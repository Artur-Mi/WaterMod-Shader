using System;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 step 7e (D28), game thread: when a ship falls into the sea, so that the water around it is simulated from just before it touches: the hole
/// it makes, the wave that rolls away, the spray it throws up. From there until it lies calm. A soft landing does not count, nor a boat that hops
/// over the waves. Knows only numbers: tools/fluidbox checks it (FallCheck).
/// </summary>
public struct Fall
{
    private const float Least = 3, Lead = 0.3f;         // m/s; s before it touches: the box needs a frame or two to be there
    private const float Latest = 1.5f;                  // m: its shape was not known in time. So far under it still makes most of its splash
    private const float Slant = 2, MostSpeed = 6;       // along the sea it goes no faster than this many times its fall, or so fast (m/s): else it is a boat
    private const float Rests = 1, Settles = 4, Goes = 2.5f, Longest = 9;  // m/s, s: slower than that for so long, and its water goes; and in any case after so long
    private const float SailsOff = 8, Deep = 9;         // m/s: then it has a box of its own; m: all of it so far under

    public bool Running;
    private float strength, calm, age;
    /// <summary>0 to 1: how much of the simulated water shows. All of it from the start: there it is as flat as the sea.</summary>
    public float Strength => strength * strength * (3 - 2 * strength);

    /// <param name="low">its lowest point over the sea with its swell (m)</param>
    /// <param name="high">its highest</param>
    /// <param name="rise">how fast it rises against that (m/s)</param>
    /// <param name="sideways">its speed along the sea (m/s)</param>
    public void Next(float low, float high, float rise, float sideways, float seconds)
    {
        if (!Running)
        {
            if (rise > -Least || low + rise * Lead > 0 || low < -Latest || sideways > Math.Max(MostSpeed, -Slant * rise)) return;
            this = new Fall { Running = true, strength = 1 };
            return;
        }
        age += seconds;
        bool still = Math.Abs(rise) < Rests || high < -Deep;
        calm = age > Longest || sideways > SailsOff && age > 1.5f ? Math.Max(calm, Settles) + seconds : still ? calm + seconds : calm < Settles ? 0 : calm;
        strength = MathHelper.Clamp(strength + (calm < Settles ? seconds : -seconds / Goes), 0, 1);
        if (strength <= 0) this = default;
    }

    /// <summary>How long until something so high over the sea touches it (s), by its speed and gravity (m/s2). Infinity: it does not come down.</summary>
    public static double Until(double low, double rise, double gravity)
    {
        if (low <= 0) return 0;
        if (rise > -1) return double.PositiveInfinity;
        return gravity < 0.1 ? low / -rise : (rise + Math.Sqrt(rise * rise + 2 * gravity * low)) / gravity;
    }
}
