using System;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// M8 step 7c (D26), game thread: when the sea closes over a ship's deck, so that the water around all of it is simulated. From the first of
/// the deck that goes under until all of the ship is well below. A dive counts as much as a wreck; a ship that sails, or one that only
/// bobs, does not. Knows only numbers: tools/fluidbox checks it (PlungeCheck).
/// </summary>
public struct Plunge
{
    private const float Soon = 0.6f, Under = 0.2f;      // s, m: that far under the sea in so short a time...
    private const float Share = 0.12f, Falls = 0.5f;    // ...so much of its upper side, going down so fast (m/s)...
    private const float Sure = 0.3f, Awash = 1;         // ...for so long (s), and not all of it is deeper than that yet (m)
    private const float Slowest = 0.3f, Below = 6.5f;   // m/s, m: slower than that or all of it less than so much short of where its air boils up from, and it ends...
    private const float Settles = 4;                    // ...after so long (s): the sea has closed and runs calm
    private const float MostSpeed = 5, SailsOff = 8;    // m/s along the sea: a ship that sails has a box of its own
    private const float Comes = 0.5f, Goes = 2.5f;      // s

    public bool Running;
    private float strength, sure, calm;
    /// <summary>0 to 1: how much of the simulated water shows.</summary>
    public float Strength => strength * strength * (3 - 2 * strength);

    /// <param name="deck">points of the ship's upper side, its own frame (m)</param>
    /// <param name="up">the sea's up in that frame</param>
    /// <param name="height">of the frame's zero over the sea with its swell (m)</param>
    /// <param name="rise">how fast that grows (m/s)</param>
    /// <param name="turn">what a point rises faster by the ship's turning: times the point (m/s)</param>
    /// <param name="sideways">the ship's speed along the sea (m/s)</param>
    /// <param name="boils"><see cref="Boils"/></param>
    public void Next(Vector3[] deck, Vector3 up, float height, float rise, Vector3 turn, float sideways, float seconds, float boils = 9)
    {
        int goes = 0;
        float highest = float.MinValue, falls = 0;
        foreach (var p in deck)
        {
            float h = height + Vector3.Dot(up, p), v = rise + Vector3.Dot(turn, p);
            highest = Math.Max(highest, h);
            falls = Math.Max(falls, -v);
            if (v < -Falls && h + Soon * v < -Under) goes++;
        }
        sure = goes > 0 && goes >= Share * deck.Length && highest > -Awash && sideways < MostSpeed ? sure + seconds : 0;
        if (!Running)
        {
            if (sure < Sure) return;
            this = new Plunge { Running = true };
        }
        // She had nearly stopped, while a second hold filled, and sinks on: the same water comes back, not another one from a flat sea
        else if (sure >= Sure) calm = 0;
        calm = sideways > SailsOff ? Math.Max(calm, Settles) + seconds : highest < Below - boils || falls < Slowest ? calm + seconds : calm < Settles ? 0 : calm;
        strength = MathHelper.Clamp(strength + (calm < Settles ? seconds / Comes : -seconds / Goes), 0, 1);
        if (strength <= 0) this = default;
    }

    /// <summary>From how deep a ship's air still makes the sea boil (m), by its size (m): from 9 m under one of 27 m. A large one holds more, and goes on for longer.</summary>
    public static float Boils(Vector3 size) => MathHelper.Clamp(9 * (float)Math.Sqrt(size.Max() / 27.5f), 9, 24);

    /// <summary>The numbers <see cref="Next"/> wants of a turning ship: how fast a point rises by it, in the ship's frame.</summary>
    public static Vector3 Turning(Vector3 spin, Vector3 up) => Vector3.Cross(up, spin);
}
