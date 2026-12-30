using System;
using ClientPlugin.Render;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 step 7d (D27): one splash of a small thing that fell into the sea, as numbers: how fast it throws the water, how deep it drags air, how long
/// it lasts, from its size and speed. Never changed after it is made. Knows only numbers: tools/fluidbox draws with it (surface --splash 1) and
/// checks it (SplashCheck).
/// </summary>
public sealed class Splash
{
    /// <summary>At once; SPLASH_MOST in Splash.hlsli.</summary>
    public const int Most = 24;
    /// <summary>Quads drawn for each, in the air and in the water; SPLASH_DROPS, SPLASH_BUBBLES.</summary>
    public const int Drops = 240, Bubbles = 128;
    /// <summary>m/s: slower things slip in.</summary>
    public const float LeastSpeed = 1.5f, LeastSpeedOut = 2.5f;
    /// <summary>Half as wide as a thing can be (m): under D8's 6 m, from which on a ship's water is simulated.</summary>
    public const float LeastSize = 0.12f, MostSize = 3;
    private const float G = 9.81f, MostThrow = 18, MostDepth = 8, RingsLast = 1.6f;     // the last: how much longer than the foam; SplashesAt in WaterPS.hlsl

    public readonly long PlanetId;
    /// <summary>From the planet's centre (its own axes are the world's), a unit vector.</summary>
    public readonly Vector3D Direction;
    /// <summary>Half as wide as what fell; what it carries along the sea (m/s); how fast the water is thrown (m/s); how deep air goes (m); how long the foam stays, and all of it (s); 0..1.</summary>
    public readonly float Size, Throw, Depth, Foam, Life, Much;
    public readonly Vector3 Way;
    /// <summary>An axis along the sea, and its own number: what makes it differ from the next.</summary>
    public readonly Vector3 U;
    public readonly int Seed;
    /// <summary>In simulation ticks, as <see cref="SplashFrame.Tick"/>.</summary>
    public readonly double Born;

    /// <param name="speed">m/s into the sea; less than 0: out of it</param>
    /// <param name="way">its velocity along the sea (m/s)</param>
    public Splash(long planetId, Vector3D direction, float size, float speed, Vector3 way, int seed, double born)
    {
        PlanetId = planetId;
        Direction = direction;
        Size = MathHelper.Clamp(size, LeastSize, MostSize);
        bool comesOut = speed < 0;
        speed = Math.Abs(speed) * (comesOut ? 0.6f : 1);
        float wave = (float)Math.Sqrt(G * Size);       // m/s: how fast the water around it moves by itself
        Throw = Math.Min(Math.Min(0.8f * speed, 1.7f * (float)Math.Sqrt(speed * wave)), MostThrow);
        Depth = MathHelper.Clamp(Size * (comesOut ? 0.6f : 1 + 0.9f * speed / wave), 0.25f, MostDepth);
        Foam = 2.2f + 2.4f * (float)Math.Sqrt(Size) * Math.Min(1, Throw / 3);
        Life = Math.Max(RingsLast * Foam, LongestBubble(Depth, Throw));
        Much = MathHelper.Clamp((speed - 0.7f) / 2, 0, 1) * (comesOut ? 0.6f : 1);
        // At most as fast as the water it throws can be told to go
        float along = way.Length();
        Way = along > 1.5f * Throw ? way * (1.5f * Throw / along) : way;
        Vector3 up = (Vector3)direction;
        U = Vector3.Normalize(Vector3.Cross(up, Math.Abs(up.Y) < 0.9f ? Vector3.Up : Vector3.Right));
        float turn = (seed * 0.618034f % 1) * MathHelper.TwoPi;
        U = U * (float)Math.Cos(turn) + Vector3.Cross(up, U) * (float)Math.Sin(turn);
        Seed = seed & 0xffff;
        Born = born;
    }

