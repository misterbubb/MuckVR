using System.Collections.Generic;
using UnityEngine;

namespace MuckVR
{
    /// <summary>Fits the stock tool's handle section against the local palm.</summary>
    internal sealed class VRWeaponGripGeometry
    {
        private static readonly Dictionary<Mesh, VRWeaponGripGeometry> Cache = new Dictionary<Mesh, VRWeaponGripGeometry>();
        private static readonly Dictionary<Mesh, Vector3[]> LooseVertices = new Dictionary<Mesh, Vector3[]>();
        private readonly Vector3 center;
        private readonly Vector3 axis;
        private readonly Vector3 crossAxis;
        private readonly List<Vector3> section;
        private readonly float radius;
        private readonly bool plant;

        private VRWeaponGripGeometry(Vector3 center, Vector3 axis, Vector3 crossAxis, List<Vector3> section, float radius, bool plant)
        {
            this.center = center;
            this.axis = axis;
            this.crossAxis = crossAxis;
            this.section = section;
            this.radius = radius;
            this.plant = plant;
        }

        internal static bool IsPlant(Mesh mesh) => mesh != null && mesh.subMeshCount == 1 &&
            ((mesh.name == "Cylinder" && mesh.vertexCount == 61 && mesh.GetIndexCount(0) == 138) ||
             (mesh.name == "Cube" && ((mesh.vertexCount == 332 && mesh.GetIndexCount(0) == 636) ||
                                      (mesh.vertexCount == 64 && mesh.GetIndexCount(0) == 150))));

        internal static bool IsLoose(InventoryItem item, Mesh mesh)
        {
            if (item.type is InventoryItem.ItemType.Item or InventoryItem.ItemType.Food or
                InventoryItem.ItemType.Station or InventoryItem.ItemType.Storage)
                return true;
            // Muck classifies Rock as an axe for resource damage. Its stock mesh
            // has no handle, so the visible grip still needs the loose-item fit.
            return item.type == InventoryItem.ItemType.Axe && VRStockMesh.IsRock(mesh);
        }

        internal static VRWeaponGripGeometry ForMesh(Mesh mesh, string dataPath)
        {
            if (mesh == null || mesh.subMeshCount != 1)
                return null;
            uint count = mesh.GetIndexCount(0);
            if (Cache.TryGetValue(mesh, out VRWeaponGripGeometry cached))
                return cached;

            // These cuts lie inside the verified shaft faces, clear of the
            // pommels, guards, and heads. The two side-facing models use +Y.
            Vector3 axis = Vector3.forward;
            Vector3 crossAxis = Vector3.right;
            bool plant = IsPlant(mesh);
            VRBowShape.Profile bow = null;
            float cut;
            switch (count)
            {
                case 138 when plant:
                    // Center ring of the mushroom stem.
                    axis = Vector3.up;
                    cut = .19905f;
                    break;
                case 150 when plant:
                    axis = Vector3.up;
                    // Between the top of the bottom ring and the first branch.
                    cut = (-.030686f + 1.230741f) * .5f;
                    break;
                case 636 when plant:
                    // Midway between the cut end of the flax stem and its first branch.
                    axis = Vector3.up;
                    cut = (-.136303f + .40345f) * .5f;
                    break;
                case 438:
                case 1404:
                case 2532:
                    cut = -.23f;
                    break;
                case 828:
                    // Midpoint between the stock shaft butt and blade start.
                    cut = (-1.0805f + .5404f) * .5f;
                    break;
                case 186:
                    // The middle of the stock arrow shaft, clear of the fletching and tip.
                    cut = 0f;
                    break;
                case 648:
                    crossAxis = Vector3.up;
                    cut = -.20f;
                    break;
                case 1083:
                case 3252:
                    cut = -.20f;
                    break;
                case 720:
                    axis = Vector3.up;
                    cut = -.20f;
                    break;
                case 990:
                    axis = Vector3.up;
                    crossAxis = Vector3.forward;
                    cut = -.20f;
                    break;
                case 756:
                case 2016:
                    bow = VRBowShape.FindProfile(mesh);
                    if (bow == null)
                        return null;
                    cut = bow.GripHeight;
                    break;
                default:
                    return null;
            }

            VRWeaponGripGeometry grip = null;
            if (VRStockMesh.TryRead(mesh, dataPath, out Vector3[] vertices, out int[] indices))
            {
                List<Vector3> points = bow != null ? VRBowShape.GetRiserSection(bow, vertices, indices) : new List<Vector3>();
                if (bow == null)
                {
                    for (int i = 0; i < indices.Length; i += 3)
                    {
                        Vector3 a = vertices[indices[i]], b = vertices[indices[i + 1]], c = vertices[indices[i + 2]];
                        AddCrossing(points, axis, cut, a, b);
                        AddCrossing(points, axis, cut, b, c);
                        AddCrossing(points, axis, cut, c, a);
                    }
                }
                if (points.Count >= 6)
                {
                    var bounds = new Bounds(points[0], Vector3.zero);
                    foreach (Vector3 point in points)
                        bounds.Encapsulate(point);
                    float radius = 0f;
                    foreach (Vector3 point in points)
                        radius = Mathf.Max(radius, Vector3.Distance(point, bounds.center));
                    grip = new VRWeaponGripGeometry(bounds.center, axis, crossAxis, points, radius, plant);
                }
            }
            Cache.Add(mesh, grip);
            return grip;
        }

