using System;
using HarmonyLib;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(InventoryCell), nameof(InventoryCell.OnPointerEnter))]
    internal static class VRInventoryFeedback
    {
        private static readonly Func<InventoryCell, InventoryItem, bool> canPlace =
            AccessTools.MethodDelegate<Func<InventoryCell, InventoryItem, bool>>(
                AccessTools.Method(typeof(InventoryCell), "IsItemCompatibleWithCell"));

        private static void Postfix(InventoryCell __instance)
        {
            ItemInfo tooltip = ItemInfo.Instance;
            InventoryItem item = __instance.currentItem;
            if (!VRInventoryManager.IsInventoryOpen || tooltip?.text == null || item == null || string.IsNullOrEmpty(tooltip.text.text))
                return;

            string native = tooltip.text.text;
            bool crafting = __instance.cellType == InventoryCell.CellType.Crafting;
            string hint = crafting ? RecipeHint(item) : SlotHint(__instance, item);
            string closeStyle = crafting ? "</size>" : "</i></size>";
            tooltip.SetText($"{native}{closeStyle}\n<size=55%>{hint}</size>");
        }

        private static string RecipeHint(InventoryItem item)
        {
            InventoryUI inventory = InventoryUI.Instance;
            if (!inventory.IsCraftable(item))
                return "Missing ingredients";
            InventoryItem held = inventory.currentMouseItem;
            if (held != null && (!item.Compare(held) || held.amount + item.craftAmount > held.max))
                return "Put down the held stack to craft";
            return $"{VRControlPrompts.Use} to craft";
        }

        private static string SlotHint(InventoryCell cell, InventoryItem item)
        {
            InventoryItem held = InventoryUI.Instance.currentMouseItem;
            if (held != null)
            {
                if (!canPlace(cell, held))
                    return "This item does not fit this slot";
                return held.amount > 1
                    ? $"{VRControlPrompts.Use} to place · {VRControlPrompts.Place} to place one"
                    : $"{VRControlPrompts.Use} to place";
            }
            return item.amount > 1
                ? $"{VRControlPrompts.Use} to take · {VRControlPrompts.Place} to split"
                : $"{VRControlPrompts.Use} to take";
        }
    }
}
