using UnityEngine;
using UnityEngine.UI;
using System.Collections.Generic;
using MuckVR.Diagnostics;
using TMPro;
using Valve.VR;

namespace MuckVR
{
    /// <summary>
    /// VR radial menu for hotbar item selection.
    /// Hold right thumbstick to open, point to select, release to equip.
    /// </summary>
    public class VRRadialMenu : MonoBehaviour
    {
        public static VRRadialMenu Instance { get; private set; }

        private GameObject menuRoot;
        private readonly List<RadialSlot> slots = new List<RadialSlot>();
        private Hotbar displayedHotbar;

        private bool isOpen = false;
        public bool IsOpen => isOpen;
        private int highlightedSlot = -1;
        private bool observedReleased;
        private bool gripReleased;
        private int inputDevice = -1;
        private const EVRButtonId SelectButton = EVRButtonId.k_EButton_SteamVR_Touchpad;

        private const float SlotRadiusPixels = 150f;
        private const float SlotSizePixels = 85f;
        private const float Distance = .35f;
        private const int UiLayer = 5;

        private class RadialSlot
        {
            internal GameObject Tile;
            internal RawImage Selection;
            internal Image Icon;
            internal TextMeshProUGUI Amount;
            internal Color Idle;
            internal Color Hover;
        }

        private void Awake()
        {
            Instance = this;
            CreateRadialUI();
        }

        private void CreateRadialUI()
        {
            menuRoot = new GameObject("VRRadialMenuUI", typeof(RectTransform), typeof(Canvas)) { layer = UiLayer };
            menuRoot.transform.SetParent(transform, false);
            menuRoot.SetActive(false);

            Canvas canvas = menuRoot.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 1000;

            var canvasScaler = menuRoot.AddComponent<CanvasScaler>();
            canvasScaler.dynamicPixelsPerUnit = 100;

            var canvasRect = menuRoot.GetComponent<RectTransform>();
            canvasRect.sizeDelta = new Vector2(400, 400);
            canvasRect.localScale = Vector3.one * 0.001f;
        }

        private void CreateSlot(int index, int count, InventoryCell skin)
        {
            float angle = (index * (360f / count) - 90f) * Mathf.Deg2Rad;
            var tile = new GameObject($"Slot_{index}", typeof(RectTransform), typeof(RawImage)) { layer = UiLayer };
            var rect = (RectTransform)tile.transform;
            rect.SetParent(menuRoot.transform, false);
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            rect.sizeDelta = Vector2.one * SlotSizePixels;
            rect.anchoredPosition = new Vector2(-Mathf.Cos(angle), Mathf.Sin(angle)) * SlotRadiusPixels;

            RawImage background = tile.GetComponent<RawImage>();
            background.raycastTarget = false;
            RawImage stockTile = skin != null ? skin.GetComponent<RawImage>() : null;
            background.enabled = stockTile != null;
            if (stockTile != null)
            {
                background.texture = stockTile.texture;
                background.uvRect = stockTile.uvRect;
                background.material = stockTile.material;
                background.color = stockTile.color;
            }

            // Clone only the graphics. InventoryCell carries live inventory and pointer behavior.
            slots.Add(new RadialSlot
            {
                Tile = tile,
                Selection = CloneGraphic(skin != null ? skin.slot ?? skin.overlay : null, rect),
                Icon = CloneGraphic(skin != null ? skin.itemImage : null, rect),
                Amount = CloneGraphic(skin != null ? skin.amount : null, rect),
                Idle = skin != null ? skin.idle : Color.clear,
                Hover = skin != null ? skin.hover : Color.clear
            });
        }

        private static T CloneGraphic<T>(T source, RectTransform parent) where T : Graphic
        {
            if (source == null)
                return null;
            T copy = Instantiate(source, parent, false);
            copy.name = source.name;
            copy.gameObject.layer = UiLayer;
            copy.raycastTarget = false;
            copy.gameObject.SetActive(true);
            return copy;
        }

        private void Update()
        {
            VRManager rig = VRManager.Instance;
            int device = rig != null ? rig.RightDeviceIndex : -1;
            if (inputDevice != device)
            {
                CancelSelection();
                inputDevice = device;
            }
            if (!TryReadSelectionButton(out bool buttonPressed))
            {
                CancelSelection();
                return;
            }
            if (!buttonPressed)
            {
                if (isOpen)
                    CloseMenu(true);
                observedReleased = true;
                return;
            }
            if (observedReleased && !isOpen)
                OpenMenu();
            if (isOpen)
            {
                UpdateSelection();
                ReadGrip();
            }
        }

        internal bool BlocksWorldInput => isOpen ||
            (observedReleased && VRManager.Instance?.RightDeviceIndex == inputDevice &&
                TryReadSelectionButton(out bool pressed) && pressed);

        private static bool TryReadSelectionButton(out bool pressed)
        {
            pressed = false;
            VRManager rig = VRManager.Instance;
            VRInputManager input = VRInputManager.Instance;
            return MuckVRPlugin.HandheldBackpack?.Value != true &&
                rig != null && rig.RightControllerTracked && input != null && Hotbar.Instance != null &&
                VRMovementController.CanDrivePlayer(PlayerInput.Instance, PlayerMovement.Instance) &&
                OtherInput.Instance?.paused == false && !VRKeyboard.BlocksInput && !VRInGameUIManager.HasOpenPanel() &&
                !VRBackpack.IsOpen && !VRPhysicalPickup.IsHoldingRight && !VRBowController.RightHandHasArrow &&
                input.TryGetButtonState(SelectButton, false, rig.RightDeviceIndex, out pressed);
        }

