using System;
using System.Runtime.InteropServices;
using VRageMath;

namespace ClientPlugin.Render;

/// <summary>The constants of HullLightCS.hlsl.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct LightConstants
{
    public Vector4 GridAt, GridMove, Ship, Ground, ShipAt, Surge;
}

/// <summary>How a ship lies in its box and goes through the water (<see cref="HullBox.Float"/>).</summary>
public struct Afloat
{
    /// <summary>Along the box's x and z: its middle (m) and how fast that goes through the water (m/s).</summary>
    public Vector2 Middle, Velocity;
    public float Length, Beam, Draft;
    /// <summary>1: she floats. Less the further her deck is under the sea; 0: that shows nothing of her.</summary>
    public float Shows;
}

/// <summary>
/// The water of a ship without the simulation (docs/milestones/contact.md, C7): where its grid of waves lies, and what the kernels of HullLightCS.hlsl need to
/// know about the ship. The grid keeps its axes and its place in the still water, and moves along with her: both are followed from the box's own moves.
///
/// Only arithmetic: tools/fluidbox runs the same (LightWater.cs). <see cref="HullFluid"/> uses it on the render side: no allocation.
/// </summary>
public sealed class LightLay
{
    public const int N = 256;                   // LN
    private const double Behind = 40;           // cells from her to the grid's middle: most of it lies behind her
    private const double SurgeTime = 2.7;       // times her speed over g: how long the water a wall throws up takes to come down, and the next to gather
    private const double Turns = 0.5;           // 1/s: how fast the grid comes round behind a ship that goes another way

    public LightConstants K;
    // The box's axes and low corner in the still water (m), and the grid's
    private double cos = 1, sin, cornerX, cornerZ, originX, originZ, behindX, behindZ, time, surge;
    private bool started;

    /// <summary>The next step is the first. The box's low corner and turn, for noise that starts where the caller wants it.</summary>
    public void Start(double x = 0, double z = 0, double yaw = 0)
    {
        cos = Math.Cos(yaw);
        sin = Math.Sin(yaw);
        cornerX = x;
        cornerZ = z;
        time = surge = 0;
        started = false;
    }

    /// <param name="move">the box's move of this step (HullConstants.BoxMove)</param>
    /// <param name="cell">of the box and the grid (m)</param>
    /// <param name="white">how much foam: 1 as the simulation</param>
    public void Step(in Vector4 move, float cell, in Afloat ship, float white, float seconds)
    {
        // A point at p in the old box is at R p + t in the new one, and still water stays where it is
        double c = cos * move.X + sin * move.Y, s = sin * move.X - cos * move.Y, n = Math.Sqrt(c * c + s * s);
        cos = c / n;
        sin = s / n;
        cornerX -= (cos * move.Z - sin * move.W) * cell;
        cornerZ -= (sin * move.Z + cos * move.W) * cell;

        float speed = ship.Velocity.Length();
        Vector2 way = speed > 0.05f ? ship.Velocity / speed : new Vector2(1, 0);
        double wayX = cos * way.X - sin * way.Y, wayZ = sin * way.X + cos * way.Y;
        double shipX = cornerX + cos * ship.Middle.X - sin * ship.Middle.Y, shipZ = cornerZ + sin * ship.Middle.X + cos * ship.Middle.Y;
        double turned = started ? 1 - Math.Exp(-Turns * seconds) : 1;
        behindX += (wayX * Behind * cell - behindX) * turned;
        behindZ += (wayZ * Behind * cell - behindZ) * turned;
        double x = shipX - behindX - N / 2 * cell, z = shipZ - behindZ - N / 2 * cell;
        K.GridMove = new Vector4(started ? (float)(x - originX) : 0, started ? (float)(z - originZ) : 0, (float)wayX, (float)wayZ);
        originX = x;
        originZ = z;
        started = true;
        time += seconds;
        K.GridAt = new Vector4((float)((cornerX - x) / cell), (float)((cornerZ - z) / cell), (float)cos, (float)sin);

        // A ship that goes sideways is as long as she is wide
        float ahead = Smooth(Math.Abs(way.X), 0.5f, 0.85f);
        float halfLength = MathHelper.Lerp(ship.Beam, ship.Length, ahead) / 2, halfBeam = MathHelper.Lerp(ship.Length, ship.Beam, ahead) / 2;
        // How high the water could run up at this speed, against her draft
        float draft = Math.Max(ship.Draft, 0.2f), runs = speed * speed / (2 * 9.81f * draft);
        K.Ship = new Vector4(speed, draft, Smooth(runs, 0.23f, 2.7f), cell);
        K.Ground = new Vector4((float)(cornerX - 256 * Math.Floor(cornerX / 256)), (float)(cornerZ - 256 * Math.Floor(cornerZ / 256)), halfBeam, (float)time);
        K.ShipAt = new Vector4((float)((shipX - x) / cell), (float)((shipZ - z) / cell), white, Smooth(runs, 0, 1.7f) * ship.Shows);
        // No two surges alike
        surge += seconds / Math.Max(SurgeTime * speed / 9.81, 0.7) * (1 + 0.2 * Math.Sin(0.7 * time) + 0.15 * Math.Sin(1.9 * time));
        K.Surge = new Vector4((float)(surge % 1024), halfLength, ship.Shows, 0);
    }

    private static float Smooth(float x, float a, float b)
    {
        x = MathHelper.Clamp((x - a) / (b - a), 0, 1);
        return x * x * (3 - 2 * x);
    }
}
