using System;
using System.Diagnostics;
using UnityEngine;
using Valve.VR;

namespace MuckVR.Diagnostics
{
    internal sealed class VRFrameTiming
    {
        private static readonly double MillisecondsPerTick = 1000d / Stopwatch.Frequency;
        private long started, previousStart, interval, nextReport;
        private double slowThresholdMs = 25d;
        internal long PoseWait, Draw, TextureSync, SubmitLeft, SubmitRight;

        internal void SetRefreshRate(float hz)
        {
            if (hz > 0f && !float.IsInfinity(hz))
                slowThresholdMs = 2000d / hz; // Two headset frame periods.
        }

        internal void Reset()
        {
            started = previousStart = interval = nextReport = 0;
        }

        internal void Begin()
        {
            if (!VRDiag.Enabled(DiagCat.Perf))
            {
                Reset();
                return;
            }
            started = Stopwatch.GetTimestamp();
            interval = previousStart != 0 ? started - previousStart : 0;
            previousStart = started;
            PoseWait = Draw = TextureSync = SubmitLeft = SubmitRight = 0;
        }

        internal long Timestamp() => started != 0 ? Stopwatch.GetTimestamp() : 0;
        internal long Elapsed(long mark) => mark != 0 ? Stopwatch.GetTimestamp() - mark : 0;

        internal void End(EVRCompositorError poseResult)
        {
            if (started == 0)
                return;
            long now = Stopwatch.GetTimestamp();
            long elapsed = now - started;
            if (now >= nextReport && Math.Max(elapsed, interval) * MillisecondsPerTick >= slowThresholdMs)
            {
                nextReport = now + Stopwatch.Frequency;
                VRDiag.Info(DiagCat.Perf, $"[VR Frame] {Ms(interval)} ms since previous loop; current loop {Ms(elapsed)} ms " +
                    $"(pose {Ms(PoseWait)} [{poseResult}], eye camera calls {Ms(Draw)}, texture sync {Ms(TextureSync)}, " +
                    $"submit L/R {Ms(SubmitLeft)}/{Ms(SubmitRight)}). Focused: {Application.isFocused}. " +
                    $"Latest compositor sample: {PerfMonitor.CompositorTiming()}.");
            }
            started = 0;
        }

        private static string Ms(long ticks) => (ticks * MillisecondsPerTick).ToString("0.##");
    }
}
