using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using UIOutline = UnityEngine.UI.Outline;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(Tutorial))]
    public static class TutorialPatches
    {
        [HarmonyPatch("TargetFollowItem")]
        [HarmonyPrefix]
        private static bool FollowWorldTarget(Tutorial __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value)
                return true;

            if (__instance.tutorialArrow != null)
                __instance.tutorialArrow.gameObject.SetActive(false);
            InventoryItem item = __instance.currentStep?.item;
            if (item != null && UiEvents.Instance != null && UiEvents.Instance.IsHardUnlocked(item.id))
                __instance.ContinueTutorial();
            else
                EnsureMarker(__instance);
            return false;
        }

        [HarmonyPatch("TargetFollowUI")]
        [HarmonyPostfix]
        private static void FollowInventoryTarget(Tutorial __instance)
        {
            if (MuckVRPlugin.VREnabled?.Value != true)
                return;
            // Keep the vanilla hotbar completion check. Its loose canvas arrow
            // is replaced with one attached to the actual target slot in VR.
            if (__instance.tutorialArrow != null)
                __instance.tutorialArrow.gameObject.SetActive(false);
            EnsureMarker(__instance);
        }

        private static void EnsureMarker(Tutorial tutorial)
        {
            if (tutorial.GetComponent<VRTutorialMarker>() == null)
                tutorial.gameObject.AddComponent<VRTutorialMarker>();
        }

        [HarmonyPatch(nameof(Tutorial.ContinueTutorial))]
        [HarmonyPrefix]
        private static void ClearCompletedTarget(Tutorial __instance)
        {
            if (MuckVRPlugin.VREnabled.Value)
                __instance.target = null;
        }

    }

    [HarmonyPatch(typeof(TutorialTaskUI), nameof(TutorialTaskUI.SetItem))]
    internal static class VRTutorialPlacementPrompt
    {
        [HarmonyPrefix]
        private static void UseVRPlacementPrompt(ref string text)
        {
            if (MuckVRPlugin.VREnabled.Value)
                text = VRControlPrompts.TutorialText(text, VRPhysicalPickup.ManualPickupAvailable);
        }
    }

    [DefaultExecutionOrder(1120)]
    internal sealed class VRTutorialMarker : MonoBehaviour
    {
        // Bound the apparent size so the ring stays readable at distance
        // and does not fill the view when the player leans toward the object.
        private const float MinAngle = 3f;
        private const float MaxAngle = 18f;
        private static readonly AccessTools.FieldRef<Hitable, Collider> hitCollider =
            AccessTools.FieldRefAccess<Hitable, Collider>("hitCollider");
        private Tutorial tutorial;
        private Transform target;
        private Collider targetCollider;
        private Renderer targetRenderer;
        private RawImage worldImage;
        private UIOutline worldOutline;
        private RawImage slotImage;

        private void Awake() => tutorial = GetComponent<Tutorial>();

        private void LateUpdate()
        {
            VRManager rig = VRManager.Instance;
            Tutorial.TutorialStep step = tutorial.currentStep;
            bool ready = step != null && MuckVRPlugin.VREnabled?.Value == true && tutorial.isActiveAndEnabled &&
                GameManager.state == GameManager.GameState.Playing && rig?.HeadTracked == true && rig.HMD != null &&
                !VRLoadFreeze.Active;

            bool worldStep = step?.state is Tutorial.TutorialState.Unlock or Tutorial.TutorialState.Tree;
            bool showWorld = ready && worldStep && !VRInGameUIManager.HasOpenPanel() &&
                VRRadialMenu.Instance?.IsOpen != true && UpdateWorld(rig, step.state == Tutorial.TutorialState.Tree);
            bool showSlot = ready && step.state == Tutorial.TutorialState.Hotbar &&
                VRInventoryManager.IsInventoryOpen && UpdateSlot(step.arrowTargetPos as RectTransform);
            if (worldImage != null)
                worldImage.gameObject.SetActive(showWorld);
            if (slotImage != null)
                slotImage.gameObject.SetActive(showSlot);
        }

        private bool UpdateWorld(VRManager rig, bool tree)
        {
            Transform next = tutorial.target;
            if (next == null || !next.gameObject.activeInHierarchy)
                return false;
            if (target != next)
            {
                target = next;
                Hitable hitable = next.GetComponent<Hitable>();
                targetCollider = hitable != null ? hitCollider(hitable) : next.GetComponentInChildren<Collider>();
                targetRenderer = next.GetComponentInChildren<Renderer>();
            }
            // The pickup trigger is much larger than the visible rock. Follow its
            // mesh, and use the hit collider for trees so the ring marks the trunk.
            if (!tree && targetRenderer != null && (!targetRenderer.enabled || targetRenderer.forceRenderingOff))
                return false;
            bool hasCollider = targetCollider != null && targetCollider.enabled;
            Bounds bounds = (!tree || !hasCollider) && targetRenderer != null ? targetRenderer.bounds
                : hasCollider ? targetCollider.bounds : default;
            if (!TryPlace(bounds, rig.HMD.position, tree, out Pose pose, out float diameter))
                return false;

            if (worldImage == null && !CreateWorldImage())
                return false;

            Transform root = worldImage.transform.parent;
            root.SetPositionAndRotation(pose.position, pose.rotation);
            worldImage.rectTransform.sizeDelta = Vector2.one * diameter;
            worldOutline.effectDistance = Vector2.one * (diameter * .0125f);
            return true;
        }

        private bool UpdateSlot(RectTransform slot)
        {
            if (slot == null || !slot.gameObject.activeInHierarchy)
                return false;

            if (slotImage == null)
            {
                RawImage stock = StockImage();
                if (stock == null || stock.texture == null)
                    return false;
                slotImage = CreateImage(stock, "Tutorial Slot Circle", slot, slot.gameObject.layer);
                var rect = slotImage.rectTransform;
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = rect.offsetMax = Vector2.zero;
            }
            if (slotImage.transform.parent != slot)
            {
                slotImage.transform.SetParent(slot, false);
                slotImage.gameObject.layer = slot.gameObject.layer;
            }
            return true;
        }

        internal static bool TryPlace(Bounds targetBounds, Vector3 eyes, bool tree, out Pose pose, out float diameter)
        {
            Vector3 center = targetBounds.center;
            Vector3 extents = targetBounds.extents;
            if (tree)
            {
                // Mark the trunk close to its base using the reach of the hit collider.
                extents.y = Mathf.Min(extents.y, Mathf.Max(extents.x, extents.z));
                center.y = targetBounds.min.y + extents.y;
            }
            pose = default;
            diameter = 0f;
            Vector3 delta = center - eyes;
            if (extents.sqrMagnitude == 0f || new Bounds(center, extents * 2f).Contains(eyes))
                return false;

            Quaternion rotation = Quaternion.LookRotation(delta);
            float width = Extent(extents, rotation * Vector3.right);
            float height = Extent(extents, rotation * Vector3.up);
            float distance = delta.magnitude;
            diameter = Mathf.Clamp(2f * Mathf.Sqrt(width * width + height * height),
                AngularDiameter(distance, MinAngle), AngularDiameter(distance, MaxAngle));
            pose = new Pose(center, rotation);
            return true;
        }

        private static float AngularDiameter(float distance, float degrees) =>
            2f * distance * Mathf.Tan(degrees * Mathf.Deg2Rad * .5f);

        private static float Extent(Vector3 bounds, Vector3 axis) =>
            Vector3.Dot(bounds, new Vector3(Mathf.Abs(axis.x), Mathf.Abs(axis.y), Mathf.Abs(axis.z)));

        private bool CreateWorldImage()
        {
            RawImage stock = StockImage();
            if (stock == null || stock.texture == null)
                return false;

            // Each VR eye draws the UI layer in its own pass after clearing
            // the world depth buffer. Keep the ring's stereo placement in that pass.
            int uiLayer = LayerMask.NameToLayer("UI");
            var root = new GameObject("MuckVR World Tutorial Marker", typeof(RectTransform), typeof(Canvas)) { layer = uiLayer };
            root.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;
            worldImage = CreateImage(stock, "Tutorial Circle", root.transform, uiLayer);
            worldOutline = worldImage.gameObject.AddComponent<UIOutline>();
            worldOutline.effectColor = new Color(0f, 0f, 0f, .75f);
            return true;
        }

        private RawImage StockImage() =>
            tutorial.tutorialArrow != null ? tutorial.tutorialArrow.GetComponent<RawImage>() : null;

        private static RawImage CreateImage(RawImage stock, string name, Transform parent, int layer)
        {
            var obj = new GameObject(name, typeof(RectTransform), typeof(RawImage)) { layer = layer };
            RawImage image = obj.GetComponent<RawImage>();
            image.transform.SetParent(parent, false);
            image.rectTransform.anchoredPosition = Vector2.zero;
            image.texture = stock.texture;
            image.uvRect = stock.uvRect;
            image.color = stock.color;
            image.raycastTarget = false;
            return image;
        }

        private void OnDisable()
        {
            if (worldImage != null)
            {
                worldImage.gameObject.SetActive(false);
                Destroy(worldImage.transform.parent.gameObject);
            }
            if (slotImage != null)
            {
                slotImage.gameObject.SetActive(false);
                Destroy(slotImage.gameObject);
            }
            worldImage = null;
            worldOutline = null;
            slotImage = null;
        }
    }
}
