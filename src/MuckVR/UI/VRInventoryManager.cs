using TMPro;
using UnityEngine;
using UnityEngine.UI;
using MuckVR.Diagnostics;

namespace MuckVR
{
    /// <summary>
    /// Adapts Muck's existing inventory to the shared VR world-space canvas and laser.
    /// The HUD manager owns canvas placement; this component only handles inventory-specific
    /// pointer details and must not detach or reposition the game's UI hierarchy.
    /// </summary>
    public sealed class VRInventoryManager : MonoBehaviour
    {
        private InventoryUI activeInventory;
        private Canvas inventoryCanvas;
        private Image cursorImage;
        private TMP_Text cursorText;
        private bool originalImageRaycastTarget;
        private bool originalTextRaycastTarget;
        private bool hasCursorState;

        public static bool IsInventoryOpen
        {
            get
            {
                InventoryUI inventory = InventoryUI.Instance;
                return MuckVRPlugin.VREnabled != null && MuckVRPlugin.VREnabled.Value &&
                    PlayerMovement.Instance != null && inventory != null &&
                    inventory.backDrop != null && inventory.backDrop.activeInHierarchy;
            }
        }

        private void LateUpdate()
        {
            if (!IsInventoryOpen || !InGameSettle.Ready())
            {
                ReleaseInventory();
                return;
            }

            InventoryUI inventory = InventoryUI.Instance;
            if (inventory != activeInventory)
            {
                ReleaseInventory();
                activeInventory = inventory;
            }

            if (inventoryCanvas == null)
            {
                inventoryCanvas = inventory.GetComponentInParent<Canvas>();
                if (inventoryCanvas == null || inventoryCanvas.renderMode != RenderMode.WorldSpace)
                    return; // VRInGameUIManager owns conversion and waits for the scene to settle.

                VRUISetup.PrepareCanvas(inventoryCanvas);
                CacheCursor(inventory);
                VRDiag.Info(DiagCat.UI, "[VR Inventory] Using the shared world-space canvas and controller pointer.");
            }

            if (inventory.currentMouseItem == null || cursorImage == null)
                return;

            VRPointerInputModule pointer = VRPointerInputModule.Instance;
            if (pointer != null && pointer.TryGetWorldPointOnCanvas(inventoryCanvas, out Vector3 point))
                cursorImage.transform.position = point;
        }

        private void CacheCursor(InventoryUI inventory)
        {
            cursorImage = inventory.mouseItemSprite;
            cursorText = inventory.mouseItemText;
            if (cursorImage != null)
            {
                originalImageRaycastTarget = cursorImage.raycastTarget;
                cursorImage.raycastTarget = false;
            }
            if (cursorText != null)
            {
                originalTextRaycastTarget = cursorText.raycastTarget;
                cursorText.raycastTarget = false;
            }
            hasCursorState = true;
        }

        private void ReleaseInventory()
        {
            if (hasCursorState)
            {
                if (cursorImage != null) cursorImage.raycastTarget = originalImageRaycastTarget;
                if (cursorText != null) cursorText.raycastTarget = originalTextRaycastTarget;
            }

            activeInventory = null;
            inventoryCanvas = null;
            cursorImage = null;
            cursorText = null;
            hasCursorState = false;
        }

        private void OnDisable() => ReleaseInventory();

        private void OnDestroy() => OnDisable();
    }
}
