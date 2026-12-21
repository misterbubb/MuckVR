using UnityEngine;
using MuckVR.Diagnostics;
using Valve.VR;

namespace MuckVR
{
    public sealed class VRCalibration : MonoBehaviour
    {
        public static VRCalibration Instance { get; private set; }
        private PlayerMovement measuredPlayer;
        private bool recalibrate;
        private bool lastUp;
        private bool lastDown;
        private float standingEyeMetres;
        private float authoredEyeHeight;
        private float authoredEyeOffset;

        internal static float Scale
        {
            get
            {
                float value = MuckVRPlugin.WorldScale?.Value ?? 1f;
                return PositiveFinite(value) ? Mathf.Clamp(value, 0.1f, 10f) : 1f;
            }
        }

        private void Awake() => Instance = this;

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.F4))
                recalibrate = true;

            VRInputManager input = VRInputManager.Instance;
            if (input == null || measuredPlayer == null || measuredPlayer.dead)
                return;

            bool up = input.GetButtonDown(EVRButtonId.k_EButton_DPad_Up, true);
            bool down = input.GetButtonDown(EVRButtonId.k_EButton_DPad_Down, true);
            if (up && !lastUp)
                MuckVRPlugin.EyeHeightOffset.Value += 0.1f;
            if (down && !lastDown)
                MuckVRPlugin.EyeHeightOffset.Value -= 0.1f;
            lastUp = up;
            lastDown = down;
        }

        internal bool TryGetFloorOffset(PlayerMovement player, MoveCamera camera, VRManager rig, out float offset)
        {
            offset = 0f;
            if (measuredPlayer != player || !PositiveFinite(standingEyeMetres) || recalibrate)
            {
                if (!rig.HeadTracked || !PositiveFinite(rig.HMD.localPosition.y))
                    return measuredPlayer == player && TryEvaluate(out offset);

                Collider capsule = player.GetPlayerCollider();
                if (capsule == null || !capsule.enabled || player.IsCrouching())
                    return measuredPlayer == player && TryEvaluate(out offset);

                Physics.SyncTransforms();
                float eyeAboveRoot = camera.offset.y;
                float eyeAboveFeet = eyeAboveRoot + (player.transform.position.y - capsule.bounds.min.y);
                if (!PositiveFinite(eyeAboveFeet))
                    return measuredPlayer == player && TryEvaluate(out offset);

                float saved = MuckVRPlugin.StandingEyeHeight.Value;
                if (recalibrate || !PositiveFinite(saved))
                {
                    saved = rig.HMD.localPosition.y;
                    MuckVRPlugin.StandingEyeHeight.Value = saved;
                }

                measuredPlayer = player;
                standingEyeMetres = saved;
                authoredEyeHeight = eyeAboveFeet;
                authoredEyeOffset = eyeAboveRoot;
                ApplySavedWorldScale();
                recalibrate = false;

                VRDiag.Info(DiagCat.Rig,
                    $"[Calibration] Authored eye {authoredEyeHeight:F3} game units above capsule floor, " +
                    $"headset {standingEyeMetres:F3} m above tracked floor, world scale {Scale:F3}.");
            }

            return TryEvaluate(out offset);
        }

        internal bool TryCaptureStandingHeight()
        {
            VRManager rig = VRManager.Instance;
            if (rig == null || !rig.HeadTracked || !PositiveFinite(rig.HMD.localPosition.y))
                return false;

            standingEyeMetres = rig.HMD.localPosition.y;
            MuckVRPlugin.StandingEyeHeight.Value = standingEyeMetres;
            recalibrate = false;
            ApplySavedWorldScale();
            return true;
        }

        internal bool TryGetHeadsetDrop(PlayerMovement player, VRManager rig, out float drop)
        {
            drop = 0f;
            if (measuredPlayer != player || recalibrate || !PositiveFinite(standingEyeMetres) || !rig.HeadTracked)
                return false;

            float height = rig.HMD.localPosition.y;
            if (float.IsNaN(height) || float.IsInfinity(height) || height < 0f)
                return false;

            drop = Mathf.Max(0f, standingEyeMetres - height) * rig.transform.lossyScale.x;
            return true;
        }

        internal void ApplySavedWorldScale()
        {
            if (MuckVRPlugin.AutoWorldScale.Value && measuredPlayer != null &&
                measuredPlayer == PlayerMovement.Instance && PositiveFinite(standingEyeMetres) &&
                PositiveFinite(authoredEyeHeight))
                MuckVRPlugin.WorldScale.Value = Mathf.Clamp(authoredEyeHeight / standingEyeMetres, 0.1f, 10f);
        }

        private bool TryEvaluate(out float offset)
        {
            float userOffset = MuckVRPlugin.EyeHeightOffset.Value;
            if (float.IsNaN(userOffset) || float.IsInfinity(userOffset))
                userOffset = 0f;
            offset = authoredEyeOffset + Scale * (userOffset - standingEyeMetres);
            return PositiveFinite(standingEyeMetres);
        }

        private static bool PositiveFinite(float value) => value > 0f && !float.IsInfinity(value);
    }
}
