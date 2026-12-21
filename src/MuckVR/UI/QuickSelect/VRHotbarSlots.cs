using HarmonyLib;

namespace MuckVR
{
    internal static class VRHotbarSlots
    {
        private static readonly AccessTools.FieldRef<Hotbar, InventoryCell[]> inventoryCells =
            AccessTools.FieldRefAccess<Hotbar, InventoryCell[]>("inventoryCells");
        private static readonly AccessTools.FieldRef<Hotbar, InventoryCell[]> displayedCells =
            AccessTools.FieldRefAccess<Hotbar, InventoryCell[]>("cells");
        private static readonly AccessTools.FieldRef<Hotbar, int> activeSlot =
            AccessTools.FieldRefAccess<Hotbar, int>("currentActive");
        private static Hotbar stowedBar;
        private static int stowedSlot = -1;

        internal static InventoryCell[] Cells(Hotbar hotbar) => hotbar != null ? inventoryCells(hotbar) : null;

        internal static InventoryCell[] DisplayedCells(Hotbar hotbar) => hotbar != null ? displayedCells(hotbar) : null;
        internal static int Active(Hotbar hotbar) => activeSlot(hotbar);

        internal static InventoryCell Cell(Hotbar hotbar, int slot)
        {
            InventoryCell[] cells = Cells(hotbar);
            return cells != null && slot >= 0 && slot < cells.Length ? cells[slot] : null;
        }

        internal static bool TryEquip(Hotbar hotbar, int slot)
        {
            if (Cell(hotbar, slot) == null)
                return false;
            stowedBar = null;
            stowedSlot = -1;
            activeSlot(hotbar) = slot;
            hotbar.UpdateHotbar();
            return true;
        }

        internal static bool TryStow(Hotbar hotbar, InventoryCell source, InventoryItem item)
        {
            if (hotbar == null || source == null || item == null || hotbar.currentItem != item)
                return false;
            int slot = Active(hotbar);
            if (Cell(hotbar, slot) != source || source.currentItem != item)
                return false;
            stowedBar = hotbar;
            stowedSlot = slot;
            hotbar.UpdateHotbar();
            if (hotbar.currentItem == null)
                return true;
            stowedBar = null;
            stowedSlot = -1;
            return false;
        }

        internal static void ReturnDrop(Hotbar hotbar, InventoryCell cell, int slot, InventoryItem item)
        {
            cell.ForceAddItem(item, item.amount);
            if (Active(hotbar) == slot)
            {
                stowedBar = hotbar;
                stowedSlot = slot;
            }
            hotbar.UpdateHotbar();
        }

        // The native hotbar still updates its icons and sends the held-item
        // change. Only the selected item is treated as empty until the next equip.
        internal static InventoryItem ReadEquippedItem(InventoryCell cell, Hotbar hotbar) =>
            hotbar == stowedBar && Active(hotbar) == stowedSlot ? null : cell.currentItem;
    }
}
