using System;
using UnityEngine;
using MuckVR.Diagnostics;

namespace MuckVR
{
    /// <summary>Presents the VR view or the independent recording target in Muck's window.</summary>
    public class VRDesktopMirror : MonoBehaviour
    {
        public RenderTexture source;
        private readonly VRDesktopFraming framing = new VRDesktopFraming();
        private VRDesktopCamera recording;
        internal VRSpectatorDiagnostic Diagnostic { get; set; }
        internal bool RecordingActive => recording?.Running == true;

        internal void InitializeRecording(string logFolder)
        {
            recording = new VRDesktopCamera(logFolder);
            if (recording.RecoverInterruptedRun() && MuckVRPlugin.DesktopView.Value == VRDesktopView.Recording)
            {
                MuckVRPlugin.DesktopView.Value = VRDesktopView.Stabilized;
                MuckVRPlugin.PluginLogger?.LogWarning("[Recording camera] The last run ended without a clean shutdown. Starting in Stabilized view.");
            }
        }

        internal void PresentEye(Matrix4x4 projection, Quaternion rotation) =>
            framing.Present(projection, rotation, Time.unscaledDeltaTime, MuckVRPlugin.DesktopRotationSmoothing.Value);

        internal void UpdateRecording(IntPtr eyeResource, VRDesktopCamera.Frame view, bool ready)
        {
            if (recording == null)
                return;
            if (MuckVRPlugin.DesktopView.Value != VRDesktopView.Recording)
            {
                StopRecording("Desktop view changed.");
                return;
            }
            if (!D3D11DeviceStatus.Supported)
            {
                MuckVRPlugin.DesktopView.Value = VRDesktopView.Stabilized;
                MuckVRPlugin.PluginLogger?.LogWarning("[Recording camera] Recording requires Direct3D 11. Using Stabilized view.");
                return;
            }
            if (!ready || Diagnostic?.Active == true)
            {
                recording.Suspend();
                return;
            }
            recording.AfterEyeFrame(eyeResource, view, Time.unscaledTime, Time.unscaledDeltaTime,
                Screen.width, Screen.height, MuckVRPlugin.DesktopFov.Value,
                MuckVRPlugin.DesktopRotationSmoothing.Value, MuckVRPlugin.DesktopPositionSmoothing.Value);
        }

        internal void ResetFraming()
        {
            framing.Reset();
            recording?.ResetPose();
        }

        internal void StopRecording(string reason) => recording?.Stop(reason);

        private void OnDisable() => StopRecording("The desktop mirror was disabled.");

        private void OnGUI()
        {
            if (source == null || Event.current == null || Event.current.type != EventType.Repaint || VRLoadFreeze.Active)
                return;

            Rect window = new Rect(0f, 0f, Screen.width, Screen.height);
            if (Diagnostic?.TryPresent(window) == true)
                return;

            VRDesktopView mode = MuckVRPlugin.DesktopView?.Value ?? VRDesktopView.EyeMirror;
            if (mode == VRDesktopView.Recording && recording?.TryPresent(window, Time.unscaledTime) == true)
                return;
            if (mode != VRDesktopView.EyeMirror && window.height > 0f &&
                framing.TryGetCrop(window.width / window.height, MuckVRPlugin.DesktopFov.Value, out Rect uv))
                GUI.DrawTextureWithTexCoords(window, source, uv, false);
            else
                GUI.DrawTexture(window, source, ScaleMode.ScaleAndCrop, false);
        }
    }
}
