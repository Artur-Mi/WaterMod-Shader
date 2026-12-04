using System;
using SharpDX.Direct3D11;
using VRage.Render11.RenderContext;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// GPU time of the sea pass (M5) from D3D11 timestamp queries. The game's own
/// <c>MyRenderContext.BeginProfilingBlock</c> is <c>[Conditional]</c> and compiled out of release builds,
/// so it records nothing. Queries are issued on the context the pass is recorded on (often the transparent
/// stage's deferred context on a worker thread; D3D11 allows Begin/End there) and read back without
/// flushing on the immediate context, on the render thread, after that context was executed
/// (postfix on <c>MyTransparentRendering.ConsumeWork</c>). A few frames of latency, never a stall.
/// </summary>
public static class GpuTimer
{
    private const int Slots = 8;
    private static double ReportSeconds => Config.Current.CostSweep ? 3.0 : 5.0;

    private sealed class Slot
    {
        public Query Disjoint, Start, End, VolumeStart, VolumeEnd;
        public bool HasVolume;
        public volatile int State; // 0 free, 1 recorded (not yet executed), 2 submitted
        public int Width, Height;
    }

    private static readonly Slot[] slots = new Slot[Slots];
    private static int next;
    private static Slot recording;
    private static bool broken;

    // Rolling statistics, render thread only.
    private static double sum, max;
    private static int count, disjointFrames;
    private static double volumeSum, volumeMax;
    private static int volumeCount;
    private static long windowStart;
    private static int lastWidth, lastHeight;

    /// <summary>Last reported average in ms (0 until a report), for anyone who wants to show it.</summary>
    public static volatile float LastAverageMs;

    public static void Begin(MyRenderContext rc)
    {
        recording = null;
        if (broken || !Config.Current.GpuTiming)
            return;
        try
        {
            var slot = slots[next];
            if (slot == null)
            {
                var device = MyRender11.DeviceInstance;
                slot = slots[next] = new Slot
                {
                    Disjoint = new Query(device, new QueryDescription { Type = QueryType.TimestampDisjoint }),
                    Start = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                    End = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                    VolumeStart = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                    VolumeEnd = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                };
            }
            if (slot.State != 0)
                return; // all slots still in flight: skip this frame
            next = (next + 1) % Slots;
            var size = MyRender11.ResolutionI;
            slot.Width = size.X;
            slot.Height = size.Y;
            slot.HasVolume = false;
            rc.Begin(slot.Disjoint);
            rc.End(slot.Start);
            recording = slot;
        }
        catch (Exception e)
        {
            broken = true;
            Log.Error(e, "GPU timing failed; timing switched off");
        }
    }

    /// <summary>End of the sea surface pass. The bracket stays open for the underwater pass until <see cref="Finish"/>.</summary>
    public static void End(MyRenderContext rc)
    {
        var slot = recording;
        if (slot == null)
            return;
        rc.End(slot.End);
    }

    /// <summary>Underwater volume pass (M6), timed on its own inside the same disjoint bracket.</summary>
    public static void VolumeBegin(MyRenderContext rc)
    {
        var slot = recording;
        if (slot == null)
            return;
        rc.End(slot.VolumeStart);
    }

    public static void VolumeEnd(MyRenderContext rc)
    {
        var slot = recording;
        if (slot == null)
            return;
        rc.End(slot.VolumeEnd);
        slot.HasVolume = true;
    }

    public static void Finish(MyRenderContext rc)
    {
        var slot = recording;
        recording = null;
        if (slot == null)
            return;
        rc.End(slot.Disjoint);
        slot.State = 1;
    }

