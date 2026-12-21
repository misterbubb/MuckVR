using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using MuckVR.Diagnostics;

namespace MuckVR
{
    /// <summary>
    /// Routes the controller laser through Unity's UI raycasters. A disabled
    /// event camera looks down the laser for hover and press. During a drag the
    /// camera stays fixed, and the module projects the live laser onto the
    /// pressed canvas to give Unity controls stable pointer deltas.
    /// </summary>
    public class VRPointerInputModule : BaseInputModule
    {
        public static VRPointerInputModule Instance { get; private set; }

        /// <summary>Fired after a UI click is dispatched.</summary>
        public static event System.Action<GameObject> OnUIClick;

        /// <summary>True while the laser is over any interactive UI. WeaponPatches must
        /// check this before mapping the right trigger to attack.</summary>
        public static bool PointerOverUI => Instance != null && Instance.hoverTarget != null;

        public const float MAX_DISTANCE = 15f;

        // --- Public state for VRLaserPointer / VRCursorFollower ---
        public bool HasHit { get; private set; }
        public Vector3 HitPoint { get; private set; }
        public Vector3 HitNormal { get; private set; }
        public GameObject HoveredObject => hoverTarget;
        public Transform RayOrigin => rayOrigin;

        private Camera eventCamera;
        public Camera EventCamera => eventCamera;

        private Transform rayOrigin;          // child of right controller, pitched by config
        private PointerEventData pointerData;
        private GameObject hoverTarget;

        // Press state
        private bool lastTrigger;
        private Plane pressPlane;             // canvas plane captured at press time
        private Canvas pressCanvas;
        private bool cameraFrozen;

        // Click forgiveness: tiny hand tremor between press and release must not eat the click.
        private GameObject lastValidHover;
        private float lastValidHoverTime;
        private const float CLICK_FORGIVENESS_SECONDS = 0.15f;

        // Scroll
        private const float SCROLL_DEADZONE = 0.35f;
        private const float SCROLL_SPEED = 40f;

        internal bool IsPressingOn(Canvas canvas) => cameraFrozen && lastTrigger && canvas != null &&
            pressCanvas != null && pressCanvas.transform.IsChildOf(canvas.transform);

        protected override void Awake()
        {
            base.Awake();
            Instance = this;
        }

        protected override void OnDestroy()
        {
            // If a scene change kills us mid-press, re-dock the frozen camera so the next
            // module instance can adopt it under the rig.
            if (cameraFrozen && eventCamera != null && rayOrigin != null)
            {
                eventCamera.transform.SetParent(rayOrigin, false);
                eventCamera.transform.localPosition = Vector3.zero;
                eventCamera.transform.localRotation = Quaternion.identity;
                cameraFrozen = false;
            }
            base.OnDestroy();
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            // We are the only input module. The stock one polls the (invisible) mouse and
            // fights us for hover/press/selection state — a major source of "inconsistent
            // button presses" in the old system.
            foreach (var m in GetComponents<StandaloneInputModule>())
                m.enabled = false;
        }

