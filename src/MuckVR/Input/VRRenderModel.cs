using UnityEngine;
using Valve.VR;
using System.Collections;
using System.Collections.Generic;
using MuckVR.Diagnostics;

namespace MuckVR
{
    public class VRRenderModel : MonoBehaviour
    {
        private uint trackedDeviceIndex = OpenVR.k_unTrackedDeviceIndexInvalid;
        private CVRRenderModels renderModels;
        private string renderModelName;
        private bool isLoading = false;
        private bool meshVisible = true;

        private GameObject modelObject;
        private Mesh loadedMesh;
        private Material loadedMaterial;
        private Texture2D loadedTexture;

        internal void SetMeshVisible(bool visible)
        {
            if (meshVisible == visible)
                return;
            meshVisible = visible;
            if (modelObject != null)
                modelObject.SetActive(meshVisible);
        }

        public void SetDeviceIndex(uint index)
        {
            if (trackedDeviceIndex == index) return;

            trackedDeviceIndex = index;
            renderModels = OpenVR.RenderModels;

            if (renderModels == null)
            {
                VRDiag.Error(DiagCat.Hands, "[VR RenderModel] RenderModels interface is null");
                return;
            }

            StartCoroutine(LoadRenderModel());
        }

        private IEnumerator LoadRenderModel()
        {
            if (isLoading || trackedDeviceIndex == OpenVR.k_unTrackedDeviceIndexInvalid)
                yield break;

            isLoading = true;

            // Get the render model name for this device
            var error = ETrackedPropertyError.TrackedProp_Success;
            var capacity = OpenVR.System.GetStringTrackedDeviceProperty(trackedDeviceIndex,
                ETrackedDeviceProperty.Prop_RenderModelName_String, null, 0, ref error);

            if (capacity > 1)
            {
                var buffer = new System.Text.StringBuilder((int)capacity);
                OpenVR.System.GetStringTrackedDeviceProperty(trackedDeviceIndex,
                    ETrackedDeviceProperty.Prop_RenderModelName_String, buffer, capacity, ref error);
                renderModelName = buffer.ToString();
            }

            if (string.IsNullOrEmpty(renderModelName))
            {
                VRDiag.Error(DiagCat.Hands, $"[VR RenderModel] Failed to get render model name for device {trackedDeviceIndex}");
                isLoading = false;
                yield break;
            }

            VRDiag.Info(DiagCat.Hands, $"[VR RenderModel] Loading model: {renderModelName} for device {trackedDeviceIndex}");

            // Load the render model
            System.IntPtr pRenderModel = System.IntPtr.Zero;
            EVRRenderModelError modelError = EVRRenderModelError.Loading;

            while (modelError == EVRRenderModelError.Loading)
            {
                modelError = renderModels.LoadRenderModel_Async(renderModelName, ref pRenderModel);
                if (modelError == EVRRenderModelError.Loading)
                    yield return null;
            }

            if (modelError != EVRRenderModelError.None)
            {
                VRDiag.Error(DiagCat.Hands, $"[VR RenderModel] Failed to load model: {modelError}");
                isLoading = false;
                yield break;
            }

            // Load the texture
            System.IntPtr pTexture = System.IntPtr.Zero;
            EVRRenderModelError textureError = EVRRenderModelError.Loading;

            var renderModel = (RenderModel_t)System.Runtime.InteropServices.Marshal.PtrToStructure(pRenderModel, typeof(RenderModel_t));

            while (textureError == EVRRenderModelError.Loading)
            {
                textureError = renderModels.LoadTexture_Async(renderModel.diffuseTextureId, ref pTexture);
                if (textureError == EVRRenderModelError.Loading)
                    yield return null;
            }

            if (textureError != EVRRenderModelError.None)
            {
                VRDiag.Error(DiagCat.Hands, $"[VR RenderModel] Failed to load texture: {textureError}");
                renderModels.FreeRenderModel(pRenderModel);
                isLoading = false;
                yield break;
            }

            // Create the mesh and material
            CreateMeshFromModel(pRenderModel, pTexture);

            // Free the native resources
            renderModels.FreeRenderModel(pRenderModel);
            renderModels.FreeTexture(pTexture);

            isLoading = false;

            VRDiag.Info(DiagCat.Hands, $"[VR RenderModel] Successfully loaded model: {renderModelName}");
        }

