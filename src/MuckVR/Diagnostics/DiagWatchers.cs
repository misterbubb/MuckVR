using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Valve.VR;

namespace MuckVR.Diagnostics
{
    /// <summary>Periodic performance snapshot without a scene-wide object scan.</summary>
    public class PerfMonitor : MonoBehaviour
    {
        private float accumTime; private int accumFrames; private float worstFrame;
        private int worstFrameIndex;
        private float lastSnapshot;
        private int lastGC;
        private bool collecting;
        private static readonly uint TimingSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Compositor_FrameTiming));

        private void Update()
        {
            if (VRLoadFreeze.Active || !VRDiag.Enabled(DiagCat.Perf))
            {
                collecting = false;
                return;
            }
            if (!collecting)
            {
                collecting = true;
                accumTime = 0f;
                accumFrames = 0;
                worstFrame = 0f;
                lastSnapshot = Time.unscaledTime;
                lastGC = System.GC.CollectionCount(0);
                return;
            }
            accumTime += Time.unscaledDeltaTime;
            accumFrames++;
            if (Time.unscaledDeltaTime > worstFrame)
            {
                worstFrame = Time.unscaledDeltaTime;
                worstFrameIndex = Time.frameCount;
            }

            float interval = Mathf.Max(2f, VRDiagConfig.PerfInterval.Value);
            if (Time.unscaledTime - lastSnapshot < interval) return;
            lastSnapshot = Time.unscaledTime;

            float avgFps = accumFrames / Mathf.Max(0.0001f, accumTime);
            float avgMs = accumTime / Mathf.Max(1, accumFrames) * 1000f;
            int gc = System.GC.CollectionCount(0);
            long managed = System.GC.GetTotalMemory(false);
            long unityAlloc = Profiler.GetTotalAllocatedMemoryLong();

            VRDiag.Block(DiagCat.Perf, DiagLevel.Info, "Performance snapshot",
                VRDiag.F("FPS (avg)", avgFps.ToString("0.#")),
                VRDiag.F("Frame time avg / worst", $"{avgMs:0.##} ms / {worstFrame * 1000f:0.#} ms (frame {worstFrameIndex})"),
                VRDiag.F("Managed memory", $"{managed / (1024 * 1024)} MB"),
                VRDiag.F("Unity allocated", $"{unityAlloc / (1024 * 1024)} MB"),
                VRDiag.F("GC gen0 collections (since last)", gc - lastGC),
                VRDiag.F("VR contact CPU", VRContactWork.ReadAndReset()),
                VRDiag.F("SteamVR last frame", CompositorTiming()));

            lastGC = gc;
            accumTime = 0; accumFrames = 0; worstFrame = 0;
        }

        internal static string CompositorTiming()
        {
            var timing = new Compositor_FrameTiming { m_nSize = TimingSize };
            if (OpenVR.Compositor?.GetFrameTiming(ref timing, 0) != true)
                return "Unavailable";
            return $"frame {timing.m_nFrameIndex}, scene GPU {timing.m_flPreSubmitGpuMs:0.##} ms, " +
                $"total GPU {timing.m_flTotalRenderGpuMs:0.##} ms, client interval {timing.m_flClientFrameIntervalMs:0.##} ms, " +
                $"presented {timing.m_nNumFramePresents}×, dropped {timing.m_nNumDroppedFrames}";
        }
    }

    /// <summary>
    /// Scene lifecycle + canvas registry. Logs scene load/unload with object counts, keeps a
    /// DontDestroyOnLoad inventory, and diffs the canvas set every second so every canvas
    /// appearance/disappearance produces a full "Canvas Registered" block.
    /// </summary>
    public class SceneDiag : MonoBehaviour
    {
        private readonly Dictionary<int, string> knownCanvases = new Dictionary<int, string>();
        private float lastCanvasScan;
        private const float CANVAS_SCAN_INTERVAL = 1f;

        private void OnEnable()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
        }
        private void OnDisable()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            VRDiag.Block(DiagCat.Scene, DiagLevel.Info, "Scene loaded",
                VRDiag.F("Scene", scene.name),
                VRDiag.F("Mode", mode),
                VRDiag.F("Root objects", scene.rootCount),
                VRDiag.F("Total transforms", FindObjectsOfType<Transform>().Length),
                VRDiag.F("Cameras", FindObjectsOfType<Camera>().Length),
                VRDiag.F("Canvases", FindObjectsOfType<Canvas>().Length));

            if (!VRDiagConfig.VerboseLogging.Value || !VRDiag.Enabled(DiagCat.Scene))
                return;
            var ddol = ObjectInspector.GetDontDestroyOnLoadRoots();
            var sb = new StringBuilder();
            foreach (var go in ddol) sb.AppendLine(go.name);
            VRDiag.Block(DiagCat.Scene, DiagLevel.Verbose, "DontDestroyOnLoad inventory",
                VRDiag.F("Count", ddol.Count), VRDiag.F("Roots", sb.ToString().TrimEnd()));
        }

        private void OnSceneUnloaded(Scene scene)
            => VRDiag.Info(DiagCat.Scene, $"Scene unloaded: '{scene.name}'");

        private void Update()
        {
            if (Time.unscaledTime - lastCanvasScan < CANVAS_SCAN_INTERVAL) return;
            lastCanvasScan = Time.unscaledTime;
            if (!VRDiagConfig.VerboseLogging.Value || !VRDiag.Enabled(DiagCat.UI)) return;

            var seen = new HashSet<int>();
            foreach (var c in FindObjectsOfType<Canvas>())
            {
                int id = c.GetInstanceID();
                seen.Add(id);
                if (knownCanvases.ContainsKey(id)) continue;

                knownCanvases[id] = c.name;
                var raycaster = c.GetComponent<GraphicRaycaster>();
                var group = c.GetComponent<CanvasGroup>();
                VRDiag.Block(DiagCat.UI, DiagLevel.Info, "Canvas Registered",
                    VRDiag.F("Canvas", c.name),
                    VRDiag.F("Mode", c.renderMode),
                    VRDiag.F("Camera", c.worldCamera != null ? c.worldCamera.name : "NULL"),
                    VRDiag.F("GraphicRaycaster", raycaster != null ? "Present" : "MISSING"),
                    VRDiag.F("Blocks Raycasts", group == null || group.blocksRaycasts),
                    VRDiag.F("Interactable", group == null || group.interactable),
                    VRDiag.F("Sorting", $"{c.sortingLayerName} ({c.sortingOrder})"),
                    VRDiag.F("Scale", VRDiag.V3(c.transform.lossyScale)),
                    VRDiag.F("Hierarchy", VRDiag.Path(c.transform)));
            }

            // Departed canvases
            var gone = new List<int>();
            foreach (var kv in knownCanvases)
                if (!seen.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (var id in gone)
            {
                VRDiag.Info(DiagCat.UI, $"Canvas gone (destroyed or scene-unloaded): '{knownCanvases[id]}' id={id}");
                knownCanvases.Remove(id);
            }
        }
    }

    /// <summary>
    /// OpenVR device watcher: connection, controller role assignment, tracking state
    /// transitions (lost/recovered), plus button/trigger/grip edge logging via
    /// VRInputManager. Pure observer — no changes to the input path.
    /// </summary>
    public class InputDiag : MonoBehaviour
    {
        public static InputDiag Instance { get; private set; }

        private struct DevState { public bool connected; public bool poseValid; public ETrackedDeviceClass cls; public string role; }
        private readonly DevState[] devices = new DevState[16];
        private readonly TrackedDevicePose_t[] poses = new TrackedDevicePose_t[16];
        private float lastDeviceScan;
        private const float DEVICE_SCAN_INTERVAL = 1f;

        private bool lLastGrip, rLastGrip, lLastTrig, rLastTrig;

        private void Awake() { Instance = this; }

        private void Update()
        {
            if (VRLoadFreeze.Active) return;
            if (!VRDiag.Enabled(DiagCat.Input)) return;
            WatchButtons();

            if (Time.unscaledTime - lastDeviceScan < DEVICE_SCAN_INTERVAL) return;
            lastDeviceScan = Time.unscaledTime;
            WatchDevices();
        }

        private void WatchButtons()
        {
            var im = VRInputManager.Instance;
            if (im == null) return;

            Edge(ref lLastGrip, im.LeftGripPressed, "Left grip");
            Edge(ref rLastGrip, im.RightGripPressed, "Right grip");
            Edge(ref lLastTrig, im.LeftTriggerPressed, "Left trigger");
            Edge(ref rLastTrig, im.RightTriggerPressed, "Right trigger");

            if (VRDiagConfig.TraceLogging.Value)
            {
                if (im.LeftTouchpad.sqrMagnitude > 0.01f)
                    VRDiag.Trace(DiagCat.Input, $"Left stick {im.LeftTouchpad}");
                if (im.RightTouchpad.sqrMagnitude > 0.01f)
                    VRDiag.Trace(DiagCat.Input, $"Right stick {im.RightTouchpad}");
            }
        }

        private static void Edge(ref bool last, bool now, string name)
        {
            if (now != last)
            {
                VRDiag.Verbose(DiagCat.Input, $"{name} {(now ? "DOWN" : "UP")}");
                last = now;
            }
        }

        private void WatchDevices()
        {
            var sys = OpenVR.System;
            if (sys == null) return;
            sys.GetDeviceToAbsoluteTrackingPose(ETrackingUniverseOrigin.TrackingUniverseStanding, 0f, poses);

            for (uint i = 0; i < devices.Length; i++)
            {
                bool connected = sys.IsTrackedDeviceConnected(i);
                var cls = sys.GetTrackedDeviceClass(i);
                bool poseValid = poses[i].bPoseIsValid && poses[i].eTrackingResult == ETrackingResult.Running_OK;
                string role = cls == ETrackedDeviceClass.Controller
                    ? sys.GetControllerRoleForTrackedDeviceIndex(i).ToString() : "-";

                ref var prev = ref devices[i];
                if (connected != prev.connected)
                    VRDiag.Info(DiagCat.Input, $"Device {i} ({cls}) {(connected ? "CONNECTED" : "DISCONNECTED")} role={role}");
                else if (connected && poseValid != prev.poseValid)
                    VRDiag.Warn(DiagCat.Input, $"Device {i} ({cls}, {role}) tracking {(poseValid ? "RECOVERED" : $"LOST ({poses[i].eTrackingResult})")}");
                else if (connected && role != prev.role && cls == ETrackedDeviceClass.Controller)
                    VRDiag.Info(DiagCat.Input, $"Device {i} controller role changed: {prev.role} -> {role}");

                prev.connected = connected; prev.poseValid = poseValid; prev.cls = cls; prev.role = role;
            }
        }

        public string DeviceReport()
        {
            var sb = new StringBuilder("OpenVR devices:\n");
            var sys = OpenVR.System;
            if (sys == null) return "OpenVR.System NULL - VR runtime not initialized.";
            for (uint i = 0; i < devices.Length; i++)
            {
                if (!devices[i].connected) continue;
                sb.AppendLine($"  [{i}] {devices[i].cls} role={devices[i].role} tracking={(devices[i].poseValid ? "OK" : "INVALID")}");
            }
            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// Laser/hand watcher. Observes VRPointerInputModule and controller transforms:
    /// target transitions, misses, update rate, jitter (angular velocity spikes of the ray
    /// with the controller otherwise steady would indicate pose-path problems), and
    /// per-hand velocity at Verbose level. Observer only.
    /// </summary>
    public class PointerDiag : MonoBehaviour
    {
        private GameObject lastTarget;
        private bool lastHasHit;
        private Quaternion lastRayRot;
        private Vector3 lastLPos, lastRPos;
        private float jitterAccum; private int jitterFrames;
        private float lastJitterReport;
        private const float JITTER_REPORT_INTERVAL = 5f;
        private const float JITTER_SPIKE_DEG = 15f; // per-frame rotation spike threshold

        private VRPointerInputModule lastModule;
        private float moduleAttachTime;

        private void LateUpdate()
        {
            if (VRLoadFreeze.Active) return;
            var module = VRPointerInputModule.Instance;
            if (module == null || module.RayOrigin == null) return;
            if (module != lastModule) { lastModule = module; moduleAttachTime = Time.unscaledTime; lastRayRot = module.RayOrigin.rotation; }

            if (VRDiag.Enabled(DiagCat.Laser))
            {
                // Target transitions (change-detected: no per-frame spam)
                if (module.HoveredObject != lastTarget)
                {
                    if (module.HoveredObject != null)
                        VRDiag.Verbose(DiagCat.Laser, $"Target -> '{module.HoveredObject.name}' hit={VRDiag.V3(module.HitPoint)} dist={Vector3.Distance(module.RayOrigin.position, module.HitPoint):0.##}", module.HoveredObject);
                    else
                        VRDiag.Verbose(DiagCat.Laser, "Target -> none (miss)");
                    lastTarget = module.HoveredObject;
                }
                if (module.HasHit != lastHasHit)
                {
                    VRDiag.Trace(DiagCat.Laser, module.HasHit ? "Ray hit begins" : "Ray hit ends");
                    lastHasHit = module.HasHit;
                }

                // Jitter: measure per-frame angular delta of the ray
                Quaternion rot = module.RayOrigin.rotation;
                float delta = Quaternion.Angle(lastRayRot, rot);
                lastRayRot = rot;
                jitterAccum += delta; jitterFrames++;
                if (delta > JITTER_SPIKE_DEG && Time.unscaledTime - moduleAttachTime > 2f)
                {
                    // Idle spikes are controller sleep/tracking reacquisition - routine.
                    // A spike DURING a press is the one that corrupts drags - warn on those.
                    bool pressed = VRInputManager.Instance != null && VRInputManager.Instance.RightTriggerPressed;
                    if (pressed)
                        VRDiag.Warn(DiagCat.Laser, $"Ray rotation spike MID-PRESS: {delta:0.#} deg in one frame (drag may jump)");
                    else
                        VRDiag.Verbose(DiagCat.Laser, $"Ray rotation spike: {delta:0.#} deg in one frame (idle - likely tracking sleep/reacquire)");
                }
                if (Time.unscaledTime - lastJitterReport > JITTER_REPORT_INTERVAL && jitterFrames > 0)
                {
                    VRDiag.Trace(DiagCat.Laser, $"Ray angular rate avg {jitterAccum / jitterFrames:0.##} deg/frame over {jitterFrames} frames");
                    lastJitterReport = Time.unscaledTime; jitterAccum = 0; jitterFrames = 0;
                }
            }

            // Hand velocity (Verbose, throttled by frame-rate anyway; cheap math)
            if (VRDiag.Enabled(DiagCat.Hands) && VRDiagConfig.TraceLogging.Value && VRManager.Instance != null)
            {
                var l = VRManager.Instance.LeftController; var r = VRManager.Instance.RightController;
                if (l != null)
                {
                    Vector3 v = (l.position - lastLPos) / Mathf.Max(Time.deltaTime, 1e-5f);
                    if (v.magnitude > 3f) VRDiag.Trace(DiagCat.Hands, $"Left hand velocity {v.magnitude:0.#} m/s");
                    lastLPos = l.position;
                }
                if (r != null)
                {
                    Vector3 v = (r.position - lastRPos) / Mathf.Max(Time.deltaTime, 1e-5f);
                    if (v.magnitude > 3f) VRDiag.Trace(DiagCat.Hands, $"Right hand velocity {v.magnitude:0.#} m/s");
                    lastRPos = r.position;
                }
            }
        }
    }

    /// <summary>
    /// Game-state watcher — the useful parts of the old VRDebugLogger, rebuilt on the
    /// framework: player spawn/despawn/death, grounded (debounced), weapon changes, and
    /// UI panel open/close transitions. All change-detected, no per-frame output.
    /// </summary>
    public class GameStateDiag : MonoBehaviour
    {
        private bool lastPlayer, lastDead, lastGrounded;
        private float lastGroundedChange;
        private string lastWeapon = "";
        private bool lastInventory, lastPause;

        private void Update()
        {
            var pm = PlayerMovement.Instance;
            bool player = pm != null;
            if (player != lastPlayer)
            {
                if (player)
                    VRDiag.Block(DiagCat.Scene, DiagLevel.Info, "Player spawned",
                        VRDiag.F("Position", VRDiag.V3(pm.transform.position)),
                        VRDiag.F("Path", VRDiag.Path(pm.transform)),
                        VRDiag.F("Renderers", pm.GetComponentsInChildren<Renderer>(true).Length));
                else
                    VRDiag.Info(DiagCat.Scene, "Player despawned (left game or scene change)");
                lastPlayer = player;
            }
            if (!player) return;

            bool dead = pm.dead;
            if (dead != lastDead)
            {
                VRDiag.Info(DiagCat.Scene, dead ? "Player DIED" : "Player respawned");
                lastDead = dead;
            }

            bool grounded = pm.grounded;
            if (grounded != lastGrounded && Time.time - lastGroundedChange > 0.5f)
            {
                VRDiag.Trace(DiagCat.Scene, grounded ? "Player landed" : "Player airborne");
                lastGrounded = grounded; lastGroundedChange = Time.time;
            }

            string weapon = Hotbar.Instance?.currentItem != null ? Hotbar.Instance.currentItem.name : "(empty)";
            if (weapon != lastWeapon)
            {
                VRDiag.Info(DiagCat.Weapon, $"Held item changed: '{lastWeapon}' -> '{weapon}'");
                lastWeapon = weapon;
            }

            if (InventoryUI.Instance != null)
                Toggle(ref lastInventory, InventoryUI.Instance.gameObject.activeInHierarchy, "Inventory");
            if (OtherInput.Instance != null && OtherInput.Instance.pauseUi != null)
                Toggle(ref lastPause, OtherInput.Instance.pauseUi.activeInHierarchy, "Pause menu");
        }

        private static void Toggle(ref bool last, bool now, string name)
        {
            if (now != last)
            {
                VRDiag.Info(DiagCat.UI, $"{name} {(now ? "OPENED" : "CLOSED")}");
                last = now;
            }
        }
    }
}
