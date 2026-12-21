using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MuckVR
{
    internal sealed class VRBowShape : IDisposable
    {
        internal sealed class Profile
        {
            public readonly int VertexCount;
            public readonly Vector3 ArrowRest;
            public readonly Vector3 StringRest;
            public readonly float HalfString;
            public readonly float CenterBand;
            public readonly float StringRadius;
            public readonly float GripHeight;
            public readonly int[] StringRanges;

            public Profile(int vertices, float restX, float restSide, float stringX, float halfString,
                float centerBand, float radius, float gripHeight, params int[] stringRanges)
            {
                VertexCount = vertices;
                ArrowRest = new Vector3(restX, restSide, 0f);
                StringRest = Vector3.right * stringX;
                HalfString = halfString;
                CenterBand = centerBand;
                StringRadius = radius;
                GripHeight = gripHeight;
                StringRanges = stringRanges;
            }
        }

        // Keep the original arrow seats and stock string rings. These lower
        // riser sections leave room for the shaft above the posed left hand.
        private static readonly Profile Wooden = new Profile(486, .012086705f, .023215113f, .28039071f, 1.0380124f,
            .007708534f, .014989614f, -.221f,
            60, 65, 78, 87, 92, 95, 132, 135, 148, 159, 240, 261, 366, 389, 478, 481);
        private static readonly Profile Ancient = new Profile(944, .024484189f, .032455996f, .56078142f, 2.0760248f,
            0f, .029979229f, -.4f,
            75, 78, 103, 114, 422, 437, 538, 541, 566, 577, 885, 900);

        private readonly Vector3[] baseVertices;
        private readonly Vector3[] baseNormals;
        private readonly Vector4[] baseTangents;
        private readonly Vector3[] posedVertices;
        private readonly Vector3[] posedNormals;
        private readonly Vector4[] posedTangents;
        private readonly List<Vector3> gripSection;
        private Vector3 lastDisplacement;

        internal Mesh Mesh { get; }
        internal Profile Dimensions { get; }
        internal float HandleRadius { get; }
        internal Vector3 GripCenter { get; }

        internal static Profile FindProfile(Mesh mesh)
        {
            if (mesh == null || mesh.subMeshCount != 1)
                return null;
            uint indices = mesh.GetIndexCount(0);
            if (indices == 756 && mesh.vertexCount == Wooden.VertexCount)
                return Wooden;
            return indices == 2016 && mesh.vertexCount == Ancient.VertexCount ? Ancient : null;
        }

        internal static VRBowShape Create(Mesh source, string dataPath)
        {
            Profile profile = FindProfile(source);
            if (profile == null || !VRStockMesh.TryRead(source, dataPath, out Vector3[] positions,
                out int[] indices, out byte[] stream))
                return null;

            List<Vector3> section = GetRiserSection(profile, positions, indices);
            if (section.Count == 0)
                return null;

            var normals = new Vector3[positions.Length];
            var tangents = new Vector4[positions.Length];
            var uv = new Vector2[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                int offset = i * VRStockMesh.VertexStride;
                normals[i] = new Vector3(Half(stream, offset + 12), Half(stream, offset + 14), Half(stream, offset + 16));
                tangents[i] = new Vector4(Half(stream, offset + 20), Half(stream, offset + 22),
                    Half(stream, offset + 24), Half(stream, offset + 26));
                uv[i] = new Vector2(Half(stream, offset + 28), Half(stream, offset + 30));
            }

            return new VRBowShape(profile, section, positions, normals, tangents, uv, indices, source.bounds);
        }

        internal static List<Vector3> GetRiserSection(Profile profile, Vector3[] positions, int[] indices)
        {
            var stringVertices = new bool[positions.Length];
            for (int range = 0; range < profile.StringRanges.Length; range += 2)
                for (int i = profile.StringRanges[range]; i <= profile.StringRanges[range + 1]; i++)
                    stringVertices[i] = true;
            var section = new List<Vector3>();
            for (int i = 0; i < indices.Length; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if (stringVertices[a] || stringVertices[b] || stringVertices[c])
                    continue;
                AddSectionPoint(positions[a], positions[b], profile.GripHeight, section);
                AddSectionPoint(positions[b], positions[c], profile.GripHeight, section);
                AddSectionPoint(positions[c], positions[a], profile.GripHeight, section);
            }
            return section;
        }

        private VRBowShape(Profile dimensions, List<Vector3> section, Vector3[] positions, Vector3[] normals,
            Vector4[] tangents, Vector2[] uv, int[] indices, Bounds originalBounds)
        {
            Dimensions = dimensions;
            gripSection = section;
            var bounds = new Bounds(section[0], Vector3.zero);
            foreach (Vector3 point in section)
                bounds.Encapsulate(point);
            GripCenter = bounds.center;
            foreach (Vector3 point in section)
                HandleRadius = Mathf.Max(HandleRadius, Vector3.Distance(GripCenter, point));
            baseVertices = positions;
            baseNormals = normals;
            baseTangents = tangents;
            posedVertices = (Vector3[])positions.Clone();
            posedNormals = (Vector3[])normals.Clone();
            posedTangents = (Vector4[])tangents.Clone();
            Mesh = new Mesh { name = "MuckVR Local Bow" };
            Mesh.MarkDynamic();
            Mesh.vertices = positions;
            Mesh.normals = normals;
            Mesh.tangents = tangents;
            Mesh.uv = uv;
            Mesh.triangles = indices;
            Mesh.bounds = originalBounds;
        }

        private static float Half(byte[] bytes, int offset) => Mathf.HalfToFloat(BitConverter.ToUInt16(bytes, offset));

        private static void AddSectionPoint(Vector3 from, Vector3 to, float z, List<Vector3> section)
        {
            if ((from.z < z) == (to.z < z))
                return;
            Vector3 point = Vector3.LerpUnclamped(from, to, (z - from.z) / (to.z - from.z));
            section.Add(new Vector3(point.x, point.y, z));
        }

        internal float HandleDepth(Vector3 localPalmNormal)
        {
            // Support distance from the handle center to the face touching the palm.
            float depth = 0f;
            foreach (Vector3 point in gripSection)
                depth = Mathf.Max(depth, Vector3.Dot(GripCenter - point, localPalmNormal));
            return depth;
        }

        internal void SetNock(Vector3 localNock)
        {
            Vector3 displacement = localNock - Dimensions.StringRest;
            if (displacement == lastDisplacement)
                return;
            lastDisplacement = displacement;

            float span = Dimensions.HalfString - Dimensions.CenterBand;
            Quaternion lower = Quaternion.FromToRotation(Vector3.forward, Vector3.forward * span + displacement);
            Quaternion upper = Quaternion.FromToRotation(Vector3.forward, Vector3.forward * span - displacement);
            int[] ranges = Dimensions.StringRanges;
            for (int range = 0; range < ranges.Length; range += 2)
            {
                for (int i = ranges[range]; i <= ranges[range + 1]; i++)
                {
                    Vector3 point = baseVertices[i];
                    float weight = 1f - Mathf.InverseLerp(Dimensions.CenterBand, Dimensions.HalfString, Mathf.Abs(point.z));
                    Quaternion rotation = point.z < 0f ? lower : point.z > 0f ? upper : Quaternion.Slerp(lower, upper, .5f);
                    posedVertices[i] = point + displacement * weight;
                    posedNormals[i] = rotation * baseNormals[i];
                    Vector4 tangent = baseTangents[i];
                    Vector3 xyz = rotation * new Vector3(tangent.x, tangent.y, tangent.z);
                    posedTangents[i] = new Vector4(xyz.x, xyz.y, xyz.z, tangent.w);
                }
            }
            Mesh.vertices = posedVertices;
            Mesh.normals = posedNormals;
            Mesh.tangents = posedTangents;
            Mesh.RecalculateBounds();
        }

        public void Dispose() => Object.Destroy(Mesh);
    }
}
