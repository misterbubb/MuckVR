using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace MuckVR.Diagnostics
{
    internal sealed class VRSpectatorDiagnostic
    {
        internal enum Stage { Target, World, Overlay, Present }
        private enum Phase { Queued, TargetWatch, ClearWatch, AwaitingRepaint, StageWatch, ReleaseWatch }

        private const float SetupWatchSeconds = 3f;
        private const float StageWatchSeconds = 5f;
        private const float ReleaseWatchSeconds = 1f;

        private FileStream trace;
        private string tracePath;
        private D3D11DeviceStatus device;
        private RenderTexture target;
        private Camera camera;
        private Stage stage;
        private Phase phase;
        private float deadline;
        private int width, height, operationFrame;
        private float fov;
        private string checkpoint;
        private bool deviceLost;

        internal bool Active => trace != null;
        internal string Status { get; private set; } = "Run Camera Test";

        internal static string Label(Stage value)
        {
            switch (value)
            {
                case Stage.Target: return "Target Allocation";
                case Stage.World: return "World Render";
                case Stage.Overlay: return "UI Render";
                case Stage.Present: return "Desktop Present";
                default: throw new ArgumentOutOfRangeException(nameof(value));
            }
        }

        internal void Begin(Stage selected, string folder, int screenWidth, int screenHeight, float verticalFov)
        {
            if (Active)
                return;
            tracePath = null;

            try
            {
                if (screenWidth <= 0 || screenHeight <= 0)
                    throw new InvalidOperationException("Desktop window has no drawable area.");
                Directory.CreateDirectory(folder);
                tracePath = Path.Combine(folder, $"SpectatorDiagnostic_{DateTime.UtcNow:yyyyMMdd_HHmmss_fff}_{selected}.log");
                trace = new FileStream(tracePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
                stage = selected;
                width = screenWidth;
                height = screenHeight;
                fov = verticalFov;
                deviceLost = false;
                phase = Phase.Queued;
                Status = "Running " + Label(stage);
                Mark($"ARMED stage={stage} unity={Application.unityVersion} api={SystemInfo.graphicsDeviceType} " +
                    $"gpu={SystemInfo.graphicsDeviceName} driver={SystemInfo.graphicsDeviceVersion}");
                Mark($"SETTINGS desktop={width}x{height} target=ARGB32 depth=24 msaa=1 verticalFov={fov:F1}");
                Mark($"CONTEXT scene={UnityEngine.SceneManagement.SceneManager.GetActiveScene().name} " +
                    $"colorSpace={QualitySettings.activeColorSpace} threaded={SystemInfo.graphicsMultiThreaded}");
                MuckVRPlugin.PluginLogger?.LogInfo($"[Spectator diagnostic] {Status}. Log: {tracePath}");
            }
            catch (Exception e)
            {
                Finish("Failed", e.ToString());
            }
        }

        internal void AfterEyeFrame(float now, RenderTexture eye, Pose headset, float near, float far,
            int worldMask, int uiMask, CameraClearFlags worldClear, Color background)
        {
            if (!Active)
                return;

            try
            {
                if (phase == Phase.Queued)
                {
                    Allocate(eye, now);
                    return;
                }

                CheckDevice();
                if (now < deadline || Time.frameCount == operationFrame)
                    return;

                switch (phase)
                {
                    case Phase.TargetWatch:
                        if (stage == Stage.Target)
                            Release(now);
                        else if (stage == Stage.Present)
                            InitializePresentTarget(now);
                        else
                            RenderCamera(now, headset, near, far, worldMask, uiMask, worldClear, background);
                        break;
                    case Phase.ClearWatch:
                        Watch(Phase.AwaitingRepaint, now, StageWatchSeconds, "waiting for desktop repaint");
                        break;
                    case Phase.AwaitingRepaint:
                        Finish("Cancelled", "No desktop repaint arrived in the observation window.");
                        break;
                    case Phase.StageWatch:
                        Release(now);
                        break;
                    case Phase.ReleaseWatch:
                        Finish("Passed", "Selected stage and release observed with device reason 0x00000000.");
                        break;
                }
            }
            catch (Exception e)
            {
                Finish("Failed", e.ToString());
            }
        }

        private void Allocate(RenderTexture eye, float now)
        {
            if (eye == null || !eye.IsCreated())
                throw new InvalidOperationException("The headset eye texture was unavailable before testing.");

            Mark($"HEADSET eye={eye.width}x{eye.height} msaa={eye.antiAliasing}");
            Mark("BEFORE setup: eye.GetNativeTexturePtr");
            IntPtr eyeResource = eye.GetNativeTexturePtr();
            Mark($"RETURNED setup: eye.GetNativeTexturePtr valid={eyeResource != IntPtr.Zero}");
            device = new D3D11DeviceStatus();
            Mark("BEFORE setup: ID3D11DeviceChild.GetDevice");
            device.Attach(eyeResource);
            Mark("RETURNED setup: ID3D11DeviceChild.GetDevice");
            Mark("BEFORE setup: ID3D11Device.GetDeviceRemovedReason");
            CheckDevice();
            Mark("RETURNED setup: initial device reason=0x00000000");

            string step = stage == Stage.Target ? "stage" : "setup";
            Mark($"BEFORE {step}: new RenderTexture");
            target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32)
            {
                name = "MuckVR Spectator Diagnostic Target",
                antiAliasing = 1
            };
            Mark($"RETURNED {step}: new RenderTexture");
            Mark($"BEFORE {step}: RenderTexture.Create");
            bool created = target.Create();
            Mark($"RETURNED {step}: RenderTexture.Create result={created}");
            CheckDevice();
            if (!created)
                throw new InvalidOperationException("RenderTexture.Create returned false.");
            Watch(Phase.TargetWatch, now, stage == Stage.Target ? StageWatchSeconds : SetupWatchSeconds, "target allocation");
        }

        private void RenderCamera(float now, Pose headset, float near, float far, int worldMask, int uiMask,
            CameraClearFlags worldClear, Color background)
        {
            bool overlay = stage == Stage.Overlay;
            Mark("BEFORE setup: create and configure mono " + stage + " camera");
            var go = new GameObject("MuckVR Diagnostic " + stage + " Camera");
            camera = go.AddComponent<Camera>();
            camera.enabled = false;
            camera.renderingPath = RenderingPath.Forward;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.clearFlags = overlay ? CameraClearFlags.Depth : worldClear;
            camera.backgroundColor = background;
            camera.cullingMask = overlay ? uiMask : worldMask;
            camera.useOcclusionCulling = !overlay;
            camera.transform.SetPositionAndRotation(headset.position, headset.rotation);
            camera.nearClipPlane = near;
            camera.farClipPlane = far;
            camera.fieldOfView = fov;
            camera.projectionMatrix = Matrix4x4.Perspective(fov, (float)width / height, near, far);
            Mark($"RETURNED setup: camera configured mask=0x{camera.cullingMask:X8} clear={camera.clearFlags} clip={near:F3}..{far:F3}");
            Mark("BEFORE setup: Camera.targetTexture assignment");
            camera.targetTexture = target;
            Mark("RETURNED setup: Camera.targetTexture assignment");
            CheckDevice();
            Mark($"BEFORE stage: Camera.Render ({stage})");
            camera.Render();
            Mark($"RETURNED stage: Camera.Render ({stage})");
            CheckDevice();
            Watch(Phase.StageWatch, now, StageWatchSeconds, stage + " render");
        }

        private void InitializePresentTarget(float now)
        {
            RenderTexture previous = RenderTexture.active;
            try
            {
                Mark("BEFORE setup: RenderTexture.active assignment");
                RenderTexture.active = target;
                Mark("RETURNED setup: RenderTexture.active assignment");
                Mark("BEFORE setup: GL.Clear black present target");
                GL.Clear(true, true, Color.black);
                Mark("RETURNED setup: GL.Clear black present target");
                Mark("BEFORE setup: restore RenderTexture.active");
            }
            finally
            {
                RenderTexture.active = previous;
            }
            Mark("RETURNED setup: restore RenderTexture.active");
            CheckDevice();
            Watch(Phase.ClearWatch, now, SetupWatchSeconds, "present target clear");
        }

        internal bool TryPresent(Rect window)
        {
            if (!Active || phase != Phase.AwaitingRepaint || window.width <= 0f || window.height <= 0f)
                return false;

            try
            {
                CheckDevice();
                Mark("BEFORE stage: GUI.DrawTexture (Present)");
                GUI.DrawTexture(window, target, ScaleMode.ScaleAndCrop, false);
                Mark("RETURNED stage: GUI.DrawTexture (Present)");
                CheckDevice();
                Watch(Phase.StageWatch, Time.unscaledTime, StageWatchSeconds, "desktop presentation");
                return true;
            }
            catch (Exception e)
            {
                Finish("Failed", e.ToString());
                return false;
            }
        }

        private void Release(float now)
        {
            Mark("BEFORE cleanup: detach and destroy diagnostic camera");
            DestroyCamera();
            Mark("RETURNED cleanup: detach and destroy diagnostic camera");
            Mark("BEFORE cleanup: RenderTexture.Release");
            target.Release();
            Mark("RETURNED cleanup: RenderTexture.Release");
            UnityEngine.Object.Destroy(target);
            target = null;
            CheckDevice();
            Watch(Phase.ReleaseWatch, now, ReleaseWatchSeconds, "release");
        }

        private void DestroyCamera()
        {
            if (camera == null)
                return;
            if (!deviceLost)
                camera.targetTexture = null;
            UnityEngine.Object.Destroy(camera.gameObject);
            camera = null;
        }

        private void Watch(Phase next, float now, float seconds, string description)
        {
            phase = next;
            deadline = now + seconds;
            operationFrame = Time.frameCount;
            Mark($"OBSERVE {description} for {seconds:F0}s (GPU execution is asynchronous)");
        }

        private void CheckDevice()
        {
            int reason = device.ReadReason();
            if (reason == 0)
                return;
            deviceLost = true;
            throw new InvalidOperationException($"ID3D11Device.GetDeviceRemovedReason=0x{reason:X8} after {checkpoint}");
        }

        internal void Cancel(string why)
        {
            if (Active)
                Finish("Cancelled", why);
        }

        private void Mark(string message)
        {
            checkpoint = message;
            byte[] line = Encoding.UTF8.GetBytes($"{DateTime.UtcNow:O} frame={Time.frameCount} {message}\r\n");
            trace.Write(line, 0, line.Length);
            trace.Flush(true);
        }

        private void Finish(string result, string explanation)
        {
            Status = $"{result} · Run Camera Test";
            string summary = $"RESULT {result}: {explanation}";
            try
            {
                if (Active)
                    Mark(summary);
            }
            catch (IOException e)
            {
                MuckVRPlugin.PluginLogger?.LogWarning($"[Spectator diagnostic] Trace write failed: {e.Message}");
            }
            finally
            {
                trace?.Dispose();
                trace = null;
                DestroyCamera();
                if (target != null)
                    UnityEngine.Object.Destroy(target);
                target = null;
                device?.Dispose();
                device = null;
            }
            MuckVRPlugin.PluginLogger?.LogInfo($"[Spectator diagnostic] {summary} Log: {tracePath}");
        }
    }
}
