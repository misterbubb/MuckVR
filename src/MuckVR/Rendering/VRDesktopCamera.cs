using System;
using System.IO;
using MuckVR.Diagnostics;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MuckVR
{
    internal sealed class VRDesktopCamera
    {
        private enum Phase { AllocationWatch, FirstPresentation, SingleFrameWatch, Trial, Recording }

        private const float AllocationSeconds = 3f;
        private const float SingleFrameSeconds = 1f;
        private const float TrialSeconds = 5f;
        private const float RepaintTimeout = 5f;
        private const float FrameInterval = 1f / 30f;
        private const int MaxTargetEdge = 1920;
        private const int PixelBudget = 1920 * 1080;
        private const string ActiveLogName = "RecordingCamera.active.log";

        internal readonly struct Frame
        {
            internal readonly Pose Head;
            internal readonly float Near, Far;
            internal readonly int WorldMask, UiMask, ObstacleMask;
            internal readonly CameraClearFlags Clear;
            internal readonly Color Background;

            internal Frame(Pose head, float near, float far, int worldMask, int uiMask, int obstacleMask,
                CameraClearFlags clear, Color background)
            {
                Head = head;
                Near = near;
                Far = far;
                WorldMask = worldMask;
                UiMask = uiMask;
                ObstacleMask = obstacleMask;
                Clear = clear;
                Background = background;
            }
        }

        private readonly string folder;
        private StreamWriter trace;
        private string checkpoint;
        private D3D11DeviceStatus device;
        private Camera worldCamera, uiCamera;
        private RenderTexture target;
        private Phase phase;
        private double deadline, nextFrame, lastPresent;
        private int renderedFrames, presentedFrames, lastPresentedFrame;
        private Pose smoothed;
        private bool hasPose, hasFrame, canPresent, deviceLost;

        internal bool Running => trace != null;

        internal VRDesktopCamera(string folder) => this.folder = folder;

        internal bool RecoverInterruptedRun()
        {
            if (!File.Exists(Path.Combine(folder, ActiveLogName)))
                return false;
            Archive("interrupted");
            return true;
        }

        internal void AfterEyeFrame(IntPtr eyeResource, Frame view, double now, float elapsed,
            int width, int height, int fov, int rotationMs, int positionMs)
        {
            if (width <= 0 || height <= 0)
            {
                Suspend();
                return;
            }

            try
            {
                if (!Running)
                {
                    if (eyeResource != IntPtr.Zero)
                        Begin(eyeResource, now, width, height);
                    return;
                }

                CheckDevice();
                canPresent = hasFrame;
                UpdatePose(view.Head, elapsed, rotationMs, positionMs);
                switch (phase)
                {
                    case Phase.AllocationWatch:
                        if (now < deadline)
                            return;
                        Render(view, fov, true);
                        phase = Phase.FirstPresentation;
                        deadline = now + RepaintTimeout;
                        return;
                    case Phase.FirstPresentation:
                        if (now >= deadline)
                            throw new InvalidOperationException("No desktop repaint arrived for the combined frame.");
                        return;
                    case Phase.SingleFrameWatch:
                        if (now < deadline)
                            return;
                        Mark("Combined frame passed. Starting the five-second trial at 30 FPS.");
                        phase = Phase.Trial;
                        deadline = now + TrialSeconds;
                        nextFrame = now;
                        break;
                    case Phase.Trial:
                        if (now >= deadline && presentedFrames > 1 && now - lastPresent < RepaintTimeout)
                        {
                            Mark($"Trial passed with {renderedFrames} rendered and {presentedFrames} presented frames. Continuing at 30 FPS.");
                            phase = Phase.Recording;
                        }
                        break;
                }

                // A minimized or undisplayed window should not spend GPU time
                // rendering frames nobody can present. A repaint resumes it.
                if (now < nextFrame || now - lastPresent >= RepaintTimeout)
                    return;
                nextFrame = now - nextFrame >= FrameInterval ? now + FrameInterval : nextFrame + FrameInterval;
                Render(view, fov, false);
            }
            catch (Exception error)
            {
                Fail(error);
            }
        }

        internal bool TryPresent(Rect window, double now)
        {
            if (!canPresent || target == null || window.width <= 0f || window.height <= 0f)
                return false;

            try
            {
                CheckDevice();
                if (!target.IsCreated())
                    throw new InvalidOperationException("The recording target was lost.");
                bool first = phase == Phase.FirstPresentation;
                if (first)
                    Mark("BEFORE first desktop presentation");
                if (Mathf.Abs(window.width * target.height - window.height * target.width) > target.width)
                    GUI.DrawTexture(window, Texture2D.blackTexture, ScaleMode.StretchToFill, false);
                GUI.DrawTexture(window, target, ScaleMode.ScaleToFit, false);
                lastPresent = now;
                if (lastPresentedFrame != renderedFrames)
                {
                    lastPresentedFrame = renderedFrames;
                    presentedFrames++;
                }

                if (first)
                {
                    Mark("RETURNED first desktop presentation");
                    CheckDevice();
                    phase = Phase.SingleFrameWatch;
                    deadline = now + SingleFrameSeconds;
                }

                return true;
            }
            catch (Exception error)
            {
                Fail(error);
                return deviceLost;
            }
        }

        internal void Suspend()
        {
            canPresent = false;
            ResetPose();
        }

        internal void ResetPose() => hasPose = false;

        private void Begin(IntPtr eyeResource, double now, int width, int height)
        {
            Directory.CreateDirectory(folder);
            trace = new StreamWriter(new FileStream(Path.Combine(folder, ActiveLogName),
                FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough));
            deviceLost = false;
            renderedFrames = presentedFrames = lastPresentedFrame = 0;
            Vector2Int size = TargetSize(width, height);
            Mark($"Starting D3D11 recording in Unity {Application.unityVersion}. " +
                $"Window {width}x{height}. Target {size.x}x{size.y}, ARGB32, 24-bit depth, no MSAA.");
            device = new D3D11DeviceStatus();
            device.Attach(eyeResource);
            CheckDevice();

            Mark("BEFORE target creation");
            target = new RenderTexture(size.x, size.y, 24, RenderTextureFormat.ARGB32)
            {
                name = "MuckVR Recording",
                antiAliasing = 1
            };
            if (!target.Create())
                throw new InvalidOperationException("RenderTexture.Create returned false.");
            Mark("RETURNED target creation");
            CheckDevice();
            phase = Phase.AllocationWatch;
            deadline = now + AllocationSeconds;
        }

        internal static Vector2Int TargetSize(int width, int height)
        {
            float scale = Mathf.Min(1f, (float)MaxTargetEdge / Mathf.Max(width, height),
                Mathf.Sqrt((float)PixelBudget / width / height));
            return new Vector2Int(Mathf.Max(1, Mathf.FloorToInt(width * scale)), Mathf.Max(1, Mathf.FloorToInt(height * scale)));
        }

        private void UpdatePose(Pose head, float elapsed, int rotationMs, int positionMs)
        {
            smoothed = hasPose
                ? new Pose(Vector3.Lerp(smoothed.position, head.position, VRDesktopFraming.Blend(elapsed, positionMs)),
                    Quaternion.Slerp(smoothed.rotation, head.rotation, VRDesktopFraming.Blend(elapsed, rotationMs)))
                : head;
            hasPose = true;
        }

        private void Render(Frame view, int fov, bool first)
        {
            if (!target.IsCreated())
                throw new InvalidOperationException("The recording target was lost.");
            if (first)
            {
                Mark($"BEFORE recording camera setup with {fov}° vertical FOV");
                worldCamera = CreateCamera("MuckVR Recording World", true);
                uiCamera = CreateCamera("MuckVR Recording UI", false);
            }

            Vector3 offset = smoothed.position - view.Head.position;
            float distance = offset.magnitude;
            Vector3 position = smoothed.position;
            if (distance > 0f && Physics.SphereCast(view.Head.position, view.Near, offset / distance,
                out RaycastHit wall, distance, view.ObstacleMask, QueryTriggerInteraction.Ignore))
                position = view.Head.position + offset * (wall.distance / distance);

            worldCamera.clearFlags = view.Clear == CameraClearFlags.Skybox ? view.Clear : CameraClearFlags.SolidColor;
            worldCamera.backgroundColor = view.Background;
            Prepare(worldCamera, position, smoothed.rotation, view, view.WorldMask, fov);
            Prepare(uiCamera, position, smoothed.rotation, view, view.UiMask, fov);

            RenderTexture previous = RenderTexture.active;
            try
            {
                Draw(worldCamera, "world", first);
                Draw(uiCamera, "UI", first);
            }
            finally
            {
                if (!deviceLost && RenderTexture.active != previous)
                    RenderTexture.active = previous;
            }
            renderedFrames++;
            canPresent = hasFrame = true;
        }

        private void Draw(Camera camera, string layer, bool first)
        {
            if (first)
                Mark($"BEFORE first {layer} render into the shared target");
            else
                checkpoint = layer + " render";
            camera.Render();
            if (first)
                Mark($"RETURNED first {layer} render");
            CheckDevice();
        }

        private Camera CreateCamera(string name, bool world)
        {
            Camera camera = new GameObject(name).AddComponent<Camera>();
            camera.enabled = false;
            camera.renderingPath = RenderingPath.Forward;
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.allowHDR = false;
            camera.allowMSAA = false;
            camera.useOcclusionCulling = world;
            camera.clearFlags = world ? CameraClearFlags.Skybox : CameraClearFlags.Depth;
            camera.targetTexture = target;
            camera.aspect = (float)target.width / target.height;
            return camera;
        }

        private static void Prepare(Camera camera, Vector3 position, Quaternion rotation, Frame view, int mask, int fov)
        {
            camera.transform.SetPositionAndRotation(position, rotation);
            camera.nearClipPlane = view.Near;
            camera.farClipPlane = view.Far;
            camera.fieldOfView = Mathf.Clamp(fov, VRDesktopFraming.MinFov, VRDesktopFraming.MaxFov);
            camera.cullingMask = mask;
        }

        private void CheckDevice()
        {
            int reason = device.ReadReason();
            if (reason == 0)
                return;
            deviceLost = true;
            throw new InvalidOperationException($"Direct3D device status 0x{reason:X8} after {checkpoint}.");
        }

        private void Fail(Exception error)
        {
            MuckVRPlugin.PluginLogger?.LogWarning($"[Recording camera] Returning to stabilized view: {error.Message}");
            try
            {
                Stop(error.ToString(), "failed");
            }
            finally
            {
                if (MuckVRPlugin.DesktopView.Value == VRDesktopView.Recording)
                    MuckVRPlugin.DesktopView.Value = VRDesktopView.Stabilized;
            }
        }

        internal void Stop(string reason, string outcome = "stopped")
        {
            Suspend();
            hasFrame = false;
            if (!Running)
                return;

            try
            {
                Mark($"Ending recording path ({outcome}). {reason}");
                DestroyCamera(worldCamera);
                DestroyCamera(uiCamera);
                if (target != null)
                    Object.Destroy(target);
                Mark("Recording cameras and target queued for destruction.");
            }
            finally
            {
                worldCamera = uiCamera = null;
                target = null;
                device?.Dispose();
                device = null;
                trace.Dispose();
                trace = null;
            }
            Archive(outcome);
        }

        private void DestroyCamera(Camera camera)
        {
            if (camera == null)
                return;
            if (!deviceLost)
                camera.targetTexture = null;
            Object.Destroy(camera.gameObject);
        }

        private void Mark(string message)
        {
            checkpoint = message;
            try
            {
                trace.WriteLine($"{DateTime.UtcNow:O} frame={Time.frameCount} {message}");
                trace.Flush();
                ((FileStream)trace.BaseStream).Flush(true);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                MuckVRPlugin.PluginLogger?.LogWarning($"[Recording camera] Trace write failed: {error.Message}");
            }
        }

        private void Archive(string outcome)
        {
            string active = Path.Combine(folder, ActiveLogName);
            try
            {
                string archived = Path.Combine(folder, $"RecordingCamera_{DateTime.UtcNow:yyyyMMdd_HHmmss_fffffff}_{outcome}.log");
                File.Move(active, archived);
                MuckVRPlugin.PluginLogger?.LogInfo($"[Recording camera] Trace: {archived}");
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                MuckVRPlugin.PluginLogger?.LogWarning($"[Recording camera] Could not archive the trace: {error.Message}");
            }
        }
    }
}
