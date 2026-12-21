using UnityEngine;

namespace MuckVR
{
    internal readonly struct VRPickupTravel
    {
        internal readonly Vector3 Anchor;
        internal readonly Vector3 SourceScale;
        private readonly Quaternion sourceRotation;
        private readonly Vector3 sourceAnchor;
        private readonly float started, duration;

        internal VRPickupTravel(Pose source, Vector3 scale, Vector3 anchor, Vector3 hand, float now, bool animate)
        {
            Anchor = anchor;
            SourceScale = scale;
            sourceRotation = source.rotation;
            sourceAnchor = source.position + source.rotation * Vector3.Scale(anchor, scale);
            started = now;
            duration = animate
                ? Mathf.Lerp(.12f, .28f, Vector3.Distance(sourceAnchor, hand) / VRPickupTargeting.DistanceReach)
                : 0f;
        }

        internal float Blend(float now) => duration > 0f ? Mathf.SmoothStep(0f, 1f, (now - started) / duration) : 1f;

        internal void Place(Transform prop, Vector3 destination, Quaternion attached, Vector3 heldScale, float blend)
        {
            Quaternion rotation = Quaternion.Slerp(sourceRotation, attached, blend);
            Vector3 scale = Vector3.Lerp(SourceScale, heldScale, blend);
            prop.localScale = scale;
            prop.SetPositionAndRotation(Vector3.Lerp(sourceAnchor, destination, blend) -
                rotation * Vector3.Scale(Anchor, scale), rotation);
        }
    }
}