        private bool EnsureSetup()
        {
            if (rayOrigin != null && eventCamera != null) return true;
            if (VRManager.Instance?.RightController == null) return false;

            // Scene changes destroy the EventSystem (and this module with it), but the ray
            // origin and event camera live under the persistent VR rig AND existing canvases
            // hold references to that camera. A fresh module instance must ADOPT them, not
            // recreate them, or every previously-prepared canvas would point at a dead camera.
            Transform existing = VRManager.Instance.RightController.Find("VRPointerRayOrigin");
            if (existing != null)
            {
                rayOrigin = existing;
                Transform camT = existing.Find("VRPointerEventCamera");
                if (camT != null) eventCamera = camT.GetComponent<Camera>();
            }

            if (rayOrigin == null)
            {
                var originGo = new GameObject("VRPointerRayOrigin");
                originGo.transform.SetParent(VRManager.Instance.RightController, false);
                rayOrigin = originGo.transform;
            }
            ApplyLaserPitch();

            if (eventCamera != null)
            {
                pointerData = new PointerEventData(eventSystem);
                VRUISetup.ReassignEventCamera(eventCamera);
                VRDiag.Info(DiagCat.UIEvent, "[VR Pointer] Input module re-attached (adopted existing rig).");
                return true;
            }

            var camGo = new GameObject("VRPointerEventCamera");
            camGo.transform.SetParent(rayOrigin, false);
            eventCamera = camGo.AddComponent<Camera>();
            eventCamera.enabled = false;            // never renders; only used for raycast math
            eventCamera.cullingMask = 0;
            eventCamera.clearFlags = CameraClearFlags.Nothing;
            eventCamera.nearClipPlane = 0.01f;
            eventCamera.farClipPlane = MAX_DISTANCE;
            eventCamera.fieldOfView = 60f;
            eventCamera.stereoTargetEye = StereoTargetEyeMask.None;

            pointerData = new PointerEventData(eventSystem);

            // Wire any canvases already registered (converted before this module existed).
            VRUISetup.ReassignEventCamera(eventCamera);

            VRDiag.Info(DiagCat.UIEvent, "[VR Pointer] Input module initialized.");
            return true;
        }

        private void ApplyLaserPitch()
        {
            float pitch = MuckVRPlugin.LaserPitchDegrees;
            rayOrigin.localRotation = Quaternion.Euler(pitch, 0f, 0f);
            rayOrigin.localPosition = Vector3.zero;
        }

        public override void Process()
        {
            if (VRLoadFreeze.Active) return;
            if (!EnsureSetup()) return;
            ApplyLaserPitch(); // live-tunable via config

            bool primaryTrigger = VRInputManager.Instance != null && VRInputManager.Instance.RightTriggerPressed;
            bool secondaryTrigger = VRInventoryManager.IsInventoryOpen &&
                VRInputManager.Instance != null && VRInputManager.Instance.LeftTriggerPressed;
            bool trigger = primaryTrigger || secondaryTrigger;
            if (VRKeyboard.BlocksInput)
            {
                lastTrigger = trigger;
                return;
            }
            bool pressedThisFrame = trigger && !lastTrigger;
            bool releasedThisFrame = !trigger && lastTrigger;
            if (pressedThisFrame)
            {
                pointerData.button = primaryTrigger
                    ? PointerEventData.InputButton.Left
                    : PointerEventData.InputButton.Right;
            }
            lastTrigger = trigger;

            UpdatePointerPosition(trigger);
            DoRaycast();
            UpdateHover(trigger);

            if (pressedThisFrame && hoverTarget != null) ProcessPress();
            if (trigger) ProcessDrag();
            if (releasedThisFrame) ProcessRelease();
            if (!trigger) ProcessScroll();
        }

        /// <summary>Get the current controller ray's intersection with a world-space canvas.</summary>
        public bool TryGetWorldPointOnCanvas(Canvas canvas, out Vector3 point)
        {
            point = Vector3.zero;
            if (canvas == null || canvas.renderMode != RenderMode.WorldSpace || rayOrigin == null)
                return false;

            Plane plane = new Plane(-canvas.transform.forward, canvas.transform.position);
            Ray ray = new Ray(rayOrigin.position, rayOrigin.forward);
            if (!plane.Raycast(ray, out float distance) || distance < 0f || distance > MAX_DISTANCE)
                return false;

            point = ray.GetPoint(distance);
            return true;
        }

