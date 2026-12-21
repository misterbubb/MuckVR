using UnityEngine;
using MuckVR.Diagnostics;

namespace MuckVR
{
    /// <summary>
    /// Overrides Muck's `CursorSprite` (the ghost item that follows your mouse when you've
    /// picked something up from inventory) and `ItemInfo` (the hover tooltip) so they track
    /// the VR laser hit point instead of `Input.mousePosition`. Runs in LateUpdate so it wins
    /// against Muck's own positioning code which runs in Update.
    /// </summary>
    public class VRCursorFollower : MonoBehaviour
    {
        public static VRCursorFollower Instance { get; private set; }

        private GameObject cursorSpriteObj;
        private GameObject itemInfoObj;
        private float lastFindAttempt = -999f;
        private const float FIND_INTERVAL = 1f;

        private void Awake() { Instance = this; }

        private void LateUpdate()
        {
            if (PlayerMovement.Instance == null) return;
            if (VRPointerInputModule.Instance == null) return;

            // Lazily resolve the targets - they're created at game start but we may run before they exist.
            if ((cursorSpriteObj == null || itemInfoObj == null)
                && Time.time - lastFindAttempt >= FIND_INTERVAL)
            {
                lastFindAttempt = Time.time;
                FindTargets();
            }

            if (!VRPointerInputModule.Instance.HasHit) return;

            GameObject hovered = VRPointerInputModule.Instance.HoveredObject;
            if (hovered == null) return;

            // Only follow when laser is on a UI element. Otherwise these would jump to whatever
            // tree/rock the laser is pointing at, which would look very wrong.
            Canvas hoveredCanvas = hovered.GetComponentInParent<Canvas>();
            if (hoveredCanvas == null) return;

            Vector3 hitPoint = VRPointerInputModule.Instance.HitPoint;
            Transform hmd = VRManager.Instance != null ? VRManager.Instance.HMD : null;

            // Push the cursor a hair toward the camera so it doesn't z-fight with the UI element
            // it's "on top of".
            Vector3 toCamera = hmd != null ? (hmd.position - hitPoint).normalized : Vector3.zero;
            Vector3 cursorPos = hitPoint + toCamera * 0.01f;

            if (cursorSpriteObj != null && cursorSpriteObj.activeSelf)
            {
                cursorSpriteObj.transform.position = cursorPos;
                cursorSpriteObj.transform.rotation = hoveredCanvas.transform.rotation;
            }

            if (itemInfoObj != null && itemInfoObj.activeSelf)
            {
                // Offset the tooltip slightly along the canvas's right + up axes so it appears
                // beside the cursor rather than directly under it.
                Vector3 offset = hoveredCanvas.transform.right * 0.18f
                               + hoveredCanvas.transform.up * 0.06f;
                itemInfoObj.transform.position = cursorPos + offset;
                itemInfoObj.transform.rotation = hoveredCanvas.transform.rotation;
            }
        }

        private void FindTargets()
        {
            if (cursorSpriteObj == null)
            {
                // CursorSprite is just a named child of "UI (1)" with no unique component
                Canvas[] canvases = FindObjectsOfType<Canvas>();
                foreach (var canvas in canvases)
                {
                    if (canvas == null || canvas.name != "UI (1)") continue;
                    Transform t = canvas.transform.Find("CursorSprite");
                    if (t != null)
                    {
                        cursorSpriteObj = t.gameObject;
                        VRDiag.Info(DiagCat.UI, "[VR Cursor] Found CursorSprite, will follow laser.");
                    }
                    break;
                }
            }

            if (itemInfoObj == null)
            {
                ItemInfo info = FindObjectOfType<ItemInfo>();
                if (info != null)
                {
                    itemInfoObj = info.gameObject;
                    VRDiag.Info(DiagCat.UI, "[VR Cursor] Found ItemInfo, will follow laser.");
                }
            }
        }
    }
}
