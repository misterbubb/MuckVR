using System;
using UnityEngine;

namespace MuckVR
{
    internal readonly struct VRPickupPalm
    {
        internal readonly Vector3 Surface;
        internal readonly Quaternion Rotation;
        internal readonly float Reach;
        internal readonly Vector3 Fingertips;
        internal readonly float HandSpan, EquippedScale;
        internal readonly Quaternion EquippedRotation;
        internal Vector3 Normal => Rotation * Vector3.back;

        internal VRPickupPalm(Vector3 surface, Quaternion rotation, float reach, Vector3 fingertips,
            float handSpan, float equippedScale, Quaternion? equippedRotation = null)
        {
            Surface = surface;
            Rotation = rotation;
            Reach = reach;
            Fingertips = fingertips;
            HandSpan = handSpan;
            EquippedScale = equippedScale;
            EquippedRotation = equippedRotation ?? Quaternion.identity;
        }

        internal static float SupportDepth(Bounds mesh, Vector3 scale, Quaternion orientationInHand, Vector3[] vertices)
        {
            Vector3 axis = Quaternion.Inverse(orientationInHand) * Vector3.back;
            if (vertices != null)
            {
                float depth = 0f;
                foreach (Vector3 vertex in vertices)
                    depth = Mathf.Max(depth, Vector3.Dot(Vector3.Scale(mesh.center - vertex, scale), axis));
                return depth;
            }
            Vector3 extents = Vector3.Scale(mesh.extents, scale);
            return Mathf.Abs(axis.x * extents.x) + Mathf.Abs(axis.y * extents.y) + Mathf.Abs(axis.z * extents.z);
        }

        internal float LooseItemScale(Bounds bounds, Vector3 worldScale)
        {
            Vector3 size = Vector3.Scale(bounds.size, worldScale);
            float longest = Mathf.Max(Mathf.Abs(size.x), Mathf.Max(Mathf.Abs(size.y), Mathf.Abs(size.z)));
            return longest > 0f ? Mathf.Min(1f, HandSpan / longest) : 1f;
        }

        internal static Vector3 ShoulderHeightCorrection(Transform torso, Vector3 headInTorso, Vector3 eyes, Vector3 up) =>
            up * Vector3.Dot(eyes - torso.TransformPoint(headInTorso), up);

        internal static bool IsWithinBackpackReach(Vector3 grip, float palmReach, float handSpan,
            Vector3 shoulder, Vector3 oppositeShoulder, Vector3 eyes, Quaternion bodyRotation)
        {
            Vector3 up = bodyRotation * Vector3.up;
            Vector3 forward = bodyRotation * Vector3.forward;
            Vector3 across = Vector3.ProjectOnPlane(oppositeShoulder - shoulder, up);
            float shoulderWidth = across.magnitude;
            Vector3 reach = grip - shoulder;
            float elevation = Vector3.Dot(reach, up);

            // Give the retrieval gesture the full span of the tracked hand
            // around the shoulder. Keep it on the owning side of the body.
            if (Vector3.Dot(reach, forward) > palmReach || elevation < -handSpan ||
                Vector3.Dot(reach, across) > shoulderWidth * shoulderWidth * .5f)
                return false;

            float top = Mathf.Max(0f, Vector3.Dot(eyes - shoulder, up));
            Vector3 nearest = up * Mathf.Clamp(elevation, -handSpan, top);
            float radius = shoulderWidth * .5f + handSpan;
            return (reach - nearest).sqrMagnitude <= radius * radius;
        }

        internal static bool IsAtShoulder(Vector3 grip, float palmReach, Transform torso, Vector3 shoulderInTorso,
            Vector3 otherShoulderInTorso, Vector3 headInTorso, Vector3 eyes, Quaternion bodyRotation, bool alreadyInside)
        {
            Vector3 up = bodyRotation * Vector3.up;
            Vector3 forward = bodyRotation * Vector3.forward;
            // Anchor height to the tracked eyes. Use the avatar's upright
            // axes so leaning the visible torso does not tilt the catch zone.
            Vector3 heightCorrection = ShoulderHeightCorrection(torso, headInTorso, eyes, up);
            Vector3 shoulder = torso.TransformPoint(shoulderInTorso) + heightCorrection;
            Vector3 otherShoulder = torso.TransformPoint(otherShoulderInTorso) + heightCorrection;
            // Lower edge of the stock Torso 1 in bind space.
            var lowerInTorso = new Vector3(shoulderInTorso.x, 1.083672f, shoulderInTorso.z);
            Vector3 lowerBack = torso.TransformPoint(lowerInTorso) + heightCorrection;
            Vector3 fromShoulder = grip - shoulder;
            float frontEdge = Mathf.Max(0f, Vector3.Dot(eyes - shoulder, forward)) + palmReach;
            if (Vector3.Dot(fromShoulder, forward) > frontEdge)
                return false;
            float bottom = Mathf.Min(0f, Vector3.Dot(lowerBack - shoulder, up));
            float top = Mathf.Max(0f, Vector3.Dot(eyes - shoulder, up));
            Vector3 nearest = up * Mathf.Clamp(Vector3.Dot(fromShoulder, up), bottom, top);
            float radius = Vector3.Distance(shoulder, otherShoulder) * .5f + palmReach;
            // Keep the target armed through small hand shifts while the grip opens.
            if (alreadyInside)
                radius += palmReach;
            return (fromShoulder - nearest).sqrMagnitude <= radius * radius;
        }
    }

