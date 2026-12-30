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
        public Query Disjoint, Start, End, VolumeStart, VolumeEnd, CopyStart, CopyEnd;
        public readonly Query[] Hull = new Query[6]; // M8: start and end of a step's first half, of its second, of the other ships' water (Fleet)
        public bool HasVolume, HasCopy, HasFirst, HasSecond, HasFleet;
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
    private static double copySum;
    private static int copyCount;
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
                    CopyStart = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                    CopyEnd = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                };
                for (int i = 0; i < slot.Hull.Length; i++)
                    slot.Hull[i] = new Query(device, new QueryDescription { Type = QueryType.Timestamp });
            }
            if (slot.State != 0)
                return; // all slots still in flight: skip this frame
            next = (next + 1) % Slots;
            var size = MyRender11.ResolutionI;
            slot.Width = size.X;
            slot.Height = size.Y;
            slot.HasVolume = false;
            slot.HasCopy = false;
            slot.HasFirst = slot.HasSecond = slot.HasFleet = false;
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

    /// <summary>True while a frame is being timed, so a caller can skip work done only for the timing.</summary>
    public static bool Recording => recording != null;

    /// <summary>
    /// M7: the local-light copy (LocalLightSplit) is recorded on the lighting job's context, outside this bracket.
    /// The volume pass repeats the same clear and copy into a scratch texture here, timed, as a stand-in for it.
    /// </summary>
    public static void CopyBegin(MyRenderContext rc)
    {
        var slot = recording;
        if (slot == null)
            return;
        rc.End(slot.CopyStart);
    }

    public static void CopyEnd(MyRenderContext rc)
    {
        var slot = recording;
        if (slot == null)
            return;
        rc.End(slot.CopyEnd);
        slot.HasCopy = true;
    }

    /// <summary>M8: one half of a hull water step. It runs between Start and End, so Collect takes it off the sea's time.</summary>
    public static void HullBegin(MyRenderContext rc, bool second)
    {
        var slot = recording;
        if (slot == null)
            return;
        rc.End(slot.Hull[second ? 2 : 0]);
    }

    public static void HullEnd(MyRenderContext rc, bool second)
    {
        var slot = recording;
        if (slot == null)
            return;
        rc.End(slot.Hull[second ? 3 : 1]);
        if (second)
            slot.HasSecond = true;
        else
            slot.HasFirst = true;
    }

    /// <summary>All of the ships with light water in this frame, their steps and what is shown of them.</summary>
    public static void FleetBegin(MyRenderContext rc)
    {
        var slot = recording;
        if (slot != null)
            rc.End(slot.Hull[4]);
    }

    public static void FleetEnd(MyRenderContext rc)
    {
        var slot = recording;
        if (slot == null)
            return;
        rc.End(slot.Hull[5]);
        slot.HasFleet = true;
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
        frames++;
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
                ms -= CollectHull(rc, slot, 0, d.Frequency) + CollectHull(rc, slot, 1, d.Frequency) + CollectHull(rc, slot, 2, d.Frequency);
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
                if (slot.HasCopy &&
                    rc.GetData(slot.CopyStart, AsynchronousFlags.DoNotFlush, out long c0) &&
                    rc.GetData(slot.CopyEnd, AsynchronousFlags.DoNotFlush, out long c1))
                {
                    double cms = (c1 - c0) * 1000.0 / d.Frequency;
                    if (cms >= 0 && cms < 1000)
                    {
                        copySum += cms;
                        copyCount++;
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

    private static readonly double[] hullSum = new double[3], hullMax = new double[3];
    private static readonly int[] hullCount = new int[3];
    private static int frames;

    /// <summary>M8, last report: a whole hull water step and its slowest half (ms), and the frame rate.</summary>
    public static volatile float LastHullStepMs, LastHullWorstMs, LastFps;

    /// <summary>The same of the ships with light water, for a frame: their steps are spread over several.</summary>
    public static volatile float LastFleetMs;
    /// <summary>Of the last frame: into how many pieces the sea was cut, and how much of the screen was drawn with a ship's code (0..1).</summary>
    public static volatile int LastPieces;
    public static volatile float LastShipShare;
    public static void Pieces(int count, float ships)
    {
        LastPieces = count;
        LastShipShare = ships;
    }

    /// <param name="i">0, 1: a half of a step; 2: the ships with light water</param>
    private static double CollectHull(MyRenderContext rc, Slot slot, int i, long frequency)
    {
        if (!(i == 2 ? slot.HasFleet : i == 1 ? slot.HasSecond : slot.HasFirst) ||
            !rc.GetData(slot.Hull[2 * i], AsynchronousFlags.DoNotFlush, out long h0) ||
            !rc.GetData(slot.Hull[2 * i + 1], AsynchronousFlags.DoNotFlush, out long h1))
            return 0;
        double ms = (h1 - h0) * 1000.0 / frequency;
        if (ms < 0 || ms > 1000)
            return 0;
        hullSum[i] += ms;
        hullMax[i] = Math.Max(hullMax[i], ms);
        hullCount[i]++;
        return ms;
    }

    private static void ReportHull(double seconds)
    {
        LastFps = (float)(frames / seconds);
        frames = 0;
        bool both = hullCount[0] > 0 && hullCount[1] > 0;
        double first = both ? hullSum[0] / hullCount[0] : 0, second = both ? hullSum[1] / hullCount[1] : 0;
        LastHullStepMs = (float)(first + second);
        LastHullWorstMs = both ? (float)Math.Max(hullMax[0], hullMax[1]) : 0;
        if (both)
            Log.Info($"GPU HullWater: first half avg {first:F3} ms, max {hullMax[0]:F3}; second half avg {second:F3} ms, max {hullMax[1]:F3}; " +
                     $"step {first + second:F3} ms, {30 * (first + second) / 60:F3} ms per frame at 60 fps; {hullCount[0]} + {hullCount[1]} halves, {LastFps:F1} frames per second. {HullFluid.TakeCounts()}");
        LastFleetMs = hullCount[2] > 0 ? (float)(hullSum[2] / hullCount[2]) : 0;
        string fleet = Fleet.TakeCounts(out int steps);
        if (hullCount[2] > 0)
            Log.Info($"GPU Fleet: {fleet}, {steps / seconds:F0} steps a second, {LastFleetMs:F3} ms a frame, at most {hullMax[2]:F3}; a ship's code on {100 * LastShipShare:F0} % of the screen, {LastPieces} pieces; {LastFps:F1} frames per second");
        Array.Clear(hullSum, 0, 3);
        Array.Clear(hullMax, 0, 3);
        Array.Clear(hullCount, 0, 3);
    }

    private static void Report()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (windowStart == 0)
            windowStart = now;
        double window = (now - windowStart) / (double)System.Diagnostics.Stopwatch.Frequency;
        if (window < ReportSeconds)
            return;
        windowStart = now;
        ReportHull(window);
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
            copySum = 0;
            copyCount = 0;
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
                 (volumeCount > 0 ? $"; underwater volume pass avg {volumeSum / volumeCount:F3} ms, max {volumeMax:F3} ms over {volumeCount} frames, x{scale:F2} = {volumeSum / volumeCount * scale:F3} ms" : "; no underwater volume pass") +
                 (copyCount > 0 ? $"; local-light copy avg {copySum / copyCount:F3} ms over {copyCount} frames (volume + copy {volumeSum / Math.Max(1, volumeCount) + copySum / copyCount:F3} ms)" : ""));
        volumeSum = volumeMax = 0;
        volumeCount = 0;
        copySum = 0;
        copyCount = 0;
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
