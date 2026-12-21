using MuckVR.Diagnostics;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MuckVR
{
    [DefaultExecutionOrder(1100)]
    public sealed class VRWristHUD : MonoBehaviour
    {
        private const int UiLayer = 5;
        internal const float WidthMetres = .18f;
        internal const int MinSizePercent = 80;
        internal const int MaxSizePercent = 140;
        private const float FaceClearanceMetres = .012f;
        private const float MinReadDistanceMetres = .18f;
        private const float OpenGazeDot = .86f;
        private const float HoldGazeDot = .82f;
        private const float OpenFacingDot = .34f;
        private const float HoldFacingDot = .26f;
        private const float CounterGap = 12f;
        private const float FadeInSeconds = .12f;
        private const float FadeOutSeconds = .18f;

        private Canvas source;
        private Canvas display;
        private CanvasGroup visibility;
        private bool reading;
        private float fade;
        private StatusUI nativeStatus, wristStatus;
        private TMP_Text nativeGold, nativeClock, nativeDay;
        private TMP_Text gold, clock, day;
        private DesktopGroup desktopStatus, desktopSummary;
        private float metresPerUnit;
        private float nextBind;

        private void LateUpdate()
        {
            PlayerMovement player = PlayerMovement.Instance;
            if (MuckVRPlugin.VREnabled?.Value != true || MuckVRPlugin.WristHUDEnabled?.Value != true || player == null)
            {
                Clear();
                return;
            }

            Canvas canvas = UiController.Instance?.canvas;
            if (source != canvas || (display == null) != (source == null))
                Clear();
            if (display == null)
            {
                if (canvas == null || !InGameSettle.Ready() || Time.unscaledTime < nextBind)
                    return;
                nextBind = Time.unscaledTime + 1f;
                if (!TryBind(canvas))
                    return;
            }

            VRManager rig = VRManager.Instance;
            VRBodyController body = VRBodyController.Instance;
            bool available = source.isActiveAndEnabled && rig != null && rig.HeadTracked &&
                rig.LeftControllerTracked && rig.LeftController != null;
            desktopStatus.SetHidden(available);
            desktopSummary.SetHidden(available);
            if (!available || player.dead || VRBackpack.IsOpen || VRInGameUIManager.HasOpenPanel())
            {
                reading = false;
                fade = visibility.alpha = 0f;
                display.enabled = false;
                return;
            }

            Transform head = rig.HMD;
            float scale = rig.transform.lossyScale.x;
            Pose wrist = default;
            bool mounted = body != null && body.TryGetWristDisplayPose(out wrist);
            Vector3 position = mounted ? wrist.position : rig.LeftController.position;
            Vector3 normal = mounted ? wrist.rotation * Vector3.back : (head.position - position).normalized;
            position += normal * (FaceClearanceMetres * scale);
            reading = CanRead(head.position, head.forward, position, normal, scale, reading);
            fade = AdvanceFade(fade, reading, Time.unscaledDeltaTime);
            visibility.alpha = Mathf.SmoothStep(0f, 1f, fade);
            display.enabled = fade > 0f;
            if (!display.enabled)
                return;

            Quaternion rotation = mounted ? wrist.rotation : Quaternion.LookRotation(-normal, head.up);
            display.transform.SetPositionAndRotation(position, rotation);
            float size = (MuckVRPlugin.WristHUDSize?.Value ?? 100) * .01f;
            display.transform.localScale = Vector3.one * (size * metresPerUnit * scale / transform.lossyScale.x);
            SyncReadout();
        }

        internal static float AdvanceFade(float current, bool visible, float seconds) =>
            Mathf.MoveTowards(current, visible ? 1f : 0f, seconds / (visible ? FadeInSeconds : FadeOutSeconds));

        internal static bool CanRead(Vector3 eyes, Vector3 gaze, Vector3 position, Vector3 normal, float scale,
            bool alreadyVisible)
        {
            Vector3 toWrist = position - eyes;
            float minDistance = MinReadDistanceMetres * scale;
            if (scale <= 0f || toWrist.sqrMagnitude < minDistance * minDistance)
                return false;

            toWrist.Normalize();
            // A pose that was comfortable to read with the HUD open can now open it.
            // Keep a separate margin so small movements do not flicker at the boundary.
            return Vector3.Dot(normal, -toWrist) >= (alreadyVisible ? HoldFacingDot : OpenFacingDot) &&
                Vector3.Dot(gaze, toWrist) >= (alreadyVisible ? HoldGazeDot : OpenGazeDot);
        }

        private bool TryBind(Canvas canvas)
        {
            StatusUI status = canvas.GetComponentInChildren<StatusUI>(true);
            ExtraUI summary = canvas.GetComponentInChildren<ExtraUI>(true);
            if (status == null || status.hpText == null || status.hpBar == null || status.shieldBar == null ||
                status.armorBar == null || status.hungerBar == null || status.staminaBar == null ||
                summary == null || summary.money == null || summary.clockText == null || summary.dayText == null)
                return false;

            Transform counters = summary.money.transform.parent?.parent;
            if (counters == null || !summary.dayText.transform.IsChildOf(counters) ||
                !summary.clockText.transform.IsChildOf(counters) ||
                (summary.playerStatusParent != null && summary.playerStatusParent.IsChildOf(counters)))
                return false;

            if (!(status.transform is RectTransform statusRect) ||
                !(summary.money.transform.parent is RectTransform moneyRow) ||
                !(summary.clockText.transform.parent is RectTransform clockRow) ||
                !(summary.dayText.transform.parent is RectTransform dayRow))
                return false;

            float statsWidth = statusRect.rect.width;
            float counterWidth = Mathf.Max(moneyRow.rect.width, clockRow.rect.width, dayRow.rect.width);
            float width = statsWidth + CounterGap + counterWidth;
            float counterHeight = moneyRow.rect.height + clockRow.rect.height + dayRow.rect.height;
            if (statsWidth <= 0f || counterWidth <= 0f || counterHeight <= 0f)
                return false;

            var root = new GameObject("MuckVR Wrist Display", typeof(RectTransform), typeof(Canvas), typeof(CanvasGroup));
            root.SetActive(false);
            root.layer = UiLayer;
            var rect = (RectTransform)root.transform;
            rect.SetParent(transform, false);
            rect.sizeDelta = new Vector2(width, Mathf.Max(statusRect.rect.height, counterHeight));
            metresPerUnit = WidthMetres / width;

            display = root.GetComponent<Canvas>();
            display.renderMode = RenderMode.WorldSpace;
            display.sortingOrder = 100;
            display.enabled = false;
            visibility = root.GetComponent<CanvasGroup>();
            visibility.alpha = 0f;
            visibility.interactable = visibility.blocksRaycasts = false;
            source = canvas;
            nativeStatus = status;
            nativeGold = summary.money;
            nativeClock = summary.clockText;
            nativeDay = summary.dayText;

            RectTransform vitals = Clone(statusRect, rect, new Vector2(-width * .5f, 0f));
            wristStatus = vitals.GetComponent<StatusUI>();
            wristStatus.enabled = false;
            MoveToPosition shieldMotion = wristStatus.shieldBar.GetComponent<MoveToPosition>();
            if (shieldMotion != null)
                shieldMotion.enabled = false;
            // Keep the game's icons, bars and numbers. Leave the vitals panel's
            // backing graphics on the desktop HUD.
            DisableBacking(vitals);
            DisableBacking(vitals.Find("Icons"));
            float x = -width * .5f + statsWidth + CounterGap;
            float top = counterHeight * .5f;
            gold = CloneCounter(moneyRow, rect, x, ref top);
            clock = CloneCounter(clockRow, rect, x, ref top);
            day = CloneCounter(dayRow, rect, x, ref top);
            if (gold == null || clock == null || day == null)
            {
                Clear();
                return false;
            }

            desktopStatus = new DesktopGroup(status.gameObject);
            desktopSummary = new DesktopGroup(counters.gameObject);
            root.SetActive(true);
            VRDiag.Info(DiagCat.UI, "[VR Wrist] Native vitals and counters bound to the glance-activated wrist readout.");
            return true;
        }

        private static RectTransform Clone(RectTransform original, RectTransform parent, Vector2 position)
        {
            RectTransform copy = Instantiate(original, parent, false);
            copy.anchorMin = copy.anchorMax = new Vector2(.5f, .5f);
            copy.pivot = new Vector2(0f, .5f);
            copy.sizeDelta = original.rect.size;
            copy.anchoredPosition3D = position;
            copy.localRotation = Quaternion.identity;
            copy.localScale = Vector3.one;
            foreach (Transform child in copy.GetComponentsInChildren<Transform>(true))
                child.gameObject.layer = UiLayer;
            foreach (Graphic graphic in copy.GetComponentsInChildren<Graphic>(true))
                graphic.raycastTarget = false;
            return copy;
        }

        private static TMP_Text CloneCounter(RectTransform row, RectTransform parent, float x, ref float top)
        {
            float halfHeight = row.rect.height * .5f;
            RectTransform copy = Clone(row, parent, new Vector2(x, top - halfHeight));
            top -= row.rect.height;
            return copy.GetComponentInChildren<TMP_Text>(true);
        }

        private static void DisableBacking(Transform target)
        {
            if (target != null && target.TryGetComponent(out Graphic backing))
                backing.enabled = false;
        }

        private void SyncReadout()
        {
            CopyScale(nativeStatus.hpBar, wristStatus.hpBar);
            CopyScale(nativeStatus.shieldBar, wristStatus.shieldBar);
            CopyScale(nativeStatus.armorBar, wristStatus.armorBar);
            CopyScale(nativeStatus.hungerBar, wristStatus.hungerBar);
            CopyScale(nativeStatus.staminaBar, wristStatus.staminaBar);
            wristStatus.shieldBar.anchoredPosition = nativeStatus.shieldBar.anchoredPosition;
            wristStatus.hpText.text = nativeStatus.hpText.text;
            gold.text = nativeGold.text;
            clock.text = nativeClock.text;
            day.text = nativeDay.text;
        }

        private static void CopyScale(Transform original, Transform copy)
        {
            Vector3 scale = original.localScale;
            if (float.IsNaN(scale.x) || float.IsInfinity(scale.x))
                scale.x = 0f;
            copy.localScale = scale;
        }

        private void Clear()
        {
            desktopStatus?.SetHidden(false);
            desktopSummary?.SetHidden(false);
            desktopStatus = desktopSummary = null;
            if (display != null)
            {
                display.enabled = false;
                Destroy(display.gameObject);
            }
            display = null;
            visibility = null;
            reading = false;
            fade = 0f;
            source = null;
        }

        private void OnDisable() => Clear();

        private sealed class DesktopGroup
        {
            private readonly CanvasGroup group;
            private readonly float alpha;
            private readonly bool blocksRaycasts;

            internal DesktopGroup(GameObject root)
            {
                group = root.GetComponent<CanvasGroup>();
                if (group == null)
                    group = root.AddComponent<CanvasGroup>();
                alpha = group.alpha;
                blocksRaycasts = group.blocksRaycasts;
            }

            internal void SetHidden(bool hidden)
            {
                if (group == null)
                    return;
                group.alpha = hidden ? 0f : alpha;
                group.blocksRaycasts = !hidden && blocksRaycasts;
            }
        }
    }
}