        /// <summary>
        /// Hover/idle: pointer sits at screen center of the controller-mounted camera, so the
        /// GraphicRaycaster ray IS the laser ray.
        /// Pressed: camera is frozen at its press pose; pointer position is the live laser's
        /// intersection with the press-canvas plane projected through the frozen camera.
        /// </summary>
        private void UpdatePointerPosition(bool pressed)
        {
            Vector2 newPos;

            if (pressed && cameraFrozen)
            {
                var ray = new Ray(rayOrigin.position, rayOrigin.forward);
                if (pressPlane.Raycast(ray, out float enter) && enter <= MAX_DISTANCE)
                {
                    Vector3 world = ray.GetPoint(enter);
                    Vector3 sp = eventCamera.WorldToScreenPoint(world);
                    newPos = new Vector2(sp.x, sp.y);
                }
                else
                {
                    newPos = pointerData.position; // laser off-plane: hold last position
                }
            }
            else
            {
                newPos = new Vector2(eventCamera.pixelWidth * 0.5f, eventCamera.pixelHeight * 0.5f);
            }

            pointerData.delta = newPos - pointerData.position;
            pointerData.position = newPos;
        }

        private void DoRaycast()
        {
            eventSystem.RaycastAll(pointerData, m_RaycastResultCache);
            // Filter to canvases we manage: game-authored world-space canvases fall back
            // to Camera.main for raycasting and would otherwise steal focus (and suppress
            // attacks) from the middle of the screen.
            for (int i = m_RaycastResultCache.Count - 1; i >= 0; i--)
                if (!VRUISetup.IsManaged(m_RaycastResultCache[i].gameObject) || VRNativeHud.IsReadout(m_RaycastResultCache[i].gameObject))
                    m_RaycastResultCache.RemoveAt(i);
            RaycastResult result = FindFirstRaycast(m_RaycastResultCache);
            m_RaycastResultCache.Clear();
            pointerData.pointerCurrentRaycast = result;

            if (result.gameObject != null)
            {
                // GraphicRaycaster does not populate worldPosition — derive it by
                // intersecting the laser with the hit element's plane.
                var t = result.gameObject.transform;
                var plane = new Plane(-t.forward, t.position);
                var ray = new Ray(rayOrigin.position, rayOrigin.forward);
                HasHit = plane.Raycast(ray, out float enter);
                HitPoint = HasHit ? ray.GetPoint(enter) : t.position;
                HitNormal = -t.forward;
            }
            else
            {
                HasHit = false;
            }
        }

        private void UpdateHover(bool pressed)
        {
            GameObject newTarget = pointerData.pointerCurrentRaycast.gameObject;

            // While dragging, keep hover pinned to the press target family so highlights
            // don't flicker as the laser crosses element boundaries mid-drag.
            if (pressed && pointerData.pointerDrag != null && newTarget == null)
                newTarget = hoverTarget;

            if (newTarget != hoverTarget)
            {
                // Walks enter/exit up to the common ancestor — correct highlight
                // transitions, unlike the old ExecuteHierarchy pairs.
                if (hoverTarget != null)
                    VRDiag.Verbose(DiagCat.UIEvent, "PointerExit", hoverTarget);
                HandlePointerExitAndEnter(pointerData, newTarget);
                hoverTarget = newTarget;
                if (newTarget != null)
                    VRDiag.Verbose(DiagCat.UIEvent, $"PointerEnter (dist={pointerData.pointerCurrentRaycast.distance:0.##}, canvas='{(newTarget.GetComponentInParent<UnityEngine.Canvas>()?.name ?? "?")}')", newTarget);

                if (newTarget != null)
                    VRInputManager.Instance?.TriggerHapticPulse(false, 300); // subtle hover tick
            }

            if (hoverTarget != null)
            {
                lastValidHover = hoverTarget;
                lastValidHoverTime = Time.unscaledTime;
            }
        }

