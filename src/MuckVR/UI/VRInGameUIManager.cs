using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using MuckVR.Diagnostics;

namespace MuckVR
{
    /// <summary>
    /// Places the stock in-game canvas in VR and lets inventory and trade panels follow the player.
    /// </summary>
    public class VRInGameUIManager : MonoBehaviour
    {
        public static VRInGameUIManager Instance { get; private set; }

        private Canvas hudCanvas;
        private bool hasConverted = false;
        private bool initialPlaceDone = false;
        private float lastFindAttempt = -999f;
        private float lastFixSweep = -999f;
        private const float FIND_INTERVAL = 1f;
        private const float FIX_SWEEP_INTERVAL = 2f;

        private float currentYaw;
        private const float YAW_DEADZONE = 30f;
        internal const int DefaultPanelDistanceCm = 95;
        internal const int MinPanelDistanceCm = 80;
        internal const int MaxPanelDistanceCm = 120;
        private const float PanelDropMetres = .08f;
        private const float PanelWidthMetres = 1.55f;
        private const float PanelFollowHalfLife = .1f;
        private bool panelPlaced;
        private bool panelFollows;
        private Vector3 panelOffset;
        private float panelCatchUpDistance;
        private Image crosshair;
        private bool crosshairEnabled;
        private Coroutine uiUpdate;

        private GameObject damageVignetteGo;
        private GameObject zoneVignetteGo;

        private void Awake()
        {
            Instance = this;
        }

        private void OnEnable()
        {
            uiUpdate = StartCoroutine(UIUpdateLoop());
        }

        private void OnDisable()
        {
            if (uiUpdate != null)
                StopCoroutine(uiUpdate);
            RestoreCrosshair();
            panelPlaced = false;
        }

        private void LateUpdate()
        {
            GameObject reticle = OtherInput.Instance?.crosshair;
            if (MuckVRPlugin.VREnabled?.Value != true || VRManager.Instance == null ||
                VRManager.Instance.HMD == null || reticle == null)
            {
                RestoreCrosshair();
                return;
            }
            if (crosshair != null && crosshair.gameObject == reticle)
                return;

            RestoreCrosshair();
            crosshair = reticle.GetComponent<Image>();
            if (crosshair != null)
            {
                // ToggleInventory changes the GameObject's active state. Its image can
                // stay disabled independently, including after the inventory closes.
                crosshairEnabled = crosshair.enabled;
                crosshair.enabled = false;
            }
        }

        private void RestoreCrosshair()
        {
            if (crosshair != null)
                crosshair.enabled = crosshairEnabled;
            crosshair = null;
        }

        internal static bool HasOpenPanel() => HasModalPanel() || HasFollowingPanel();

        private static bool HasInventoryOrTradePanel()
        {
            InventoryUI inventory = InventoryUI.Instance;
            TraderUI trader = TraderUI.Instance;
            return (inventory != null && IsOpen(inventory.gameObject)) || (trader != null && IsOpen(trader.root));
        }

        private static bool HasFollowingPanel() =>
            HasInventoryOrTradePanel() || Map.Instance?.active == true || IsOpen(RespawnTotemUI.Instance?.root);

        internal static bool HasModalPanel()
        {
            OtherInput input = OtherInput.Instance;
            return (input != null && (IsOpen(input.pauseUi) || IsOpen(input.settingsUi))) ||
                ChatBox.Instance?.typing == true ||
                GameManager.state == GameManager.GameState.GameOver;
        }

        private static bool IsOpen(GameObject panel) => panel != null && panel.activeInHierarchy;

        private System.Collections.IEnumerator UIUpdateLoop()
        {
            var waitForEnd = new WaitForEndOfFrame();
            while (true)
            {
                yield return waitForEnd;
                UIUpdate();
            }
        }

        private void UIUpdate()
        {
            if (MuckVRPlugin.VREnabled == null || !MuckVRPlugin.VREnabled.Value) return;
            if (VRManager.Instance == null || VRManager.Instance.HMD == null) return;
            if (PlayerMovement.Instance == null)
            {
                panelPlaced = false;
                initialPlaceDone = false;
                return;
            }
            if (!hasConverted && !InGameSettle.Ready()) return;

            // The scene controller owns the authored canvas.
            if (hudCanvas == null && Time.unscaledTime - lastFindAttempt >= FIND_INTERVAL)
            {
                lastFindAttempt = Time.unscaledTime;
                hudCanvas = UiController.Instance?.canvas;
                if (hudCanvas == null) return;
                hasConverted = false;
                initialPlaceDone = false;
                panelPlaced = false;
            }
            if (hudCanvas == null) return;

            if (!hasConverted)
            {
                VRDiag.Info(DiagCat.UI, "[VR HUD] Conversion: BEGIN");
                VRDiag.FlushNow();
                ConvertHudToWorldSpace();
                hasConverted = true;
                VRDiag.Info(DiagCat.UI, "[VR HUD] Conversion: COMPLETE");
                VRDiag.FlushNow();
            }

            // Periodic fix sweep for dynamically spawned UI elements
            if (Time.time - lastFixSweep >= FIX_SWEEP_INTERVAL)
            {
                lastFixSweep = Time.time;
                SetLayerRecursive(hudCanvas.transform, 5);
                FixTMPMaterials();
                DisableUIMasks();
            }

            // Vignette enforcement runs EVERY frame because the game's DamageVignette /
            // ZoneVignette scripts re-enable the GameObject on damage/zone triggers - a
            // 2-second sweep would let them flash visible.
            EnforceVignettesDisabled();

            UpdatePlacement(Time.unscaledDeltaTime);
        }

