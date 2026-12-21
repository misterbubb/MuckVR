using HarmonyLib;
using System.Collections.Generic;
using System.Reflection.Emit;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(PlayerInput))]
    public class PlayerInputMovementPatches
    {
        [HarmonyPatch("MyInput")]
        [HarmonyPrefix]
        public static bool MyInput_Prefix(PlayerInput __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value || VRInputManager.Instance == null)
            {
                VRMovementController.ResetControls();
                return true;
            }

            VRMovementController.HandleVRInput(__instance);
            return false;
        }

        [HarmonyPatch("StopInput")]
        [HarmonyPrefix]
        private static void StopInputPrefix() => VRMovementController.ResetControls();

        [HarmonyPatch("Look")]
        [HarmonyPrefix]
        private static bool LookPrefix(PlayerInput __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value || VRManager.Instance?.HMD == null)
                return true;

            VRCameraController.ApplyHeadDirection(__instance);
            return false;
        }

        [HarmonyPatch("FixedUpdate")]
        [HarmonyPrefix]
        private static void FixedUpdatePrefix(PlayerInput __instance)
        {
            if (!MuckVRPlugin.VREnabled.Value || VRManager.Instance?.HMD == null)
                return;

            PlayerMovement player = PlayerMovement.Instance;
            if (!VRMovementController.CanLocomote(__instance, player))
            {
                VRMovementController.StopInput(__instance);
                return;
            }

            VRCameraController.ApplyHeadDirection(__instance);
            VRCameraController.MoveRoomScale(player);
        }
    }

    [HarmonyPatch(typeof(PlayerMovement), nameof(PlayerMovement.Movement))]
    internal static class VRHeldJumpPatch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var jump = AccessTools.Method(typeof(PlayerMovement), nameof(PlayerMovement.Jump));
            var heldJump = AccessTools.Method(typeof(VRHeldJumpPatch), nameof(JumpFromHeldInput));
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(jump))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = heldJump;
                }
                yield return instruction;
            }
        }

        private static void JumpFromHeldInput(PlayerMovement player)
        {
            // VR already jumps on the button edge. The held signal still
            // drives swimming and the native movement and landing logic.
            if (player != PlayerMovement.Instance || MuckVRPlugin.VREnabled?.Value != true ||
                VRManager.Instance == null || VRInputManager.Instance == null)
                player.Jump();
        }
    }

    [HarmonyPatch(typeof(OnlinePlayer), nameof(OnlinePlayer.SpawnSmoke))]
    internal static class VRLocalAvatarSmokePatch
    {
        private static bool Prefix(OnlinePlayer __instance) => !VRBodyController.OwnsOnlineAvatar(__instance);
    }

    [HarmonyPatch(typeof(PlayerStatus), nameof(PlayerStatus.Respawn))]
    internal static class VRRespawnControlsPatch
    {
        private static void Prefix() => VRMovementController.ResetControls();
    }
}