        private void CreateMeshFromModel(System.IntPtr pRenderModel, System.IntPtr pTexture)
        {
            var renderModel = (RenderModel_t)System.Runtime.InteropServices.Marshal.PtrToStructure(pRenderModel, typeof(RenderModel_t));
            var textureData = (RenderModel_TextureMap_t)System.Runtime.InteropServices.Marshal.PtrToStructure(pTexture, typeof(RenderModel_TextureMap_t));

            // Create mesh
            Mesh mesh = new Mesh();

            // Vertices
            Vector3[] vertices = new Vector3[renderModel.unVertexCount];
            Vector3[] normals = new Vector3[renderModel.unVertexCount];
            Vector2[] uvs = new Vector2[renderModel.unVertexCount];

            int stride = System.Runtime.InteropServices.Marshal.SizeOf(typeof(RenderModel_Vertex_t));
            for (int i = 0; i < renderModel.unVertexCount; i++)
            {
                System.IntPtr ptr = new System.IntPtr(renderModel.rVertexData.ToInt64() + i * stride);
                RenderModel_Vertex_t vert = (RenderModel_Vertex_t)System.Runtime.InteropServices.Marshal.PtrToStructure(ptr, typeof(RenderModel_Vertex_t));

                vertices[i] = new Vector3(vert.vPosition.v0, vert.vPosition.v1, -vert.vPosition.v2);
                normals[i] = new Vector3(vert.vNormal.v0, vert.vNormal.v1, -vert.vNormal.v2);
                uvs[i] = new Vector2(vert.rfTextureCoord0, vert.rfTextureCoord1);
            }

            // Triangles - read as uint16 indices
            int triangleCount = (int)renderModel.unTriangleCount * 3;
            int[] triangles = new int[triangleCount];

            // Copy triangle indices as unsigned 16-bit integers
            for (int i = 0; i < triangleCount; i++)
            {
                ushort index = (ushort)System.Runtime.InteropServices.Marshal.ReadInt16(renderModel.rIndexData, i * 2);
                triangles[i] = index;
            }

            // Validate indices before flipping
            bool validIndices = true;
            for (int i = 0; i < triangles.Length; i++)
            {
                if (triangles[i] < 0 || triangles[i] >= renderModel.unVertexCount)
                {
                    validIndices = false;
                    VRDiag.Error(DiagCat.Hands, $"[VR RenderModel] Invalid triangle index {triangles[i]} at position {i}, vertex count: {renderModel.unVertexCount}");
                    break;
                }
            }

            if (!validIndices)
            {
                VRDiag.Error(DiagCat.Hands, "[VR RenderModel] Mesh has invalid indices, skipping");
                return;
            }

            // Flip triangle winding for Unity
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int temp = triangles[i];
                triangles[i] = triangles[i + 2];
                triangles[i + 2] = temp;
            }

            mesh.vertices = vertices;
            mesh.normals = normals;
            mesh.uv = uvs;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();

            // Create texture
            Texture2D texture = new Texture2D(textureData.unWidth, textureData.unHeight, TextureFormat.RGBA32, false);
            byte[] textureBytes = new byte[textureData.unWidth * textureData.unHeight * 4];
            System.Runtime.InteropServices.Marshal.Copy(textureData.rubTextureMapData, textureBytes, 0, textureBytes.Length);
            texture.LoadRawTextureData(textureBytes);
            texture.Apply();

            // Create material with shader fallback chain (Standard may be stripped in shipped builds)
            Shader shader = Shader.Find("Standard")
                ?? Shader.Find("Diffuse")
                ?? Shader.Find("Mobile/Diffuse")
                ?? Shader.Find("Unlit/Texture");
            Material material = new Material(shader);
            material.mainTexture = texture;

            // Replace any prior model and free its resources
            DestroyLoadedAssets();

            modelObject = new GameObject("RenderModel_" + renderModelName);
            modelObject.transform.SetParent(transform);
            modelObject.transform.localPosition = Vector3.zero;
            modelObject.transform.localRotation = Quaternion.identity;
            modelObject.transform.localScale = Vector3.one;
            // UI layer (5): the controllers are drawn by the dedicated UI cameras alongside the
            // world-space UI, so they depth-sort against it (a hand in front occludes the HUD)
            // instead of the UI overlay blanket-covering them.
            modelObject.layer = 5;

            MeshFilter meshFilter = modelObject.AddComponent<MeshFilter>();
            meshFilter.mesh = mesh;

            MeshRenderer meshRenderer = modelObject.AddComponent<MeshRenderer>();
            meshRenderer.material = material;
            meshRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;

            loadedMesh = mesh;
            loadedMaterial = material;
            loadedTexture = texture;
            modelObject.SetActive(meshVisible);
        }

        private void DestroyLoadedAssets()
        {
            if (modelObject != null) { Destroy(modelObject); modelObject = null; }
            if (loadedMesh != null) { Destroy(loadedMesh); loadedMesh = null; }
            if (loadedMaterial != null) { Destroy(loadedMaterial); loadedMaterial = null; }
            if (loadedTexture != null) { Destroy(loadedTexture); loadedTexture = null; }
        }

        private void OnDestroy()
        {
            DestroyLoadedAssets();
        }
    }
}