        private void EnforceVignettesDisabled()
        {
            if (hudCanvas == null) return;

            if (damageVignetteGo == null)
            {
                Transform t = hudCanvas.transform.Find("DamageVignette");
                if (t != null)
                {
                    damageVignetteGo = t.gameObject;
                    VRDiag.Info(DiagCat.UI, "[VR HUD] Cached DamageVignette - will keep it disabled.");
                }
            }
            if (zoneVignetteGo == null)
            {
                Transform t = hudCanvas.transform.Find("ZoneVignette");
                if (t != null)
                {
                    zoneVignetteGo = t.gameObject;
                    VRDiag.Info(DiagCat.UI, "[VR HUD] Cached ZoneVignette - will keep it disabled.");
                }
            }

            if (damageVignetteGo != null && damageVignetteGo.activeSelf)
                damageVignetteGo.SetActive(false);
            if (zoneVignetteGo != null && zoneVignetteGo.activeSelf)
                zoneVignetteGo.SetActive(false);
        }

        /// <summary>
        /// Muck's settings scroll-view clips its rows with a stencil <c>Mask</c>. TextMeshPro
        /// text inside that mask is invisible in our world-space UI camera setup (the masked
        /// backgrounds render, the text doesn't). The text renders perfectly fine UNMASKED
        /// (the settings tabs prove it - same shader, no mask). So disable the masks: the
        /// scroll content is no longer clipped, but the text becomes visible.
        /// </summary>
        private void DisableUIMasks()
        {
            if (hudCanvas == null) return;

            Mask[] masks = hudCanvas.GetComponentsInChildren<Mask>(true);
            int disabled = 0;
            foreach (var mask in masks)
            {
                if (mask == null || !mask.enabled) continue;

                mask.enabled = false;
                // The mask's own graphic would otherwise pop in as a solid rectangle.
                Graphic g = mask.GetComponent<Graphic>();
                if (g != null) g.enabled = false;
                disabled++;
            }

            if (disabled > 0)
            {
                VRDiag.Info(DiagCat.UI, $"[VR HUD] Disabled {disabled} stencil Masks so masked text renders.");
            }
        }

        /// <summary>
        /// Muck's settings rows sit inside a stencil <c>Mask</c> (the scroll-view Viewport) and
        /// their TextMeshPro text uses the "TextMeshPro/Distance Field Overlay" shader. That
        /// Overlay shader doesn't support stencil masking, so the masked text is invisible.
        /// Swap any TMP text using an Overlay shader to the standard maskable "Distance Field"
        /// shader (cloning the material so we don't disturb shared assets).
        /// </summary>
        private void FixTMPMaterials()
        {
            if (hudCanvas == null) return;

            Shader maskableShader = Shader.Find("TextMeshPro/Distance Field");
            if (maskableShader == null) return;

            TMP_Text[] texts = hudCanvas.GetComponentsInChildren<TMP_Text>(true);
            int swapped = 0;
            foreach (var t in texts)
            {
                if (t == null) continue;
                Material m = t.fontSharedMaterial;
                if (m == null || m.shader == null) continue;
                if (!m.shader.name.Contains("Overlay")) continue; // already maskable

                Material fixedMat;
                if (!maskableMatCache.TryGetValue(m, out fixedMat) || fixedMat == null)
                {
                    // Clone keeps every SDF property (atlas, gradient scale, face color...) -
                    // only the shader changes, from Overlay to the maskable Distance Field.
                    fixedMat = new Material(m);
                    fixedMat.shader = maskableShader;
                    maskableMatCache[m] = fixedMat;
                }

                t.fontSharedMaterial = fixedMat;
                t.ForceMeshUpdate();
                swapped++;
            }

            if (swapped > 0)
            {
                VRDiag.Info(DiagCat.UI, $"[VR HUD] Switched {swapped} TMP texts off the Overlay shader so masked text renders.");
            }
        }