        private void ProcessPress()
        {
            GameObject go = hoverTarget;

            pointerData.eligibleForClick = true;
            pointerData.pressPosition = pointerData.position;
            pointerData.pointerPressRaycast = pointerData.pointerCurrentRaycast;
            pointerData.useDragThreshold = true;

            // StandaloneInputModule semantics: pointerPress is whoever handled pointerDown,
            // falling back to the click handler.
            GameObject newPressed = ExecuteEvents.ExecuteHierarchy(go, pointerData, ExecuteEvents.pointerDownHandler);
            if (newPressed == null)
                newPressed = ExecuteEvents.GetEventHandler<IPointerClickHandler>(go);

            pointerData.pointerPress = newPressed;
            pointerData.rawPointerPress = go;
            pointerData.clickTime = Time.unscaledTime;

            VRDiag.Info(DiagCat.UIEvent,
                $"PointerDown on '{go.name}' -> press={(newPressed != null ? newPressed.name : "none")} at {VRDiag.V3(HitPoint)}", go);

            pointerData.pointerDrag = ExecuteEvents.GetEventHandler<IDragHandler>(go);
            // A selector click in the VR list should survive small controller motion. The list
            // still scrolls from the stick, wheel, scrollbar or a drag started on the background.
            if (pointerData.pointerDrag != null && newPressed != null && newPressed.GetComponent<Button>() != null &&
                pointerData.pointerDrag.GetComponent<VRSettingsPanel>() != null)
                pointerData.pointerDrag = null;
            if (pointerData.pointerDrag != null)
                ExecuteEvents.Execute(pointerData.pointerDrag, pointerData, ExecuteEvents.initializePotentialDrag);

            // Freeze the event camera and capture the canvas plane for drag-plane locking.
            pressCanvas = go.GetComponentInParent<Canvas>();
            Transform planeT = pressCanvas != null ? pressCanvas.transform : go.transform;
            pressPlane = new Plane(-planeT.forward, HasHit ? HitPoint : planeT.position);
            eventCamera.transform.SetParent(null, true);
            cameraFrozen = true;

            VRInputManager.Instance?.TriggerHapticPulse(false, 900);
        }

        private void ProcessDrag()
        {
            if (pointerData.pointerDrag == null) return;

            if (!pointerData.dragging &&
                (pointerData.pressPosition - pointerData.position).sqrMagnitude >=
                eventSystem.pixelDragThreshold * eventSystem.pixelDragThreshold)
            {
                ExecuteEvents.Execute(pointerData.pointerDrag, pointerData, ExecuteEvents.beginDragHandler);
                pointerData.dragging = true;
                VRDiag.Info(DiagCat.UIEvent, "BeginDrag", pointerData.pointerDrag);
            }

            if (pointerData.dragging)
            {
                // A drag cancels the click, same as mouse behaviour.
                if (pointerData.pointerPress != pointerData.pointerDrag)
                {
                    ExecuteEvents.Execute(pointerData.pointerPress, pointerData, ExecuteEvents.pointerUpHandler);
                    pointerData.eligibleForClick = false;
                    pointerData.pointerPress = null;
                    pointerData.rawPointerPress = null;
                }
                ExecuteEvents.Execute(pointerData.pointerDrag, pointerData, ExecuteEvents.dragHandler);
            }
        }

