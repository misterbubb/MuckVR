using System.Collections.Generic;
using UnityEngine;

namespace MuckVR
{
    internal sealed class VRTwoHandGrip
    {
        private readonly struct SurfaceMesh
        {
            internal readonly Vector3[] Vertices;
            internal readonly int[] Triangles;

            internal SurfaceMesh(Vector3[] vertices, int[] triangles)
            {
                Vertices = vertices;
                Triangles = triangles;
            }
        }

        internal struct Contact
        {
            internal Vector3 Point, Center, Axis;
            internal Quaternion Wrist;
        }

        private static readonly Dictionary<Mesh, SurfaceMesh> meshes = new Dictionary<Mesh, SurfaceMesh>();
        private MeshFilter candidate, held;
        private Mesh heldMesh;
        private bool mainLeft, observedRelease;
        private int device = -1;
        private Contact contact;
        private Vector3 aimInItem;
        private Quaternion steering = Quaternion.identity;

        internal bool Supporting(bool left) => held != null && left != mainLeft;

        internal bool TryGetSteering(MeshFilter item, out Quaternion rotation)
        {
            rotation = steering;
            return held != null && held == item && heldMesh == held.sharedMesh;
        }

        internal void Reset()
        {
            candidate = null;
            device = -1;
            observedRelease = false;
            Release();
        }

        private void Release()
        {
            held = null;
            heldMesh = null;
            steering = Quaternion.identity;
        }

        internal bool Read(MeshFilter item, bool left, int supportDevice, bool pressed,
            VRPickupPalm primary, VRPickupPalm support, string dataPath)
        {
            if (item != candidate || left != mainLeft || supportDevice != device)
            {
                Reset();
                candidate = item;
                mainLeft = left;
                device = supportDevice;
            }

            if (!pressed)
            {
                Release();
                observedRelease = true;
                return false;
            }
            if (held != null && heldMesh == item.sharedMesh)
                return false;
            Release();
            if (!observedRelease)
                return false;

            observedRelease = false;
            Vector3 aim = support.Surface - primary.Surface;
            if (aim.sqrMagnitude < support.Reach * support.Reach ||
                !TryFindContact(item, primary, support, dataPath, out contact))
                return false;

            held = item;
            heldMesh = item.sharedMesh;
            aimInItem = Quaternion.Inverse(item.transform.rotation) * aim;
            return true;
        }

        internal bool TrySolve(MeshFilter item, VRPickupPalm primary, VRPickupPalm support,
            out Quaternion turn, out Vector3 surface, out Quaternion wrist, out Vector3 center, out Vector3 axis)
        {
            turn = wrist = Quaternion.identity;
            surface = center = axis = default;
            if (held == null || held != item || heldMesh != item.sharedMesh)
                return false;

            Transform prop = item.transform;
            Vector3 pivot = primary.Surface;
            Vector3 neutral = prop.rotation * aimInItem;
            Vector3 tracked = support.Surface - pivot;
            if (Vector3.Dot(neutral, tracked) <= 0f)
            {
                Release();
                return false;
            }

            turn = Quaternion.FromToRotation(neutral, tracked);
            surface = pivot + turn * (prop.TransformPoint(contact.Point) - pivot);
            if ((surface - support.Surface).sqrMagnitude > support.HandSpan * support.HandSpan)
            {
                Release();
                return false;
            }
            wrist = turn * prop.rotation * contact.Wrist;
            center = pivot + turn * (prop.TransformPoint(contact.Center) - pivot);
            axis = turn * prop.TransformDirection(contact.Axis);
            steering = turn;
            return true;
        }