        private readonly Dictionary<Material, Material> maskableMatCache = new Dictionary<Material, Material>();

        private static void SetLayerRecursive(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++)
                SetLayerRecursive(t.GetChild(i), layer);
        }

        private void ConvertHudToWorldSpace()
        {
            if (hudCanvas.renderMode != RenderMode.WorldSpace)
            {
                VRDiag.Info(DiagCat.UI, $"[VR HUD] Converting '{hudCanvas.name}' to WorldSpace.");
                hudCanvas.renderMode = RenderMode.WorldSpace;
            }

            // Disable any animator that might fight our positioning
            var animator = hudCanvas.GetComponent<Animator>();
            if (animator != null) animator.enabled = false;

            // Wire the canvas into the laser pointer pipeline (raycaster + event camera).
            VRUISetup.PrepareCanvas(hudCanvas);
        }

        private void UpdatePlacement(float unscaledDeltaTime)
        {
            bool otherPanelOpen = HasModalPanel();
            bool followPanelOpen = !otherPanelOpen && HasFollowingPanel();
            if (!otherPanelOpen && !followPanelOpen && panelPlaced)
            {
                panelPlaced = false;
                initialPlaceDone = false;
            }

            VRManager rig = VRManager.Instance;
            if (!rig.HeadTracked)
                return;
            Transform hmd = rig.HMD;

            if (otherPanelOpen || followPanelOpen)
            {
                RectTransform panel = (RectTransform)hudCanvas.transform;
                if (!panelPlaced || panelFollows != followPanelOpen)
                {
                    float worldScale = rig.transform.lossyScale.x;
                    int distanceCm = followPanelOpen
                        ? MuckVRPlugin.GameplayPanelDistance?.Value ?? DefaultPanelDistanceCm
                        : DefaultPanelDistanceCm;
                    float panelDistance = distanceCm * .01f * worldScale;
                    Quaternion heading = Quaternion.Euler(0f, hmd.eulerAngles.y, 0f);
                    panelOffset = heading * Vector3.forward * panelDistance -
                        Vector3.up * (PanelDropMetres * worldScale);
                    panelCatchUpDistance = panelDistance * .5f;
                    panel.SetPositionAndRotation(hmd.position + panelOffset, heading);
                    panel.localScale = Vector3.one * (PanelWidthMetres * worldScale / Mathf.Max(1f, panel.rect.width));
                    panelPlaced = true;
                    panelFollows = followPanelOpen;
                }
                else if (followPanelOpen && VRPointerInputModule.Instance?.IsPressingOn(hudCanvas) != true)
                {
                    Vector3 displacement = hmd.position + panelOffset - panel.position;
                    // Close larger gaps faster so the panel stays in reach after a sprint or a long press.
                    float catchUp = Mathf.Max(1f, displacement.magnitude / panelCatchUpDistance);
                    float blend = 1f - Mathf.Pow(.5f, unscaledDeltaTime * catchUp / PanelFollowHalfLife);
                    panel.position += displacement * blend;
                }
                return;
            }

            const float distance = 1.5f;
            const float heightOffset = -0.1f;
            const float scale = 0.0015f;
            const float followSpeed = 6f;

            // Yaw-only follow with deadzone: only start following if you look beyond the deadzone
            float targetYaw = hmd.eulerAngles.y;

            if (!initialPlaceDone)
            {
                // First frame: snap to target
                currentYaw = targetYaw;
            }
            else
            {
                // Calculate yaw difference (handle 0-360 wrap)
                float yawDiff = Mathf.DeltaAngle(currentYaw, targetYaw);

                // Only update if outside deadzone
                if (Mathf.Abs(yawDiff) > YAW_DEADZONE)
                {
                    // Smoothly chase, but maintain the deadzone offset
                    float deadzoneAdjustedTarget = targetYaw - Mathf.Sign(yawDiff) * YAW_DEADZONE;
                    currentYaw = Mathf.LerpAngle(currentYaw, deadzoneAdjustedTarget, Time.deltaTime * Mathf.Max(0.01f, followSpeed));
                }
            }

            Quaternion yawRot = Quaternion.Euler(0f, currentYaw, 0f);
            Vector3 forward = yawRot * Vector3.forward;

            // Position: at HMD height + offset, distance forward in the yaw-only direction.
            // We do NOT use HMD pitch, so looking up doesn't lift the UI off the floor.
            Vector3 hmdPos = hmd.position;
            Vector3 targetPos = hmdPos + forward * distance + Vector3.up * heightOffset;

            hudCanvas.transform.position = targetPos;
            hudCanvas.transform.rotation = yawRot;
            hudCanvas.transform.localScale = Vector3.one * scale;

            initialPlaceDone = true;
        }
    }
}