    /// <summary>Render thread, after the context holding the queries was executed on the immediate context.</summary>
    public static void Collect()
    {
        if (broken)
            return;
        try
        {
            var rc = MyRender11.RC;
            foreach (var slot in slots)
            {
                if (slot == null || slot.State == 0)
                    continue;
                if (slot.State == 1)
                {
                    slot.State = 2; // executed by now; read from the next frame on
                    continue;
                }
                if (!rc.GetData(slot.Disjoint, AsynchronousFlags.DoNotFlush, out QueryDataTimestampDisjoint d))
                    continue;
                if (!rc.GetData(slot.Start, AsynchronousFlags.DoNotFlush, out long t0) ||
                    !rc.GetData(slot.End, AsynchronousFlags.DoNotFlush, out long t1))
                    continue;
                slot.State = 0;
                if (d.Disjoint || d.Frequency <= 0)
                {
                    disjointFrames++;
                    continue;
                }
                double ms = (t1 - t0) * 1000.0 / d.Frequency;
                if (ms < 0 || ms > 1000)
                    continue;
                if (slot.HasVolume &&
                    rc.GetData(slot.VolumeStart, AsynchronousFlags.DoNotFlush, out long v0) &&
                    rc.GetData(slot.VolumeEnd, AsynchronousFlags.DoNotFlush, out long v1))
                {
                    double vms = (v1 - v0) * 1000.0 / d.Frequency;
                    if (vms >= 0 && vms < 1000)
                    {
                        volumeSum += vms;
                        volumeMax = Math.Max(volumeMax, vms);
                        volumeCount++;
                    }
                }
                sum += ms;
                max = Math.Max(max, ms);
                count++;
                lastWidth = slot.Width;
                lastHeight = slot.Height;
            }
            Report();
        }
        catch (Exception e)
        {
            broken = true;
            Log.Error(e, "GPU timing readback failed; timing switched off");
        }
    }

    private static void Report()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (windowStart == 0)
            windowStart = now;
        if ((now - windowStart) / (double)System.Diagnostics.Stopwatch.Frequency < ReportSeconds)
            return;
        windowStart = now;
        if (count == 0)
        {
            if (Config.Current.GpuTiming)
                Log.Info($"GPU WaterSurface: no samples in {ReportSeconds:F0} s (sea not drawn?), disjoint {disjointFrames}");
            disjointFrames = 0;
            return;
        }

        bool log = CostSweep.OnReport(out string sweepStep);
        if (!log)
        {
            sum = max = 0;
            count = disjointFrames = 0;
            volumeSum = volumeMax = 0;
            volumeCount = 0;
            return;
        }
        double avg = sum / count;
        double scale = 2560.0 * 1440.0 / Math.Max(1.0, (double)lastWidth * lastHeight);
        var settings = WaterRenderer.LastSettings;
        float budget = settings != null && settings.Budgeted ? Budget(settings.Preset) : 0f;
        string verdict = budget > 0 ? (avg * scale <= budget ? $"within the {budget:F1} ms budget" : $"OVER the {budget:F1} ms budget") : "no budget (Custom)";
        Log.Info($"GPU WaterSurface: avg {avg:F3} ms, max {max:F3} ms over {count} frames at {lastWidth}x{lastHeight}; " +
                 $"x{scale:F2} to 1440p = {avg * scale:F3} ms, {verdict}. {(sweepStep != null ? "Sweep step " : "Preset ")}{settings}, " +
                 $"patches {WaterRenderer.LastPatchCount}, disjoint {disjointFrames}" +
                 (volumeCount > 0 ? $"; underwater volume pass avg {volumeSum / volumeCount:F3} ms, max {volumeMax:F3} ms over {volumeCount} frames, x{scale:F2} = {volumeSum / volumeCount * scale:F3} ms" : "; no underwater volume pass"));
        volumeSum = volumeMax = 0;
        volumeCount = 0;
        LastAverageMs = (float)avg;
        sum = max = 0;
        count = disjointFrames = 0;
    }

    /// <summary>PLAN 8 budgets at 1440p (Medium sits between Low and High).</summary>
    public static float Budget(WaterQuality q) => q switch
    {
        WaterQuality.Low => 0.5f,
        WaterQuality.Medium => 0.8f,
        WaterQuality.High => 1.2f,
        WaterQuality.Ultra => 2.0f,
        _ => 0f,
    };
}
