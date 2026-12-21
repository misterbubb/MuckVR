using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace MuckVR.Diagnostics
{
    /// <summary>
    /// Diagnostic command processor.
    ///
    /// Three ways to run a command:
    ///   1. Hotkeys (see HOTKEYS below) — quickest from the desktop while testing.
    ///   2. Command file: type a command into BepInEx/MuckVR_Logs/command.txt and save —
    ///      it executes and the file is cleared. Works while you're in the headset if
    ///      someone (or a second monitor session) can touch the desktop.
    ///   3. Code: VRDiagCommands.Execute("dump ui") — hook this to chat later if desired.
    ///
    /// Commands:
    ///   dump scene | player | body | rig | ui | canvases | cameras | physics | weapons
    ///   dump hierarchy | renderers | animators | eventsystem | input | buffer | everything
    ///   why invisible &lt;name&gt;     - full visibility analysis for every renderer under &lt;name&gt;
    ///   watch &lt;name&gt; / unwatch &lt;name&gt; - attach/remove a per-object event logger
    ///   help
    /// </summary>
    public class VRDiagCommands : MonoBehaviour
    {
        public static VRDiagCommands Instance { get; private set; }

        // HOTKEYS (chosen to avoid F4 recalibrate used by VRCalibration)
        private struct Hotkey
        {
            public readonly KeyCode Key; public readonly string Cmd;
            public Hotkey(KeyCode key, string cmd) { Key = key; Cmd = cmd; }
        }
        private static readonly Hotkey[] HOTKEYS =
        {
            new Hotkey(KeyCode.F6, "dump everything"),
            new Hotkey(KeyCode.F7, "dump ui"),
            new Hotkey(KeyCode.F8, "dump scene"),
            new Hotkey(KeyCode.F9, "dump rig"),
        };

        private string commandFilePath;
        private float lastFileCheck;
        private const float FILE_CHECK_INTERVAL = 1f;

        private void Awake()
        {
            Instance = this;
            commandFilePath = Path.Combine(BepInEx.Paths.BepInExRootPath, "MuckVR_Logs", "command.txt");
        }

        private bool rigWatched;

        private void Update()
        {
            // Auto-watch the rig pieces: destroy/re-parent/scale events on the HMD or
            // controllers are prime "everything broke" causes and must always be captured.
            if (!rigWatched && VRManager.Instance != null && VRManager.Instance.HMD != null
                && VRManager.Instance.LeftController != null && VRManager.Instance.RightController != null)
            {
                rigWatched = true;
                foreach (var t in new[] { VRManager.Instance.transform, VRManager.Instance.HMD,
                                          VRManager.Instance.LeftController, VRManager.Instance.RightController })
                    if (t.GetComponent<ObjectWatcher>() == null) t.gameObject.AddComponent<ObjectWatcher>();
                VRDiag.Info(DiagCat.Rig, "Auto-watchers attached to rig, HMD, and both controllers.");
            }

            foreach (var hk in HOTKEYS)
                if (UnityEngine.Input.GetKeyDown(hk.Key)) Execute(hk.Cmd);

            if (VRDiagConfig.CommandFile.Value && Time.unscaledTime - lastFileCheck > FILE_CHECK_INTERVAL)
            {
                lastFileCheck = Time.unscaledTime;
                PollCommandFile();
            }
        }

        private void PollCommandFile()
        {
            try
            {
                if (!File.Exists(commandFilePath)) return;
                string text = File.ReadAllText(commandFilePath).Trim();
                if (string.IsNullOrEmpty(text)) return;
                File.WriteAllText(commandFilePath, ""); // consume
                foreach (var line in text.Split('\n'))
                    if (!string.IsNullOrWhiteSpace(line)) Execute(line.Trim());
            }
            catch { /* file locked by editor mid-save: retry next poll */ }
        }

        // ------------------------------------------------------------------ dispatcher

        public static void Execute(string command)
        {
            if (string.IsNullOrWhiteSpace(command)) return;
            command = command.Trim().ToLowerInvariant();
            VRDiag.Info(DiagCat.Core, $"Command: '{command}'");

            try
            {
                switch (command)
                {
                    case "dump scene": Dump("scene", ObjectInspector.DumpSceneHierarchy()); break;
                    case "dump hierarchy": Dump("hierarchy", ObjectInspector.DumpSceneHierarchy()); break;
                    case "dump player": DumpPlayer(); break;
                    case "dump body": DumpBody(); break;
                    case "dump rig": DumpRig(); break;
                    case "dump ui": DumpUI(); break;
                    case "dump canvases": Dump("canvases", ObjectInspector.DumpAll<Canvas>("Canvases", ObjectInspector.DescribeCanvas)); break;
                    case "dump cameras": Dump("cameras", ObjectInspector.DumpAll<Camera>("Cameras", ObjectInspector.DescribeCamera)); break;
                    case "dump physics": DumpPhysics(); break;
                    case "dump weapons": DumpWeapons(); break;
                    case "dump renderers": DumpRenderers(); break;
                    case "dump animators": Dump("animators", ObjectInspector.DumpAll<Animator>("Animators", ObjectInspector.DescribeAnimator)); break;
                    case "dump eventsystem": Dump("eventsystem", ObjectInspector.DescribeEventSystems()); break;
                    case "dump input": DumpInput(); break;
                    case "dump buffer": DumpBuffer(); break;
                    case "dump everything": DumpEverything(); break;
                    case "camera test target": RunCameraTest(VRSpectatorDiagnostic.Stage.Target); break;
                    case "camera test world": RunCameraTest(VRSpectatorDiagnostic.Stage.World); break;
                    case "camera test overlay": RunCameraTest(VRSpectatorDiagnostic.Stage.Overlay); break;
                    case "camera test present": RunCameraTest(VRSpectatorDiagnostic.Stage.Present); break;
                    case "help": Help(); break;
                    default:
                        if (command.StartsWith("why invisible ")) { WhyInvisible(command.Substring(14).Trim()); break; }
                        if (command.StartsWith("watch ")) { Watch(command.Substring(6).Trim(), true); break; }
                        if (command.StartsWith("unwatch ")) { Watch(command.Substring(8).Trim(), false); break; }
                        VRDiag.Warn(DiagCat.Core, $"Unknown command '{command}'. Try 'help'.");
                        break;
                }
            }
            catch (Exception e)
            {
                VRDiag.Error(DiagCat.Core, $"Command '{command}' threw: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
        }

        private static void Dump(string title, string body) => VRDiag.EmitDump(title, body);

        private static void RunCameraTest(VRSpectatorDiagnostic.Stage stage)
        {
            string result = VRManager.Instance?.StartSpectatorDiagnostic(stage) ?? "Start a VR World First";
            VRDiag.Info(DiagCat.Core, $"Camera test {VRSpectatorDiagnostic.Label(stage)}: {result}");
        }

        private static void Help()
        {
            Dump("help",
                "dump scene|player|body|rig|ui|canvases|cameras|physics|weapons|hierarchy|renderers|animators|eventsystem|input|buffer|everything\n" +
                "why invisible <name>   watch <name>   unwatch <name>\n" +
                "camera test target|world|overlay|present\n" +
                "Hotkeys: F6 everything, F7 ui, F8 scene, F9 rig. Command file: BepInEx/MuckVR_Logs/command.txt");
        }

        // ------------------------------------------------------------------ specific dumps

        private static void DumpRig()
        {
            var sb = new StringBuilder();
            var mgr = VRManager.Instance;
            if (mgr == null) { Dump("rig", "VRManager.Instance is NULL - VR never initialized."); return; }

            sb.AppendLine("=== VR RIG ===");
            sb.AppendLine(ObjectInspector.Describe(mgr.gameObject, includeChildren: true));
            sb.AppendLine();
            sb.AppendLine("--- HMD ---");
            sb.AppendLine(mgr.HMD != null ? ObjectInspector.Describe(mgr.HMD.gameObject) : "HMD transform NULL");
            sb.AppendLine();
            sb.AppendLine("--- Left Controller ---");
            sb.AppendLine(mgr.LeftController != null ? ObjectInspector.Describe(mgr.LeftController.gameObject, true) : "NULL");
            sb.AppendLine();
            sb.AppendLine("--- Right Controller ---");
            sb.AppendLine(mgr.RightController != null ? ObjectInspector.Describe(mgr.RightController.gameObject, true) : "NULL");
            sb.AppendLine();
            sb.AppendLine("--- Main Camera ---");
            sb.AppendLine(Camera.main != null ? ObjectInspector.DescribeCamera(Camera.main) : "Camera.main NULL");
            Dump("rig", sb.ToString());
        }

        private static void DumpPlayer()
        {
            var pm = PlayerMovement.Instance;
            if (pm == null) { Dump("player", "PlayerMovement.Instance is NULL (not in game)."); return; }
            var sb = new StringBuilder();
            sb.AppendLine(ObjectInspector.Describe(pm.gameObject, includeChildren: true));
            var rb = pm.GetComponent<Rigidbody>();
            if (rb != null) { sb.AppendLine(); sb.AppendLine(ObjectInspector.DescribeRigidbody(rb)); }
            Dump("player", sb.ToString());
        }

        private static void DumpBody()
        {
            var sb = new StringBuilder();
            var body = VRBodyController.Instance;
            sb.AppendLine($"Avatar View: {MuckVRPlugin.AvatarView.Value}");
            sb.AppendLine(body != null ? body.DiagReport() : "VRBodyController.Instance NULL");

            if (PlayerMovement.Instance != null)
            {
                sb.AppendLine();
                sb.AppendLine("--- Player renderers ---");
                foreach (var r in PlayerMovement.Instance.GetComponentsInChildren<Renderer>(true))
                    sb.AppendLine($"  {r.GetType().Name} '{r.name}' enabled={r.enabled} activeInHierarchy={r.gameObject.activeInHierarchy} path='{VRDiag.Path(r.transform)}'");
                sb.AppendLine();
                sb.AppendLine("--- Player animators ---");
                foreach (var a in PlayerMovement.Instance.GetComponentsInChildren<Animator>(true))
                    sb.AppendLine(ObjectInspector.DescribeAnimator(a));
            }
            Dump("body", sb.ToString());
        }

        private static void DumpUI()
        {
            var sb = new StringBuilder();
            sb.AppendLine(ObjectInspector.DescribeEventSystems());
            sb.AppendLine();
            var module = VRPointerInputModule.Instance;
            sb.AppendLine(module != null ? module.DiagReport() : "VRPointerInputModule.Instance NULL - laser interaction not running.");
            sb.AppendLine();
            sb.AppendLine(ObjectInspector.DumpAll<Canvas>("Canvases", ObjectInspector.DescribeCanvas));
            Dump("ui", sb.ToString());
        }

        private static void DumpPhysics()
        {
            var sb = new StringBuilder();
            var rbs = UnityEngine.Object.FindObjectsOfType<Rigidbody>();
            sb.AppendLine($"Rigidbodies: {rbs.Length}   Colliders: {UnityEngine.Object.FindObjectsOfType<Collider>().Length}");
            sb.AppendLine($"Gravity: {VRDiag.V3(UnityEngine.Physics.gravity)}   FixedDeltaTime: {Time.fixedDeltaTime}");
            sb.AppendLine(new string('-', 60));
            foreach (var rb in rbs) { sb.AppendLine(ObjectInspector.DescribeRigidbody(rb)); sb.AppendLine(); }
            Dump("physics", sb.ToString());
        }

        private static void DumpWeapons()
        {
            var sb = new StringBuilder();
            sb.AppendLine(VRWeaponController.DiagReport());
            var hotbar = Hotbar.Instance;
            sb.AppendLine($"Hotbar.currentItem: {(hotbar?.currentItem != null ? hotbar.currentItem.name : "none")}");
            Dump("weapons", sb.ToString());
        }

        private static void DumpRenderers()
        {
            var sb = new StringBuilder();
            var all = UnityEngine.Object.FindObjectsOfType<Renderer>();
            sb.AppendLine($"Renderers: {all.Length} (showing enabled state + path; use 'why invisible <name>' for full analysis)");
            foreach (var r in all)
                sb.AppendLine($"  {r.GetType().Name} '{r.name}' enabled={r.enabled} active={r.gameObject.activeInHierarchy} layer={LayerMask.LayerToName(r.gameObject.layer)} path='{VRDiag.Path(r.transform)}'");
            Dump("renderers", sb.ToString());
        }

        private static void DumpInput()
        {
            var sb = new StringBuilder();
            var im = VRInputManager.Instance;
            if (im == null) sb.AppendLine("VRInputManager.Instance NULL");
            else
            {
                sb.AppendLine($"LeftGrip: {im.LeftGripPressed}   LeftTrigger: {im.LeftTriggerPressed}   LeftStick: {im.LeftTouchpad}");
                sb.AppendLine($"RightGrip: {im.RightGripPressed}   RightTrigger: {im.RightTriggerPressed}   RightStick: {im.RightTouchpad}");
            }
            sb.AppendLine();
            sb.AppendLine(InputDiag.Instance != null ? InputDiag.Instance.DeviceReport() : "InputDiag not running");
            Dump("input", sb.ToString());
        }

        private static void DumpBuffer()
        {
            var lines = VRDiag.BufferSnapshot();
            Dump("black box buffer", $"{lines.Length} entries\n" + string.Join("\n", lines));
        }

        private static void DumpEverything()
        {
            DumpRig(); DumpPlayer(); DumpBody(); DumpUI();
            Dump("cameras", ObjectInspector.DumpAll<Camera>("Cameras", ObjectInspector.DescribeCamera));
            DumpWeapons(); DumpInput(); DumpPhysics();
            Dump("scene", ObjectInspector.DumpSceneHierarchy());
            VRDiag.Info(DiagCat.Core, "dump everything complete.");
        }

        private static void WhyInvisible(string name)
        {
            var target = FindByName(name);
            if (target == null) { Dump("why invisible", $"No GameObject named '{name}' found (search includes inactive)."); return; }

            var sb = new StringBuilder();
            var renderers = target.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0)
                sb.AppendLine($"'{VRDiag.Path(target.transform)}' has NO renderers in its hierarchy - there is nothing to draw.");
            var cams = ObjectInspector.ActiveCameras();
            foreach (var r in renderers)
            {
                sb.AppendLine(ObjectInspector.ExplainVisibility(r, cams));
                sb.AppendLine();
            }
            Dump($"why invisible {name}", sb.ToString());
        }

        private static void Watch(string name, bool add)
        {
            var target = FindByName(name);
            if (target == null) { VRDiag.Warn(DiagCat.Core, $"watch: no GameObject named '{name}'"); return; }
            var existing = target.GetComponent<ObjectWatcher>();
            if (add && existing == null)
            {
                target.AddComponent<ObjectWatcher>();
                VRDiag.Info(DiagCat.Core, $"Now watching {VRDiag.Ctx(target)}");
            }
            else if (!add && existing != null)
            {
                UnityEngine.Object.Destroy(existing);
                VRDiag.Info(DiagCat.Core, $"Stopped watching '{name}'");
            }
        }

        private static GameObject FindByName(string name)
        {
            // Includes inactive objects - GameObject.Find doesn't.
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
                if (t != null && t.gameObject.scene.IsValid() &&
                    string.Equals(t.name, name, StringComparison.OrdinalIgnoreCase))
                    return t.gameObject;
            return null;
        }
    }

    /// <summary>
    /// Per-object event logger attached via 'watch &lt;name&gt;' (and auto-attached to the VR
    /// rig pieces). Logs exactly the events that are invisible from polling: collisions,
    /// triggers, re-parenting, enable/disable, and destruction — with full context.
    /// </summary>
    public class ObjectWatcher : MonoBehaviour
    {
        private Transform lastParent;
        private Vector3 lastScale;

        private void Awake()
        {
            lastParent = transform.parent;
            lastScale = transform.localScale;
            VRDiag.Info(DiagCat.Scene, "Watcher attached", gameObject);
        }

        private void OnEnable() => VRDiag.Verbose(DiagCat.Scene, "Enabled", gameObject);
        private void OnDisable() => VRDiag.Verbose(DiagCat.Scene, "Disabled", gameObject);

        private void OnDestroy()
            => VRDiag.Warn(DiagCat.Scene, $"DESTROYED (was at {VRDiag.V3(transform.position)}, parent='{(lastParent != null ? lastParent.name : "none")}')", null);

        private void LateUpdate()
        {
            if (transform.parent != lastParent)
            {
                VRDiag.Info(DiagCat.Scene,
                    $"RE-PARENTED: '{(lastParent != null ? VRDiag.Path(lastParent) : "(root)")}' -> '{(transform.parent != null ? VRDiag.Path(transform.parent) : "(root)")}'",
                    gameObject);
                lastParent = transform.parent;
            }
            if ((transform.localScale - lastScale).sqrMagnitude > 1e-8f)
            {
                VRDiag.Verbose(DiagCat.Scene, $"Scale changed {VRDiag.V3(lastScale)} -> {VRDiag.V3(transform.localScale)}", gameObject);
                lastScale = transform.localScale;
            }
        }

        private void OnCollisionEnter(Collision c)
            => VRDiag.Info(DiagCat.Physics, $"CollisionEnter with '{c.gameObject.name}' impulse={VRDiag.V3(c.impulse)} contacts={c.contactCount}", gameObject);
        private void OnCollisionExit(Collision c)
            => VRDiag.Verbose(DiagCat.Physics, $"CollisionExit with '{c.gameObject.name}'", gameObject);
        private void OnTriggerEnter(Collider c)
            => VRDiag.Info(DiagCat.Physics, $"TriggerEnter '{c.name}' (layer {LayerMask.LayerToName(c.gameObject.layer)})", gameObject);
        private void OnTriggerExit(Collider c)
            => VRDiag.Verbose(DiagCat.Physics, $"TriggerExit '{c.name}'", gameObject);
    }
}
