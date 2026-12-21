using System.Collections.Generic;
using UnityEngine;

namespace MuckVR
{
    internal sealed class VRHeldMeshShape
    {
        private static readonly Dictionary<Mesh, VRHeldMeshShape> Shapes = new Dictionary<Mesh, VRHeldMeshShape>();
        private readonly Mesh surface;
        private readonly bool owned;
        private readonly Vector3[] vertices;
        private readonly Bounds bounds;
        private readonly int[] triangles;
        private readonly Vector3[] boxVertices;
        private VRHeldMass? mass;
        internal Mesh Surface => surface;

        internal VRHeldMass Mass => mass ?? (mass = VRHeldMass.Measure(bounds, vertices, triangles)).Value;

        internal float DistanceToSurfaceSquared(Vector3 point, float maximumSquared)
        {
            if (bounds.SqrDistance(point) > maximumSquared)
                return float.PositiveInfinity;
            float closest = float.PositiveInfinity;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                Vector3 a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                if (normal == Vector3.zero)
                    continue;
                float distance = (point - VRTwoHandGrip.ClosestPoint(point, a, b, c, normal)).sqrMagnitude;
                closest = Mathf.Min(closest, distance);
            }
            return closest <= maximumSquared ? closest : float.PositiveInfinity;
        }

        internal bool Contacts(Mesh obstacle, Transform scenery, Pose pose, Vector3 scale,
            out Vector3 normal, out Vector3 point, out bool ready, VRMeshSurfaceContact.SurfaceMotion? approach = null)
        {
            Matrix4x4 worldToScenery = scenery.worldToLocalMatrix;
            Matrix4x4 toObstacle = worldToScenery * Matrix4x4.TRS(pose.position, pose.rotation, scale);
            if (!VRMeshSurfaceContact.TryContact(obstacle, toObstacle, vertices, triangles, boxVertices,
                out Vector3 localNormal, out Vector3 localPoint, out ready, bounds, approach))
            {
                normal = point = default;
                return false;
            }
            normal = worldToScenery.transpose.MultiplyVector(localNormal).normalized;
            point = scenery.TransformPoint(localPoint);
            return true;
        }

        private VRHeldMeshShape(Mesh mesh, Vector3[] points, int[] indices, bool owned)
        {
            surface = mesh;
            this.owned = owned;
            var unique = new List<Vector3>();
            var remap = new Dictionary<Vector3, int>();
            triangles = new int[indices.Length];
            for (int i = 0; i < indices.Length; i++)
            {
                Vector3 point = points[indices[i]];
                if (!remap.TryGetValue(point, out int index))
                {
                    index = unique.Count;
                    unique.Add(point);
                    remap.Add(point, index);
                }
                triangles[i] = index;
            }
            vertices = unique.ToArray();
            boxVertices = new Vector3[vertices.Length];
            bounds = mesh.bounds;
        }

        internal static VRHeldMeshShape For(Mesh mesh, string dataPath)
        {
            if (Shapes.TryGetValue(mesh, out VRHeldMeshShape shape))
                return shape;

            if (mesh.isReadable)
                shape = new VRHeldMeshShape(mesh, mesh.vertices, mesh.triangles, false);
            else if (VRStockMesh.TryRead(mesh, dataPath, out Vector3[] vertices, out int[] triangles))
            {
                var readable = new Mesh { name = "MuckVR held collision surface" };
                readable.vertices = vertices;
                readable.triangles = triangles;
                readable.RecalculateBounds();
                shape = new VRHeldMeshShape(readable, vertices, triangles, true);
            }
            Shapes.Add(mesh, shape);
            return shape;
        }

        internal static void Clear()
        {
            VRMeshSurfaceContact.Clear();
            foreach (VRHeldMeshShape shape in Shapes.Values)
                if (shape?.owned == true)
                    UnityEngine.Object.Destroy(shape.surface);
            Shapes.Clear();
        }

    }
}
