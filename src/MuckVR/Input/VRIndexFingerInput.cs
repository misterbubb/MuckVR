using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using MuckVR.Diagnostics;

namespace MuckVR
{
    // SteamVR disables GetControllerState for a client that registers an action manifest.
    // The companion owns skeletal actions while Muck keeps its existing button bindings.
    internal sealed class VRIndexFingerInput : IDisposable
    {
        private const ulong MaxSampleAgeMs = 250;
        private readonly object sampleLock = new object();
        private Process process;
        private ulong sampledAt;
        private VRIndexFingerSample leftSample, rightSample;
        private string pendingError;
        private bool started;

        internal void Poll(bool indexConnected, string dataPath)
        {
            string error = Interlocked.Exchange(ref pendingError, null);
            if (error != null)
                VRDiag.Warn(DiagCat.Input, $"Index finger input: {error}");

            if (process != null && process.HasExited)
            {
                VRDiag.Info(DiagCat.Input, $"Index finger reader exited with code {process.ExitCode}.");
                Close();
            }
            if (!indexConnected)
            {
                if (process == null)
                    started = false;
                return;
            }
            if (started)
                return;

            started = true;
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(typeof(VRIndexFingerInput).Assembly.Location),
                    "MuckVR.IndexInput", "MuckVR.IndexInput.exe");
                if (!File.Exists(path))
                    throw new FileNotFoundException("MuckVR.IndexInput.exe is missing beside the mod.");

                var start = new ProcessStartInfo(path, "--stream-fingers")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetDirectoryName(path),
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                // The preloader installs the native library in one of these two locations.
                string native = Path.Combine(dataPath, "Plugins");
                start.EnvironmentVariables["PATH"] = Path.Combine(native, "x86_64") + Path.PathSeparator + native +
                    Path.PathSeparator + start.EnvironmentVariables["PATH"];
                start.EnvironmentVariables.Remove("SteamAppId");
                start.EnvironmentVariables.Remove("SteamGameId");
                start.EnvironmentVariables.Remove("SteamOverlayGameId");
                process = new Process { StartInfo = start };
                process.ErrorDataReceived += (_, line) =>
                {
                    if (!string.IsNullOrEmpty(line.Data))
                        Interlocked.Exchange(ref pendingError, line.Data);
                };
                process.Start();
                process.BeginErrorReadLine();
                Stream output = process.StandardOutput.BaseStream;
                new Thread(() => Read(output)) { IsBackground = true, Name = "MuckVR Index finger samples" }.Start();
                VRDiag.Info(DiagCat.Input, "Started SteamVR Index finger reader. Legacy MuckVR controller input remains active.");
            }
            catch (Exception exception)
            {
                Close();
                VRDiag.Warn(DiagCat.Input, $"Index finger reader could not start: {exception.Message}");
            }
        }

        private void Read(Stream output)
        {
            try
            {
                using (var reader = new BinaryReader(output))
                {
                    while (true)
                    {
                        ulong timestamp = reader.ReadUInt64();
                        VRIndexFingerSample left = VRIndexFingerSample.Read(reader);
                        VRIndexFingerSample right = VRIndexFingerSample.Read(reader);
                        lock (sampleLock)
                        {
                            sampledAt = timestamp;
                            leftSample = left;
                            rightSample = right;
                        }
                    }
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }

        internal bool TryGet(bool left, int index, out VRIndexFingerSample sample)
        {
            lock (sampleLock)
            {
                sample = left ? leftSample : rightSample;
                ulong now = VRIndexFingerSample.Now;
                return sampledAt > 0 && now >= sampledAt && now - sampledAt <= MaxSampleAgeMs && sample.Matches(index);
            }
        }

        private void Close()
        {
            if (process == null)
                return;
            try { process.StandardInput.Close(); }
            catch (InvalidOperationException) { }
            catch (IOException) { }
            process.Dispose();
            process = null;
        }

        public void Dispose() => Close();
    }
}
