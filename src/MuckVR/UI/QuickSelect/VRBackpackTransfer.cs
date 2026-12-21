using UnityEngine;
using UnityEngine.Rendering;

namespace MuckVR
{
    internal sealed class VRBackpackTransfer
    {
        internal readonly struct Visual
        {
            internal readonly Mesh Mesh;
            internal readonly Material Material;
            internal readonly Pose Pose;
            internal readonly Vector3 Scale;
            internal readonly int Layer;

            internal Visual(MeshFilter source)
            {
                Mesh = source.sharedMesh;
                Material = source.GetComponent<MeshRenderer>().sharedMaterial;
                Transform origin = source.transform;
                Pose = new Pose(origin.position, origin.rotation);
                Scale = origin.lossyScale;
                Layer = source.gameObject.layer;
            }
        }

        private MeshFilter prop;
        private MeshRenderer renderer;
        private VRPickupTravel travel;
        private Quaternion rotationInPalm;
        private Pose clipPose;
        private float clipFit;
        private bool returning;
        internal bool Active => prop != null && prop.gameObject.activeSelf;
        internal bool Returning => Active && returning;

        internal void Start(MeshFilter source, VRPickupPalm hand, float now)
        {
            if (!Capture(source, out Visual visual))
            {
                Clear();
                return;
            }
            Show(visual);
            returning = false;
            Vector3 anchor = visual.Mesh.bounds.center;
            travel = new VRPickupTravel(visual.Pose, visual.Scale, anchor, hand.Surface, now, animate: true);
            rotationInPalm = Quaternion.Inverse(hand.Rotation) * visual.Pose.rotation;
            Place(hand.Surface, visual.Pose.rotation, visual.Scale, anchor);
            prop.gameObject.SetActive(true);
        }

        internal bool CaptureHeld(MeshFilter held, out Visual visual) =>
            Capture(Active && !returning ? prop : held, out visual);

        internal void StartReturn(Visual visual, Transform pack, Pose destination, float fit, float now)
        {
            Show(visual);
            clipPose = destination;
            clipFit = fit;
            returning = true;
            Vector3 anchor = visual.Mesh.bounds.center;
            travel = new VRPickupTravel(visual.Pose, visual.Scale, anchor,
                pack.TransformPoint(destination.position + destination.rotation * (anchor * fit)), now, animate: true);
            prop.transform.localScale = visual.Scale;
            prop.transform.SetPositionAndRotation(visual.Pose.position, visual.Pose.rotation);
            prop.gameObject.SetActive(true);
        }

        internal void UpdateReturn(Transform pack, float now)
        {
            float blend = travel.Blend(now);
            if (blend >= 1f)
            {
                Clear();
                return;
            }
            Vector3 anchor = pack.TransformPoint(clipPose.position + clipPose.rotation * (travel.Anchor * clipFit));
            travel.Place(prop.transform, anchor, pack.rotation * clipPose.rotation, pack.lossyScale * clipFit, blend);
        }

        internal static bool Capture(MeshFilter source, out Visual visual)
        {
            visual = default;
            if (source == null || source.sharedMesh == null)
                return false;
            visual = new Visual(source);
            return true;
        }

        private void Show(Visual visual)
        {
            if (prop == null)
            {
                var instance = new GameObject("MuckVR Backpack Item Transfer");
                prop = instance.AddComponent<MeshFilter>();
                renderer = instance.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = ShadowCastingMode.Off;
            }
            prop.gameObject.layer = visual.Layer;
            prop.sharedMesh = visual.Mesh;
            renderer.sharedMaterial = visual.Material;
        }

        internal void Update(MeshFilter held, VRPickupPalm hand, float now)
        {
            float blend = travel.Blend(now);
            if (blend >= 1f)
            {
                Clear();
                return;
            }
            if (held == null)
            {
                // The native mount may arrive on the next avatar update.
                Place(hand.Surface, hand.Rotation * rotationInPalm, travel.SourceScale, travel.Anchor);
                return;
            }

            // Grow around the grip on the latest equipped pose. Interpolating
            // from a world-space slot would drag behind a moving hand.
            Transform target = held.transform;
            Vector3 scale = Vector3.Lerp(travel.SourceScale, target.lossyScale, blend);
            Place(hand.Surface, target.rotation, scale, target.InverseTransformPoint(hand.Surface));
        }

        private void Place(Vector3 palm, Quaternion rotation, Vector3 scale, Vector3 anchor)
        {
            prop.transform.localScale = scale;
            prop.transform.SetPositionAndRotation(palm - rotation * Vector3.Scale(anchor, scale), rotation);
        }

        internal void Clear()
        {
            returning = false;
            if (!Active)
                return;
            prop.gameObject.SetActive(false);
            prop.sharedMesh = null;
            renderer.sharedMaterial = null;
        }

        internal void Dispose()
        {
            Clear();
            if (prop != null)
                Object.Destroy(prop.gameObject);
        }
    }
}