    internal readonly struct VRPickupTarget
    {
        private static readonly int OutlineWidth = Shader.PropertyToID("_OutlineWidth");
        private static readonly MaterialPropertyBlock noOutline = new MaterialPropertyBlock();
        internal readonly MonoBehaviour Source;
        internal readonly MeshFilter Filter;
        internal readonly MeshRenderer Renderer;
        internal bool Exists => Source != null;
        internal bool Visible => Exists && Renderer != null && Renderer.enabled && !Renderer.forceRenderingOff;
        internal InventoryItem Item => Source is PickupInteract forage ? forage.item : ((Item)Source).item;

        private VRPickupTarget(MonoBehaviour source, MeshFilter filter, MeshRenderer renderer)
        {
            Source = source;
            Filter = filter;
            Renderer = renderer;
        }

        internal void ApplyCarryMaterial(MeshRenderer visual)
        {
            // The stock dropped-item material has an outline even at rest.
            // A carried item uses the same material as its equipped mesh.
            Material material = Item?.material ?? Renderer.sharedMaterial;
            visual.sharedMaterial = material;
            if (material != null && material.HasProperty(OutlineWidth))
            {
                noOutline.SetFloat(OutlineWidth, 0f);
                visual.SetPropertyBlock(noOutline);
            }
            else
                visual.SetPropertyBlock(null);
        }

        internal static bool TryFind(Collider shape, out VRPickupTarget target)
        {
            MonoBehaviour source = shape.isTrigger ? (MonoBehaviour)shape.GetComponent<PickupInteract>() : shape.GetComponent<Item>();
            return TryResolve(source, out target) && target.Visible;
        }

        internal static bool TryResolve(MonoBehaviour source, out VRPickupTarget target)
        {
            if (TryDescribe(source, out target) && VRPickupPatches.CanGrab(target))
                return true;
            target = default;
            return false;
        }

        internal static bool TryDescribe(MonoBehaviour source, out VRPickupTarget target)
        {
            target = default;
            if (source == null || !source.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null ||
                !source.TryGetComponent(out MeshRenderer renderer))
                return false;
            target = new VRPickupTarget(source, filter, renderer);
            return true;
        }

        internal Vector3 ClosestPoint(Vector3 world)
        {
            Transform mesh = Filter.transform;
            Bounds bounds = Filter.sharedMesh.bounds;
            return mesh.TransformPoint(bounds.ClosestPoint(mesh.InverseTransformPoint(world)));
        }

        internal bool TryAim(Ray ray, float tolerance, float previewRadius, out Vector3 meshPoint, out bool direct)
        {
            Transform mesh = Filter.transform;
            Bounds actual = Filter.sharedMesh.bounds;
            var localRay = new Ray(mesh.InverseTransformPoint(ray.origin), mesh.InverseTransformVector(ray.direction));
            meshPoint = default;
            direct = Intersect(actual, localRay, out float distance);
            if (!direct)
            {
                Vector3 scale = mesh.lossyScale;
                var inverseDiameter = new Vector3(2f / Mathf.Abs(scale.x), 2f / Mathf.Abs(scale.y), 2f / Mathf.Abs(scale.z));
                Bounds reach = actual;
                reach.Expand(inverseDiameter * tolerance);
                if (!Intersect(reach, localRay, out distance))
                {
                    reach = actual;
                    reach.Expand(inverseDiameter * previewRadius);
                    if (!Intersect(reach, localRay, out distance))
                        return false;
                }
            }
            meshPoint = mesh.TransformPoint(actual.ClosestPoint(localRay.GetPoint(distance)));
            return true;
        }

        private static bool Intersect(Bounds bounds, Ray ray, out float distance)
        {
            distance = 0f;
            return bounds.Contains(ray.origin) || bounds.IntersectRay(ray, out distance);
        }
    }

