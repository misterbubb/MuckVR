using UnityEngine;

namespace MuckVR
{
    /// <summary>
    /// Load freeze: total suspension of VR activity during scene loads.
    ///
    /// The bisect experiment behind it: vanilla Muck loads fine; modded Muck crashes
    /// natively during the spawn storm even with rendering paused and UI surgery gated.
    /// The remaining mod activity at crash time was WaitGetPoses (blocking compositor
    /// sync), the desktop mirror blit, controller polling, and camera adoption. This
    /// gate suspends ALL of it from scene load until the player exists plus the settle
    /// delay - so a crash while frozen proves the trigger is passive (open OpenVR
    /// session / eye-texture memory), and a survival lets us resume systems one at a
    /// time to find the culprit.
    ///
    /// In the headset, expect the SteamVR grey grid ("not responding") for the few
    /// seconds of loading - that's the freeze working, not a hang.
    ///
    /// Consumers check VRLoadFreeze.Active at the top of their per-frame work.
    /// </summary>
    public static class VRLoadFreeze
    {
        private static float frozenAt = -1f;
        private const float MAX_FREEZE_SECONDS = 20f;   // deadlock-proof cap
        private const float MENU_FREEZE_SECONDS = 2f;   // menu has no player; release fast

        public static void OnSceneLoaded(string sceneName)
        {
            if (!MuckVRPlugin.LoadFreezeEnabled) return;
            frozenAt = Time.unscaledTime;
            Diagnostics.VRDiag.Info(Diagnostics.DiagCat.Rig,
                $"[VR] LOAD FREEZE engaged for scene '{sceneName}' - all VR activity suspended (compositor sync, mirror, input, pointer, watchers). Headset will show the SteamVR grid until release.");
            Diagnostics.VRDiag.FlushNow();
        }

        public static bool Active
        {
            get
            {
                if (frozenAt < 0f) return false;

                float elapsed = Time.unscaledTime - frozenAt;
                bool isMenu = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Menu";

                // Release freeze as soon as player exists (or menu timeout/max timeout)
                // UI surgery still waits for InGameSettle.Ready() separately
                bool playerExists = PlayerMovement.Instance != null;
                bool release =
                    playerExists ||
                    (isMenu && elapsed > MENU_FREEZE_SECONDS) ||
                    elapsed > MAX_FREEZE_SECONDS;

                if (release)
                {
                    frozenAt = -1f;
                    Diagnostics.VRDiag.Info(Diagnostics.DiagCat.Rig,
                        $"[VR] LOAD FREEZE released after {elapsed:0.#}s - resuming all VR activity.");
                    Diagnostics.VRDiag.FlushNow();
                    return false;
                }
                return true;
            }
        }
    }
}
