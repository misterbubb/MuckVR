using System;
using UnityEngine;

namespace MuckVR
{
    internal sealed class VRAvatarArmor : IDisposable
    {
        private readonly Slot[] slots;

        private struct Slot
        {
            internal SkinnedMeshRenderer Renderer;
            internal bool StockOffscreenUpdate;
            internal Bounds StockBounds;
            internal int DisplayedItem;
        }

        internal VRAvatarArmor(SkinnedMeshRenderer[] armor)
        {
            slots = new Slot[armor?.Length ?? 0];
            for (int i = 0; i < slots.Length; i++)
            {
                SkinnedMeshRenderer renderer = armor[i];
                if (renderer == null)
                    continue;
                slots[i] = new Slot
                {
                    Renderer = renderer,
                    StockOffscreenUpdate = renderer.updateWhenOffscreen,
                    StockBounds = renderer.localBounds,
                    DisplayedItem = int.MinValue
                };
                renderer.updateWhenOffscreen = true;
            }
        }

        internal void SyncLocal(PlayerManager avatar, InventoryItem[] equipped, VRLocalHeadShadow headShadow)
        {
            if (avatar == null || avatar.onlinePlayer == null || equipped == null)
                return;
            int count = Math.Min(slots.Length, equipped.Length);
            for (int i = 0; i < count; i++)
            {
                ref Slot slot = ref slots[i];
                InventoryItem item = equipped[i];
                int id = item != null ? item.id : -1;
                if (slot.Renderer == null || slot.DisplayedItem == id)
                    continue;

                // The visual clone uses the same slot renderers as a network player.
                // SetArmor updates only their appearance and sends no packets.
                avatar.SetArmor(i, id);
                slot.DisplayedItem = id;
                headShadow?.SyncArmorMaterial(slot.Renderer);
            }
        }

        public void Dispose()
        {
            foreach (Slot slot in slots)
                if (slot.Renderer != null)
                {
                    slot.Renderer.updateWhenOffscreen = slot.StockOffscreenUpdate;
                    slot.Renderer.localBounds = slot.StockBounds;
                }
        }
    }
}