        private void ProcessRelease()
        {
            GameObject go = pointerData.pointerCurrentRaycast.gameObject;

            ExecuteEvents.Execute(pointerData.pointerPress, pointerData, ExecuteEvents.pointerUpHandler);

            // Click forgiveness: if a 1-frame tremor dropped the raycast right at release,
            // resolve the click against the last valid hover instead of eating it.
            GameObject clickResolveTarget = go;
            if (clickResolveTarget == null &&
                Time.unscaledTime - lastValidHoverTime <= CLICK_FORGIVENESS_SECONDS)
            {
                clickResolveTarget = lastValidHover;
            }

            GameObject clickHandler = ExecuteEvents.GetEventHandler<IPointerClickHandler>(clickResolveTarget);
            if (pointerData.pointerPress != null && pointerData.eligibleForClick && clickHandler == pointerData.pointerPress)
            {
                ExecuteEvents.Execute(pointerData.pointerPress, pointerData, ExecuteEvents.pointerClickHandler);
                try { OnUIClick?.Invoke(pointerData.pointerPress); } catch (System.Exception ex) { VRDiag.Warn(DiagCat.UIEvent, $"OnUIClick handler threw: {ex.Message}"); }
                VRDiag.Info(DiagCat.UIEvent,
                    $"CLICK '{pointerData.pointerPress.name}'{(go == null ? " (via click forgiveness - raycast was lost at release)" : "")}",
                    pointerData.pointerPress);
                VRInputManager.Instance?.TriggerHapticPulse(false, 1200);
            }
            else if (pointerData.pointerDrag != null && pointerData.dragging && go != null)
            {
                ExecuteEvents.ExecuteHierarchy(go, pointerData, ExecuteEvents.dropHandler);
                VRDiag.Info(DiagCat.UIEvent, $"Drop onto '{go.name}' from drag of '{pointerData.pointerDrag.name}'", go);
            }
            else if (pointerData.pointerPress != null && pointerData.eligibleForClick
                     && pointerData.pointerPress.GetComponent<IPointerClickHandler>() != null)
            {
                // A real click target was pressed but the click did NOT fire - say why.
                // (Press targets without click handlers - sliders, drag surfaces - are
                // expected to end without a click and are not warned about.)
                VRDiag.Verbose(DiagCat.UIEvent,
                    $"Click MISSED: pressed '{pointerData.pointerPress.name}' but released over " +
                    $"'{(go != null ? go.name : "nothing")}' (handler={(clickHandler != null ? clickHandler.name : "none")})");
            }

            if (pointerData.dragging)
            {
                ExecuteEvents.Execute(pointerData.pointerDrag, pointerData, ExecuteEvents.endDragHandler);
                VRDiag.Verbose(DiagCat.UIEvent, "EndDrag", pointerData.pointerDrag);
            }

            pointerData.dragging = false;
            pointerData.eligibleForClick = false;
            pointerData.pointerPress = null;
            pointerData.rawPointerPress = null;
            pointerData.pointerDrag = null;

            // Unfreeze: re-attach the event camera to the laser.
            eventCamera.transform.SetParent(rayOrigin, false);
            eventCamera.transform.localPosition = Vector3.zero;
            eventCamera.transform.localRotation = Quaternion.identity;
            cameraFrozen = false;
            pressCanvas = null;
        }

