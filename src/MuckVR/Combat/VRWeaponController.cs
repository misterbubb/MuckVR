using UnityEngine;
using MuckVR.Diagnostics;

namespace MuckVR
{
    public static class VRWeaponController
    {
        private static Transform originalParent;
        private static Vector3 originalLocalPosition;
        private static Quaternion originalLocalRotation;
        private static Vector3 originalLocalScale;
        private static bool isAttached = false;
        private static readonly VRControllerGrip fallbackGrip = new VRControllerGrip();

        internal static bool TryGetPlantRotation(InventoryItem item, out Quaternion rotation)
        {
            rotation = Quaternion.identity;
            if (!VRWeaponGripGeometry.IsPlant(item?.mesh))
                return false;

            rotation = Quaternion.Euler(item.rotationOffset);
            return true;
        }

        /// <summary>Returns the mesh renderer source that is actually visible in the local VR view.</summary>
        public static MeshFilter GetVisibleWeaponMeshFilter(InventoryItem item)
        {
            if (VRBodyController.TakeoverActive)
                return VRBodyController.Instance != null ? VRBodyController.Instance.GetVisibleWeaponMeshFilter(item) : null;

            UseInventory inventory = UseInventory.Instance;
            return inventory != null && inventory.meshFilter != null &&
                inventory.meshFilter.gameObject.activeInHierarchy && inventory.meshRenderer != null &&
                inventory.meshRenderer.enabled ? inventory.meshFilter : null;
        }

        /// <summary>Weapon attach/hold state for 'dump weapons'.</summary>
        public static string DiagReport()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"VRWeaponController: attached={isAttached}");
            var ui = UseInventory.Instance;
            if (ui != null && ui.renderTransform != null)
            {
                sb.AppendLine($"  renderTransform: '{ui.renderTransform.name}' parent='{(ui.renderTransform.parent != null ? Diagnostics.VRDiag.Path(ui.renderTransform.parent) : "none")}'");
                sb.AppendLine($"  local pos={Diagnostics.VRDiag.V3(ui.renderTransform.localPosition)} rot={Diagnostics.VRDiag.Euler(ui.renderTransform.localRotation)} scale={Diagnostics.VRDiag.V3(ui.renderTransform.localScale)}");
                sb.AppendLine($"  visible renderers: {ui.renderTransform.GetComponentsInChildren<Renderer>(true).Length}");
            }
            else sb.AppendLine("  UseInventory.Instance or renderTransform NULL");
            sb.AppendLine($"  PointerOverUI (attack suppressed): {VRPointerInputModule.PointerOverUI}");
            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Decide how a held item is shown now that the VR body holds items for real.
        ///
        /// The body VRBodyController spawns is the game's own multiplayer model, and the game
        /// already draws held items in that model's hand: "Weapon (1)" is parented under
        /// Hand.R_end, and OnlinePlayer.UpdateWeapon(id) swaps its mesh. VRBodyController.SyncWeapon
        /// drives that whenever your hotbar selection changes - so what you hold now appears in
        /// your avatar's hand exactly the way other players already see it.
        ///
        /// That makes the old "parent the viewmodel to the right controller" system redundant.
        /// It only ever existed because there was no body to hold anything, and it was pure
        /// guesswork - hand-authored position/rotation per item type, 30% scale. Running both
        /// would draw every item twice. So while the body is driving, the viewmodel is hidden.
        ///
        /// It is not deleted, because it's the fallback: if full body is off, or bone resolution
        /// fails on a modded/updated rig, nothing would hold your item and you'd swing at thin
        /// air. Then the old controller attach still runs.
        /// </summary>
        public static void HandleWeaponVisual(UseInventory useInventory, InventoryItem item)
        {
            if (useInventory == null || useInventory.renderTransform == null) return;

            if (VRBodyController.TakeoverActive)
            {
                HideViewmodel(useInventory);
                return;
            }
            AttachWeaponToHand(useInventory, item);
        }

        /// <summary>Hide the flat-screen viewmodel; the VR body's own hand shows the item.</summary>
        private static void HideViewmodel(UseInventory useInventory)
        {
            int hidden = 0;
            foreach (var r in useInventory.renderTransform.GetComponentsInChildren<Renderer>(true))
                if (r.enabled) { r.enabled = false; hidden++; }

            if (hidden > 0)
                VRDiag.Info(DiagCat.Weapon,
                    $"Viewmodel hidden ({hidden} renderers) - the VR body holds the item in its own hand " +
                    "(UpdateWeapon on the avatar's Weapon(1) under Hand.R_end).");
        }