    internal readonly struct VRPickupAim
    {
        internal readonly VRPickupTarget Target;
        internal readonly Vector3 Point;
        internal readonly bool Pull;
        internal readonly float Error, Distance;
        internal bool Exists => Target.Exists;

        internal VRPickupAim(VRPickupTarget target, Vector3 point, bool pull, float error, float distance)
        {
            Target = target;
            Point = point;
            Pull = pull;
            Error = error;
            Distance = distance;
        }

        internal bool Beats(VRPickupAim other)
        {
            if (!Exists)
                return false;
            if (!other.Exists || Pull != other.Pull)
                return !other.Exists || !Pull;
            if (!Mathf.Approximately(Error, other.Error))
                return Error < other.Error;
            return Distance < other.Distance;
        }
    }

    internal sealed class VRPickupTargeting
    {
        // Same four world units as the stock interactable reach.
        internal const float DistanceReach = 4f;
        internal const float GuideRadius = 1.5f; // Stock interaction sphere cast.
        // Allow a quarter of the measured wrist-to-palm reach for jitter.
        // Use the same margin for switching and releasing an acquired target.
        private const float FocusMarginFraction = .25f;
        // Largest gap between the stock forage trigger and its mesh bounds:
        // Wheat's Interact sphere misses the top of its mesh by up to .55124.
        // Only expand the collider search. The mesh and sight checks still decide the grab.
        private const float ForageMeshOverhang = .552f;
        private readonly int pickupLayers = LayerMask.GetMask("Pickup", "Interact");
        internal static readonly int WorldBarriers = LayerMask.GetMask("Default", "Ground", "Object", "Enemy",
            "GroundAndObjectOnly", "PlayerAndObjectOnly");
        private Collider[] overlaps = new Collider[16];

        internal VRPickupAim Find(VRPickupPalm palm, Ray aim, Vector3 eyes, out VRWorldAimGuide guide,
            Predicate<VRPickupTarget> canTarget = null, VRPickupAim previous = default)
        {
            guide = default;
            float margin = palm.Reach * FocusMarginFraction;
            VRPickupAim nearby = FindNearby(palm, previous, margin, canTarget);
            return nearby.Exists ? nearby : FindAtDistance(aim, palm.Reach, eyes, previous, margin, out guide, canTarget);
        }

