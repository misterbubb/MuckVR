using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Valve.VR;

namespace MuckVR.Patches
{
    [HarmonyPatch(typeof(MoveCamera), "SpectateCamera")]
    internal static class VRSpectatePatch
    {
        // These are the native spectator range and wall clearance.
        private const float ViewDistance = 10f;
        private const float WallClearance = .8f;
        private static MoveCamera owner;
        private static PlayerManager watched;
        private static Vector3 station;
        private static bool placed, stickReady;
        private static bool menuReady;

        private static bool Prefix(MoveCamera __instance)
        {
            VRManager rig = VRManager.Instance;
            if (MuckVRPlugin.VREnabled?.Value != true || rig == null || rig.HMD == null)
            {
                Reset();
                return true;
            }
            if (VRLoadFreeze.Active || !rig.HeadTracked || GameManager.players == null)
                return false;

            if (owner != __instance)
            {
                Reset();
                owner = __instance;
                // The VR observer rig owns rotation and room-scale motion.
                __instance.transform.SetParent(null, true);
            }

            bool menuOpen = VRInGameUIManager.HasOpenPanel() || VRKeyboard.BlocksInput;
            VRInputManager input = VRInputManager.Instance;
            float x = input != null && rig.RightControllerTracked && !menuOpen ? input.RightTouchpad.x : 0f;
            int direction = ReadDirection(x, input != null && rig.RightControllerTracked && !menuOpen);
            bool hasTarget = Eligible(watched) && GameManager.players.TryGetValue(watched.id, out PlayerManager current) && current == watched;
            if (!hasTarget || direction != 0)
            {
                PlayerManager chosen = Select(GameManager.players, hasTarget ? watched : null, direction);
                if (watched != chosen)
                    placed = false;
                watched = chosen;
            }
            if (watched == null)
                return false;

            Vector3 focus = watched.transform.position;
            // Follow long moves with a new fixed viewpoint instead of carrying
            // the headset along every step or turn of the spectated player.
            if (!placed || (focus - station).sqrMagnitude > ViewDistance * ViewDistance)
            {
                station = focus;
                Vector3 backward = -VRCameraController.HeadPlanarForward(rig.HMD.rotation).normalized;
                float distance = ViewDistance;
                if (Physics.Raycast(focus, backward, out RaycastHit hit, distance, __instance.whatIsGround, QueryTriggerInteraction.Ignore))
                    distance = Mathf.Max(0f, hit.distance - WallClearance);
                __instance.transform.position = focus + backward * distance;
                rig.ResetDesktopFraming();
                placed = true;
            }
            return false;
        }

        private static int ReadDirection(float x, bool tracked)
        {
            if (!tracked)
                stickReady = false;
            else if (Mathf.Abs(x) < .25f)
                stickReady = true;
            if (!stickReady || Mathf.Abs(x) < .7f)
                return 0;
            stickReady = false;
            return x > 0f ? 1 : -1;
        }

        internal static PlayerManager Select(Dictionary<int, PlayerManager> players, PlayerManager current, int direction)
        {
            PlayerManager first = null, next = null;
            foreach (PlayerManager player in players.Values)
            {
                if (!Eligible(player))
                    continue;
                if (first == null || ComesBefore(player, first, direction))
                    first = player;
                if (current != null && ComesBefore(current, player, direction) &&
                    (next == null || ComesBefore(player, next, direction)))
                    next = player;
            }
            return next != null ? next : first;
        }

        private static bool Eligible(PlayerManager player) =>
            player != null && !player.dead && !player.disconnected && player.gameObject.activeInHierarchy;

        private static bool ComesBefore(PlayerManager first, PlayerManager second, int direction) =>
            direction < 0 ? first.id > second.id : first.id < second.id;

        internal static void UpdatePanels()
        {
            OtherInput menu = OtherInput.Instance;
            VRInputManager input = VRInputManager.Instance;
            if (GameManager.state != GameManager.GameState.Playing || menu == null || input == null ||
                VRLoadFreeze.Active || VRManager.Instance?.LeftControllerTracked != true)
            {
                menuReady = false;
                return;
            }

            bool held = input.GetButtonDown(EVRButtonId.k_EButton_ApplicationMenu, true);
            if (!held)
            {
                menuReady = true;
                return;
            }
            if (!menuReady)
                return;
            menuReady = false;
            if (VRKeyboard.Cancel() || VRWorldMap.CloseMap() || VRSettingsIntegration.TryReturnFromPauseSettings(menu))
                return;
            if (menu.pauseUi != null && menu.pauseUi.activeInHierarchy)
                menu.Unpause();
            else if (!VRInGameUIManager.HasOpenPanel())
                menu.Pause();
        }

        internal static void Reset()
        {
            owner = null;
            watched = null;
            station = Vector3.zero;
            placed = stickReady = false;
        }

        internal static void LeaveObserverMode() => menuReady = false;

        internal static string ObserverPrompt() => owner != null && owner.state == MoveCamera.CameraState.Spectate && Eligible(watched)
            ? $"Spectating {watched.username}\n{VRControlPrompts.RightAxis} Left/Right to switch · Y to pause" : null;
    }
}
