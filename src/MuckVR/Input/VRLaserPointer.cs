using MuckVR.Patches;
using UnityEngine;

namespace MuckVR
{
    /// <summary>Renders the active UI ray or the aiming ray supplied by world interaction.</summary>
    public class VRLaserPointer : MonoBehaviour
    {
        private const float DOT_SCALE = 0.02f;
        private const int UI_LAYER = 5;

        private LineRenderer line;
        private Transform dot;
        private Material lineMat;
        private Material dotMat;

        private static readonly Color IdleColor = new Color(0f, 0.8f, 1f, 0.8f);
        private static readonly Color PressColor = new Color(1f, 1f, 1f, 0.95f);

        private void Start() => StartCoroutine(SetupLaser());

        private System.Collections.IEnumerator SetupLaser()
        {
            while (VRPointerInputModule.Instance == null || VRPointerInputModule.Instance.RayOrigin == null)
                yield return null;

            Transform rayOrigin = VRPointerInputModule.Instance.RayOrigin;
            // Keep objects with the persistent rig. World aim may come from either hand.
            var lineGo = new GameObject("VRLaserLine") { layer = UI_LAYER };
            lineGo.transform.SetParent(rayOrigin, false);
            line = lineGo.AddComponent<LineRenderer>();
            lineMat = new Material(Shader.Find("Unlit/Color")) { color = IdleColor };
            line.material = lineMat;
            line.positionCount = 2;
            line.useWorldSpace = true;
            line.enabled = false;

            var dotGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            dotGo.name = "VRLaserDot";
            dotGo.layer = UI_LAYER;
            Destroy(dotGo.GetComponent<Collider>());
            dot = dotGo.transform;
            dot.SetParent(rayOrigin, false);
            dot.localScale = Vector3.one * DOT_SCALE;
            dotMat = new Material(Shader.Find("Unlit/Color")) { color = PressColor };
            dotGo.GetComponent<Renderer>().material = dotMat;
            dotGo.SetActive(false);
        }

        private void LateUpdate()
        {
            if (line == null)
                return;
            VRPointerInputModule module = VRPointerInputModule.Instance;
            if (module == null || module.RayOrigin == null)
            {
                line.enabled = false;
                dot.gameObject.SetActive(false);
                return;
            }

            VRManager rig = VRManager.Instance;
            bool uiHit = module.HasHit && module.HoveredObject != null;
            bool focused = uiHit;
            Vector3 origin = module.RayOrigin.position;
            Vector3 end = module.HitPoint;
            VRWorldAimGuide guide = default;
            if (!uiHit)
            {
                guide = WorldGuide(rig, module.RayOrigin);
                guide.EndPoint(out end, out focused);
                origin = guide.Ray.origin;
            }

            bool show = uiHit || guide.Exists;
            line.enabled = show;
            dot.gameObject.SetActive(show && focused);
            if (!show)
                return;

            line.SetPosition(0, origin);
            line.SetPosition(1, end);
            float rigScale = rig != null ? rig.transform.lossyScale.x : 1f;
            float width = MuckVRPlugin.LaserWidth * rigScale;
            line.startWidth = width;
            line.endWidth = width * .5f;
            bool pressed = uiHit && VRInputManager.Instance?.RightTriggerPressed == true;
            lineMat.color = pressed ? PressColor : IdleColor;
            dot.position = end - (end - origin).normalized * (.005f * rigScale);
            float distance = Vector3.Distance(origin, end) / rigScale;
            dot.localScale = Vector3.one * DOT_SCALE * Mathf.Clamp(distance, .5f, 4f);
        }

        private static VRWorldAimGuide WorldGuide(VRManager rig, Transform rightAim)
        {
            if (rig == null || !rig.HeadTracked || !VRMovementController.CanUseWorld(PlayerInput.Instance, PlayerMovement.Instance))
                return default;

            VRWorldAimGuide pickup = VRPhysicalPickup.AimGuide;
            if (pickup.Focused || !rig.RightControllerTracked)
                return pickup;

            VRWorldAimGuide direct = VRInteractionPatches.AimGuide(VRInteractionPatches.WorldRay(rightAim));
            return direct.Exists ? direct : pickup;
        }
    }

    internal readonly struct VRWorldAimGuide
    {
        internal readonly Ray Ray;
        internal readonly float Distance, Error;
        internal readonly bool Focused;
        internal bool Exists => Distance > 0f;

        internal VRWorldAimGuide(Ray ray, float distance, bool focused, float error = 0f)
        {
            Ray = ray;
            Distance = distance;
            Focused = focused;
            Error = error;
        }

        internal void EndPoint(out Vector3 point, out bool onTarget)
        {
            point = Ray.GetPoint(Distance);
            onTarget = Focused;
            if (Exists && Physics.Raycast(Ray, out RaycastHit obstruction, Distance,
                VRPickupTargeting.WorldBarriers, QueryTriggerInteraction.Ignore))
            {
                point = obstruction.point;
                onTarget = false;
            }
        }
    }
}
