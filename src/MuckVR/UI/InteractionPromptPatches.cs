using HarmonyLib;
using System.Text.RegularExpressions;

namespace MuckVR.Patches
{
    /// <summary>
    /// Replaces keyboard interaction prompts with VR controller button prompts dynamically.
    /// Uses VRControlPrompts to map actions to the correct VR buttons.
    /// </summary>
    [HarmonyPatch]
    public class InteractionPromptPatches
    {
        /// <summary>
        /// Patch PickupInteract.GetName() to show VR controls instead of "Press E to pickup"
        /// </summary>
        [HarmonyPatch(typeof(PickupInteract), nameof(PickupInteract.GetName))]
        [HarmonyPostfix]
        public static void PickupInteract_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            // Replace "Press \"E\" to pickup" with VR button prompt
            __result = __result.Replace("Press \"E\" to pickup", $"Press {VRControlPrompts.Interact} to pickup");
        }

        /// <summary>
        /// Patch CraftingInteract.GetName() to show VR controls
        /// Format: "Anvil\n<size=50%>(Press \"E\" to use)"
        /// </summary>
        [HarmonyPatch(typeof(CraftingInteract), nameof(CraftingInteract.GetName))]
        [HarmonyPostfix]
        public static void CraftingInteract_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            // Replace keyboard prompt with VR button
            __result = Regex.Replace(
                __result,
                @"Press ""[^""]*"" to use",
                $"Press {VRControlPrompts.Interact} to use"
            );
        }

        /// <summary>
        /// Patch ChestInteract.GetName() to show VR controls
        /// </summary>
        [HarmonyPatch(typeof(ChestInteract), nameof(ChestInteract.GetName))]
        [HarmonyPostfix]
        public static void ChestInteract_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            __result = Regex.Replace(
                __result,
                @"Press ""[^""]*"" to",
                $"Press {VRControlPrompts.Interact} to"
            );
        }

        /// <summary>
        /// Patch DoorInteractable.GetName() to show VR controls
        /// </summary>
        [HarmonyPatch(typeof(DoorInteractable), nameof(DoorInteractable.GetName))]
        [HarmonyPostfix]
        public static void DoorInteractable_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            __result = Regex.Replace(
                __result,
                @"Press ""[^""]*"" to",
                $"Press {VRControlPrompts.Interact} to"
            );
        }

        /// <summary>
        /// Patch LootContainerInteract.GetName() to show VR controls
        /// Format: "Buy for X coins\n<size=50%>(Press \"E\" to open)"
        /// </summary>
        [HarmonyPatch(typeof(LootContainerInteract), nameof(LootContainerInteract.GetName))]
        [HarmonyPostfix]
        public static void LootContainerInteract_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            __result = Regex.Replace(
                __result,
                @"Press ""[^""]*"" to",
                $"Press {VRControlPrompts.Interact} to"
            );
        }

        /// <summary>
        /// Patch TraderInteract.GetName() to show VR controls
        /// Format: "Press E to trade with Trader"
        /// </summary>
        [HarmonyPatch(typeof(TraderInteract), nameof(TraderInteract.GetName))]
        [HarmonyPostfix]
        public static void TraderInteract_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            // This uses InputManager.interact which could be dynamic, so replace any button reference
            __result = Regex.Replace(
                __result,
                @"Press [^\s]+ to",
                $"Press {VRControlPrompts.Interact} to"
            );
        }

        /// <summary>
        /// Patch RepairInteract.GetName() to show VR controls
        /// Format: "Repair X (Y coins)\n<size=50%>(Press \"E\" to repair)"
        /// </summary>
        [HarmonyPatch(typeof(RepairInteract), nameof(RepairInteract.GetName))]
        [HarmonyPostfix]
        public static void RepairInteract_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            __result = Regex.Replace(
                __result,
                @"Press ""[^""]*"" to",
                $"Press {VRControlPrompts.Interact} to"
            );
        }

        /// <summary>
        /// Patch BillyInteract.GetName() to show VR controls (the KARLSON easter egg)
        /// Format: "Press E to wishlist KARLSON now gamer!"
        /// </summary>
        [HarmonyPatch(typeof(BillyInteract), nameof(BillyInteract.GetName))]
        [HarmonyPostfix]
        public static void BillyInteract_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            __result = Regex.Replace(
                __result,
                @"Press [^\s]+ to",
                $"Press {VRControlPrompts.Interact} to"
            );
        }

        /// <summary>
        /// Patch GraveInteract.GetName() to show VR controls
        /// Format: "Grave (Press \"E\" to loot)" or "X's Grave\n<size=50%>(Y respawn)"
        /// </summary>
        [HarmonyPatch(typeof(GraveInteract), nameof(GraveInteract.GetName))]
        [HarmonyPostfix]
        public static void GraveInteract_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            __result = Regex.Replace(
                __result,
                @"Press ""[^""]*"" to",
                $"Press {VRControlPrompts.Interact} to"
            );
        }

        /// <summary>
        /// Patch FinishGameInteract.GetName() to show VR controls
        /// Format: "Escape ship (X/Y players ready)\n<size=50%>(Press \"E\" to ready)"
        /// </summary>
        [HarmonyPatch(typeof(FinishGameInteract), nameof(FinishGameInteract.GetName))]
        [HarmonyPostfix]
        public static void FinishGameInteract_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            __result = Regex.Replace(
                __result,
                @"Press ""[^""]*"" to",
                $"Press {VRControlPrompts.Interact} to"
            );
        }

        /// <summary>
        /// Patch ShrineInteractable.GetName() - may need prompt in future
        /// Currently just "Start battle" but patching for consistency
        /// </summary>
        [HarmonyPatch(typeof(ShrineInteractable), nameof(ShrineInteractable.GetName))]
        [HarmonyPostfix]
        public static void ShrineInteractable_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            // Add VR prompt if not present
            if (!__result.Contains("Press") && !__result.Contains("("))
            {
                __result += $"\n<size=50%>(Press {VRControlPrompts.Interact} to start)";
            }
        }

        /// <summary>
        /// Patch ShrineRespawn.GetName() for consistency
        /// Currently just "Revive the homies"
        /// </summary>
        [HarmonyPatch(typeof(ShrineRespawn), nameof(ShrineRespawn.GetName))]
        [HarmonyPostfix]
        public static void ShrineRespawn_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            // Add VR prompt if not present
            if (!__result.Contains("Press") && !__result.Contains("("))
            {
                __result += $"\n<size=50%>(Press {VRControlPrompts.Interact} to revive)";
            }
        }

        /// <summary>
        /// Patch ShrineBoss.GetName() for consistency
        /// Format: "Challenge [BossName]"
        /// </summary>
        [HarmonyPatch(typeof(ShrineBoss), nameof(ShrineBoss.GetName))]
        [HarmonyPostfix]
        public static void ShrineBoss_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            // Add VR prompt if not present
            if (!__result.Contains("Press") && !__result.Contains("("))
            {
                __result += $"\n<size=50%>(Press {VRControlPrompts.Interact} to start)";
            }
        }

        /// <summary>
        /// Patch ShrineGuardian.GetName() for consistency
        /// Format: "Challenge [GuardianName]"
        /// </summary>
        [HarmonyPatch(typeof(ShrineGuardian), nameof(ShrineGuardian.GetName))]
        [HarmonyPostfix]
        public static void ShrineGuardian_GetName(ref string __result)
        {
            if (!MuckVRPlugin.VREnabled.Value) return;

            // Add VR prompt if not present
            if (!__result.Contains("Press") && !__result.Contains("("))
            {
                __result += $"\n<size=50%>(Press {VRControlPrompts.Interact} to start)";
            }
        }
    }
}