        /// <summary>
        /// Fallback only: parent the viewmodel to the right controller. Used when the VR body
        /// isn't driving (full body off, or bones unresolved) - otherwise nothing holds your item.
        /// </summary>
        private static void AttachWeaponToHand(UseInventory useInventory, InventoryItem item)
        {
            if (VRManager.Instance == null || VRManager.Instance.RightController == null)
                return;

            if (useInventory.renderTransform == null)
                return;

            // Store original transform if not already attached
            if (!isAttached)
            {
                originalParent = useInventory.renderTransform.parent;
                originalLocalPosition = useInventory.renderTransform.localPosition;
                originalLocalRotation = useInventory.renderTransform.localRotation;
                originalLocalScale = useInventory.renderTransform.localScale;
            }

            Transform handTransform = VRManager.Instance.RightController;

            VRDiag.Info(DiagCat.Weapon,
                $"Attach '{(item != null ? item.name : "item")}' type={(item != null ? item.type.ToString() : "?")} " +
                $"to right controller (prev parent='{(useInventory.renderTransform.parent != null ? useInventory.renderTransform.parent.name : "none")}')");

            // Parent to right controller
            useInventory.renderTransform.SetParent(handTransform, false);

            // Position and rotate based on item type
            if (item != null)
            {
                // Scale down weapons - they're designed for screen viewmodel
                Vector3 weaponScale = originalLocalScale * 0.3f; // 30% of original size

                if (item.type == InventoryItem.ItemType.Bow)
                {
                    // Bow positioning - held vertically in hand
                    useInventory.renderTransform.localPosition = new Vector3(0f, 0f, 0.1f);
                    useInventory.renderTransform.localRotation = Quaternion.Euler(0f, 90f, 0f);
                    useInventory.renderTransform.localScale = weaponScale;
                }
                else if (item.type == InventoryItem.ItemType.Pickaxe)
                {
                    // Pickaxe - handle gripped in hand, head points down and forward
                    useInventory.renderTransform.localPosition = new Vector3(0f, 0.03f, -0.08f);
                    useInventory.renderTransform.localRotation = Quaternion.Euler(-45f, 0f, 0f);
                    useInventory.renderTransform.localScale = weaponScale;
                }
                else if (item.type == InventoryItem.ItemType.Axe)
                {
                    // Axe - handle gripped in hand, blade points forward
                    useInventory.renderTransform.localPosition = new Vector3(0f, 0.03f, -0.08f);
                    useInventory.renderTransform.localRotation = Quaternion.Euler(-45f, 0f, 0f);
                    useInventory.renderTransform.localScale = weaponScale;
                }
                else if (item.type == InventoryItem.ItemType.Sword)
                {
                    // Sword - handle gripped in hand, blade points forward and up
                    useInventory.renderTransform.localPosition = new Vector3(0f, 0.05f, -0.05f);
                    useInventory.renderTransform.localRotation = Quaternion.Euler(-30f, 0f, -90f);
                    useInventory.renderTransform.localScale = weaponScale;
                }
                else
                {
                    // Default positioning for other items (rocks, food, etc)
                    useInventory.renderTransform.localPosition = new Vector3(0f, 0f, 0.03f);
                    useInventory.renderTransform.localScale = weaponScale * 0.4f; // Smaller for throwables
                    if (TryGetPlantRotation(item, out Quaternion rotation))
                    {
                        useInventory.renderTransform.localRotation = rotation;
                        VRManager rig = VRManager.Instance;
                        Vector3 gripPosition = fallbackGrip.TryGetWorldPose(rig.RightDeviceIndex, handTransform, out Pose grip)
                            ? grip.position : handTransform.position;
                        VRWeaponGripGeometry.ForMesh(item.mesh, Application.dataPath)?.CenterAt(useInventory.renderTransform, gripPosition);
                    }
                    else
                        useInventory.renderTransform.localRotation = Quaternion.identity;
                }

                VRDiag.Info(DiagCat.Weapon, $"[VR Weapon] Attached {item.name} to right hand - Type: {item.type}, Pos: {useInventory.renderTransform.localPosition}, Rot: {useInventory.renderTransform.localRotation.eulerAngles}");

                // The weapon viewmodel may sit on a layer the VR eye cameras don't render
                // (e.g. a dedicated viewmodel layer). Force it onto the Default layer (0),
                // which the eye cameras DO render, so it shows up in the headset. Also log
                // the renderers for diagnosis.
                LogAndFixWeaponRenderers(useInventory.renderTransform);
            }
            else
            {
                // No item, restore original parent
                if (originalParent != null)
                {
                    useInventory.renderTransform.SetParent(originalParent, false);
                    useInventory.renderTransform.localPosition = originalLocalPosition;
                    useInventory.renderTransform.localRotation = originalLocalRotation;
                    useInventory.renderTransform.localScale = originalLocalScale;
                    VRDiag.Info(DiagCat.Weapon, "[VR Weapon] Detached weapon from hand");
                }
            }

            isAttached = (item != null);
        }

        private static void LogAndFixWeaponRenderers(Transform weaponRoot)
        {
            var renderers = weaponRoot.GetComponentsInChildren<Renderer>(true);
            VRDiag.Info(DiagCat.Weapon, $"[VR Weapon] renderTransform '{weaponRoot.name}' layer={weaponRoot.gameObject.layer}, active={weaponRoot.gameObject.activeInHierarchy}, renderers={renderers.Length}");
            foreach (var r in renderers)
            {
                if (r == null) continue;
                VRDiag.Info(DiagCat.Weapon, $"[VR Weapon]   - {r.gameObject.name}: type={r.GetType().Name}, layer={r.gameObject.layer}, enabled={r.enabled}, activeInHierarchy={r.gameObject.activeInHierarchy}");
            }

            // Force the whole weapon onto the Default layer so the VR eye cameras render it.
            SetLayerRecursive(weaponRoot, 0);
        }

        private static void SetLayerRecursive(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            for (int i = 0; i < t.childCount; i++)
                SetLayerRecursive(t.GetChild(i), layer);
        }
    }
}
