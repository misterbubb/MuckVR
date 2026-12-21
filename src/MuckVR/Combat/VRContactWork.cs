using System.Diagnostics;
using UnityEngine;

namespace MuckVR
{
    internal static class VRContactWork
    {
        internal enum Stage { None, Weight, Melee }
        private static readonly long[] total = new long[3], peak = new long[3];
        private static readonly int[] samples = new int[3];
        private static readonly int[] peakFrame = new int[3];

        internal static Sample Measure(Stage stage) => new Sample(stage, Stopwatch.GetTimestamp());

        internal readonly struct Sample : System.IDisposable
        {
            private readonly Stage stage;
            private readonly long started;

            internal Sample(Stage stage, long started)
            {
                this.stage = stage;
                this.started = started;
            }

            public void Dispose()
            {
                if (stage == Stage.None)
                    return;
                long time = Stopwatch.GetTimestamp() - started;
                int index = (int)stage;
                total[index] += time;
                if (time > peak[index])
                {
                    peak[index] = time;
                    peakFrame[index] = Time.frameCount;
                }
                samples[index]++;
            }
        }

        internal static string ReadAndReset()
        {
            string Format(Stage stage)
            {
                int i = (int)stage;
                double ms = 1000d / Stopwatch.Frequency;
                string formatted = $"{total[i] * ms / System.Math.Max(1, samples[i]):0.###}/{peak[i] * ms:0.###} ms";
                if (samples[i] > 0)
                    formatted += $" (peak frame {peakFrame[i]})";
                total[i] = peak[i] = 0;
                samples[i] = 0;
                return formatted;
            }
            string summary = $"held weight {Format(Stage.Weight)}, melee {Format(Stage.Melee)} (mean/peak per sample)";
            return summary;
        }
    }
}
