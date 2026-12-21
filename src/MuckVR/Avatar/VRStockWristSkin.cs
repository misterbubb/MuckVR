using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace MuckVR
{
    /// <summary>Adds wrists to a local copy of Muck's skinned body.</summary>
    internal sealed class VRStockWristSkin : IDisposable
    {
        private const int VertexCount = 1465;
        private const int IndexCount = 5142;
        private const int StockBoneCount = 12;
        private const int LeftForearmIndex = 5;
        private const int RightForearmIndex = 7;
        private const float RingMin = 1.96533f;
        private const float RingMax = 1.98517f;
        // Area centroids of the closed cross-sections through the central palm
        // band, measured in the forearm bind spaces of this mesh revision.
        private static readonly Vector3 LeftPalm = new Vector3(-0.047397f, 2.288079f, 0.020951f);
        private static readonly Vector3 RightPalm = new Vector3(0.047398f, 2.288079f, 0.020951f);
        // Intersections of the centroid's -Z ray with stock triangles
        // (326, 487, 330) and (781, 785, 794), respectively.
        private static readonly Vector3 LeftPalmSurface = new Vector3(LeftPalm.x, LeftPalm.y, -0.07172429f);
        private static readonly Vector3 RightPalmSurface = new Vector3(RightPalm.x, RightPalm.y, -0.07172429f);
        // Dorsal point of the stock left wrist seam (vertex 395 in forearm bind space).
        private static readonly Vector3 LeftWristDorsal = new Vector3(-0.01448818f, 1.96785628f, 0.11103874f);

        // Steam Muck's Unity 2019.4.19f1 Cube mesh, path ID 576 in sharedassets0.
        // The imported mesh is CPU-unreadable. Read this one inline record from
        // the user's installation, with a hash guard before decoding its layout.
        private const int RecordOffset = 4662544;
        private const int RecordSize = 123240;
        private const string RecordHash = "6C68876AFF3B7CD6EBFABD03D3847ED6D493D827EE68E0318FB6670DA135C1C3";
        private const int BindPoseOffset = 176;
        private const int IndexOffset = 1308;
        private const int VertexOffset = 11660;
        private const int UvOffset = VertexOffset + 58608;
        private const int WeightOffset = VertexOffset + 64480;

        private struct Vertex
        {
            public Vector3 Position;
            public Vector3 Normal;
            public Vector4 Tangent;
        }

        private struct HalfUv
        {
            public ushort U;
            public ushort V;
        }

        private readonly SkinnedMeshRenderer renderer;
        private readonly Mesh stockMesh;
        private readonly bool stockOffscreenUpdate;
        private readonly Bounds stockBounds;
        private readonly Mesh localMesh;
        private readonly Transform[] stockBones;
        private readonly Transform leftTip;
        private readonly Transform rightTip;
        private readonly Vector3 leftTipRest;
        private readonly Vector3 rightTipRest;
        private readonly VRFingerSkin.Digit[] leftDigits, rightDigits;
        private VRHandsOnlyView handsOnlyView;

        internal Transform LeftWrist { get; private set; }
        internal Transform RightWrist { get; private set; }
        internal Vector3 LeftPalmPosition => LeftWrist.TransformPoint(LeftPalm - LeftWrist.localPosition);
        internal Vector3 RightPalmPosition => RightWrist.TransformPoint(RightPalm - RightWrist.localPosition);
        internal Vector3 LeftPalmSurfacePosition => LeftWrist.TransformPoint(LeftPalmSurface - LeftWrist.localPosition);
        internal Vector3 RightPalmSurfacePosition => RightWrist.TransformPoint(RightPalmSurface - RightWrist.localPosition);
        internal Vector3 LeftPalmNormal => LeftWrist.TransformDirection(Vector3.back);
        internal VRHandFingers LeftFingers { get; private set; }
        internal VRHandFingers RightFingers { get; private set; }
        internal Transform[] PoseBones { get; }
        internal Matrix4x4[] BindPoses => localMesh.bindposes;
        internal Quaternion NeutralHeadRotation(Transform head)
        {
            // Inverse bind matrices map each bone into the stock mesh frame.
            const int headBone = 3;
            return stockBones[headBone] == head
                ? renderer.transform.rotation * BindPoses[headBone].inverse.rotation
                : head.rotation;
        }
        internal VRBodyCrouch CreateCrouch() => VRBodyCrouch.Create(stockBones);
        internal Pose LeftWristDisplayPose
        {
            get
            {
                Transform forearm = LeftWrist.parent;
                // Match the seam's equal forearm/wrist skin weights as the wrist bends.
                Vector3 forearmPoint = forearm.TransformPoint(LeftWristDorsal);
                Vector3 wristPoint = LeftWrist.TransformPoint(LeftWristDorsal - LeftWrist.localPosition);
                return new Pose((forearmPoint + wristPoint) * .5f,
                    Quaternion.LookRotation(-forearm.forward, forearm.right));
            }
        }

        internal static VRStockWristSkin Attach(Transform avatar, Transform leftForearm, Transform leftTip,
            Transform rightForearm, Transform rightTip, string dataPath)
        {
            if (leftForearm == null || rightForearm == null || leftTip == null || rightTip == null ||
                leftTip.parent != leftForearm || rightTip.parent != rightForearm)
                return null;

            foreach (var renderer in avatar.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Mesh source = renderer.sharedMesh;
                if (source == null || source.name != "Cube" || source.vertexCount != VertexCount || source.subMeshCount != 3)
                    continue;
                Transform[] bones = renderer.bones;
                if (bones.Length != StockBoneCount || bones[LeftForearmIndex] != leftForearm ||
                    bones[RightForearmIndex] != rightForearm)
                    continue;

                byte[] record = ReadStockRecord(dataPath);
                Mesh mesh = MakeLocalMesh(source, record, out Vector3 leftPivot, out Vector3 rightPivot);
                return new VRStockWristSkin(renderer, bones, mesh, leftTip, rightTip, leftPivot, rightPivot);
            }
            return null;
        }

        private VRStockWristSkin(SkinnedMeshRenderer renderer, Transform[] bones, Mesh mesh,
            Transform leftTip, Transform rightTip, Vector3 leftPivot, Vector3 rightPivot)
        {
            this.renderer = renderer;
            stockMesh = renderer.sharedMesh;
            stockOffscreenUpdate = renderer.updateWhenOffscreen;
            stockBounds = renderer.localBounds;
            localMesh = mesh;
            stockBones = bones;
            this.leftTip = leftTip;
            this.rightTip = rightTip;
            leftTipRest = leftTip.localPosition;
            rightTipRest = rightTip.localPosition;

            try
            {
                LeftWrist = AddWrist(leftTip, leftPivot, "MuckVR Left Wrist");
                RightWrist = AddWrist(rightTip, rightPivot, "MuckVR Right Wrist");
                Mesh withFingers = VRFingerSkin.TryBuild(localMesh, StockBoneCount, StockBoneCount + 1,
                    out leftDigits, out rightDigits);
                if (withFingers != null)
                {
                    Object.Destroy(localMesh);
                    localMesh = withFingers;
                }
                var localBones = new Transform[localMesh.bindposes.Length];
                Array.Copy(bones, localBones, bones.Length);
                localBones[StockBoneCount] = LeftWrist;
                localBones[StockBoneCount + 1] = RightWrist;
                if (withFingers != null)
                {
                    LeftFingers = new VRHandFingers(LeftWrist, leftDigits, localBones,
                        LeftPalm - leftPivot, LeftPalmSurface - leftPivot);
                    RightFingers = new VRHandFingers(RightWrist, rightDigits, localBones,
                        RightPalm - rightPivot, RightPalmSurface - rightPivot);
                }
                renderer.bones = localBones;
                renderer.sharedMesh = localMesh;
                // Unity's imported culling bounds cover the authored animations.
                // VR can pose the stock hands well outside that volume.
                renderer.updateWhenOffscreen = true;
                PoseBones = localBones;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void UpdateView(Transform avatar, Transform weapon, bool handsOnly, bool leftTracked, bool rightTracked)
        {
            if (!handsOnly)
            {
                handsOnlyView?.Restore();
                return;
            }

            if (handsOnlyView == null)
                handsOnlyView = new VRHandsOnlyView(renderer, localMesh, StockBoneCount, StockBoneCount + 1,
                    LeftFingers != null ? leftDigits : null, RightFingers != null ? rightDigits : null);
            handsOnlyView.Show(avatar, weapon, leftTracked, rightTracked);
        }

        private static byte[] ReadStockRecord(string dataPath)
        {
            string path = Path.Combine(dataPath, "sharedassets0.assets");
            using (var file = File.OpenRead(path))
            using (var reader = new BinaryReader(file))
            using (var sha = SHA256.Create())
            {
                file.Position = RecordOffset;
                byte[] record = reader.ReadBytes(RecordSize);
                string hash = BitConverter.ToString(sha.ComputeHash(record)).Replace("-", "");
                if (record.Length != RecordSize || hash != RecordHash)
                    throw new InvalidDataException("Muck's installed body mesh does not match the supported revision.");
                return record;
            }
        }

        private static Mesh MakeLocalMesh(Mesh source, byte[] record, out Vector3 leftPivot, out Vector3 rightPivot)
        {
            var vertices = new Vertex[VertexCount];
            var uvs = new HalfUv[VertexCount];
            var indices = new ushort[IndexCount];
            var bindPoses = new Matrix4x4[StockBoneCount + 2];
            var weights = new BoneWeight[VertexCount];
            using (var reader = new BinaryReader(new MemoryStream(record, false)))
            {
                reader.BaseStream.Position = BindPoseOffset;
                for (int i = 0; i < StockBoneCount; i++)
                    for (int row = 0; row < 4; row++)
                        for (int column = 0; column < 4; column++)
                            bindPoses[i][row, column] = reader.ReadSingle();

                reader.BaseStream.Position = IndexOffset;
                for (int i = 0; i < indices.Length; i++)
                    indices[i] = reader.ReadUInt16();

                reader.BaseStream.Position = VertexOffset;
                for (int i = 0; i < vertices.Length; i++)
                {
                    vertices[i].Position = ReadVector(reader);
                    vertices[i].Normal = ReadVector(reader);
                    vertices[i].Tangent = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                }

                reader.BaseStream.Position = UvOffset;
                for (int i = 0; i < uvs.Length; i++)
                    uvs[i] = new HalfUv { U = reader.ReadUInt16(), V = reader.ReadUInt16() };

                reader.BaseStream.Position = WeightOffset;
                for (int i = 0; i < weights.Length; i++)
                {
                    weights[i] = new BoneWeight
                    {
                        weight0 = reader.ReadSingle(), weight1 = reader.ReadSingle(),
                        weight2 = reader.ReadSingle(), weight3 = reader.ReadSingle(),
                        boneIndex0 = reader.ReadInt32(), boneIndex1 = reader.ReadInt32(),
                        boneIndex2 = reader.ReadInt32(), boneIndex3 = reader.ReadInt32()
                    };
                }
            }

            leftPivot = AddWristWeights(vertices, weights, bindPoses, LeftForearmIndex, StockBoneCount);
            rightPivot = AddWristWeights(vertices, weights, bindPoses, RightForearmIndex, StockBoneCount + 1);

            var mesh = new Mesh { name = "MuckVR Local " + source.name };
            try
            {
                mesh.SetVertexBufferParams(VertexCount,
                    new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                    new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
                    new VertexAttributeDescriptor(VertexAttribute.Tangent, VertexAttributeFormat.Float32, 4),
                    new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float16, 2, 1));
                mesh.SetVertexBufferData(vertices, 0, 0, vertices.Length);
                mesh.SetVertexBufferData(uvs, 0, 0, uvs.Length, 1);
                mesh.SetIndexBufferParams(IndexCount, IndexFormat.UInt16);
                mesh.SetIndexBufferData(indices, 0, 0, indices.Length);
                mesh.subMeshCount = source.subMeshCount;
                for (int i = 0; i < source.subMeshCount; i++)
                    mesh.SetSubMesh(i, source.GetSubMesh(i), MeshUpdateFlags.DontRecalculateBounds);

                mesh.bindposes = bindPoses;
                mesh.boneWeights = weights;
                mesh.bounds = source.bounds;
                return mesh;
            }
            catch
            {
                Object.Destroy(mesh);
                throw;
            }
        }

        private static Vector3 AddWristWeights(Vertex[] vertices, BoneWeight[] weights, Matrix4x4[] bindPoses,
            int forearm, int wrist)
        {
            var ring = new HashSet<Vector3>();
            Vector3 center = Vector3.zero;
            for (int i = 0; i < weights.Length; i++)
            {
                BoneWeight weight = weights[i];
                // On this mesh the wrist and everything past it is fully
                // weighted to this slot. Keep elbow blend weights verbatim.
                if (weight.boneIndex0 != forearm || weight.weight0 != 1f)
                    continue;
                Vector3 point = bindPoses[forearm].MultiplyPoint3x4(vertices[i].Position);
                if (point.y < RingMin)
                    continue;
                if (point.y <= RingMax)
                {
                    if (ring.Add(vertices[i].Position))
                        center += point;
                    weight.weight0 = 0.5f;
                    weight.weight1 = 0.5f;
                    weight.boneIndex1 = wrist;
                }
                else
                {
                    weight.boneIndex0 = wrist;
                }
                weights[i] = weight;
            }
            if (ring.Count != 8)
                throw new InvalidDataException("The installed forearm is missing its measured wrist ring.");

            center /= ring.Count;
            // The child has the same axes as the original forearm at rest.
            // Both weights therefore produce identical positions at rest.
            bindPoses[wrist] = Matrix4x4.Translate(-center) * bindPoses[forearm];
            return center;
        }

        private static Vector3 ReadVector(BinaryReader reader) =>
            new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

        private static Transform AddWrist(Transform tip, Vector3 pivot, string name)
        {
            Transform wrist = new GameObject(name).transform;
            wrist.SetParent(tip.parent, false);
            wrist.localPosition = pivot;
            tip.SetParent(wrist, false);
            tip.localPosition -= pivot;
            return wrist;
        }

        private static void RemoveWrist(Transform tip, Transform wrist, Vector3 restPosition)
        {
            if (tip != null && wrist != null)
            {
                tip.SetParent(wrist.parent, false);
                tip.localPosition = restPosition;
            }
            if (wrist != null)
                Object.Destroy(wrist.gameObject);
        }

        public void Dispose()
        {
            handsOnlyView?.Dispose();
            if (renderer != null)
            {
                renderer.sharedMesh = stockMesh;
                renderer.bones = stockBones;
                renderer.updateWhenOffscreen = stockOffscreenUpdate;
                renderer.localBounds = stockBounds;
            }
            RemoveWrist(leftTip, LeftWrist, leftTipRest);
            RemoveWrist(rightTip, RightWrist, rightTipRest);
            Object.Destroy(localMesh);
        }
    }
}
