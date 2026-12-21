using UnityEngine;

namespace MuckVR
{
    /// <summary>
    /// Gate for in-game UI surgery (wrist HUD reparenting, HUD canvas conversion, TMP/mask
    /// fixes). Crash forensics showed the game dying within a frame of the wrist HUD
    /// reparenting live UI elements during the spawn storm, before PlayerMovement even
    /// initialized. Moving RectTransforms between canvases while Unity's canvas system is
    /// rebuilding under load is a known native-crash recipe - so all UI takeover now waits
    /// until the player exists AND the world has had a few seconds to settle.
    /// </summary>
    public static class InGameSettle
    {
        private static float playerSince = -1f;

        internal static void Reset() => playerSince = -1f;

        public static bool Ready()
        {
            if (PlayerMovement.Instance == null) { playerSince = -1f; return false; }
            if (playerSince < 0f)
            {
                playerSince = Time.unscaledTime;
                Diagnostics.VRDiag.Info(Diagnostics.DiagCat.UI,
                    $"[VR UI] Player detected - in-game UI takeover in {Seconds():0.#}s (VR.InGameUISettleSeconds).");
            }
            return Time.unscaledTime - playerSince >= Seconds();
        }

        private static float Seconds() => 3f;
    }
}
