using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MuckVR.Diagnostics
{
    public enum DiagCat
    {
        Core,       // plugin lifecycle, OpenVR init, compositor
        Rig,        // XR rig, HMD, camera offset, main camera adoption
        Body,       // skeleton, bones, IK, renderers
        Hands,      // controllers as hands: poses, velocity, models
        UI,         // canvas registration/conversion/placement
        UIEvent,    // pointer enter/exit/down/up/click/drag/raycast results
        Laser,      // laser pointer state, event camera, jitter
        Physics,    // rigidbodies, colliders, collision/trigger events
        Weapon,     // weapon attach/use/swing
        Input,      // devices, buttons, tracking state
        Scene,      // scene load/unload, spawns, DDOL
        Camera,     // all cameras
        Perf,       // periodic performance snapshots
        Visibility, // why-is-this-invisible reports
    }

    public enum DiagLevel { Trace = 0, Verbose = 1, Info = 2, Warn = 3, Error = 4 }

    /// <summary>
    /// Writes support warnings and errors to BepInEx. Detailed session logging
    /// and the recent-entry buffer are enabled through DebugMode.
    ///
    /// Every entry carries: timestamp, frame number, scene name, thread id (when off the
    /// main thread), category, severity, and - when a context object is provided - its
    /// name, instance ID, and full hierarchy path.
    ///
    /// Sinks: BepInEx console/log + a buffered per-session file
    /// (BepInEx/MuckVR_Logs/MuckVR_Session_&lt;timestamp&gt;.log) + an in-memory ring buffer
    /// (the "black box") holding the last BUFFER_CAPACITY entries regardless of category
    /// gates, dumped on demand via the 'dump buffer' command or automatically on Error.
    /// </summary>
    public static class VRDiag
    {
        private const int BUFFER_CAPACITY = 4000;
        private const float FILE_FLUSH_INTERVAL = 0.5f;

        private static readonly Queue<string> ring = new Queue<string>();
        private static readonly object writeLock = new object();
        private static StreamWriter fileWriter;
        private static string sessionPath;
        private static float lastFlush;
        private static int mainThreadId;
        private static string cachedSceneName = "?";
        private static int cachedSceneFrame = -1;

        public static void Initialize()
        {
            mainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
            if (!MuckVRPlugin.DebugMode.Value)
                return;

            if (VRDiagConfig.LogToFile.Value)
            {
                try
                {
                    string dir = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "MuckVR_Logs");
                    Directory.CreateDirectory(dir);
                    sessionPath = System.IO.Path.Combine(dir, $"MuckVR_Session_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.log");
                    fileWriter = new StreamWriter(sessionPath, false) { AutoFlush = false };
                    fileWriter.WriteLine($"=== MuckVR {PluginInfo.BuildVersion} ({MuckVRPlugin.BuildConfiguration}) diagnostics === {DateTime.Now:F}");
                    fileWriter.WriteLine($"Unity {Application.unityVersion} | {SystemInfo.deviceName} | {SystemInfo.graphicsDeviceName}");
                    fileWriter.WriteLine(new string('=', 80));
                }
                catch (Exception e)
                {
                    MuckVRPlugin.PluginLogger.LogError($"[Diag] Could not open session file: {e.Message}");
                    fileWriter = null;
                }
            }

            // Capture Unity-side errors/exceptions (from ANY code: game, Unity, other
            // mods) with stack traces, and unhandled CLR exceptions. Without this, a
            // crash during scene load leaves no explanation in the session file.
            Application.logMessageReceived += OnUnityLog;
            AppDomain.CurrentDomain.UnhandledException += OnUnhandled;

            Info(DiagCat.Core, $"Diagnostics initialized. Session file: {sessionPath ?? "(disabled)"}");
        }

        private static void OnUnityLog(string condition, string stackTrace, LogType type)
        {
            if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
            string line = $"{Stamp(DiagCat.Core, DiagLevel.Error)} [UNITY {type}] {condition}" +
                          (string.IsNullOrEmpty(stackTrace) ? "" : "\n    " + stackTrace.TrimEnd().Replace("\n", "\n    "));
            lock (writeLock)
            {
                if (ring.Count >= BUFFER_CAPACITY) ring.Dequeue();
                ring.Enqueue(line);
                try { fileWriter?.WriteLine(line); fileWriter?.Flush(); } catch { }
            }
        }

        private static void OnUnhandled(object sender, UnhandledExceptionEventArgs e)
        {
            string line = $"{Stamp(DiagCat.Core, DiagLevel.Error)} [UNHANDLED CLR EXCEPTION] {e.ExceptionObject}";
            lock (writeLock)
            {
                try { fileWriter?.WriteLine(line); fileWriter?.Flush(); } catch { }
            }
        }

        public static string SessionPath => sessionPath;

        // ------------------------------------------------------------------ gating

        public static bool Enabled(DiagCat cat)
        {
            if (!MuckVRPlugin.DebugMode.Value) return false;
            var e = VRDiagConfig.CategoryEntry(cat);
            return e == null || e.Value;
        }

        private static bool LevelEnabled(DiagLevel level)
        {
            if (level >= DiagLevel.Info) return true;
            if (level == DiagLevel.Verbose) return VRDiagConfig.VerboseLogging.Value;
            return VRDiagConfig.TraceLogging.Value; // Trace
        }

        // ------------------------------------------------------------------ API

        public static void Trace(DiagCat cat, string msg, UnityEngine.Object ctx = null) => Write(cat, DiagLevel.Trace, msg, ctx);
        public static void Verbose(DiagCat cat, string msg, UnityEngine.Object ctx = null) => Write(cat, DiagLevel.Verbose, msg, ctx);
        public static void Info(DiagCat cat, string msg, UnityEngine.Object ctx = null) => Write(cat, DiagLevel.Info, msg, ctx);
        public static void Warn(DiagCat cat, string msg, UnityEngine.Object ctx = null) => Write(cat, DiagLevel.Warn, msg, ctx);

        public static void Error(DiagCat cat, string msg, UnityEngine.Object ctx = null)
        {
            Write(cat, DiagLevel.Error, msg, ctx);
            // Black box: an error dumps recent history so the lead-up is always captured.
            DumpBufferToFile($"auto (error in {cat})");
        }

        /// <summary>Multi-line block in the standard format: header line, then indented
        /// label/value pairs. Values may themselves be multi-line (e.g. trees).</summary>
        public static void Block(DiagCat cat, DiagLevel level, string title,
                                 params KeyValuePair<string, string>[] fields)
        {
            if (level < DiagLevel.Warn && (!Enabled(cat) || !LevelEnabled(level))) return;

            var sb = new StringBuilder(256);
            sb.AppendLine();
            sb.Append(Stamp(cat, level)).Append(' ').Append(title);
            foreach (var f in fields)
            {
                sb.AppendLine();
                if (f.Value != null && f.Value.Contains("\n"))
                {
                    sb.Append("  ").Append(f.Key).Append(':');
                    foreach (var line in f.Value.Split('\n'))
                        sb.AppendLine().Append("    ").Append(line.TrimEnd('\r'));
                }
                else
                {
                    sb.Append("  ").Append(f.Key).Append(": ").Append(f.Value);
                }
            }
            Emit(level, sb.ToString());
        }

        public static KeyValuePair<string, string> F(string k, object v)
            => new KeyValuePair<string, string>(k, v?.ToString() ?? "null");

        // ------------------------------------------------------------------ formatting helpers

        public static string V3(Vector3 v) => $"({v.x:0.###}, {v.y:0.###}, {v.z:0.###})";
        public static string Euler(Quaternion q) { var e = q.eulerAngles; return $"({e.x:0.#}, {e.y:0.#}, {e.z:0.#})"; }

        public static string Path(Transform t)
        {
            if (t == null) return "null";
            var sb = new StringBuilder(t.name);
            for (var p = t.parent; p != null; p = p.parent)
                sb.Insert(0, p.name + "/");
            return sb.ToString();
        }

        public static string Ctx(UnityEngine.Object o)
        {
            if (o == null) return "(destroyed/null)";
            var go = o as GameObject ?? (o as Component)?.gameObject;
            if (go != null) return $"'{go.name}' id={go.GetInstanceID()} path='{Path(go.transform)}'";
            return $"'{o.name}' id={o.GetInstanceID()}";
        }

        /// <summary>ASCII tree of a transform hierarchy (bounded depth/children to keep dumps sane).</summary>
        public static string Tree(Transform root, int maxDepth = 8, int maxChildrenPerNode = 40)
        {
            var sb = new StringBuilder();
            BuildTree(root, sb, "", true, 0, maxDepth, maxChildrenPerNode);
            return sb.ToString().TrimEnd();
        }

        private static void BuildTree(Transform t, StringBuilder sb, string prefix, bool last,
                                      int depth, int maxDepth, int maxChildren)
        {
            sb.Append(prefix);
            if (depth > 0) sb.Append(last ? "└── " : "├── ");
            sb.Append(t.name);
            if (!t.gameObject.activeSelf) sb.Append(" [inactive]");
            sb.AppendLine();

            if (depth >= maxDepth) return;
            string childPrefix = depth == 0 ? "" : prefix + (last ? "    " : "│   ");
            int n = Mathf.Min(t.childCount, maxChildren);
            for (int i = 0; i < n; i++)
                BuildTree(t.GetChild(i), sb, childPrefix, i == n - 1 && t.childCount <= maxChildren, depth + 1, maxDepth, maxChildren);
            if (t.childCount > maxChildren)
                sb.Append(childPrefix).AppendLine($"└── ... {t.childCount - maxChildren} more children");
        }

        // ------------------------------------------------------------------ core write path

        private static string Stamp(DiagCat cat, DiagLevel level)
        {
            int frame; string scene;
            bool onMain = System.Threading.Thread.CurrentThread.ManagedThreadId == mainThreadId;
            if (onMain)
            {
                frame = UnityEngine.Time.frameCount;
                if (cachedSceneFrame != frame)
                {
                    cachedSceneName = SceneManager.GetActiveScene().name;
                    cachedSceneFrame = frame;
                }
                scene = cachedSceneName;
            }
            else
            {
                frame = -1;
                scene = cachedSceneName; // last known from main thread
            }

            var sb = new StringBuilder(64);
            sb.Append('[').Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(']');
            sb.Append("[Frame ").Append(frame < 0 ? "?" : frame.ToString()).Append(']');
            sb.Append('[').Append(scene).Append(']');
            if (!onMain) sb.Append("[T").Append(System.Threading.Thread.CurrentThread.ManagedThreadId).Append(']');
            sb.Append('[').Append(cat).Append(']');
            sb.Append('[').Append(level.ToString().ToUpperInvariant()).Append(']');
            return sb.ToString();
        }

        private static void Write(DiagCat cat, DiagLevel level, string msg, UnityEngine.Object ctx)
        {
            if (level < DiagLevel.Warn && (!Enabled(cat) || !LevelEnabled(level))) return;
            string line = ctx != null
                ? $"{Stamp(cat, level)} {msg} :: {Ctx(ctx)}"
                : $"{Stamp(cat, level)} {msg}";
            Emit(level, line);
        }

        private static void Emit(DiagLevel level, string line)
        {
            if (MuckVRPlugin.DebugMode.Value)
            {
                lock (writeLock)
                {
                    if (ring.Count >= BUFFER_CAPACITY) ring.Dequeue();
                    ring.Enqueue(line);
                    if (fileWriter != null)
                    {
                        try
                        {
                            fileWriter.WriteLine(line);
                            if (level >= DiagLevel.Warn ||
                                UnityEngine.Time.realtimeSinceStartup - lastFlush > FILE_FLUSH_INTERVAL)
                            {
                                fileWriter.Flush();
                                lastFlush = UnityEngine.Time.realtimeSinceStartup;
                            }
                        }
                        catch { /* A log write failure should not interrupt gameplay. */ }
                    }
                }
            }

            switch (level)
            {
                case DiagLevel.Error: MuckVRPlugin.PluginLogger.LogError(line); break;
                case DiagLevel.Warn: MuckVRPlugin.PluginLogger.LogWarning(line); break;
                default: MuckVRPlugin.PluginLogger.LogInfo(line); break;
            }
        }

        /// <summary>Write a big pre-formatted dump. Goes to the file and console, and a
        /// one-line marker goes into the ring so the black box records that a dump happened.</summary>
        public static void EmitDump(string title, string body)
        {
            string header = $"{Stamp(DiagCat.Core, DiagLevel.Info)} ===== DUMP: {title} =====";
            lock (writeLock)
            {
                if (ring.Count >= BUFFER_CAPACITY) ring.Dequeue();
                ring.Enqueue(header);
                if (fileWriter != null)
                {
                    try { fileWriter.WriteLine(header); fileWriter.WriteLine(body); fileWriter.Flush(); }
                    catch { }
                }
            }
            MuckVRPlugin.PluginLogger.LogInfo(header + "\n" + body);
        }

        /// <summary>Force the session file to disk immediately (crash breadcrumbs).</summary>
        public static void FlushNow()
        {
            lock (writeLock) { try { fileWriter?.Flush(); } catch { } }
        }

        public static void DumpBufferToFile(string reason)
        {
            if (fileWriter == null) return;
            lock (writeLock)
            {
                try
                {
                    fileWriter.WriteLine($"----- RING BUFFER DUMP ({reason}), {ring.Count} entries -----");
                    // Ring already streamed to file live; this marker plus a flush guarantees
                    // everything up to the error is on disk even if the game dies right after.
                    fileWriter.Flush();
                }
                catch { }
            }
        }

        public static string[] BufferSnapshot()
        {
            lock (writeLock) return ring.ToArray();
        }

        public static void Shutdown()
        {
            Application.logMessageReceived -= OnUnityLog;
            AppDomain.CurrentDomain.UnhandledException -= OnUnhandled;
            lock (writeLock)
            {
                try { fileWriter?.Flush(); fileWriter?.Dispose(); } catch { }
                fileWriter = null;
            }
        }
    }

    /// <summary>All diagnostics config lives here, not in MuckVRPlugin — one Bind() call wires it.</summary>
    public static class VRDiagConfig
    {
        public static ConfigEntry<bool> VerboseLogging, TraceLogging, LogToFile, CommandFile;
        public static ConfigEntry<float> PerfInterval;

        private static readonly Dictionary<DiagCat, ConfigEntry<bool>> catEntries
            = new Dictionary<DiagCat, ConfigEntry<bool>>();

        public static ConfigEntry<bool> CategoryEntry(DiagCat cat)
            => catEntries.TryGetValue(cat, out var e) ? e : null;

        public static void Bind(ConfigFile config)
        {
            VerboseLogging = config.Bind("Diagnostics", "VerboseLogging", false,
                "Enable Verbose-level entries (state transitions, per-object detail). Moderate log volume.");
            TraceLogging = config.Bind("Diagnostics", "TraceLogging", false,
                "Enable Trace-level entries (per-event UI/pointer/input firehose). LARGE log volume - " +
                "expect GC pressure and frame cost in VR; turn on only while hunting a specific bug.");
            LogToFile = config.Bind("Diagnostics", "LogToFile", true,
                "Write a per-session diagnostics file to BepInEx/MuckVR_Logs/.");
            CommandFile = config.Bind("Diagnostics", "CommandFileEnabled", MuckVRPlugin.DefaultDiagnostics,
                "Watch BepInEx/MuckVR_Logs/command.txt for dump commands (type a command, save the file). " +
                "Useful while in the headset - the desktop side can trigger dumps.");
            PerfInterval = config.Bind("Diagnostics", "PerfIntervalSeconds", 10f,
                "Seconds between periodic performance snapshots (PerformanceLogging category).");

            Cat(config, DiagCat.Rig,        "RigLogging",        true,  "XR rig / camera hierarchy events.");
            Cat(config, DiagCat.Body,       "BodyLogging",       true,  "VR body, bones, IK.");
            Cat(config, DiagCat.Hands,      "HandsLogging",      true,  "Hand/controller pose and model events.");
            Cat(config, DiagCat.UI,         "UILogging",         true,  "Canvas registration/conversion/placement.");
            Cat(config, DiagCat.UIEvent,    "UIEventLogging",    true,  "Pointer enter/exit/click/drag events (per-event; Trace adds hover detail).");
            Cat(config, DiagCat.Laser,      "LaserLogging",      true,  "Laser pointer state, target changes, jitter.");
            Cat(config, DiagCat.Physics,    "PhysicsLogging",    false, "Physics snapshots and watched-object collision events.");
            Cat(config, DiagCat.Weapon,     "WeaponLogging",     true,  "Weapon attach/use/swing events.");
            Cat(config, DiagCat.Input,      "InputLogging",      true,  "Device connect/disconnect, tracking, button edges.");
            Cat(config, DiagCat.Scene,      "SceneLogging",      true,  "Scene load/unload, spawns, DontDestroyOnLoad inventory.");
            Cat(config, DiagCat.Camera,     "CameraLogging",     true,  "Camera creation and configuration.");
            Cat(config, DiagCat.Perf,       "PerformanceLogging", true, "Periodic FPS/memory/object-count snapshots.");
            Cat(config, DiagCat.Visibility, "VisibilityLogging", true,  "Why-is-this-invisible analysis output.");
            Cat(config, DiagCat.Core,       "CoreLogging",       true,  "Plugin/OpenVR lifecycle.");
        }

        private static void Cat(ConfigFile config, DiagCat cat, string key, bool def, string desc)
            => catEntries[cat] = config.Bind("Diagnostics", key, def, desc);
    }
}