        private void CancelSelection()
        {
            observedReleased = false;
            if (isOpen)
                CloseMenu(false);
        }

        private static Transform RightAim()
        {
            VRPointerInputModule pointer = VRPointerInputModule.Instance;
            Transform aim = pointer != null ? pointer.RayOrigin : null;
            return aim != null ? aim : VRManager.Instance.RightController;
        }

        private void OpenMenu()
        {
            Hotbar hotbar = Hotbar.Instance;
            InventoryCell[] cells = VRHotbarSlots.Cells(hotbar);
            if (cells == null || cells.Length == 0)
                return;
            if (displayedHotbar != hotbar || slots.Count != cells.Length)
            {
                foreach (RadialSlot slot in slots)
                {
                    slot.Tile.SetActive(false);
                    Destroy(slot.Tile);
                }
                slots.Clear();
                InventoryCell[] skins = VRHotbarSlots.DisplayedCells(hotbar);
                for (int i = 0; i < cells.Length; i++)
                {
                    InventoryCell skin = skins != null && i < skins.Length && skins[i] != null ? skins[i] : cells[i];
                    CreateSlot(i, cells.Length, skin);
                }
                displayedHotbar = hotbar;
            }

            Transform aim = RightAim();
            menuRoot.transform.position = aim.position + aim.forward * Distance;

            // A Unity Canvas reads from its local negative Z side, as Muck's native panels do.
            Vector3 fromHead = menuRoot.transform.position - VRManager.Instance.HMD.position;
            fromHead.y = 0f;
            if (fromHead != Vector3.zero)
                menuRoot.transform.rotation = Quaternion.LookRotation(fromHead);

            UpdateSlotItems(cells);
            highlightedSlot = -1;
            UpdateHighlights();

            isOpen = true;
            gripReleased = false;
            menuRoot.SetActive(true);

            VRInputManager.Instance?.TriggerHapticPulse(false, 500);
        }

        private void CloseMenu(bool equip)
        {
            int slot = highlightedSlot;
            isOpen = false;
            menuRoot.SetActive(false);
            highlightedSlot = -1;
            if (equip && slot >= 0)
                EquipSlot(slot);
        }

        private void UpdateHighlights()
        {
            int selected = highlightedSlot >= 0 ? highlightedSlot : VRHotbarSlots.Active(displayedHotbar);
            for (int i = 0; i < slots.Count; i++)
            {
                RadialSlot slot = slots[i];
                if (slot.Selection != null)
                    slot.Selection.color = i == selected ? slot.Hover : slot.Idle;
            }
        }

        private void UpdateSelection()
        {
            Transform aim = RightAim();
            Transform panel = menuRoot.transform;
            var ray = new Ray(aim.position, aim.forward);
            var plane = new Plane(panel.forward, panel.position);
            int newSlot = -1;
            if (plane.Raycast(ray, out float distance))
            {
                Vector3 pixel = panel.InverseTransformPoint(ray.GetPoint(distance));
                if (new Vector2(pixel.x, pixel.y).sqrMagnitude >= SlotRadiusPixels * SlotRadiusPixels / 4f)
                {
                    float angle = Mathf.Repeat(Mathf.Atan2(pixel.y, -pixel.x) * Mathf.Rad2Deg + 90f, 360f);
                    newSlot = Mathf.RoundToInt(angle / (360f / slots.Count)) % slots.Count;
                }
            }

            if (newSlot != highlightedSlot)
            {
                highlightedSlot = newSlot;
                UpdateHighlights();
                if (highlightedSlot >= 0 && highlightedSlot < slots.Count)
                    VRInputManager.Instance?.TriggerHapticPulse(false, 300);
            }
        }

        private void ReadGrip()
        {
            VRInputManager input = VRInputManager.Instance;
            if (!input.TryGetGrip(false, inputDevice, out bool pressed))
            {
                gripReleased = false;
                return;
            }
            bool grab = pressed && gripReleased;
            gripReleased = !pressed;
            if (!grab)
                return;
            Hotbar hotbar = Hotbar.Instance;
            InventoryItem item = VRHotbarSlots.Cell(hotbar, highlightedSlot)?.currentItem;
            if (item == null || item.amount <= 0 || !EquipSlot(highlightedSlot))
                return;
            CancelSelection();
            VRHotbarGrip.Arm(hotbar, inputDevice);
            input.TriggerHapticPulse(false, 730);
        }

        private void UpdateSlotItems(InventoryCell[] cells)
        {
            for (int i = 0; i < cells.Length; i++)
            {
                InventoryCell cell = cells[i];
                RadialSlot slot = slots[i];
                bool occupied = cell != null && cell.currentItem != null;
                if (slot.Icon != null)
                {
                    slot.Icon.enabled = occupied && cell.itemImage != null;
                    if (slot.Icon.enabled)
                    {
                        slot.Icon.sprite = cell.itemImage.sprite;
                        slot.Icon.color = cell.itemImage.color;
                    }
                }
                if (slot.Amount != null)
                    slot.Amount.text = occupied && cell.amount != null ? cell.amount.text : string.Empty;
            }
        }

        private static bool EquipSlot(int slotIndex)
        {
            Hotbar hotbar = Hotbar.Instance;
            if (!VRHotbarSlots.TryEquip(hotbar, slotIndex))
                return false;
            VRDiag.Info(DiagCat.Input, $"[VR Hotbar] Selected slot {slotIndex + 1}: {hotbar.currentItem?.name ?? "empty"}.");
            return true;
        }

        private void OnDestroy()
        {
            if (menuRoot != null)
                Destroy(menuRoot);
            if (Instance == this)
                Instance = null;
        }
    }
}
