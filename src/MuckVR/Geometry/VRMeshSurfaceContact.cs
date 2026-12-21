using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace MuckVR
{
    // Narrow phase for two triangle surfaces. Unity's penetration query
    // supplies the preceding, inexpensive convex overlap and response.
    internal sealed class VRMeshSurfaceContact
    {
        private readonly struct Triangle
        {
            internal readonly Vector3 A, B, C;
            internal readonly Bounds Bounds;

            internal Triangle(Vector3 a, Vector3 b, Vector3 c)
            {
                A = a;
                B = b;
                C = c;
                Bounds = new Bounds(a, Vector3.zero);
                Bounds.Encapsulate(b);
                Bounds.Encapsulate(c);
            }
        }

        private sealed class Node
        {
            internal Bounds Bounds;
            internal Node Left, Right;
            internal int Start, Count;
        }

        private sealed class CenterOrder : IComparer<Triangle>
        {
            private readonly int axis;
            internal CenterOrder(int axis) => this.axis = axis;
            public int Compare(Triangle a, Triangle b) => a.Bounds.center[axis].CompareTo(b.Bounds.center[axis]);
        }

        private sealed class Entry
        {
            internal Task<VRMeshSurfaceContact> Building;
            internal VRMeshSurfaceContact Surface;
        }

        private static readonly Dictionary<Mesh, Entry> Cache = new Dictionary<Mesh, Entry>();
        private static readonly CenterOrder[] Orders = { new CenterOrder(0), new CenterOrder(1), new CenterOrder(2) };
        private readonly Triangle[] triangles;
        private readonly Node root;

        private VRMeshSurfaceContact(Vector3[] vertices, int[] indices)
        {
            triangles = new Triangle[indices.Length / 3];
            for (int i = 0; i < triangles.Length; i++)
                triangles[i] = new Triangle(vertices[indices[i * 3]], vertices[indices[i * 3 + 1]], vertices[indices[i * 3 + 2]]);
            if (triangles.Length > 0)
                root = Build(0, triangles.Length);
        }

        internal static void Clear() => Cache.Clear();

        internal readonly struct SurfaceMotion
        {
            private readonly Matrix4x4 from, to;

            internal SurfaceMotion(Matrix4x4 from, Matrix4x4 to)
            {
                this.from = from;
                this.to = to;
            }

            internal bool Enters(Vector3 normal, Vector3 point) =>
                Vector3.Dot(normal, to.MultiplyPoint3x4(point) - from.MultiplyPoint3x4(point)) < 0f;
        }

        internal static bool TryContact(Mesh obstacle, Matrix4x4 toObstacle, Vector3[] heldVertices, int[] heldTriangles,
            Vector3[] transformed, out Vector3 normal, out Vector3 point, out bool ready, Bounds? heldBounds = null,
            SurfaceMotion? approach = null)
        {
            normal = point = default;
            VRMeshSurfaceContact surface = GetSurface(obstacle);
            ready = surface != null;
            return ready && surface.root != null &&
                (!heldBounds.HasValue || surface.HasTriangleBounds(surface.root, TransformBounds(heldBounds.Value, toObstacle))) &&
                surface.TryContactTransformed(heldTriangles, TransformPoints(toObstacle, heldVertices, transformed),
                    approach, out normal, out point);
        }

        private static VRMeshSurfaceContact GetSurface(Mesh obstacle)
        {
            if (!Cache.TryGetValue(obstacle, out Entry entry))
            {
                Vector3[] vertices = obstacle.vertices;
                int[] indices = obstacle.triangles;
                entry = new Entry();
                Cache.Add(obstacle, entry);
                // Muck's terrain can contain a whole map in one MeshCollider.
                // Take the Unity snapshot here, then build from plain arrays
                // off the headset frame. Keep the native hull during the build.
                if (indices.Length > 3 * 4096)
                    entry.Building = Task.Run(() => new VRMeshSurfaceContact(vertices, indices));
                else
                    entry.Surface = new VRMeshSurfaceContact(vertices, indices);
            }
            if (entry.Building != null && entry.Building.Status == TaskStatus.RanToCompletion)
            {
                entry.Surface = entry.Building.Result;
                entry.Building = null;
            }
            VRMeshSurfaceContact surface = entry.Surface;
            return surface;
        }

        private static Vector3[] TransformPoints(Matrix4x4 matrix, Vector3[] points, Vector3[] transformed)
        {
            for (int i = 0; i < points.Length; i++)
                transformed[i] = matrix.MultiplyPoint3x4(points[i]);
            return transformed;
        }

        private bool TryContactTransformed(int[] indices, Vector3[] points, SurfaceMotion? approach,
            out Vector3 normal, out Vector3 point)
        {
            normal = point = default;
            for (int i = 0; i < indices.Length; i += 3)
            {
                var triangle = new Triangle(points[indices[i]], points[indices[i + 1]], points[indices[i + 2]]);
                if (Intersects(root, triangle, approach, out normal, out point))
                    return true;
            }
            return false;
        }

        internal static Bounds TransformBounds(Bounds bounds, Matrix4x4 matrix)
        {
            Vector3 e = bounds.extents;
            var extent = new Vector3(
                Mathf.Abs(matrix.m00) * e.x + Mathf.Abs(matrix.m01) * e.y + Mathf.Abs(matrix.m02) * e.z,
                Mathf.Abs(matrix.m10) * e.x + Mathf.Abs(matrix.m11) * e.y + Mathf.Abs(matrix.m12) * e.z,
                Mathf.Abs(matrix.m20) * e.x + Mathf.Abs(matrix.m21) * e.y + Mathf.Abs(matrix.m22) * e.z);
            var result = new Bounds(matrix.MultiplyPoint3x4(bounds.center), 2f * extent);
            result.Expand(.0001f);
            return result;
        }

        private bool HasTriangleBounds(Node node, Bounds bounds)
        {
            if (!node.Bounds.Intersects(bounds))
                return false;
            if (node.Left != null)
                return HasTriangleBounds(node.Left, bounds) || HasTriangleBounds(node.Right, bounds);
            for (int i = node.Start; i < node.Start + node.Count; i++)
                if (triangles[i].Bounds.Intersects(bounds))
                    return true;
            return false;
        }

        private Node Build(int start, int count)
        {
            Bounds bounds = triangles[start].Bounds;
            for (int i = start + 1; i < start + count; i++)
                bounds.Encapsulate(triangles[i].Bounds);
            var node = new Node { Bounds = bounds, Start = start, Count = count };
            if (count <= 8)
                return node;

            Vector3 size = bounds.size;
            int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            Array.Sort(triangles, start, count, Orders[axis]);
            int half = count / 2;
            node.Left = Build(start, half);
            node.Right = Build(start + half, count - half);
            return node;
        }

        private bool Intersects(Node node, Triangle triangle, SurfaceMotion? approach,
            out Vector3 normal, out Vector3 point)
        {
            normal = point = default;
            if (!node.Bounds.Intersects(triangle.Bounds))
                return false;
            if (node.Left != null)
                return Intersects(node.Left, triangle, approach, out normal, out point) ||
                    Intersects(node.Right, triangle, approach, out normal, out point);
            for (int i = node.Start; i < node.Start + node.Count; i++)
                if (triangles[i].Bounds.Intersects(triangle.Bounds) && Overlaps(triangles[i], triangle))
                {
                    Triangle hit = triangles[i];
                    normal = Vector3.Cross(hit.B - hit.A, hit.C - hit.A).normalized;
                    if (!TryCross(triangle, hit, out point) && !TryCross(hit, triangle, out point))
                        point = hit.A;
                    if (!approach.HasValue || approach.Value.Enters(normal, point))
                        return true;
                }
            return false;
        }

        private static bool TryCross(Triangle edge, Triangle face, out Vector3 point) =>
            TryCross(edge.A, edge.B, face, out point) || TryCross(edge.B, edge.C, face, out point) ||
            TryCross(edge.C, edge.A, face, out point);

        private static bool TryCross(Vector3 from, Vector3 to, Triangle face, out Vector3 point)
        {
            point = default;
            Vector3 travel = to - from, ab = face.B - face.A, ac = face.C - face.A;
            Vector3 p = Vector3.Cross(travel, ac);
            float det = Vector3.Dot(ab, p);
            if (Mathf.Abs(det) < 1e-12f)
                return false;
            Vector3 origin = from - face.A;
            float u = Vector3.Dot(origin, p) / det;
            if (u < 0f || u > 1f)
                return false;
            Vector3 q = Vector3.Cross(origin, ab);
            float v = Vector3.Dot(travel, q) / det;
            float t = Vector3.Dot(ac, q) / det;
            if (v < 0f || u + v > 1f || t < 0f || t > 1f)
                return false;
            point = from + travel * t;
            return true;
        }

        private static bool Overlaps(Triangle a, Triangle b)
        {
            Vector3 a0 = a.B - a.A, a1 = a.C - a.B, a2 = a.A - a.C;
            Vector3 b0 = b.B - b.A, b1 = b.C - b.B, b2 = b.A - b.C;
            Vector3 an = Vector3.Cross(a0, a1).normalized, bn = Vector3.Cross(b0, b1).normalized;
            if (an == Vector3.zero || bn == Vector3.zero)
                return false;
            if (Separated(a, b, an) || Separated(a, b, bn))
                return false;
            if (Vector3.Cross(an, bn).sqrMagnitude < 1e-8f)
            {
                // Coplanar triangles also need their in-plane edge axes.
                return !SeparatedByEdge(a, b, an, a0, a1, a2) &&
                    !SeparatedByEdge(a, b, bn, b0, b1, b2);
            }
            return !SeparatedByEdge(a, b, a0, b0, b1, b2) &&
                !SeparatedByEdge(a, b, a1, b0, b1, b2) &&
                !SeparatedByEdge(a, b, a2, b0, b1, b2);
        }

        private static bool SeparatedByEdge(Triangle a, Triangle b, Vector3 axis, Vector3 p, Vector3 q, Vector3 r) =>
            Separated(a, b, Vector3.Cross(axis, p)) || Separated(a, b, Vector3.Cross(axis, q)) ||
            Separated(a, b, Vector3.Cross(axis, r));

        private static bool Separated(Triangle a, Triangle b, Vector3 axis)
        {
            if (axis.sqrMagnitude <= 1e-16f)
                return false;
            float a1 = Vector3.Dot(a.B - a.A, axis), a2 = Vector3.Dot(a.C - a.A, axis);
            float b0 = Vector3.Dot(b.A - a.A, axis), b1 = Vector3.Dot(b.B - a.A, axis), b2 = Vector3.Dot(b.C - a.A, axis);
            return Mathf.Max(0f, Mathf.Max(a1, a2)) < Mathf.Min(b0, Mathf.Min(b1, b2)) ||
                Mathf.Max(b0, Mathf.Max(b1, b2)) < Mathf.Min(0f, Mathf.Min(a1, a2));
        }
    }
}