        private VRPickupAim FindNearby(VRPickupPalm palm, VRPickupAim previous, float margin, Predicate<VRPickupTarget> canTarget)
        {
            float exitReach = previous.Exists && !previous.Pull ? palm.Reach + margin : palm.Reach;
            int count = Scan(palm.Surface, palm.Fingertips, exitReach);
            VRPickupAim nearest = default, retained = default;
            float reachSquared = palm.Reach * palm.Reach;
            for (int i = 0; i < count; i++)
            {
                if (!VRPickupTarget.TryFind(overlaps[i], out VRPickupTarget target) ||
                    (canTarget != null && !canTarget(target)))
                    continue;

                if (target.Source == previous.Target.Source)
                {
                    float limitSquared = exitReach * exitReach;
                    ConsiderContact(palm.Surface, limitSquared, target, ref retained);
                    ConsiderContact(palm.Fingertips, limitSquared, target, ref retained);
                    if (retained.Error <= reachSquared && retained.Beats(nearest))
                        nearest = retained;
                }
                else
                {
                    ConsiderContact(palm.Surface, reachSquared, target, ref nearest);
                    ConsiderContact(palm.Fingertips, reachSquared, target, ref nearest);
                }
            }
            return StableTarget(nearest, retained, margin);
        }

        private void ConsiderContact(Vector3 hand, float reachSquared, VRPickupTarget target, ref VRPickupAim best)
        {
            Vector3 point = target.ClosestPoint(hand);
            float error = (point - hand).sqrMagnitude;
            var candidate = new VRPickupAim(target, point, false, error, 0f);
            if (error <= reachSquared && candidate.Beats(best) && !Blocked(hand, point))
                best = candidate;
        }

        private VRPickupAim FindAtDistance(Ray aim, float tolerance, Vector3 eyes, VRPickupAim previous, float margin,
            out VRWorldAimGuide guide, Predicate<VRPickupTarget> canTarget)
        {
            int count = Scan(aim.origin, aim.GetPoint(DistanceReach), Mathf.Max(tolerance, GuideRadius));
            VRPickupAim nearest = default, retained = default, preview = default;
            for (int i = 0; i < count; i++)
            {
                if (!VRPickupTarget.TryFind(overlaps[i], out VRPickupTarget target) ||
                    (canTarget != null && !canTarget(target)))
                    continue;
                bool remembered = target.Source == previous.Target.Source;
                float limit = remembered ? tolerance + margin : tolerance;
                if (!target.TryAim(aim, limit, GuideRadius, out Vector3 point, out bool direct))
                    continue;
                float alongRay = Vector3.Dot(point - aim.origin, aim.direction);
                float error = direct ? 0f : (point - aim.GetPoint(alongRay)).sqrMagnitude;
                var candidate = new VRPickupAim(target, point, true, error, alongRay);
                bool focused = error <= tolerance * tolerance;
                bool hold = remembered && error <= limit * limit;
                if (alongRay <= 0f || alongRay > DistanceReach || error > GuideRadius * GuideRadius ||
                    (!hold && !candidate.Beats(focused ? nearest : preview)) ||
                    Blocked(aim.origin, point) || Blocked(eyes, point))
                    continue;
                if (hold)
                    retained = candidate;
                if (focused && candidate.Beats(nearest))
                    nearest = candidate;
                else if (!focused && candidate.Beats(preview))
                    preview = candidate;
            }
            nearest = StableTarget(nearest, retained, margin);
            if (nearest.Exists)
            {
                Vector3 beam = nearest.Point - aim.origin;
                guide = new VRWorldAimGuide(new Ray(aim.origin, beam.normalized), beam.magnitude, true, nearest.Error);
            }
            else
                guide = new VRWorldAimGuide(aim, preview.Distance, false, preview.Error);
            return nearest;
        }

        private static VRPickupAim StableTarget(VRPickupAim nearest, VRPickupAim retained, float margin)
        {
            if (retained.Exists && (!nearest.Exists || Mathf.Sqrt(nearest.Error) + margin >= Mathf.Sqrt(retained.Error)))
                return retained;
            return nearest;
        }

        private int Scan(Vector3 origin, Vector3 end, float radius)
        {
            int count;
            while ((count = Physics.OverlapCapsuleNonAlloc(origin, end, radius + ForageMeshOverhang, overlaps, pickupLayers,
                QueryTriggerInteraction.Collide)) == overlaps.Length)
                Array.Resize(ref overlaps, overlaps.Length * 2);
            return count;
        }

        private bool Blocked(Vector3 origin, Vector3 point) =>
            Physics.Linecast(origin, point, WorldBarriers, QueryTriggerInteraction.Ignore);
    }
}
