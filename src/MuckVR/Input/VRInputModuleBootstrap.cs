using UnityEngine;
using UnityEngine.EventSystems;
using MuckVR.Diagnostics;

namespace MuckVR
{
    /// <summary>
    /// Attaches VRPointerInputModule to the scene's EventSystem.
    ///
    /// Why this exists: an input module MUST live on the same GameObject as the EventSystem
    /// to be picked up, but Muck's EventSystems are scene objects — they're destroyed and
    /// recreated on scene changes, so we can't just AddComponent once at startup from the
    /// DontDestroyOnLoad rig. This component (which DOES live on the persistent rig) polls
    /// twice a second and re-attaches the module to whichever EventSystem currently exists.
    /// </summary>
    public class VRInputModuleBootstrap : MonoBehaviour
    {
        private const float CHECK_INTERVAL = 0.5f;
        private float lastCheck = -999f;

        private void Update()
        {
            if (Time.unscaledTime - lastCheck < CHECK_INTERVAL) return;
            lastCheck = Time.unscaledTime;

            EventSystem es = EventSystem.current;
            if (es == null) es = FindObjectOfType<EventSystem>();
            if (es == null) return;

            if (es.GetComponent<VRPointerInputModule>() == null)
            {
                es.gameObject.AddComponent<VRPointerInputModule>();
                VRDiag.Info(DiagCat.UIEvent,
                    $"[VR Pointer] Attached input module to EventSystem '{es.gameObject.name}'.");
            }
        }
    }
}
