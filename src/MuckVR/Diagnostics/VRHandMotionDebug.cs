#if DEBUG
using UnityEngine;

namespace MuckVR.Diagnostics
{
    internal sealed class VRHandMotionDebug : MonoBehaviour
    {
        private Material material;
        private LineRenderer left;
        private LineRenderer right;

        private void Awake()
        {
            var shader = Shader.Find("Unlit/Color");
            if (shader == null)
            {
                enabled = false;
                return;
            }

            material = new Material(shader) { color = new Color(.9f, .33f, .31f) };
            left = CreateLine("Left hand velocity");
            right = CreateLine("Right hand velocity");
        }

        private LineRenderer CreateLine(string name)
        {
            var child = new GameObject(name);
            child.transform.SetParent(transform, false);
            var line = child.AddComponent<LineRenderer>();
            line.sharedMaterial = material;
            line.useWorldSpace = true;
            line.widthMultiplier = .006f;
            line.positionCount = 2;
            line.enabled = false;
            return line;
        }

        private void LateUpdate()
        {
            VRManager rig = VRManager.Instance;
            Draw(rig, true, left);
            Draw(rig, false, right);
        }

        private static void Draw(VRManager rig, bool isLeft, LineRenderer line)
        {
            Transform hand = rig == null ? null : isLeft ? rig.LeftController : rig.RightController;
            line.enabled = MuckVRPlugin.DebugMode.Value && hand != null &&
                (isLeft ? rig.LeftControllerTracked : rig.RightControllerTracked);
            if (!line.enabled)
                return;

            rig.GetControllerMotion(isLeft, out Vector3 velocity, out _);
            line.SetPosition(0, hand.position);
            line.SetPosition(1, hand.position + velocity);
        }

        private void OnDestroy()
        {
            if (material != null)
                Destroy(material);
        }
    }
}
#endif