    /// <summary>As SplashBubble (HullBubblesVS.hlsl) has it: the last one is left behind at the bottom and lives the longest.</summary>
    private static float LongestBubble(float depth, float thrown) => 2.82f * depth / (1.4f * thrown + 0.5f) + 1.5f + 1.1f * (float)Math.Sqrt(depth);

    /// <summary>How far from its middle anything of it can be on the sea (m) at this age: foam, or rings that still show.</summary>
    public static float Reach(float size, float thrown, float age) => FoamReach(size, thrown) * 1.5f + RingReach(size, age);
    /// <summary>foamReach of SplashesAt in WaterPS.hlsl.</summary>
    public static float FoamReach(float size, float thrown) => 1.2f * size + 0.15f * thrown;
    /// <summary>Where the longest waves that show are: those of wave number 0.7 / the ring's width (SplashesAt in WaterPS.hlsl).</summary>
    public static float RingReach(float size, float age) => 0.5f * age * (float)Math.Sqrt(G * 1.3f * size / 0.7f);

    /// <summary>
    /// Whether a thing goes through the sea in this tick. low: its underside over the sea (m), before and now; rate: how fast that changes (m/s).
    /// Returns its speed into the sea, less than 0 out of it, 0: neither.
    /// </summary>
    public static float Through(float before, float now, float size, float rate)
    {
        if (before > 0 && now <= 0 && rate < -LeastSpeed) return -rate;
        // Out: when the last of it leaves
        float width = 2 * size;
        if (before < -0.5f * width && now >= -0.5f * width && rate > LeastSpeedOut) return -rate;
        return 0;
    }
}

/// <summary>What the render side gets of all splashes, every tick there are any. Never changed after it is published.</summary>
public sealed class SplashFrame
{
    public readonly Splash[] List;
    /// <summary>Simulation ticks, which stand still while the game is paused, and when (Stopwatch) and how fast they went.</summary>
    public readonly double Tick, TicksPerSecond;
    public readonly long Timestamp;

    public SplashFrame(Splash[] list, double tick, double ticksPerSecond, long timestamp)
    {
        List = list;
        Tick = tick;
        TicksPerSecond = ticksPerSecond;
        Timestamp = timestamp;
    }

    /// <summary>Of <see cref="Lay"/>.</summary>
    public const int Rows = 1 + 4 * Splash.Most;

    /// <summary>
    /// The constants of Splash.hlsli. tick, timer: the simulation's and the swell's time now; amplitude: how high the swell is (m), 0 for none.
    /// Returns how many splashes there are.
    /// </summary>
    public int Lay(WaterSnapshot water, Vector3D camera, double tick, double timer, float amplitude, Vector4[] rows)
    {
        int n = 0;
        foreach (var s in List)
        {
            double age = (tick - s.Born) / 60;
            if (s.PlanetId != water.PlanetId || age < 0 || age > s.Life || n == Splash.Most)
                continue;
            double height = water.Radius + Vector3D.Dot(s.Direction, water.TideDirection) * water.TideHeight;
            if (amplitude != 0)
            {
                WaveNoiseMirror.Split(s.Direction, water.Radius, timer, water.WaveScale, out var cell, out var offset);
                height += WaveNoiseMirror.NoiseGrad(cell, offset).W * amplitude;
            }
            rows[4 * n + 1] = new Vector4((Vector3)(water.Center + s.Direction * height - camera), (float)age);
            rows[4 * n + 2] = new Vector4(s.U, s.Size);
            rows[4 * n + 3] = new Vector4(s.Way, s.Throw);
            rows[4 * n + 4] = new Vector4(s.Depth, s.Foam, s.Much, s.Seed);
            n++;
        }
        rows[0] = new Vector4(n, 0, 0, 0);
        return n;
    }

    /// <summary>As WaterSnapshot.WaveTimerAt.</summary>
    public double TickAt(long timestamp) => Tick + MathHelper.Clamp((timestamp - Timestamp) / (double)System.Diagnostics.Stopwatch.Frequency * TicksPerSecond, 0, WaterSnapshot.MaxExtrapolatedTicks);
}
