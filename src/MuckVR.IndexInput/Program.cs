using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Valve.VR;

namespace MuckVR
{
    internal static class Program
    {
        private const string AppKey = "com.mrbub.muckvr.indexinput";
        private static readonly uint SetSize = (uint)Marshal.SizeOf(typeof(VRActiveActionSet_t));
        private static readonly uint ActionSize = (uint)Marshal.SizeOf(typeof(InputSkeletalActionData_t));
        private static readonly uint OriginSize = (uint)Marshal.SizeOf(typeof(InputOriginInfo_t));
        private static readonly uint EventSize = (uint)Marshal.SizeOf(typeof(VREvent_t));

        private static int Main(string[] args)
        {
            if (args.Length != 1 || args[0] != "--stream-fingers" || !Console.IsInputRedirected || !Console.IsOutputRedirected)
                return 2;

            using (var stop = new ManualResetEvent(false))
            {
                // An EOF also stops the companion if Muck crashes.
                new Thread(() => WaitForParent(stop)) { IsBackground = true }.Start();
                try
                {
                    var error = EVRInitError.None;
                    CVRSystem system = OpenVR.Init(ref error, EVRApplicationType.VRApplication_Overlay);
                    if (system == null || error != EVRInitError.None)
                        throw new InvalidOperationException($"OpenVR overlay initialization returned {error}.");

                    try
                    {
                        CVRApplications apps = OpenVR.Applications;
                        if (apps == null)
                            throw new InvalidOperationException("SteamVR did not expose its applications interface.");

                        string manifest = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "index_input.vrmanifest");
                        Require(apps.AddApplicationManifest(manifest, true), "registering the temporary Index client");
                        try
                        {
                            Identify(apps);
                            StreamFingers(system, OpenVR.Input, stop);
                        }
                        finally
                        {
                            apps.RemoveApplicationManifest(manifest);
                        }
                    }
                    finally
                    {
                        OpenVR.Shutdown();
                    }
                    return 0;
                }
                catch (Exception e)
                {
                    if (stop.WaitOne(0))
                        return 0;
                    Console.Error.WriteLine(e.Message);
                    return 1;
                }
            }
        }

        private static void WaitForParent(ManualResetEvent stop)
        {
            try { Console.OpenStandardInput().ReadByte(); }
            catch (IOException) { }
            try { stop.Set(); }
            catch (ObjectDisposedException) { }
        }

        private static void Identify(CVRApplications apps)
        {
            using (Process process = Process.GetCurrentProcess())
            {
                uint pid = (uint)process.Id;
                Require(apps.IdentifyApplication(pid, AppKey), "identifying the Index client");
                var key = new StringBuilder((int)OpenVR.k_unMaxApplicationKeyLength);
                Require(apps.GetApplicationKeyByProcessId(pid, key, (uint)key.Capacity), "checking the Index client identity");
                if (!string.Equals(key.ToString(), AppKey, StringComparison.Ordinal))
                    throw new InvalidOperationException("SteamVR assigned the Index client an unexpected application key.");
            }
        }

        private static void StreamFingers(CVRSystem system, CVRInput input, ManualResetEvent stop)
        {
            if (input == null)
                throw new InvalidOperationException("SteamVR did not expose its action input interface.");

            string manifest = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "actions.json");
            Require(input.SetActionManifestPath(manifest), "loading the Index action manifest");
            ulong actionSet = 0, left = 0, right = 0;
            Require(input.GetActionSetHandle("/actions/fingers", ref actionSet), "opening the finger action set");
            Require(input.GetActionHandle("/actions/fingers/in/left", ref left), "opening the left skeleton action");
            Require(input.GetActionHandle("/actions/fingers/in/right", ref right), "opening the right skeleton action");
            var sets = new[] { new VRActiveActionSet_t { ulActionSet = actionSet } };

            EVRInputError lastError = EVRInputError.None;
            using (var output = new BinaryWriter(new BufferedStream(Console.OpenStandardOutput())))
            {
                while (!stop.WaitOne(0) && !QuitRequested(system))
                {
                    EVRInputError error = input.UpdateActionState(sets, SetSize);
                    if (error != EVRInputError.None && error != lastError)
                        Console.Error.WriteLine($"Updating Index skeleton actions returned {error}.");
                    lastError = error;
                    output.Write(VRIndexFingerSample.Now);
                    (error == EVRInputError.None ? Read(input, left) : VRIndexFingerSample.Unavailable).Write(output);
                    (error == EVRInputError.None ? Read(input, right) : VRIndexFingerSample.Unavailable).Write(output);
                    output.Flush();
                    stop.WaitOne(TimeSpan.FromSeconds(1d / 120d));
                }
            }
        }

        private static VRIndexFingerSample Read(CVRInput input, ulong action)
        {
            InputSkeletalActionData_t state = default;
            InputOriginInfo_t origin = default;
            EVRSkeletalTrackingLevel tracking = EVRSkeletalTrackingLevel.VRSkeletalTracking_Estimated;
            VRSkeletalSummaryData_t curls = default;
            if (input.GetSkeletalActionData(action, ref state, ActionSize) != EVRInputError.None || !state.bActive ||
                state.activeOrigin == OpenVR.k_ulInvalidInputValueHandle ||
                input.GetOriginTrackedDeviceInfo(state.activeOrigin, ref origin, OriginSize) != EVRInputError.None ||
                origin.trackedDeviceIndex >= OpenVR.k_unMaxTrackedDeviceCount ||
                input.GetSkeletalTrackingLevel(action, ref tracking) != EVRInputError.None ||
                tracking < EVRSkeletalTrackingLevel.VRSkeletalTracking_Partial ||
                input.GetSkeletalSummaryData(action, EVRSummaryType.FromDevice, ref curls) != EVRInputError.None)
                return VRIndexFingerSample.Unavailable;

            // OpenVR's EVRFinger order is thumb, index, middle, ring, pinky.
            return new VRIndexFingerSample((int)origin.trackedDeviceIndex, curls.flFingerCurl0,
                curls.flFingerCurl1, curls.flFingerCurl2, curls.flFingerCurl3, curls.flFingerCurl4);
        }

        private static bool QuitRequested(CVRSystem system)
        {
            VREvent_t next = default;
            while (system.PollNextEvent(ref next, EventSize))
            {
                if (next.eventType == (uint)EVREventType.VREvent_Quit)
                {
                    system.AcknowledgeQuit_Exiting();
                    return true;
                }
            }
            return false;
        }

        private static void Require(EVRInputError error, string operation)
        {
            if (error != EVRInputError.None)
                throw new InvalidOperationException($"SteamVR returned {error} while {operation}.");
        }

        private static void Require(EVRApplicationError error, string operation)
        {
            if (error != EVRApplicationError.None)
                throw new InvalidOperationException($"SteamVR returned {error} while {operation}.");
        }
    }
}