        internal VRHandFingers.Grip Mount(Transform weapon, Quaternion authoredRotation, Transform wrist, Vector3 palm,
            Vector3 itemRotation = default, float itemScale = 1f)
        {
            Quaternion mountInWrist = Quaternion.Inverse(wrist.rotation) * weapon.parent.rotation * authoredRotation;
            Quaternion rotation = wrist.rotation * HandOrientation(mountInWrist, itemRotation, false);
            if (itemScale > 0f)
                weapon.localScale *= itemScale;
            Vector3 shaft = rotation * axis;
            // The authored plant angle can put the stem slightly off the palm
            // plane. Fit its actual cross-section to the palm at that angle.
            Vector3 normal = plant ? -wrist.forward : Vector3.ProjectOnPlane(-wrist.forward, shaft).normalized;
            weapon.rotation = rotation;
            float depth = 0f;
            foreach (Vector3 point in section)
                depth = Mathf.Max(depth, Vector3.Dot(weapon.TransformVector(center - point), normal));
            Vector3 worldCenter = palm + normal * depth;
            weapon.position = worldCenter - weapon.TransformVector(center);
            return new VRHandFingers.Grip(wrist.InverseTransformPoint(worldCenter),
                wrist.InverseTransformDirection(shaft), radius * weapon.lossyScale.x / wrist.lossyScale.x);
        }

        internal static VRHandFingers.Grip MountLoose(MeshFilter filter, Quaternion authoredRotation, Transform wrist,
            VRPickupPalm palm, Vector3 itemRotation, float itemScale, string dataPath)
        {
            Mesh mesh = filter.sharedMesh;
            Transform weapon = filter.transform;
            weapon.rotation = weapon.parent.rotation * authoredRotation * Quaternion.Euler(itemRotation);
            float authoredLimit = itemScale > 0f ? itemScale : 1f;
            weapon.localScale *= Mathf.Min(authoredLimit, palm.LooseItemScale(mesh.bounds, weapon.lossyScale));

            // Use the visible hull and the actual transform rather than a fixed
            // controller offset or the corners of a rotated bounding box.
            Vector3 anchor = mesh.bounds.center;
            Vector3[] vertices = ReadLooseVertices(mesh, dataPath);
            float depth = 0f;
            if (vertices != null)
            {
                foreach (Vector3 vertex in vertices)
                    depth = Mathf.Max(depth, Vector3.Dot(weapon.TransformVector(anchor - vertex), palm.Normal));
            }
            else
            {
                Vector3 half = mesh.bounds.extents;
                depth = Mathf.Abs(Vector3.Dot(weapon.TransformVector(Vector3.right * half.x), palm.Normal)) +
                    Mathf.Abs(Vector3.Dot(weapon.TransformVector(Vector3.up * half.y), palm.Normal)) +
                    Mathf.Abs(Vector3.Dot(weapon.TransformVector(Vector3.forward * half.z), palm.Normal));
            }
            Vector3 center = palm.Surface + palm.Normal * depth;
            weapon.position = center - weapon.TransformVector(anchor);
            Vector3 inWrist = wrist.InverseTransformPoint(center);
            return new VRHandFingers.Grip(inWrist, Vector3.Distance(wrist.InverseTransformPoint(palm.Surface), inWrist));
        }

        internal static Vector3[] ReadLooseVertices(Mesh mesh, string dataPath)
        {
            if (!LooseVertices.TryGetValue(mesh, out Vector3[] vertices))
            {
                if (mesh.isReadable)
                    vertices = mesh.vertices;
                else
                    VRStockMesh.TryRead(mesh, dataPath, out vertices, out _);
                LooseVertices.Add(mesh, vertices);
            }
            return vertices;
        }

        internal void CenterAt(Transform weapon, Vector3 target) =>
            weapon.position = target - weapon.TransformVector(center);

        internal Vector3 PickupCenter => center;
        internal Vector3 ShaftAxis => axis;
        internal float GripRadius => radius;

        internal Quaternion HandOrientation(Quaternion mountInWrist, Vector3 itemRotation, bool left)
        {
            Quaternion orientation = mountInWrist * Quaternion.Euler(itemRotation);
            if (!plant)
                orientation = Quaternion.FromToRotation(orientation * axis, Vector3.right) * orientation;
            if (!left)
                return orientation;

            // Reflect the grip axis and working edge in wrist space. Rebuild a proper
            // rotation so the original mesh and triangles keep their handedness.
            Vector3 mirror = new Vector3(-1f, 1f, 1f);
            Quaternion mirrorFrame = Quaternion.LookRotation(Vector3.Scale(orientation * axis, mirror),
                Vector3.Scale(orientation * crossAxis, mirror));
            return mirrorFrame * Quaternion.Inverse(Quaternion.LookRotation(axis, crossAxis));
        }

        internal Pose FitPickup(VRPickupPalm palm, Vector3 scale, Quaternion orientationInHand)
        {
            Quaternion rotation = palm.Rotation * orientationInHand;
            Vector3 localNormal = Quaternion.Inverse(rotation) * palm.Normal;
            float support = 0f;
            foreach (Vector3 point in section)
                support = Mathf.Max(support, Vector3.Dot(Vector3.Scale(center - point, scale), localNormal));
            return new Pose(palm.Surface + palm.Normal * support - rotation * Vector3.Scale(center, scale), rotation);
        }

        private static void AddCrossing(List<Vector3> points, Vector3 axis, float cut, Vector3 a, Vector3 b)
        {
            float first = Vector3.Dot(a, axis) - cut;
            float last = Vector3.Dot(b, axis) - cut;
            if ((first > 0f) != (last > 0f))
                points.Add(Vector3.LerpUnclamped(a, b, first / (first - last)));
        }
    }
}
