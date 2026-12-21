using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace MuckVR
{
    internal sealed class VRSettingsPanel : MonoBehaviour
    {
        private const float ScrollbarWidth = 20f;
        private readonly List<Action> refreshValues = new List<Action>();
        private MyBoolSetting toggleTemplate;
        private ScrollSettings selectorTemplate;
        private RectTransform content;
        private TextMeshProUGUI measureLabel;
        private string measurementMessage;

        internal static VRSettingsPanel Create(Settings settings, RectTransform template, string name)
        {
            RawImage wood = template.GetComponent<RawImage>();
            VerticalLayoutGroup layout = template.GetComponent<VerticalLayoutGroup>();
            Button action = template.Find("MenuButton")?.GetComponent<Button>();
            if (wood == null || layout == null || !HasTemplates(settings, action))
                return null;

            var obj = new GameObject(name, typeof(RectTransform)) { layer = template.gameObject.layer };
            obj.SetActive(false);
            var rect = (RectTransform)obj.transform;
            rect.SetParent(settings.transform, false);
            rect.anchorMin = template.anchorMin;
            rect.anchorMax = template.anchorMax;
            rect.pivot = template.pivot;
            rect.sizeDelta = template.sizeDelta;
            rect.anchoredPosition = template.anchoredPosition;
            rect.localScale = template.localScale;
            rect.localRotation = template.localRotation;

            RawImage background = obj.AddComponent<RawImage>();
            background.texture = wood.texture;
            background.uvRect = wood.uvRect;
            background.color = wood.color;
            background.material = wood.material;
            background.maskable = wood.maskable;
            background.raycastTarget = wood.raycastTarget;

            var panel = obj.AddComponent<VRSettingsPanel>();
            panel.toggleTemplate = settings.camShake;
            panel.selectorTemplate = settings.shadowQuality;
            panel.content = CreateScrollableRows(rect, background, layout);
            panel.Build(action);
            return panel;
        }

        private static RectTransform CreateScrollableRows(RectTransform page, RawImage wood, VerticalLayoutGroup layout)
        {
            RectTransform viewport = CreateRect("Viewport", page);
            viewport.offsetMax = new Vector2(-ScrollbarWidth, 0f);
            viewport.gameObject.AddComponent<RectMask2D>();
            // Blank gaps in the list must receive the same scroll events as the rows.
            viewport.gameObject.AddComponent<Image>().color = Color.clear;

            RectTransform content = CreateRect("VR Settings Rows", viewport);
            content.anchorMin = new Vector2(0f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            VerticalLayoutGroup rows = content.gameObject.AddComponent<VerticalLayoutGroup>();
            RectOffset padding = layout.padding;
            rows.padding = new RectOffset(padding.left, padding.right, padding.top, padding.bottom);
            rows.spacing = layout.spacing;
            rows.childAlignment = layout.childAlignment;
            rows.childControlWidth = layout.childControlWidth;
            rows.childControlHeight = false;
            rows.childForceExpandWidth = layout.childForceExpandWidth;
            rows.childForceExpandHeight = false;
            content.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            RectTransform track = CreateRect("Scrollbar", page);
            track.anchorMin = new Vector2(1f, 0f);
            track.offsetMin = new Vector2(-ScrollbarWidth, 0f);
            var trackGraphic = track.gameObject.AddComponent<RawImage>();
            trackGraphic.texture = wood.texture;
            trackGraphic.color = wood.color * new Color(0.65f, 0.65f, 0.65f, 1f);
            RectTransform slide = CreateRect("Sliding Area", track);
            RectTransform handle = CreateRect("Handle", slide);
            var handleGraphic = handle.gameObject.AddComponent<RawImage>();
            handleGraphic.texture = wood.texture;
            var scrollbar = track.gameObject.AddComponent<Scrollbar>();
            scrollbar.handleRect = handle;
            scrollbar.targetGraphic = handleGraphic;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;

            var scroll = page.gameObject.AddComponent<ScrollRect>();
            scroll.viewport = viewport;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.inertia = false;
            scroll.verticalScrollbar = scrollbar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            scroll.scrollSensitivity = 45f;
            return content;
        }

        private static RectTransform CreateRect(string name, RectTransform parent)
        {
            var obj = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
            var rect = (RectTransform)obj.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return rect;
        }

        private static bool HasTemplates(Settings settings, Button action)
        {
            MyBoolSetting toggle = settings.camShake;
            ScrollSettings selector = settings.shadowQuality;
            return toggle != null && toggle.checkMark != null && RowLabel(toggle.transform) != null &&
                toggle.GetComponentInChildren<Button>(true) != null &&
                IsSelectorTemplate(selector) &&
                action != null && action.GetComponentInChildren<TextMeshProUGUI>(true) != null;
        }

        private static bool IsSelectorTemplate(ScrollSettings selector) =>
            selector != null && selector.settingText != null && RowLabel(selector.transform) != null &&
            selector.scrollLeft != null && selector.scrollLeft.GetComponent<Button>() != null &&
            selector.scrollRight != null && selector.scrollRight.GetComponent<Button>() != null;

        private static string SmoothingLabel(int milliseconds) => milliseconds == 0 ? "Off" : $"{milliseconds} ms";

        private void Build(Button actionTemplate)
        {
            Section("Movement");
            Selector("Sprint Mode", () => (int)MuckVRPlugin.SprintMode.Value,
                (int)VRSprintMode.Hold, (int)VRSprintMode.ArmSwing, 1,
                value => value == (int)VRSprintMode.ArmSwing ? "Arm Swing" : ((VRSprintMode)value).ToString(),
                value => MuckVRPlugin.SprintMode.Value = (VRSprintMode)value);
            Selector("Turn Mode", () => (int)MuckVRPlugin.TurnMode.Value,
                (int)VRTurnMode.Snap, (int)VRTurnMode.Off, 1,
                value => ((VRTurnMode)value).ToString(), value => MuckVRPlugin.TurnMode.Value = (VRTurnMode)value);
            Selector("Snap Turn Angle", () => MuckVRPlugin.SnapTurnAngle.Value,
                15, 90, 15, value => $"{value}°", value => MuckVRPlugin.SnapTurnAngle.Value = value,
                () => MuckVRPlugin.TurnMode.Value == VRTurnMode.Snap);
            Selector("Smooth Turn Speed", () => MuckVRPlugin.SmoothTurnSpeed.Value,
                30, 240, 15, value => $"{value}°/s", value => MuckVRPlugin.SmoothTurnSpeed.Value = value,
                () => MuckVRPlugin.TurnMode.Value == VRTurnMode.Smooth);
            Selector("Turn Stick Deadzone", () => MuckVRPlugin.TurnStickDeadzone.Value,
                5, 40, 5, value => $"{value}%", value => MuckVRPlugin.TurnStickDeadzone.Value = value,
                () => MuckVRPlugin.TurnMode.Value == VRTurnMode.Smooth);
            Toggle("Invert Turning", MuckVRPlugin.InvertTurning, visible: () => MuckVRPlugin.TurnMode.Value != VRTurnMode.Off);
            Selector("Move Stick Deadzone", () => MuckVRPlugin.MoveStickDeadzone.Value,
                5, 40, 5, value => $"{value}%", value => MuckVRPlugin.MoveStickDeadzone.Value = value);
            Toggle("Room-Scale Movement", MuckVRPlugin.RoomScaleMovement);

            Section("Calibration");
            AddMeasureButton(actionTemplate);
            Toggle("Auto World Scale", MuckVRPlugin.AutoWorldScale,
                () => VRCalibration.Instance?.ApplySavedWorldScale());
            Selector("World Scale", () => Mathf.RoundToInt(VRCalibration.Scale * 100f), 10, 1000, 5,
                value => $"{value / 100f:0.00}×", value => MuckVRPlugin.WorldScale.Value = value / 100f,
                () => !MuckVRPlugin.AutoWorldScale.Value);
            Selector("Eye Height Offset", () => Mathf.RoundToInt(MuckVRPlugin.EyeHeightOffset.Value * 100f),
                -50, 50, 2, value => $"{value / 100f:+0.00;-0.00;0.00} m",
                value => MuckVRPlugin.EyeHeightOffset.Value = value / 100f);
            Section("Interface");
            Selector("Avatar View", () => (int)MuckVRPlugin.AvatarView.Value,
                (int)VRAvatarView.FullBody, (int)VRAvatarView.HandsOnly, 1,
                value => value == (int)VRAvatarView.HandsOnly ? "Hands Only" : "Full Body",
                value => MuckVRPlugin.AvatarView.Value = (VRAvatarView)value);
            Toggle("Wrist HUD", MuckVRPlugin.WristHUDEnabled);
            Selector("Wrist HUD Size", () => MuckVRPlugin.WristHUDSize.Value,
                VRWristHUD.MinSizePercent, VRWristHUD.MaxSizePercent, 10,
                value => $"{value}%", value => MuckVRPlugin.WristHUDSize.Value = value,
                () => MuckVRPlugin.WristHUDEnabled.Value);
            Selector("Gameplay Panel Distance", () => MuckVRPlugin.GameplayPanelDistance.Value,
                VRInGameUIManager.MinPanelDistanceCm, VRInGameUIManager.MaxPanelDistanceCm, 5,
                value => $"{value / 100f:0.00} m", value => MuckVRPlugin.GameplayPanelDistance.Value = value);
            Selector("Quick Select", () => MuckVRPlugin.HandheldBackpack.Value ? 0 : 1, 0, 1, 1,
                value => value == 0 ? "Backpack" : "Radial Menu",
                value => MuckVRPlugin.HandheldBackpack.Value = value == 0);
            Section("Combat");
            Toggle("Melee Trigger Assist", MuckVRPlugin.MeleeTriggerAssist);
            Selector("Melee Vibration", () => MuckVRPlugin.MeleeImpactPulse.Value,
                0, 3000, 300, value => value == 0 ? "Off" : $"{Mathf.RoundToInt(value / 30f)}%",
                value => MuckVRPlugin.MeleeImpactPulse.Value = value);
            Section("Graphics");
            Selector("Eye Render Scale", () => Mathf.RoundToInt(MuckVRPlugin.EyeRenderScale.Value * 100f),
                50, 200, 5, value => $"{value}%", value => MuckVRPlugin.EyeRenderScale.Value = value / 100f);
            Selector("Eye Anti-Aliasing", () => MuckVRPlugin.EyeMSAA.Value switch { 1 => 0, 4 => 2, 8 => 3, _ => 1 },
                0, 3, 1, value => value == 0 ? "Off" : $"{1 << value}× MSAA", value => MuckVRPlugin.EyeMSAA.Value = 1 << value);
            Selector("Grass (Next World)", () => MuckVRPlugin.GrassDensity.Value,
                50, 100, 5, value => $"{value}%", value => MuckVRPlugin.GrassDensity.Value = value);
            Section("Desktop");
            Selector("Desktop View", () => (int)MuckVRPlugin.DesktopView.Value,
                (int)VRDesktopView.EyeMirror, (int)VRDesktopView.Recording, 1,
                value => value == (int)VRDesktopView.EyeMirror ? "Eye Mirror" : ((VRDesktopView)value).ToString(),
                value => MuckVRPlugin.DesktopView.Value = (VRDesktopView)value);
            Selector("Desktop FOV", () => MuckVRPlugin.DesktopFov.Value,
                VRDesktopFraming.MinFov, VRDesktopFraming.MaxFov, 5, value => $"{value}°", value => MuckVRPlugin.DesktopFov.Value = value,
                () => MuckVRPlugin.DesktopView.Value != VRDesktopView.EyeMirror);
            Selector("Aim Smoothing", () => MuckVRPlugin.DesktopRotationSmoothing.Value,
                0, VRDesktopFraming.MaxSmoothingMs, 25, SmoothingLabel, value => MuckVRPlugin.DesktopRotationSmoothing.Value = value,
                () => MuckVRPlugin.DesktopView.Value != VRDesktopView.EyeMirror);
            Selector("Position Smoothing", () => MuckVRPlugin.DesktopPositionSmoothing.Value,
                0, VRDesktopFraming.MaxSmoothingMs, 25, SmoothingLabel, value => MuckVRPlugin.DesktopPositionSmoothing.Value = value,
                () => MuckVRPlugin.DesktopView.Value == VRDesktopView.Recording);
        }

        private void Section(string title)
        {
            TextMeshProUGUI label = Instantiate(RowLabel(selectorTemplate.transform), content, false);
            label.name = label.text = title;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.enableWordWrapping = false;
            label.raycastTarget = false;
            label.gameObject.SetActive(true);
        }

        private void OnEnable()
        {
            measurementMessage = null;
            Refresh();
        }

        private void AddMeasureButton(Button template)
        {
            Button button = Instantiate(template, content, false);
            button.name = "Measure Standing Height";
            measureLabel = button.GetComponentInChildren<TextMeshProUGUI>(true);
            measureLabel.enableWordWrapping = false;

            // The stock wood button is the Reset Save row. The clone is under an
            // inactive page and its entire event is replaced before it can be used.
            BindButton(button, () =>
            {
                measurementMessage = VRCalibration.Instance != null && VRCalibration.Instance.TryCaptureStandingHeight()
                    ? "Standing Height Saved"
                    : "Headset Tracking Unavailable";
                Refresh();
            });
            button.gameObject.SetActive(true);
            refreshValues.Add(() =>
            {
                float height = MuckVRPlugin.StandingEyeHeight.Value;
                string measure = measurementMessage ?? "Stand Upright and Measure Height";
                measureLabel.text = height > 0f && !float.IsInfinity(height) ? $"{measure} ({height:0.00} m)" : measure;
            });
        }

        private void Toggle(string name, ConfigEntry<bool> entry, Action onChanged = null, Func<bool> visible = null)
        {
            MyBoolSetting row = Instantiate(toggleTemplate, content, false);
            row.name = name;
            SetRowLabel(row.transform, name);
            row.onClick = new Setting.ButtonClickedEvent();
            BindButton(row.GetComponentInChildren<Button>(true), () =>
            {
                entry.Value = !entry.Value;
                onChanged?.Invoke();
                Refresh();
            });
            row.gameObject.SetActive(true);
            refreshValues.Add(() =>
            {
                if (visible != null)
                    row.gameObject.SetActive(visible());
                row.SetSetting(entry.Value);
            });
        }

        private void Selector(string name, Func<int> read, int min, int max, int step,
            Func<int, string> display, Action<int> write, Func<bool> visible = null)
        {
            ScrollSettings row = Instantiate(selectorTemplate, content, false);
            row.name = name;
            SetRowLabel(row.transform, name);
            FitSelectorValue(row);
            row.onClick = new Setting.ButtonClickedEvent();
            Button left = row.scrollLeft.GetComponent<Button>();
            Button right = row.scrollRight.GetComponent<Button>();
            BindButton(left, () => Change(-step));
            BindButton(right, () => Change(step));
            row.gameObject.SetActive(true);
            refreshValues.Add(() =>
            {
                if (visible != null)
                    row.gameObject.SetActive(visible());
                int value = read();
                row.settingText.text = display(value);
                left.interactable = row.scrollLeft.enabled = value > min;
                right.interactable = row.scrollRight.enabled = value < max;
            });

            void Change(int delta)
            {
                int value = read();
                if ((delta < 0 && value <= min) || (delta > 0 && value >= max))
                    return;
                write(Mathf.Clamp(value + delta, min, max));
                Refresh();
            }

        }

        private static void FitSelectorValue(ScrollSettings row)
        {
            TextMeshProUGUI value = row.settingText;
            value.enableWordWrapping = false;
            RectTransform rect = value.rectTransform;
            Rect left = row.scrollLeft.rectTransform.rect;
            Rect right = row.scrollRight.rectTransform.rect;
            // The stock value slot is narrower than "Arm Swing". Use the spare
            // space beside the arrows without changing the row or arrow sizes.
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, rect.rect.width + left.width + right.width);
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, Mathf.Max(rect.rect.height, left.height, right.height));
        }

        private static void SetRowLabel(Transform row, string text)
        {
            TextMeshProUGUI label = RowLabel(row);
            label.text = text;
            label.enableWordWrapping = false;
        }

        private static TextMeshProUGUI RowLabel(Transform row) =>
            row.Find("Text/Text (TMP)")?.GetComponent<TextMeshProUGUI>();

        private static void BindButton(Button button, Action click)
        {
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(() => click());
        }

        private void Refresh()
        {
            foreach (Action updateValue in refreshValues)
                updateValue();
        }
    }
}
