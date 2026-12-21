using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MuckVR
{
    // This observer creates renderers only. Native projectile and damage handlers stay independent of pose traffic.
    internal sealed class VRRemoteEquipment : IDisposable
    {
        private readonly OnlinePlayer player;
        private readonly string dataPath;
        private readonly Visual weapon = new Visual("MuckVR Remote Equipped Item");
        private readonly Visual arrow = new Visual("MuckVR Remote Nocked Arrow");
        private Renderer stock;
        private bool stockWasHidden;
        private InventoryItem shapedItem;
        private VRBowShape shape;

        internal VRRemoteEquipment(OnlinePlayer player, string dataPath)
        {
            this.player = player;
            this.dataPath = dataPath;
        }

        internal void Apply(VRWorldEquipmentPose pose, VRWorldAvatarRig rig)
        {
            InventoryItem item = FindItem(pose.Weapon);
            if (player == null || item == null || player.currentWeaponId != item.id ||
                (item.type == InventoryItem.ItemType.Bow) != pose.IsBow)
            {
                Hide();
                return;
            }

            Mesh mesh = item.mesh;
            if (pose.IsBow)
            {
                if (item != shapedItem)
                {
                    shape?.Dispose();
                    shape = null;
                    shapedItem = item;
                    try { shape = VRBowShape.Create(mesh, dataPath); }
                    catch (System.IO.IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                if (shape == null)
                {
                    Hide();
                    return;
                }
                shape.SetNock(pose.Nock);
                mesh = shape.Mesh;
            }

            if (!weapon.Draw(mesh, item.material, pose.Weapon, rig.Wrist(pose.IsBow)))
            {
                Hide();
                return;
            }

            Renderer native = player.weapon != null ? player.weapon.GetComponent<Renderer>() : null;
            if (native != stock)
            {
                RestoreStock();
                stock = native;
                if (stock != null)
                    stockWasHidden = stock.forceRenderingOff;
            }
            if (stock != null)
                stock.forceRenderingOff = true;

            InventoryItem ammo = pose.IsBow ? FindItem(pose.Arrow) : null;
            if (!VRBowShot.IsStockArrow(ammo) || !arrow.Draw(ammo.mesh, ammo.material, pose.Arrow, rig.Wrist(false)))
                arrow.Hide();
        }

        private static InventoryItem FindItem(VRWorldItemPose pose) => pose.Active && ItemManager.Instance?.allItems != null &&
            ItemManager.Instance.allItems.TryGetValue(pose.Id, out InventoryItem item) ? item : null;

        private void Hide()
        {
            RestoreStock();
            weapon.Hide();
            arrow.Hide();
        }

        private void RestoreStock()
        {
            if (stock != null)
                stock.forceRenderingOff = stockWasHidden;
            stock = null;
        }

        public void Dispose()
        {
            Hide();
            weapon.Dispose();
            arrow.Dispose();
            shape?.Dispose();
        }

        private sealed class Visual : IDisposable
        {
            private readonly string name;
            private MeshFilter filter;
            private MeshRenderer renderer;

            internal Visual(string name) => this.name = name;

            internal bool Draw(Mesh mesh, Material material, VRWorldItemPose item, Transform wrist)
            {
                if (mesh == null || material == null || wrist == null)
                    return false;
                if (filter == null)
                {
                    var model = new GameObject(name);
                    filter = model.AddComponent<MeshFilter>();
                    renderer = model.AddComponent<MeshRenderer>();
                }
                if (filter.sharedMesh != mesh)
                    filter.sharedMesh = mesh;
                if (renderer.sharedMaterial != material)
                    renderer.sharedMaterial = material;
                Pose pose = item.AtWrist(wrist);
                filter.transform.SetPositionAndRotation(pose.position, pose.rotation);
                filter.transform.localScale = item.Scale;
                renderer.enabled = true;
                return true;
            }

            internal void Hide()
            {
                if (renderer != null)
                    renderer.enabled = false;
            }

            public void Dispose()
            {
                if (filter != null)
                    Object.Destroy(filter.gameObject);
            }
        }
    }
}
