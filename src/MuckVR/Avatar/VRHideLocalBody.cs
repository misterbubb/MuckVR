using System.Collections.Generic;
using UnityEngine;
using MuckVR.Diagnostics;

namespace MuckVR
{
    /// <summary>
    /// Safety net for local player meshes.
    ///
    /// NOTE (verified by decompiling GameManager.SpawnPlayer): Muck's localPlayerPrefab has
    /// no character mesh - the visible body is a different prefab used only for remote
    /// players. So this class normally finds nothing to hide, and that's correct. It stays
    /// as a guard for modded/updated prefabs. Full body is provided by VRBodyController,
    /// which spawns the remote-player model as a local avatar.
    ///
    /// Hides the local player's body mesh in VR. With the camera at the head position,
    /// you'd otherwise see the inside of your own head/torso meshes flickering around the
    /// view. Walks the PlayerMovement transform tree and disables any SkinnedMeshRenderer
    /// and MeshRenderer it finds. Re-runs periodically to catch armor pieces and similar
    /// late-spawned visual children.
    /// </summary>
    public class VRHideLocalBody : MonoBehaviour
    {
        public static VRHideLocalBody Instance { get; private set; }
        private void Awake() { Instance = this; }

        /// <summary>Called when full-body takeover deactivates so hiding resumes cleanly.</summary>
        public void ResetCache() { alreadyDisabled.Clear(); lastCheck = -999f; }

        private float lastCheck = -999f;
        private const float CHECK_INTERVAL = 2f;
        private readonly HashSet<Renderer> alreadyDisabled = new HashSet<Renderer>();

        private void Update()
        {
            if (VRBodyController.TakeoverActive) return;
            if (PlayerMovement.Instance == null) return;
            if (Time.time - lastCheck < CHECK_INTERVAL) return;
            lastCheck = Time.time;

            Transform playerRoot = PlayerMovement.Instance.transform;
            DisableUnder<SkinnedMeshRenderer>(playerRoot);
        }

        private void DisableUnder<T>(Transform root) where T : Renderer
        {
            T[] renderers = root.GetComponentsInChildren<T>(true);
            foreach (T r in renderers)
            {
                if (r == null) continue;
                if (alreadyDisabled.Contains(r)) continue;

                // Don't kill the weapon viewmodel - VRWeaponController attaches that to the
                // right controller and it must stay visible.
                if (IsWeaponViewmodel(r)) continue;

                r.enabled = false;
                alreadyDisabled.Add(r);
                VRDiag.Info(DiagCat.Body, $"[VR Body] Hidden local renderer: {r.gameObject.name} ({typeof(T).Name})");
            }
        }

        private static bool IsWeaponViewmodel(Renderer r)
        {
            // The weapon viewmodel lives under UseInventory.renderTransform. Walk up the
            // hierarchy looking for UseInventory; if we find one, this renderer is the
            // current weapon and should stay visible.
            Transform t = r.transform;
            while (t != null)
            {
                if (t.GetComponent<UseInventory>() != null) return true;
                t = t.parent;
            }
            return false;
        }
    }
}
