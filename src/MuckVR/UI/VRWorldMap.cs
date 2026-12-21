using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace MuckVR
{
    internal sealed class VRWorldMap : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        private const string ViewName = "MuckVR Map Viewport";
        private const string EntryName = "MuckVR Map Button";
        private const float MinZoom = .2f;
        private const float MaxZoom = 6f;
        private const float StickDeadzone = .2f;

        private Map owner;
        private RectTransform viewport, content;
        private Transform originalParent;
        private int originalOrder;
        private Texture originalTexture;
        private Material originalMaterial;
        private GameObject footer;
        private bool fitted, drag, zoomReady;
        private Vector2 dragPoint;

        private static bool Enabled => MuckVRPlugin.VREnabled?.Value == true && VRManager.Instance != null;

        internal static bool CloseMap()
        {
            Map map = Map.Instance;
            if (map == null || !map.active)
                return false;
            map.ToggleMap();
            return true;
        }

        internal static void AddPauseButton(OtherInput menu)
        {
            var pause = menu.pauseUi;
            if (!Enabled || Map.Instance?.map == null || pause == null || pause.transform.Find(EntryName) != null)
                return;
            Button template = FindTemplate(menu);
            if (template == null)
                return;

            Button entry = MakeButton(template, pause.transform, "Map", () => OpenFromPause(menu));
            entry.name = EntryName;
            Transform leave = pause.transform.Find("LeaveBtn");
            if (leave != null)
                entry.transform.SetSiblingIndex(leave.GetSiblingIndex());
            LayoutRebuilder.MarkLayoutForRebuild((RectTransform)pause.transform);
        }

        private static void OpenFromPause(OtherInput menu)
        {
            Map map = Map.Instance;
            if (!Enabled || map == null || map.mapParent == null || map.active || !menu.paused ||
                menu.pauseUi == null || !menu.pauseUi.activeInHierarchy || GameManager.state != GameManager.GameState.Playing)
                return;
            menu.Unpause();
            map.ToggleMap();
        }

        internal static Button FindTemplate(OtherInput menu) =>
            menu?.pauseUi?.transform.Find("ResumeBtn")?.GetComponent<Button>();

        internal static Button MakeButton(Button template, Transform parent, string title, UnityAction action)
        {
            Button button = Instantiate(template, parent, false);
            button.name = title;
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(action);
            TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>(true);
            if (label != null)
                label.text = title;
            return button;
        }

        private static VRWorldMap Find(Map map) => map.mapParent?.Find(ViewName)?.GetComponent<VRWorldMap>();

        private static void Opened(Map map)
        {
            if (!Enabled || !map.active || map.mapParent == null || map.map == null || Find(map) != null)
                return;
            Button template = FindTemplate(OtherInput.Instance);
            if (template == null)
                return;
            var obj = new GameObject(ViewName, typeof(RectTransform), typeof(Image), typeof(RectMask2D));
            obj.layer = map.mapParent.gameObject.layer;
            obj.transform.SetParent(map.mapParent, false);
            obj.GetComponent<Image>().color = Color.clear;
            obj.AddComponent<VRWorldMap>().Bind(map, template);
        }

        private void Bind(Map map, Button template)
        {
            owner = map;
            viewport = (RectTransform)transform;
            content = map.map;
            originalParent = content.parent;
            originalOrder = content.GetSiblingIndex();
            if (map.mapRender != null)
            {
                originalTexture = map.mapRender.texture;
                originalMaterial = map.mapRender.material;
                UpdateTerrainMaterial();
            }
            var buttonRect = (RectTransform)template.transform;
            float rowHeight = buttonRect.rect.height;
            float padding = rowHeight * .25f;
            viewport.anchorMin = Vector2.zero;
            viewport.anchorMax = Vector2.one;
            viewport.offsetMin = new Vector2(padding, rowHeight + padding * 2f);
            viewport.offsetMax = new Vector2(-padding, -padding);
            content.SetParent(viewport, false);

            footer = new GameObject("Map Controls", typeof(RectTransform));
            footer.layer = gameObject.layer;
            var row = (RectTransform)footer.transform;
            row.SetParent(map.mapParent, false);
            row.anchorMin = row.anchorMax = new Vector2(.5f, 0f);
            row.pivot = new Vector2(.5f, 0f);
            row.sizeDelta = new Vector2(buttonRect.rect.width * 2f + padding, rowHeight);
            row.anchoredPosition = new Vector2(0f, padding);
            PlaceButton(MakeButton(template, row, "Center", Center), buttonRect.rect.size, .0f);
            PlaceButton(MakeButton(template, row, "Close map", () => CloseMap()), buttonRect.rect.size, 1f);

            TextMeshProUGUI stockText = template.GetComponentInChildren<TextMeshProUGUI>(true);
            if (stockText != null)
            {
                TextMeshProUGUI hint = Instantiate(stockText, map.mapParent, false);
                hint.name = "Map Controls Hint";
                hint.transform.SetParent(row, false);
                hint.text = $"{VRControlPrompts.RightAxis} zoom    {VRControlPrompts.Use} drag";
                hint.alignment = TextAlignmentOptions.Center;
                hint.fontSize = stockText.fontSize * .75f;
                hint.raycastTarget = false;
                RectTransform bounds = hint.rectTransform;
                bounds.anchorMin = bounds.anchorMax = new Vector2(.5f, 1f);
                bounds.pivot = new Vector2(.5f, 0f);
                bounds.sizeDelta = new Vector2(((RectTransform)map.mapParent).rect.width, rowHeight * .5f);
                bounds.anchoredPosition = Vector2.zero;
                viewport.offsetMin += Vector2.up * bounds.sizeDelta.y;
            }
        }

        private static void PlaceButton(Button button, Vector2 size, float edge)
        {
            var rect = (RectTransform)button.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(edge, .5f);
            rect.pivot = new Vector2(edge, .5f);
            rect.sizeDelta = size;
            rect.anchoredPosition = Vector2.zero;
        }

        private void OnEnable()
        {
            zoomReady = false;
            drag = false;
        }

        private void LateUpdate()
        {
            if (!Enabled || owner == null || content == null)
                return;
            UpdateTerrainMaterial();
            if (!fitted && viewport.rect.width > 0f && viewport.rect.height > 0f)
            {
                fitted = true;
                float fit = Mathf.Min(viewport.rect.width / content.rect.width, viewport.rect.height / content.rect.height, 1f);
                content.localScale = Vector3.one * Mathf.Clamp(fit, MinZoom, MaxZoom);
                Center();
            }

            VRInputManager input = VRInputManager.Instance;
            VRManager rig = VRManager.Instance;
            if (VRLoadFreeze.Active || input == null || !rig.RightControllerTracked)
                drag = false;
            bool canRead = input != null && !VRLoadFreeze.Active && !VRKeyboard.BlocksInput;
            bool rightTracked = canRead && rig.RightControllerTracked;
            Vector2 right = rightTracked ? input.RightTouchpad : Vector2.zero;
            ApplyZoomStick(right, Time.unscaledDeltaTime, rightTracked);
        }

        internal void ApplyZoomStick(Vector2 right, float seconds, bool rightTracked)
        {
            if (!rightTracked)
                zoomReady = false;
            else if (right.magnitude <= StickDeadzone)
                zoomReady = true;
            if (!zoomReady || drag || !fitted || right.magnitude <= StickDeadzone || right.y == 0f)
                return;
            float zoom = right.normalized.y * Mathf.InverseLerp(StickDeadzone, 1f, right.magnitude);
            float previous = content.localScale.x;
            float next = Mathf.Clamp(previous * Mathf.Exp(zoom * seconds), MinZoom, MaxZoom);
            content.localScale = Vector3.one * next;
            SetPosition(content.anchoredPosition * (next / previous));
        }

        private void Center()
        {
            if (content == null || owner.playerIcon == null)
                return;
            Vector2 mapPoint = content.InverseTransformPoint(owner.playerIcon.position);
            SetPosition(-mapPoint * content.localScale.x);
        }

        private void Pan(Vector2 delta) => SetPosition(content.anchoredPosition + delta);

        private void SetPosition(Vector2 position)
        {
            Vector2 extent = content.rect.size * content.localScale.x * .5f;
            content.anchoredPosition = new Vector2(Mathf.Clamp(position.x, -extent.x, extent.x),
                Mathf.Clamp(position.y, -extent.y, extent.y));
        }

        public void OnBeginDrag(PointerEventData data)
        {
            drag = Enabled && data.button == PointerEventData.InputButton.Left &&
                RectTransformUtility.RectangleContainsScreenPoint(viewport, data.pressPosition, data.pressEventCamera) &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(viewport, data.pressPosition, data.pressEventCamera, out dragPoint);
        }

        public void OnDrag(PointerEventData data)
        {
            if (drag && RectTransformUtility.ScreenPointToLocalPointInRectangle(viewport, data.position, data.pressEventCamera, out Vector2 point))
            {
                Pan(point - dragPoint);
                dragPoint = point;
            }
        }

        public void OnEndDrag(PointerEventData data) => drag = false;

        private void Restore()
        {
            if (owner != null && owner.mapRender != null)
            {
                owner.mapRender.material = originalMaterial;
                owner.mapRender.texture = originalTexture;
            }
            if (content != null && originalParent != null)
            {
                content.SetParent(originalParent, false);
                content.SetSiblingIndex(originalOrder);
            }
            Destroy(footer);
            Destroy(gameObject);
        }

        private void UpdateTerrainMaterial()
        {
            RawImage terrain = owner.mapRender;
            Texture texture = owner.mapTextureMaterial != null ? owner.mapTextureMaterial.mainTexture : originalTexture;
            if (terrain == null || texture == null)
                return;

            // The stock map uses Particles/Standard Unlit, which ignores the
            // canvas clipping rectangle when zoom pushes the image past it.
            if (terrain.material != terrain.defaultMaterial)
                terrain.material = null;
            if (terrain.texture != texture)
                terrain.texture = texture;
        }

        [HarmonyPatch(typeof(Map), nameof(Map.ToggleMap))]
        private static class TogglePatch
        {
            private static void Postfix(Map __instance) => Opened(__instance);
        }

        [HarmonyPatch(typeof(Map), "PlayerInput")]
        private static class InputPatch
        {
            private static bool Prefix(Map __instance)
            {
                VRWorldMap view = Find(__instance);
                if (view == null)
                    return true;
                if (Enabled)
                    return false;
                view.Restore();
                return true;
            }
        }

        [HarmonyPatch(typeof(OtherInput), nameof(OtherInput.Pause))]
        private static class PausePatch
        {
            private static void Postfix(OtherInput __instance)
            {
                AddPauseButton(__instance);
                VRKeyboard.AddChatButton(__instance);
            }
        }
    }
}
