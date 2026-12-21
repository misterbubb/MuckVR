using MuckVR.Diagnostics;
using UnityEngine;

namespace MuckVR
{
    /// <summary>Owns the authored main-menu canvas and the two menu viewing anchors.</summary>
    public sealed class VRUIManager : MonoBehaviour
    {
        public static VRUIManager Instance { get; private set; }
        private const float PanelDistance = 4f;
        private const float PanelScale = 0.004f;

        private MenuUI menu;
        private Canvas canvas;
        private MeshRenderer menuGrass;
        private Transform placedStage;
        private Vector3 trackingOrigin;
        private Quaternion trackingHeading = Quaternion.identity;
        private float trackingScale;
        private bool hasTrackingOrigin;

        private void Awake() => Instance = this;

        private void OnEnable()
        {
            if (menu != null)
                menuGrass = VRMenuGrass.Suppress(menu.gameObject.scene);
        }

        private void OnDisable() => RestoreMenuGrass();

        internal void Bind(MenuUI owner)
        {
            if (owner == null || owner == menu)
                return;
            RestoreMenuGrass();
            menu = owner;
            canvas = owner.mainUi != null ? owner.mainUi.GetComponentInParent<Canvas>() : null;
            placedStage = null;
            hasTrackingOrigin = false;
            trackingOrigin = Vector3.zero;
            trackingHeading = Quaternion.identity;
            if (isActiveAndEnabled)
                menuGrass = VRMenuGrass.Suppress(owner.gameObject.scene);
            if (canvas == null)
                return;

            Animator animator = canvas.GetComponent<Animator>();
            if (animator != null)
                animator.enabled = false;
            canvas.renderMode = RenderMode.WorldSpace;
            VRUISetup.PrepareCanvas(canvas);
        }

        private void RestoreMenuGrass()
        {
            if (menuGrass != null)
                menuGrass.forceRenderingOff = false;
            menuGrass = null;
        }

        internal void UpdateMenuView(MenuCamera menuCamera)
        {
            VRManager rig = VRManager.Instance;
            if (menu == null || menu.menuCam != menuCamera || canvas == null || rig == null || rig.HMD == null)
                return;

            bool inLobby = menu.lobbyUi != null && menu.lobbyUi.activeSelf;
            Transform stage = inLobby ? menuCamera.lobbyPos : menuCamera.startPos;
            if (stage == null)
                return;

            Quaternion yaw = Quaternion.Euler(0f, stage.eulerAngles.y, 0f);
            if (placedStage != stage)
            {
                canvas.transform.SetPositionAndRotation(stage.position + yaw * (Vector3.forward * PanelDistance), yaw);
                canvas.transform.localScale = Vector3.one * PanelScale;
                placedStage = stage;
                VRDiag.Info(DiagCat.UI, $"VR menu placed at the game's {(inLobby ? "lobby" : "main menu")} anchor.");
            }

            float scale = VRCalibration.Scale;
            Vector3 headLocal = rig.HMD.localPosition;
            if (rig.HeadTracked)
            {
                if (!hasTrackingOrigin)
                {
                    trackingOrigin = headLocal;
                    trackingHeading = HeadHeading(rig.HMD.localRotation);
                    hasTrackingOrigin = true;
                }
                else if (trackingScale != scale)
                    trackingOrigin = headLocal - (headLocal - trackingOrigin) * (trackingScale / scale);
                trackingScale = scale;
            }

            // Change viewpoints on the lobby transition while still following
            // physical head movement around the tracked neutral pose.
            Quaternion rigYaw = yaw * Quaternion.Inverse(trackingHeading);
            rig.transform.localScale = Vector3.one * scale;
            rig.transform.SetPositionAndRotation(stage.position - rigYaw * (trackingOrigin * scale), rigYaw);
        }

        private static Quaternion HeadHeading(Quaternion headRotation)
        {
            Vector3 forward = Vector3.ProjectOnPlane(headRotation * Vector3.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.01f)
            {
                Vector3 right = Vector3.ProjectOnPlane(headRotation * Vector3.right, Vector3.up);
                forward = Vector3.Cross(right, Vector3.up);
            }
            return Quaternion.LookRotation(forward.normalized, Vector3.up);
        }
    }
}
