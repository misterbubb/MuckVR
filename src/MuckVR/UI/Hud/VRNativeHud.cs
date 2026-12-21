using HarmonyLib;
using MuckVR.Patches;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace MuckVR
{
    [DefaultExecutionOrder(1160)]
    internal sealed class VRNativeHud : MonoBehaviour
    {
        private static VRNativeHud instance;
        private Canvas hudCanvas;
        private DetectInteractables detector;
        private Transform worldLabel;
        private TextMeshProUGUI worldText;
        private Billboard billboard;
        private bool billboardEnabled, worldRaycast;
        private Quaternion textInWorldLabel;
        private PlayerMovement player;
        private string notice;
        private float noticeUntil;
        private ZoneVignette zone;
        private bool outsideZone;
        private GameObject card;
        private RectTransform cardRect;
        private TextMeshProUGUI cardText;
        private string stockCardText;
        private Vector2 stockCardSize, stockPadding;
        private Graphic[] cardGraphics;
        private bool[] cardRaycasts;

        private void OnEnable() => instance = this;

        internal static void ShowNotice(string message)
        {
            if (instance == null)
                return;
            instance.notice = message;
            instance.noticeUntil = Time.unscaledTime + 1.5f;
        }

        private void LateUpdate()
        {
            VRManager rig = VRManager.Instance;
            if (MuckVRPlugin.VREnabled?.Value != true || rig == null)
            {
                Restore();
                return;
            }

            // The rig survives scene changes. The game's HUD singletons can retain destroyed objects.
            Scene scene = SceneManager.GetActiveScene();
            UiController ui = UiController.Instance;
            Canvas canvas = ui != null && ui.gameObject.scene == scene ? ui.canvas : null;
            if (canvas == null || canvas.gameObject.scene != scene)
            {
                Restore();
                return;
            }
            if (!ReferenceEquals(hudCanvas, canvas))
            {
                if (!ReferenceEquals(hudCanvas, null))
                    Restore();
                hudCanvas = canvas;
            }

            if (!ReferenceEquals(player, PlayerMovement.Instance))
            {
                player = PlayerMovement.Instance;
                notice = null;
            }

            DetectInteractables currentDetector = DetectInteractables.Instance;
            BindWorldLabel(currentDetector != null && currentDetector.gameObject.scene == scene ? currentDetector : null);
            BuildManager build = BuildManager.Instance;
            if (build == null || build.gameObject.scene != scene)
                build = null;
            BindActionCard(build != null ? build.rotateText : null);

            bool display = rig.HeadTracked && rig.HMD != null && canvas.enabled;
            bool world = display && VRMovementController.CanUseWorld(PlayerInput.Instance, player);
            UpdateWorldLabel(world, rig);
            string observer = display && !VRLoadFreeze.Active && !VRKeyboard.BlocksInput && !VRInGameUIManager.HasOpenPanel()
                ? VRSpectatePatch.ObserverPrompt() : null;
            UpdateActionCard(world, build, observer);
        }

        private void BindWorldLabel(DetectInteractables current)
        {
            if (current != null && current == detector && worldLabel != null && worldText != null)
                return;
            RestoreWorldLabel();
            if (current == null)
                return;

            VRInteractionPatches.ReadNativeLabel(current, out Transform label, out TextMeshProUGUI text);
            if (label == null || text == null)
                return;
            detector = current;
            worldLabel = label;
            worldText = text;
            textInWorldLabel = Quaternion.Inverse(worldLabel.rotation) * worldText.transform.rotation;
            billboard = worldLabel.GetComponent<Billboard>();
            if (billboard != null)
            {
                billboardEnabled = billboard.enabled;
                billboard.enabled = false;
            }
            worldRaycast = worldText.raycastTarget;
            worldText.raycastTarget = false;
        }

        private void UpdateWorldLabel(bool world, VRManager rig)
        {
            if (worldLabel == null || worldText == null)
                return;
            if (world && TryWorldHint(rig.RightControllerTracked, rig.LeftControllerTracked, out Bounds bounds, out string text))
            {
                Vector3 position = bounds.center + Vector3.up * bounds.extents.y;
                Vector3 facing = position - rig.HMD.position;
                if (facing.sqrMagnitude <= Mathf.Epsilon)
                    facing = rig.HMD.forward;
                // InteractUI's stock text child is rotated 180 degrees inside its canvas.
                // Aim the glyphs' own plane, compensating for the authored child rotation.
                Quaternion textRotation = Quaternion.LookRotation(facing, rig.HMD.up);
                worldLabel.SetPositionAndRotation(position, textRotation * Quaternion.Inverse(textInWorldLabel));
                if (worldText.text != text)
                    worldText.text = text;
                if (!worldLabel.gameObject.activeSelf)
                {
                    worldLabel.gameObject.SetActive(true);
                    worldText.CrossFadeAlpha(1f, .25f, true);
                }
            }
            else if (worldLabel.gameObject.activeSelf)
            {
                worldLabel.gameObject.SetActive(false);
                worldText.canvasRenderer.SetAlpha(0f);
            }
        }

        private bool TryWorldHint(bool rightTracked, bool leftTracked, out Bounds bounds, out string hint)
        {
            if (rightTracked && TryPickupHint(false, out bounds, out hint))
                return true;
            if (leftTracked && TryPickupHint(true, out bounds, out hint))
                return true;
            if (rightTracked && detector != null && VRInteractionPatches.TryReadDirectTarget(detector, out bounds, out hint))
                return true;
            bounds = default;
            hint = null;
            return false;
        }

        private static bool TryPickupHint(bool left, out Bounds bounds, out string hint)
        {
            bounds = default;
            hint = null;
            if (!VRPhysicalPickup.TryGetFocus(left, out VRPickupTarget focus, out bool pull))
                return false;
            bounds = focus.Renderer.bounds;
            hint = VRControlPrompts.PickupHint(focus.Item.name, left, pull);
            return true;
        }

        private void BindActionCard(GameObject current)
        {
            if (current == card && cardText != null)
                return;
            RestoreActionCard();
            card = current;
            if (card == null || !(card.transform is RectTransform rect))
                return;
            cardText = card.GetComponentInChildren<TextMeshProUGUI>(true);
            if (cardText == null)
                return;

            cardRect = rect;
            stockCardText = cardText.text;
            stockCardSize = rect.sizeDelta;
            stockPadding = Vector2.Max(Vector2.zero, stockCardSize - cardText.GetPreferredValues(stockCardText));
            cardGraphics = card.GetComponentsInChildren<Graphic>(true);
            cardRaycasts = new bool[cardGraphics.Length];
            for (int i = 0; i < cardGraphics.Length; i++)
            {
                cardRaycasts[i] = cardGraphics[i].raycastTarget;
                cardGraphics[i].raycastTarget = false;
            }
        }

        private void UpdateActionCard(bool world, BuildManager build, string observer)
        {
            if (card == null || cardRect == null || cardText == null)
                return;
            string hint = VRBackpack.Prompt() ?? observer;
            if (world)
            {
                hint = VRHotbarGrip.StowReady ? VRHotbarGrip.Prompt() : VRPhysicalPickup.CarryPrompt();
                string placement = VRBuildPlacement.GrabbedPreviewPrompt(build);
                if (placement != null && !VRHotbarGrip.StowReady)
                    hint = hint == null ? placement : placement + "\n" + hint;
                if (hint == null && notice != null && Time.unscaledTime < noticeUntil)
                    hint = notice;
                if (hint == null && outsideZone && zone != null && zone == ZoneVignette.Instance)
                    hint = "Outside the zone";
                hint = hint ?? VRBowController.DrawPrompt() ?? VRHotbarGrip.Prompt() ?? VRBuildPlacement.PreviewPrompt(build);
            }

            if (hint != null && cardText.text != hint)
            {
                cardText.text = hint;
                cardRect.sizeDelta = Vector2.Max(stockCardSize, cardText.GetPreferredValues(hint) + stockPadding);
            }
            if (card.activeSelf != (hint != null))
                card.SetActive(hint != null);
        }

        internal static bool IsReadout(GameObject target) => target != null &&
            (target.GetComponentInParent<ItemInfo>() != null || target.GetComponentInParent<ItemPickedupUI>() != null ||
             target.GetComponentInParent<TutorialTaskUI>() != null || target.GetComponentInParent<BossUI>() != null ||
             target.GetComponentInParent<CooldownBar>() != null || target.GetComponentInParent<StatusUI>() != null);

        private void RestoreWorldLabel()
        {
            if (detector != null)
                VRInteractionPatches.ClearSelection(detector);
            if (billboard != null)
                billboard.enabled = billboardEnabled;
            if (worldText != null)
                worldText.raycastTarget = worldRaycast;
            if (worldLabel != null)
                worldLabel.gameObject.SetActive(false);
            detector = null;
            worldLabel = null;
            worldText = null;
            billboard = null;
        }

        private void RestoreActionCard()
        {
            if (cardGraphics != null)
            {
                if (cardText != null)
                    cardText.text = stockCardText;
                if (cardRect != null)
                    cardRect.sizeDelta = stockCardSize;
                for (int i = 0; i < cardGraphics.Length; i++)
                    if (cardGraphics[i] != null)
                        cardGraphics[i].raycastTarget = cardRaycasts[i];
                BuildManager build = BuildManager.Instance;
                if (card != null)
                    card.SetActive(build != null && build.rotateText == card && build.ghostItem != null && build.ghostItem.activeSelf);
            }
            card = null;
            cardText = null;
            cardRect = null;
            cardGraphics = null;
            cardRaycasts = null;
        }

        private void Restore()
        {
            RestoreWorldLabel();
            RestoreActionCard();
            hudCanvas = null;
            player = null;
            notice = null;
            zone = null;
            outsideZone = false;
        }

        private void OnDisable()
        {
            Restore();
            if (instance == this)
                instance = null;
        }

        [HarmonyPatch(typeof(ZoneVignette), nameof(ZoneVignette.SetVignette))]
        private static class ZonePatch
        {
            private static void Postfix(ZoneVignette __instance, bool on)
            {
                if (instance == null)
                    return;
                instance.zone = __instance;
                instance.outsideZone = on;
            }
        }
    }
}