        internal static bool TryFindContact(MeshFilter filter, VRPickupPalm primary, VRPickupPalm support,
            string dataPath, out Contact contact)
        {
            contact = default;
            Mesh mesh = filter.sharedMesh;
            if (mesh == null)
                return false;
            if (!meshes.TryGetValue(mesh, out SurfaceMesh data))
            {
                if (mesh.isReadable)
                    data = new SurfaceMesh(mesh.vertices, mesh.triangles);
                else if (VRStockMesh.TryRead(mesh, dataPath, out Vector3[] vertices, out int[] triangles))
                    data = new SurfaceMesh(vertices, triangles);
                meshes.Add(mesh, data);
            }
            if (data.Triangles == null)
                return false;

            Transform item = filter.transform;
            Vector3 palm = support.Surface;
            float best = support.Reach * support.Reach;
            Vector3 point = default, outward = default;
            for (int i = 0; i < data.Triangles.Length; i += 3)
            {
                Vector3 a = item.TransformPoint(data.Vertices[data.Triangles[i]]);
                Vector3 b = item.TransformPoint(data.Vertices[data.Triangles[i + 1]]);
                Vector3 c = item.TransformPoint(data.Vertices[data.Triangles[i + 2]]);
                Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                if (normal == Vector3.zero)
                    continue;
                Vector3 closest = ClosestPoint(palm, a, b, c, normal);
                float distance = (closest - palm).sqrMagnitude;
                if (distance > best)
                    continue;
                if (Vector3.Dot(normal, palm - closest) < 0f)
                    normal = -normal;
                if (Vector3.Dot(normal, support.Normal) >= 0f)
                    continue;
                point = closest;
                outward = normal;
                best = distance;
            }

            if (outward == Vector3.zero || (point - primary.Surface).sqrMagnitude < primary.Reach * primary.Reach)
                return false;

            Vector3 inward = -outward;
            Quaternion wrist = Quaternion.FromToRotation(support.Normal, inward) * support.Rotation;
            Vector3 worldAxis = Vector3.zero;
            Vector3 gripCenter = point + inward * SurfaceRadius(item, data, point, inward, support.Reach);
            VRWeaponGripGeometry handle = VRWeaponGripGeometry.ForMesh(mesh, dataPath);
            if (handle != null)
            {
                Vector3 tangent = Vector3.ProjectOnPlane(item.TransformDirection(handle.ShaftAxis), outward).normalized;
                if (tangent != Vector3.zero)
                {
                    Vector3 thumb = wrist * Vector3.right;
                    if (Vector3.Dot(thumb, tangent) < 0f)
                        tangent = -tangent;
                    wrist = Quaternion.FromToRotation(thumb, tangent) * wrist;
                    worldAxis = tangent;
                }
            }

            contact = new Contact
            {
                Point = item.InverseTransformPoint(point),
                Center = item.InverseTransformPoint(gripCenter),
                Axis = item.InverseTransformDirection(worldAxis),
                Wrist = Quaternion.Inverse(item.rotation) * wrist
            };
            return true;
        }

        private static float SurfaceRadius(Transform item, SurfaceMesh mesh, Vector3 surface, Vector3 inward, float palmReach)
        {
            float thickness = 2f * palmReach;
            for (int i = 0; i < mesh.Triangles.Length; i += 3)
            {
                Vector3 a = item.TransformPoint(mesh.Vertices[mesh.Triangles[i]]);
                Vector3 b = item.TransformPoint(mesh.Vertices[mesh.Triangles[i + 1]]);
                Vector3 c = item.TransformPoint(mesh.Vertices[mesh.Triangles[i + 2]]);
                Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                float facing = Vector3.Dot(inward, normal);
                if (Mathf.Abs(facing) <= 1e-5f)
                    continue;
                float depth = Vector3.Dot(a - surface, normal) / facing;
                if (depth > 1e-5f && depth < thickness && IsInside(surface + inward * depth, a, b, c, normal))
                    thickness = depth;
            }
            return thickness * .5f;
        }

        internal static Vector3 ClosestPoint(Vector3 point, Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
        {
            Vector3 projected = point - normal * Vector3.Dot(point - a, normal);
            if (IsInside(projected, a, b, c, normal))
                return projected;
            Vector3 ab = ClosestOnEdge(point, a, b);
            Vector3 bc = ClosestOnEdge(point, b, c);
            Vector3 ca = ClosestOnEdge(point, c, a);
            Vector3 best = (point - ab).sqrMagnitude < (point - bc).sqrMagnitude ? ab : bc;
            return (point - best).sqrMagnitude < (point - ca).sqrMagnitude ? best : ca;
        }

        private static bool IsInside(Vector3 point, Vector3 a, Vector3 b, Vector3 c, Vector3 normal) =>
            Vector3.Dot(Vector3.Cross(b - a, point - a), normal) >= 0f &&
            Vector3.Dot(Vector3.Cross(c - b, point - b), normal) >= 0f &&
            Vector3.Dot(Vector3.Cross(a - c, point - c), normal) >= 0f;

        private static Vector3 ClosestOnEdge(Vector3 point, Vector3 a, Vector3 b)
        {
            Vector3 edge = b - a;
            return a + edge * Mathf.Clamp01(Vector3.Dot(point - a, edge) / edge.sqrMagnitude);
        }
    }
}