        /// <summary>Full pointer-pipeline state for diagnostics dumps.</summary>
        public string DiagReport()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("VRPointerInputModule:");
            sb.AppendLine($"  Enabled: {enabled}   On EventSystem: '{(eventSystem != null ? eventSystem.gameObject.name : "NULL")}'");
            sb.AppendLine($"  RayOrigin: {(rayOrigin != null ? $"{VRDiag.Path(rayOrigin)} pos={VRDiag.V3(rayOrigin.position)} fwd={VRDiag.V3(rayOrigin.forward)}" : "NULL <-- not set up (controller missing?)")}");
            sb.AppendLine($"  EventCamera: {(eventCamera != null ? $"'{eventCamera.name}' frozen={cameraFrozen} parent='{(eventCamera.transform.parent != null ? eventCamera.transform.parent.name : "none")}'" : "NULL <-- no canvas can raycast")}");
            sb.AppendLine($"  LaserPitch: {MuckVRPlugin.LaserPitchDegrees:0.#} deg   MaxDistance: {MAX_DISTANCE}");
            sb.AppendLine($"  HasHit: {HasHit}   HitPoint: {VRDiag.V3(HitPoint)}   HitNormal: {VRDiag.V3(HitNormal)}");
            sb.AppendLine($"  Hovered: {(hoverTarget != null ? VRDiag.Ctx(hoverTarget) : "none")}");
            sb.AppendLine($"  Press: {(pointerData?.pointerPress != null ? pointerData.pointerPress.name : "none")}   Dragging: {pointerData?.dragging ?? false}   Drag: {(pointerData?.pointerDrag != null ? pointerData.pointerDrag.name : "none")}");
            sb.AppendLine($"  PointerPos: {pointerData?.position}   Trigger: {(VRInputManager.Instance != null && VRInputManager.Instance.RightTriggerPressed)}");
            sb.AppendLine($"  Raycast: {(pointerData != null && pointerData.pointerCurrentRaycast.gameObject != null ? $"'{pointerData.pointerCurrentRaycast.gameObject.name}' dist={pointerData.pointerCurrentRaycast.distance:0.##} module={pointerData.pointerCurrentRaycast.module?.GetType().Name}" : "no hit")}");
            return sb.ToString().TrimEnd();
        }

        private void ProcessScroll()
        {
            if (hoverTarget == null || VRInputManager.Instance == null) return;

            float y = VRInputManager.Instance.RightTouchpad.y;
            float wheel = Input.mouseScrollDelta.y;
            if (Mathf.Abs(y) < SCROLL_DEADZONE && wheel == 0f) return;

            var scrollTarget = ExecuteEvents.GetEventHandler<IScrollHandler>(hoverTarget);
            if (scrollTarget == null) return;

            if (scrollTarget.GetComponent<VRSettingsPanel>() == null)
                wheel = 0f;
            float stick = Mathf.Abs(y) >= SCROLL_DEADZONE ? y * SCROLL_SPEED * Time.unscaledDeltaTime : 0f;
            if (wheel == 0f && stick == 0f) return;
            pointerData.scrollDelta = new Vector2(0f, stick + wheel);
            ExecuteEvents.ExecuteHierarchy(scrollTarget, pointerData, ExecuteEvents.scrollHandler);
            VRDiag.Trace(DiagCat.UIEvent, $"Scroll {pointerData.scrollDelta.y:0.##} on '{scrollTarget.name}'");
        }
    }

    /// <summary>
    /// One place that makes a canvas laser-interactive. Replaces AddCollidersToButtons,
    /// EnsureButtonColliders, and every periodic collider rescan — colliders are no longer
    /// used for UI at all.
    /// </summary>
    public static class VRUISetup
    {
        // Canvases explicitly wired into the laser pipeline. The raycast is filtered to
        // this set so game-authored world-space canvases (nameplates, enemy health bars)
        // can never grab pointer focus - a hover on an enemy health bar would otherwise
        // suppress attacks via PointerOverUI.
        private static readonly HashSet<Canvas> managed = new HashSet<Canvas>();

        public static void PrepareCanvas(Canvas canvas)
        {
            if (canvas == null) return;

            var raycaster = canvas.GetComponent<GraphicRaycaster>();
            if (raycaster == null)
                raycaster = canvas.gameObject.AddComponent<GraphicRaycaster>();
            // Placement uses fixed rotations; never let back-face rejection eat clicks.
            raycaster.ignoreReversedGraphics = false;

            if (VRPointerInputModule.Instance != null)
                canvas.worldCamera = VRPointerInputModule.Instance.EventCamera;

            managed.Add(canvas);
        }

        public static bool IsManaged(GameObject uiElement)
        {
            if (uiElement == null) return false;
            managed.RemoveWhere(c => c == null);
            var canvas = uiElement.GetComponentInParent<Canvas>();
            while (canvas != null)
            {
                if (managed.Contains(canvas)) return true;
                var parent = canvas.transform.parent;
                canvas = parent != null ? parent.GetComponentInParent<Canvas>() : null;
            }
            return false;
        }

        /// <summary>Re-wire every managed canvas to the (possibly new) event camera.</summary>
        public static void ReassignEventCamera(Camera eventCamera)
        {
            managed.RemoveWhere(c => c == null);
            foreach (var c in managed) c.worldCamera = eventCamera;
        }
    }
}
