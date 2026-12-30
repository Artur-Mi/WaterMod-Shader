using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using ClientPlugin.Render;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using VRageMath;
using Buffer = SharpDX.Direct3D11.Buffer;

namespace FluidBox
{
    /// <summary>
    /// The plugin's real sea shaders (WaterVS.hlsl, WaterPS.hlsl with the game's headers) over a made-up shore, island and boat, without the
    /// game: what they cost, part by part, and whether two versions of them give the same picture.
    ///   FluidBox.exe surface [--of "label|folder|DEFINE+DEFINE=1|cells=8|mesh=4,..."] [--view N] [--waterline 1: the eye at and just under the surface, with the pass that draws the water around it; 2: out of the window of a dry room; 3: a swimmer near a beach] [--place 0..5: on another face of the planet's cube] [--shadows 0..3] [--frames N] [--tag NAME] [--pictures 0] [--debug N, a view of WaterDebugView]
    /// Folder: with the shaders, empty for ClientPlugin/Shaders. The first one is what the others are compared with. OPAQUE among the defines: the sea of the Low preset.
    /// </summary>
    static class SurfaceScene
    {
        const int W = 1440, H = 900, Cascades = 6, ShadowSize = 2048,
            Shade = 8;                              // pixels to a texel of the shade in the water, as SeaShade.cs in the plugin
        const float Near = 0.05f;
        const double Radius = 59289;

        sealed class View
        {
            public string Name;
            public double Height, Pitch, Heading, Sun = 50, SunHeading = 140;
            public float Swell = 1, Shore = 1e6f, Steep = 0.12f, Hill = 0;
            public bool Boat, Wake;
            public float East = 3.5f, North = 15;   // the boat's middle, from the camera (m). She heads north
            public bool Wreck;                      // on the seabed: a wreck, and a pillar from there up over the sea
            public float Ship = float.NaN;          // a ship hovers this far ahead (m), 3 m over the sea, and casts its shadow on that and on the seabed
            public double Level = double.NaN;       // a flooding room around the eye: its water stands this far over the eye (m)
            public float Churn;
            public double Under = double.NaN;       // the eye this far under the water where it is (m), instead of Height
            public float At = -1;                   // s after a big ship is holed (BurstScene.cs), seen from Eye to Target (m, among its blocks)
            public Vector3 Eye, Target;
            public float Hold = float.NaN;          // an open boat, its hold 6 x 6 m and dry, 2.5 m under the sea to 1 m over it, begins this far ahead (m), with a window across the waterline ahead and astern
            public bool Astern;                     // the glass is in that one
            public bool InHold => Height < 1 && Hold < 0;
            public Fell[] Splashes = new Fell[0];
        }

        /// <summary>Something that fell into the sea: so far ahead and to the right (m), half its width, how fast it came down and along the way it is seen (m/s), how long ago (s).</summary>
        struct Fell
        {
            public float Ahead, Aside, Size, Speed, Way, Age;
            public Fell(float ahead, float aside, float size, float speed, float age, float way = 0) { Ahead = ahead; Aside = aside; Size = size; Speed = speed; Age = age; Way = way; }
        }

        static View Above(string name, double height, double pitch, params Fell[] fell) => new View { Name = name, Height = height, Pitch = pitch, Heading = 20, Swell = 0.4f, SunHeading = 60, Splashes = fell };
        static View Below(string name, double under, double pitch, params Fell[] fell) => new View { Name = name, Under = under, Pitch = pitch, Heading = 20, Swell = 0.4f, SunHeading = 60, Splashes = fell };
        static Fell[] Hail(int n) => Enumerable.Range(0, n).Select(i => new Fell(9 + i * 1.7f % 26, (i * 7.3f % 24) - 12, 0.2f + i * 0.13f % 0.6f, 6 + i * 2.3f % 9, i * 0.31f % 4)).ToArray();

        // --splash 1: small things that fell into the sea (step 7d)
        static readonly View[] Splashing =
        {
            Above("a rock, 0.1 s", 2.5, -8, new Fell(9, 0, 0.5f, 12, 0.1f)),
            Above("a rock, 0.35 s", 2.5, -8, new Fell(9, 0, 0.5f, 12, 0.35f)),
            Above("a rock, 0.8 s", 2.5, -8, new Fell(9, 0, 0.5f, 12, 0.8f)),
            Above("a rock, 1.5 s", 2.5, -8, new Fell(9, 0, 0.5f, 12, 1.5f)),
            Above("a rock, 3 s", 2.5, -8, new Fell(9, 0, 0.5f, 12, 3)),
            Above("a person, 0.3 s", 1.8, -8, new Fell(6, 0, 0.35f, 8, 0.3f)),
            Above("a person, 1 s", 1.8, -8, new Fell(6, 0, 0.35f, 8, 1)),
            Above("wreckage, 0.6 s", 6, -6, new Fell(28, 0, 2.2f, 20, 0.6f)),
            Above("wreckage, 1.6 s", 6, -6, new Fell(28, 0, 2.2f, 20, 1.6f)),
            Above("wreckage, 4 s", 6, -6, new Fell(28, 0, 2.2f, 20, 4)),
            Above("a stone, slowly, 0.4 s", 1.8, -20, new Fell(4, 0, 0.15f, 4, 0.4f)),
            Above("at a slant, 0.4 s", 2.5, -8, new Fell(10, -3, 0.5f, 10, 0.4f, 12)),
            Above("24 at once", 5, -14, Hail(24)),
            Above("a rock from above, 2 s", 10, -60, new Fell(6, 0, 0.5f, 12, 2)),
            // As the one who fell sees it, just before the eyes go under
            Above("a person's own eyes, 0.08 s", 0.9, -12, new Fell(-0.2f, 0, 0.35f, 10, 0.08f)),
            Above("a person's own eyes, 0.14 s", 0.3, -8, new Fell(-0.2f, 0, 0.35f, 10, 0.14f)),
        };
        // --splash 1 --waterline 1
        static readonly View[] SplashingBelow =
        {
            Below("a rock from below, 0.15 s", 2, 2, new Fell(5, 0, 0.5f, 12, 0.15f)),
            Below("a rock from below, 0.6 s", 2, 2, new Fell(5, 0, 0.5f, 12, 0.6f)),
            Below("a rock from below, 1.5 s", 2, 2, new Fell(5, 0, 0.5f, 12, 1.5f)),
            Below("a rock from below, 3 s", 2, 2, new Fell(5, 0, 0.5f, 12, 3)),
            Below("a person from below, 0.8 s", 1.5, 5, new Fell(4, 0, 0.35f, 8, 0.8f)),
            Below("wreckage from below, 1 s", 4, 2, new Fell(16, 0, 2.2f, 20, 1)),
            Below("wreckage from below, 3 s", 4, 2, new Fell(16, 0, 2.2f, 20, 3)),
            Below("24 at once from below", 3, 10, Hail(24)),
            Below("eye at the surface, 0.4 s", 0.02, 3, new Fell(6, 0, 0.5f, 12, 0.4f)),
            Below("a person's own eyes, 0.2 s", 0.3, -3, new Fell(-0.2f, 0, 0.35f, 10, 0.2f)),
            Below("a person's own eyes, 0.4 s", 1.2, 0, new Fell(-0.2f, 0, 0.35f, 10, 0.4f)),
            Below("a person's own eyes, 1.5 s", 2, 15, new Fell(-0.2f, 0, 0.35f, 10, 1.5f)),
        };

        static readonly View[] Views =
        {
            new View { Name = "open sea, 12 m up", Height = 12, Pitch = -9, Heading = 20 },
            new View { Name = "open sea, 2.5 m up", Height = 2.5, Pitch = -5, Heading = 20 },
            new View { Name = "a beach, 3 m up", Height = 3, Pitch = -8, Heading = 50, Shore = 45, Hill = 25 },
            new View { Name = "a beach in the hill's shade", Height = 5, Pitch = -10, Heading = 50, Shore = 45, Hill = 40, Sun = 22, SunHeading = 80 },
            new View { Name = "shallows from 60 m up", Height = 60, Pitch = -35, Heading = 60, Shore = 90, Steep = 0.05f },
            new View { Name = "beside a boat, 5 m up", Height = 5, Pitch = -14, Heading = 20, Boat = true, SunHeading = 40 },
            new View { Name = "a boat under way, 7 m up", Height = 7, Pitch = -18, Heading = 20, Boat = true, Wake = true, SunHeading = 40 },
        };

        // --ship FILE: a boat of 20 x 7.5 m under way, with the water that `follow --dump 1` wrote down
        static readonly View[] Sailing =
        {
            Sails("beside her, 5 m up", 5, -12, 90, 20, 0),
            Sails("astern, 4 m up", 4, -11, 0, 1, 26),
            Sails("near her side, 2.5 m up", 2.5, -14, 55, 9, 0),
            Sails("over her, 26 m up", 26, -52, 90, 20, 5),
            Sails("60 m off, 8 m up", 8, -7, 90, 60, 8),
            Sails("in her wake, 1.8 m up", 1.8, -7, 10, 3, 38),
        };
        static View Sails(string name, double height, double pitch, double heading, float east, float north) =>
            new View { Name = name, Height = height, Pitch = pitch, Heading = heading, East = east, North = north, Boat = true, Wake = true, Swell = 0.4f, SunHeading = 40 };

        // --shade 1: what shadows a ship casts on clear water and on the seabed under it
        static readonly View[] Shades =
        {
            new View { Name = "ship over 2 m of water", Height = 9, Pitch = -30, Ship = 14, Shore = 20, Steep = 0.1f, Swell = 0.25f, Sun = 45, SunHeading = 60 },
            new View { Name = "ship over 6 m of water", Height = 9, Pitch = -30, Ship = 14, Shore = 60, Steep = 0.1f, Swell = 0.25f, Sun = 45, SunHeading = 60 },
            new View { Name = "ship over 15 m of water", Height = 9, Pitch = -30, Ship = 14, Shore = 150, Steep = 0.1f, Swell = 0.25f, Sun = 45, SunHeading = 60 },
            new View { Name = "ship over deep water", Height = 9, Pitch = -30, Ship = 14, Swell = 0.25f, Sun = 45, SunHeading = 60 },
            new View { Name = "ship 45 m off, 6 m of water", Height = 14, Pitch = -20, Ship = 40, Shore = 60, Steep = 0.1f, Swell = 0.25f, Sun = 40, SunHeading = 60 },
            new View { Name = "a boat, 6 m of water", Height = 9, Pitch = -30, Boat = true, Shore = 60, Steep = 0.1f, Swell = 0.25f, Sun = 35, SunHeading = 60 },
            new View { Name = "a wreck in 6 m of water", Height = 9, Pitch = -30, Wreck = true, Shore = 60, Steep = 0.1f, Swell = 0.25f, Sun = 45, SunHeading = 60 },
        };

        static readonly View[] Waterline =
        {
            new View { Name = "eye 15 cm under water", Under = 0.15, Heading = 20 },
            new View { Name = "eye 3 cm under water", Under = 0.03, Heading = 20 },
            new View { Name = "eye 1 cm under water", Under = 0.01, Heading = 110 },
            new View { Name = "eye 1 cm over water", Under = -0.01, Heading = 20 },
            new View { Name = "eye 3 cm over water", Under = -0.03, Heading = 200 },
            new View { Name = "eye 3 cm under, a beach", Under = 0.03, Heading = 50, Shore = 45, Hill = 25 },
            new View { Name = "eye 40 cm under water", Under = 0.4, Pitch = 10, Heading = 20 },
            new View { Name = "eye 40 cm over water", Under = -0.4, Heading = 20 },
            // A hair over the lowest sea OceanQuadtree allows for (the swell and a metre): there it took the horizon to be 24 m off
            new View { Name = "eye 1.2 m under water", Height = -1.245, Swell = 0.25f, Pitch = 15, Heading = 20 },
            new View { Name = "eye 6 m under water", Under = 6, Swell = 0.25f, Pitch = 10, Heading = 20 },
        };

        // In a dry room 6 m wide around the eye, with a window 3 m ahead
        static readonly View[] Windows =
        {
            new View { Name = "window, eye 30 cm over water", Under = -0.3 },
            new View { Name = "window, eye 5 cm over water", Under = -0.05 },
            new View { Name = "window, eye 5 cm under water", Under = 0.05 },
            new View { Name = "window, eye 40 cm under water", Under = 0.4 },
            new View { Name = "window, eye 1 m over water", Under = -1 },
            new View { Name = "window, eye 1 m under water", Under = 1 },
            new View { Name = "window, a beach", Under = 0.1, Shore = 45, Hill = 25 },
            new View { Name = "window, low sun", Under = -0.1, Sun = 12, SunHeading = 20 },
        };

        // The same room, holed and filling (step 7b): walls around, water of its own on the floor, the sea higher outside
        static readonly View[] Flooded =
        {
            new View { Name = "flooding, 1.2 m over its water", Under = 0.3, Level = -1.2, Pitch = -25, Churn = 0.2f },
            new View { Name = "flooding, all stirred up", Under = 0.3, Level = -1.2, Pitch = -25, Churn = 1 },
            new View { Name = "flooding, eye 5 cm over it", Under = 1, Level = -0.05, Pitch = -5, Churn = 0.2f },
            new View { Name = "flooding, eye 5 cm under it", Under = 1, Level = 0.05, Pitch = 0, Churn = 0.2f },
            new View { Name = "flooding, 80 cm under, looking up", Under = 1.5, Level = 0.8, Pitch = 30, Churn = 0.2f },
            new View { Name = "flooding, higher than the sea", Under = -1.8, Level = -0.8, Pitch = -20, Churn = 0 },
            new View { Name = "flooding, a corner from above", Under = 0.3, Level = -1.2, Pitch = -35, Heading = 130, Churn = 0.5f },
            new View { Name = "flooding, nearly full", Under = 2.5, Level = 1.5, Pitch = 5, Churn = 0.2f },
            // Full: the sea's surface lies within centimetres of the room's own, and must not show in the room
            new View { Name = "flooded, 1 m under, looking up", Under = 1, Level = 1.04, Pitch = 25, Churn = 0 },
            new View { Name = "flooded, sun in at the window", Under = -1.2, Level = -1.16, Pitch = -25, Churn = 0, Sun = 35, SunHeading = 30 },
        };

        // An open boat, seen from over the sea: through its window from in it, and from outside
        static readonly View[] Holds =
        {
            new View { Name = "over a boat, its window", Height = 2.2, Hold = -2, Pitch = -35, Swell = 0.25f },
            new View { Name = "just over its hold", Height = 1.25, Hold = -3, Pitch = -28, Swell = 0.25f },
            new View { Name = "in its hold", Height = 0.95, Hold = -3, Pitch = -25, Swell = 0.25f },
            new View { Name = "over its rail, far window", Height = 3.2, Hold = 3, Pitch = -23, Swell = 0.25f },
            new View { Name = "over a boat, high waves", Height = 2.2, Hold = -2, Pitch = -35, Swell = 1 },
            new View { Name = "a window from outside", Height = 1.6, Hold = 3, Astern = true, Pitch = -25, Swell = 0.25f },
            new View { Name = "a window from 12 m off", Height = 4, Hold = 12, Astern = true, Pitch = -18, Swell = 0.25f },
            new View { Name = "a window, eye 20 cm up", Height = 0.2, Hold = 3, Astern = true, Pitch = -5, Swell = 0.05f },
        };

        // Water bursts into the hold of a big ship
        static readonly View[] Bursting =
        {
            Burst(1, "from inside", new Vector3(16.5f, 7.95f, 2.2f), new Vector3(8, 2.55f, 13)),
            Burst(2, "from inside", new Vector3(16.5f, 7.95f, 2.2f), new Vector3(8, 2.55f, 13)),
            Burst(4, "from inside", new Vector3(16.5f, 7.95f, 2.2f), new Vector3(8, 2.55f, 13)),
            Burst(4, "from above", new Vector3(-7, 22.75f, -13.5f), new Vector3(13, 2.75f, 8.5f)),
            Burst(8, "from inside", new Vector3(16.5f, 7.95f, 2.2f), new Vector3(8, 2.55f, 13)),
            Burst(8, "behind the doorway", new Vector3(36.5f, 8.15f, 12.5f), new Vector3(20, 2.15f, 6.5f)),
            Burst(16, "from inside", new Vector3(16.5f, 7.95f, 2.2f), new Vector3(8, 2.55f, 13)),
            Burst(16, "from above", new Vector3(-7, 22.75f, -13.5f), new Vector3(13, 2.75f, 8.5f)),
            Burst(16, "eye under its water", new Vector3(17, 2.2f, 5), new Vector3(9, 3, 13)),
        };
        static View Burst(float at, string from, Vector3 eye, Vector3 target)
        {
            Vector3 d = target - eye;
            return new View
            {
                Name = $"burst, {at} s, {from}", At = at, Eye = eye, Target = target, Height = eye.Y - BurstScene.Sea, Swell = 0.3f, Sun = 65, SunHeading = 20,
                Heading = Math.Atan2(d.X, -d.Z) * 180 / Math.PI, Pitch = Math.Atan2(d.Y, Math.Sqrt(d.X * d.X + d.Z * d.Z)) * 180 / Math.PI,
            };
        }
        // The same ship, its hole from under the sea to half a metre over it, and its water level: lower than the sea, as high, higher
        static readonly View[] Holed =
        {
            Hole(-0.35f, "from inside", new Vector3(8.4f, 7, 7), new Vector3(8.75f, 5.4f, 15)),
            Hole(-0.35f, "from outside", new Vector3(7, 7.6f, 24), new Vector3(8.75f, 5.2f, 13)),
            Hole(0, "from inside", new Vector3(8.4f, 7, 7), new Vector3(8.75f, 5.4f, 15)),
            Hole(0, "along the wall", new Vector3(14, 6.6f, 11), new Vector3(8, 5.4f, 14.5f)),
            Hole(0.35f, "from inside", new Vector3(8.4f, 7, 7), new Vector3(8.75f, 5.4f, 15)),
            Hole(0.35f, "from outside", new Vector3(7, 7.6f, 24), new Vector3(8.75f, 5.2f, 13)),
            Hole(-0.35f, "eye under both", new Vector3(8.4f, 4, 7), new Vector3(8.75f, 5.4f, 15)),
            Hole(-1.5f, "from inside", new Vector3(8.4f, 7, 5), new Vector3(8.75f, 4.4f, 15)),
            Hole(-4, "from inside", new Vector3(8.4f, 7, 5), new Vector3(8.75f, 4.4f, 15)),
        };
        // --high 1: water bursts in through that hole. --behind 1: the level by hand has not reached the eye yet
        static readonly View[] HighBurst =
        {
            Burst(2, "from inside", new Vector3(8.4f, 7, 7), new Vector3(8.75f, 5.4f, 15)),
            Burst(6, "from inside", new Vector3(8.4f, 7, 7), new Vector3(8.75f, 5.4f, 15)),
            Burst(2, "from outside, near", new Vector3(11.5f, 8.6f, 21.5f), new Vector3(8.75f, 5.2f, 14)),
            Burst(6, "from outside", new Vector3(7, 7.6f, 24), new Vector3(8.75f, 5.2f, 13)),
            Burst(6, "along the wall", new Vector3(14, 6.6f, 11), new Vector3(8, 5.4f, 14.5f)),
            Burst(20, "from inside", new Vector3(8.4f, 7, 7), new Vector3(8.75f, 5.4f, 15)),
            Burst(20, "from outside", new Vector3(7, 7.6f, 24), new Vector3(8.75f, 5.2f, 13)),
            Burst(20, "eye under its water", new Vector3(8.4f, 0.9f, 6), new Vector3(8.75f, 2.6f, 13)),
            Burst(20, "eye at its surface", new Vector3(8.4f, 2.45f, 6), new Vector3(8.75f, 2.4f, 15)),
            // With --wreck 2: the sea runs in, calms, and the foam fades
            Wreck(4), Wreck(6), Wreck(8), Wreck(11), Wreck(14), Wreck(18), Wreck(22),
        };
        /// <summary>Pixels that hold no number, or an endless one: the game's glow makes a black octagon of a single one. Null: none.</summary>
        static string Broken(Gpu gpu, Texture2D color, string after)
        {
            var d = color.Description; d.Usage = ResourceUsage.Staging; d.BindFlags = BindFlags.None; d.CpuAccessFlags = CpuAccessFlags.Read; d.OptionFlags = ResourceOptionFlags.None;
            using (var read = new Texture2D(gpu.Device, d))
            {
                gpu.Ctx.CopyResource(color, read);
                var data = gpu.Ctx.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                var row = new uint[d.Width];
                int n = 0, x0 = 0, y0 = 0;
                for (int y = 0; y < d.Height; y++)
                {
                    SharpDX.Utilities.Read(data.DataPointer + y * data.RowPitch, row, 0, d.Width);
                    for (int x = 0; x < d.Width; x++)
                    {
                        uint v = row[x];        // R11G11B10: an exponent of all ones
                        if ((v & 0x7c0) != 0x7c0 && (v & 0x3e0000) != 0x3e0000 && (v & 0xf8000000) != 0xf8000000) continue;
                        if (n++ == 0) { x0 = x; y0 = y; }
                    }
                }
                gpu.Ctx.UnmapSubresource(read, 0);
                return n == 0 ? null : $"{n} pixels after {after}, the first at {x0}, {y0}";
            }
        }

        // --plunge 1, 2, 3: a ship goes under (SinkScene.cs). From where the game's test looks on, from low beside it, over its deck; at last from under water
        static View[] Going(bool level)
        {
            View Out(float at) => Burst(at, "from outside", new Vector3(6.5f, 14.5f, -24), new Vector3(13.5f, 3.5f, 5));
            View Low(float at) => Burst(at, "low beside her", new Vector3(33, 9.2f, -11), new Vector3(14, 4.6f, 6));
            View Over(float at) => Burst(at, "over her deck", new Vector3(27, 13, 5), new Vector3(9, 4.5f, 5));
            View Below(float at) => Burst(at, "from under water", new Vector3(20, 1, -16), new Vector3(12, 2.5f, 5));
            // As a diver sees it: beside her under the foam along her side, and from under the sea that closes
            View Diver(float at) => Burst(at, "a diver beside her", new Vector3(17, BurstScene.Sea - 2.5f, -5), new Vector3(12, BurstScene.Sea, 4));
            View Up(float at) => Burst(at, "a diver looking up", new Vector3(31, BurstScene.Sea - 4, 6), new Vector3(20, BurstScene.Sea, 6));
            return level ? new[] { Out(1), Out(2), Low(2), Over(2), Out(3), Over(3), Out(4), Low(4), Out(6), Out(9), Out(13), Below(3), Diver(3), Up(3), Diver(6), Up(9) }
                : new[] { Out(1), Out(4), Low(4), Over(6), Out(8), Low(8), Out(11), Low(11), Out(14), Over(16), Out(19), Below(9), Diver(6), Up(6), Diver(12), Up(16) };
        }
        static View[] FallingLong()
        {
            View See(float after, string what, float x, float up, float z, float tx, float tup) => Burst(1 + after, what, new Vector3(x, BurstScene.Sea + up, z), new Vector3(tx, BurstScene.Sea + tup, 8.75f));
            View Out(float after) => See(after, "the ship of 200 m", 215, 14, -95, 110, 4);
            View Bow(float after) => See(after, "her bow", 232, 5, -26, 185, 5);
            return new[] { Out(0.4f), Out(1.1f), Out(1.8f), Out(3), Out(6), Bow(0.4f), Bow(1.1f), Bow(1.8f), Bow(3) };
        }
        // --plunge 4: a ship falls into the sea (D28), touching it at 1 s
        static View[] Falling()
        {
            View See(float after, string what, float x, float up, float z, float tx, float tup, float tz = 5) => Burst(1 + after, what, new Vector3(x, BurstScene.Sea + up, z), new Vector3(tx, BurstScene.Sea + tup, tz));
            View Out(float after) => See(after, "from outside", -16, 8, -40, 12.5f, 3);
            View Low(float after) => See(after, "low beside her", 38, 2, -24, 13, 3.5f);
            View Down(float after) => See(after, "from above", 8, 26, -30, 12.5f, -1);
            View Below(float after) => See(after, "from under water", 26, -5, -12, 14, -2.5f);
            // Her wave beyond the simulation's box (D29)
            View Far(float after) => See(after, "her wave from high up", -30, 42, -62, 16, 0, 0);
            View Beside(float after) => See(after, "her wave from a boat", 30, 4, -48, 13, 1.5f);
            // What the game showed first (2026-12-30): spray in her shade almost black, and the bubbles over the sea for an eye at the waterline
            View Shade(float after) => See(after, "her shaded side", -12, 6, 44, 12.5f, 2.5f);
            View Swims(float after) => See(after, "the eye at the waterline", 14, 0.5f, -15, 13, 1.5f);
            return new[] { Out(0.05f), Out(0.2f), Out(0.4f), Out(0.7f), Out(1.1f), Out(1.6f), Out(2.4f), Out(4), Out(7), Low(0.3f), Low(0.7f), Low(1.3f), Low(2.2f), Down(0.4f), Down(0.9f), Down(1.6f), Down(3), Below(0.3f), Below(1), Below(3), Far(1.5f), Far(3), Far(5), Far(7.5f), Beside(3), Beside(5), Beside(7.5f), Shade(0.4f), Shade(0.7f), Shade(1.1f), Swims(0.7f), Swims(2.4f), Swims(4), See(1.1f, "the eye half under water", 14, 0, -15, 13, 0.6f), See(2.4f, "the eye half under water", 14, -0.35f, -15, 13, 0.2f) };
        }
        // The ship of 200 m: her fore deck as the box begins, her houses, and her stern as the last of her goes
        static View[] GoingLong()
        {
            View See(float at, string what, float x, float up, float z, float tx, float tup) => Burst(at, what, new Vector3(x, BurstScene.Sea + up, z), new Vector3(tx, BurstScene.Sea + tup, 8.75f));
            View Fore(float at) => See(at, "her fore deck", 205, 13, -22, 172, -1);
            View Bridge(float at) => See(at, "along her fore deck", 147, 9, 8.75f, 185, -2);
            View House(float at) => See(at, "her house", 82, 16, -30, 50, 1);
            View Stern(float at) => See(at, "her stern", 62, 13, -42, 26, 0);
            return new[] { Fore(6.5f), Fore(7), Fore(7.5f), Fore(8.5f), Bridge(7), Bridge(7.5f), Bridge(8.5f), Bridge(10), Fore(11), House(20), House(26), House(30), Stern(36), Stern(40), Stern(44), Stern(47), Stern(50), Stern(55) };
        }
        static View Wreck(float at) => Burst(at, "what is left of her", new Vector3(34, 15, 30), new Vector3(20, 5, 8));
        static View Hole(float level, string from, Vector3 eye, Vector3 target)
        {
            var v = Burst(level, from, eye, target);
            v.Name = $"hole, its water {level:0.00} m, {from}";
            return v;
        }
        /// <summary>In the hold or a cell from it, as DryVolume.IsNear.</summary>
        static bool NearHold(View v) => v.Height < 1.5 && v.Hold < 0.5;
        /// <summary>Where the plugin drew the water around the eye from the start: at the sea's surface, under it, or in a dry room.</summary>
        static bool AtWater(View v) => v.Height < 0.7 || NearHold(v);
        const int MostBoxes = 24;                   // BoxLo, BoxHi (SurfaceTest.hlsl)

        // A swimmer near a beach: the foam at its edge belongs there, not on the wave before the eyes
        static readonly View[] Swimmer =
        {
            new View { Name = "eye 5 cm up, a beach 8 m off", Under = -0.05, Heading = 50, Shore = 8, Hill = 25 },
            new View { Name = "eye 5 cm up, a beach 20 m off", Under = -0.05, Heading = 50, Shore = 20, Hill = 25 },
            new View { Name = "eye 5 cm up, a flat beach 20 m off", Under = -0.05, Heading = 50, Shore = 20, Steep = 0.03f, Hill = 25 },
            new View { Name = "eye 10 cm up, a beach 45 m off", Under = -0.1, Heading = 50, Shore = 45, Hill = 25 },
            new View { Name = "eye 10 cm up, a flat beach 90 m off", Under = -0.1, Heading = 60, Shore = 90, Steep = 0.03f, Hill = 25 },
            new View { Name = "eye 30 cm up, a beach 20 m off", Under = -0.3, Heading = 50, Shore = 20, Hill = 25 },
            new View { Name = "eye 1 m up, a flat beach 20 m off", Under = -1, Pitch = -5, Heading = 50, Shore = 20, Steep = 0.03f, Hill = 25 },
            new View { Name = "eye 1.7 m up, a beach 20 m off", Under = -1.7, Pitch = -8, Heading = 50, Shore = 20, Hill = 25 },
        };

        /// <summary>What <see cref="Look.Dump"/> wrote of a boat's water.</summary>
        sealed class Sailed
        {
            public readonly int Width, Depth;
            public readonly float[] Patch, Foam;
            readonly float cell, texel, cornerX, cornerZ, cos, sin, foamX, foamZ, hullX, hullZ;

            public Sailed(string path)
            {
                byte[] all = File.ReadAllBytes(path);
                var head = System.Text.Encoding.ASCII.GetString(all, 0, 1023).Trim().Split(' ').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                Width = (int)head[0]; Depth = (int)head[1];
                cell = head[4]; texel = head[5]; cornerX = head[6]; cornerZ = head[7]; cos = head[8]; sin = head[9]; foamX = head[10]; foamZ = head[11]; hullX = head[12]; hullZ = head[13];
                Patch = new float[4 * Width * Depth]; Foam = new float[2 * 512 * 512];
                System.Buffer.BlockCopy(all, 1024 + 4 * Patch.Length, Patch, 0, 4 * Patch.Length);        // the last frame, not the mean
                System.Buffer.BlockCopy(all, 1024 + 8 * Patch.Length, Foam, 0, 4 * Foam.Length);
            }

            /// <summary>--fleet N: more of them around her (m, east and north of her).</summary>
            public static readonly (float East, float North)[] Beside = { (30, -14), (-32, -22), (56, 12), (-64, 16), (16, -66), (-22, 74), (84, -48) };

            /// <summary>As ships with light water (Fleet.hlsli): she herself, or only those beside her, so many of them.</summary>
            public void BindFleet(Reflected r, View view, Vector3 east, Vector3 up, Vector3 north, bool herself, int others)
            {
                var ships = new System.Collections.Generic.List<Vector4>();
                for (int i = herself ? -1 : 0; i < others; i++)
                {
                    float e = i < 0 ? 0 : Beside[i].East, n = i < 0 ? 0 : Beside[i].North;
                    Vector3 low = east * (view.East + e - hullZ) + north * (view.North + n - hullX) - up * (float)view.Height;
                    float x0 = -Vector3.Dot(north, low), z0 = -Vector3.Dot(east, low);
                    ships.Add(new Vector4(north, x0)); ships.Add(new Vector4(east, z0)); ships.Add(new Vector4(1 / cell, Width, Depth, 1));
                    ships.Add(new Vector4((north * cos - east * sin) / texel, (cos * x0 - sin * z0 + cornerX - foamX) / texel));
                    ships.Add(new Vector4((north * sin + east * cos) / texel, (sin * x0 + cos * z0 + cornerZ - foamZ) / texel));
                    ships.Add(new Vector4(1, 0, 0, texel));
                }
                if (ships.Count > 0) r.Set("HullField.FleetShips", ships.ToArray());
                r.Set("HullField.FleetHead", ships.Count / 6, 0, 0, 0);
            }

            /// <summary>Her box so that she is where the view has the boat. Ahead is north, to starboard east.</summary>
            public void Bind(Reflected r, View view, Vector3 east, Vector3 up, Vector3 north)
            {
                Vector3 low = east * (view.East - hullZ) + north * (view.North - hullX) - up * (float)view.Height;
                float x0 = -Vector3.Dot(north, low), z0 = -Vector3.Dot(east, low);
                r.Set("HullField.PatchParams", 1, 1, 0.05f, 0); r.Set("HullField.BoxSize", Width / 2, 2 * cell, Depth / 2, 0);
                r.Set("HullField.BoxAxisX", new Vector4(north, x0)); r.Set("HullField.BoxAxisY", new Vector4(up, (float)view.Height)); r.Set("HullField.BoxAxisZ", new Vector4(east, z0));
                r.Set("HullField.FoamAxisU", new Vector4((north * cos - east * sin) / texel, (cos * x0 - sin * z0 + cornerX - foamX) / texel));
                r.Set("HullField.FoamAxisV", new Vector4((north * sin + east * cos) / texel, (sin * x0 + cos * z0 + cornerZ - foamZ) / texel));
                r.Set("HullField.FoamParams", 1, 0, 0, 0);
                r.Set("HullField.SwellCell", 0, 0, 0, Bits(1 | 1 << 8));      // a texel of the foam map is 0.25 m
            }
        }

        // Label, folder of its shaders, defines, mesh
        sealed class Version
        {
            public string Label;
            public PixelShader FloodPs;
            public VertexShader FloodVs;        // the water in flooding rooms
            public bool Joined;                 // it knows of holes (RoomMouth.hlsli)
            public bool OldCells;               // before step 7b: 128 | distance
            public PixelShader Ps, Place;       // Place: of a version that draws in two steps (SeaPlacePS.hlsl)
            public PixelShader Volume;          // the water around the eye, a pass of its own (WATER_VOLUME)
            public Reflected VolumeReflection;
            public VertexShader[] BubblesVs;    // the bubbles in a ship's water (HullBubblesVS/PS.hlsl): haze, single ones; and what lights them (WATER_BUBBLES)
            public PixelShader[] BubblesPs;
            public PixelShader BubblesLit;
            public Reflected BubblesVsReflection, BubblesPsReflection, BubblesReflection;
            public VertexShader SprayVs;        // the drops of splashes (HullSprayVS/PS.hlsl with SPLASH), and what lights them (WATER_SPRAY)
            public PixelShader SprayPs, SprayLit;
            public Reflected SprayVsReflection, SprayPsReflection, SprayReflection;
            public VertexShader Vs;
            public Dictionary<string, Buffer> Buffers = new Dictionary<string, Buffer>();
            public Reflected Reflection, VsReflection;
            public VertexShader Corner;         // the full-screen triangle with the light in a flooded room (RoomLightVS.hlsl)
            public Reflected CornerReflection;
            public int Cells = OceanQuadtree.GridCells;
            public double Mesh = 4;
            public bool Line;                   // an older copy, which had the strength of a dark line where the eye's depth is now
            public bool Panes;                  // knows of the game's glass (GlassMap.cs)
            public bool Opaque;                 // the sea of the Low preset: no copy of the scene to look into
            public PixelShader Behind;          // for that: the scene's depth in as few texels as the shade
            public PixelShader Shade;           // the shade in the water, a map between the two steps (SeaShadePS.hlsl)
            public Reflected ShadeReflection;
            public PixelShader BedEdges, Bed;   // soften the sun's shadows on the seabed, in the game's mask of them (SeabedShadePS.hlsl)
            public Reflected BedReflection;
            public Texture2D Soft;              // the mask it made
            public ShaderResourceView SoftIn;
            public Texture2D Scene;             // with --shade 1: the scene in the light that mask leaves
            public PixelShader Tint;            // puts dark glass under the sea into the scene's copies (PaneTintPS.hlsl)
            public bool Over;                   // draws the water behind a boat's window for an eye over it, too
            public PixelShader Glass;           // the water before that (WATER_GLASS)
            public Reflected GlassReflection;
            public bool NoBurst;                // the room as if there were no water in it, for what that costs
            public bool Light;                  // --ship: she is one of the ships with light water, not the simulated one
            public int Others;                  // --fleet: how many of the others have water
            public int Side;                    // tell the shaders the eye is over (1) or under (-1) the water, instead of letting them find out
        }

        /// <summary>Constants of a compiled shader by name, so that the test need not know where the game or the plugin keeps them.</summary>
        sealed class Reflected
        {
            public readonly Dictionary<string, byte[]> Data = new Dictionary<string, byte[]>();
            /// <summary>Of its textures and samplers, and of its constant buffers: the game has one of each called CSM.</summary>
            public readonly Dictionary<string, int> Slot = new Dictionary<string, int>(), BufferSlot = new Dictionary<string, int>();
            readonly ShaderReflection r;
            public string Size => $"{r.Description.InstructionCount} instructions, {r.Description.TempRegisterCount} registers";

            public Reflected(byte[] code)
            {
                r = new ShaderReflection(code);
                for (int i = 0; i < r.Description.BoundResources; i++)
                {
                    var b = r.GetResourceBindingDescription(i);
                    if (b.Type != ShaderInputType.ConstantBuffer) { Slot[b.Name] = b.BindPoint; continue; }
                    BufferSlot[b.Name] = b.BindPoint;
                    Data[b.Name] = new byte[r.GetConstantBuffer(b.Name).Description.Size];
                }
            }

            /// <summary>path: Buffer.Variable or Buffer.Variable.Member.Member. Nothing happens when the shader does not have it.</summary>
            public void Set(string path, params float[] v)
            {
                var p = path.Split('.');
                if (!Data.TryGetValue(p[0], out var to)) return;
                var variable = r.GetConstantBuffer(p[0]).GetVariable(p[1]);
                int at;
                try { at = variable.Description.StartOffset; } catch (SharpDX.SharpDXException) { return; }
                var type = variable.GetVariableType();
                for (int i = 2; i < p.Length; i++) { type = type.GetMemberType(p[i]); at += type.Description.Offset; }
                System.Buffer.BlockCopy(v, 0, to, at, Math.Min(4 * v.Length, to.Length - at));
            }

            public void Set(string path, Vector4 v) => Set(path, v.X, v.Y, v.Z, v.W);
            public void Set(string path, Vector3 v) => Set(path, v.X, v.Y, v.Z);
            public void Set(string path, Vector4[] v) => Set(path, v.SelectMany(x => new[] { x.X, x.Y, x.Z, x.W }).ToArray());
            /// <summary>As the game writes them: transposed, for mul(row vector, matrix).</summary>
            public void Set(string path, Matrix m) => Set(path, m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42, m.M13, m.M23, m.M33, m.M43, m.M14, m.M24, m.M34, m.M44);
        }

        /// <summary>Of the game's own shader for its mask of the sun's shadows (Shadows/Shadows.hlsl).</summary>
        static Reflected gameMask;

        static IEnumerable<(string, Reflected)> Stages(Version v) =>
            new[] { ("ps ", v.Reflection), ("vs ", v.VsReflection), ("volume ", v.VolumeReflection), ("bubbles vs ", v.BubblesVsReflection), ("bubbles ps ", v.BubblesPsReflection), ("bubbles ", v.BubblesReflection), ("spray vs ", v.SprayVsReflection), ("spray ps ", v.SprayPsReflection), ("spray ", v.SprayReflection), ("shade ", v.ShadeReflection), ("bed ", v.BedReflection), ("mask ", gameMask), ("glass ", v.GlassReflection), ("corner ", v.CornerReflection) }.Where(x => x.Item2 != null);

        /// <summary>--lamp: no sun, hardly a sky, and a spotlight over the sea (or in it) 15 m from the first splash, as Render/WaterLights.cs hands them over.</summary>
        static void Lamp(Reflected r, View view, Vector3 level, Vector3 up, int where, float bright)
        {
            const string l = "Frame.frame_.Light.", i = "WaterLights.Lights.";
            const float night = 0.01f, wide = 0.7f;      // the tangent of half the cone's angle
            r.Set(l + "directionalLightColor", 0, 0, 0); r.Set("WaterGlobals.SunColor", 0, 0, 0); r.Set("WaterGlobals.AirUp", new Vector4(up, 0));      // no map of the air: it is one of the day
            foreach (var x in new[] { "ambientDiffuseFactor", "ambientSpecularFactor", "skyboxBrightness" }) r.Set(l + x, night);
            r.Set("Frame.frame_.Fog.color", 0.5f * night, 0.6f * night, 0.8f * night);
            Vector3 right = Vector3.Cross(level, up), along = where == 2 ? -level : where == 3 ? level : right;
            float high = where == 4 ? -1 : 2;
            var fell = view.Splashes[0];
            Vector3 at = level * fell.Ahead + right * fell.Aside - up * (float)view.Height - along * 15 + up * high, aside = Vector3.Cross(along, up);
            Vector4 Column(Vector3 v) => new Vector4(v, -Vector3.Dot(v, at));
            Vector4 u = Column(along * 0.5f + aside * (0.5f / wide)), w = Column(along * 0.5f - up * (0.5f / wide)), z = Column(along);
            r.Set("WaterLights.LightParams", 1, 1, 0, 1); r.Set("WaterLights.LightParams2", 1 / 512f, 0, 0, 0);
            r.Set(i + "PosRange", new Vector4(at, 120)); r.Set(i + "ColorFalloff", bright, bright, bright, 60); r.Set(i + "Factors", 1, 1, -1, 0);
            r.Set(i + "SpotDirCos", new Vector4(along, (float)(1 / Math.Sqrt(1 + wide * wide)))); r.Set(i + "UpHeight", new Vector4(up, high)); r.Set(i + "Rect", 0, 0, 1e4f, 1e4f);
            r.Set(i + "Shadow", new Matrix(u.X, w.X, z.X, z.X, u.Y, w.Y, z.Y, z.Y, u.Z, w.Z, z.Z, z.Z, u.W, w.W, z.W, z.W));
        }

        static float Bits(int v) => BitConverter.ToSingle(BitConverter.GetBytes(v), 0);
        static Vector4 Cell(Vector3D p, double units, out Vector4 frac, float w)
        {
            p *= units;
            var c = new Vector3D(Math.Floor(p.X), Math.Floor(p.Y), Math.Floor(p.Z));
            frac = new Vector4((Vector3)(p - c), w);
            return new Vector4(Bits((int)c.X), Bits((int)c.Y), Bits((int)c.Z), (float)units);
        }

        static Texture2D Target(Gpu gpu, int w, int h, Format format, BindFlags flags, int levels = 1, int slices = 1, ResourceOptionFlags options = ResourceOptionFlags.None) =>
            new Texture2D(gpu.Device, new Texture2DDescription
            {
                Width = w, Height = h, ArraySize = slices, MipLevels = levels, Format = format, SampleDescription = new SampleDescription(1, 0), BindFlags = flags, OptionFlags = options,
            });

        static ShaderResourceView Cube(Gpu gpu, int size, Func<Random, Vector4> color)
        {
            var random = new Random(5);
            using (var t = Target(gpu, size, size, Format.R16G16B16A16_Float, BindFlags.ShaderResource | BindFlags.RenderTarget, 0, 6, ResourceOptionFlags.TextureCube | ResourceOptionFlags.GenerateMipMaps))
            {
                var px = new ushort[size * size * 4];
                for (int f = 0; f < 6; f++)
                {
                    for (int i = 0; i < size * size; i++)
                    {
                        var c = color(random);
                        px[4 * i] = Half(c.X); px[4 * i + 1] = Half(c.Y); px[4 * i + 2] = Half(c.Z); px[4 * i + 3] = Half(1);
                    }
                    gpu.Ctx.UpdateSubresource(px, t, f * t.Description.MipLevels, size * 8);
                }
                var v = new ShaderResourceView(gpu.Device, t);
                gpu.Ctx.GenerateMips(v);
                return v;
            }
        }

        static ushort Half(float v) => (ushort)(new VRageMath.PackedVector.HalfVector4(v, 0, 0, 0).PackedValue & 0xffff);

        static void Fill(Gpu gpu, Buffer to, byte[] data)
        {
            var box = gpu.Ctx.MapSubresource(to, 0, MapMode.WriteDiscard, SharpDX.Direct3D11.MapFlags.None);
            Marshal.Copy(data, 0, box.DataPointer, data.Length);
            gpu.Ctx.UnmapSubresource(to, 0);
        }

        static Buffer Constants(Gpu gpu, int size) => new Buffer(gpu.Device, (size + 15) & ~15, ResourceUsage.Dynamic, BindFlags.ConstantBuffer, CpuAccessFlags.Write, ResourceOptionFlags.None, 0);

        static byte[] Raw<T>(T v) where T : struct
        {
            var bytes = new byte[System.Runtime.InteropServices.Marshal.SizeOf(v)];
            var pin = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
            System.Runtime.InteropServices.Marshal.StructureToPtr(v, pin.AddrOfPinnedObject(), false);
            pin.Free();
            return bytes;
        }

        static byte[] Bytes(Vector4[] v)
        {
            var b = new byte[16 * v.Length];
            var pin = GCHandle.Alloc(v, GCHandleType.Pinned);
            try { Marshal.Copy(pin.AddrOfPinnedObject(), b, 0, b.Length); } finally { pin.Free(); }
            return b;
        }

        static readonly (string, string)[][] ShadowMacros =
        {
            new[] { ("NO_SHADOWS", "") }, new[] { ("ENABLE_PCF", ""), ("PoissonSamplesNum", "8") },
            new[] { ("ENABLE_PCF", ""), ("PoissonSamplesNum", "12"), ("HIGHER_CASCADE_PREFERENCE", ""), ("ENABLE_CASCADE_BLEND", "") },
            new[] { ("ENABLE_PCF", ""), ("PoissonSamplesNum", "16"), ("HIGHER_CASCADE_PREFERENCE", ""), ("ENABLE_DISTORTION", ""), ("ENABLE_CASCADE_BLEND", "") },
        };

        public static void Run(Gpu gpu, Dictionary<string, string> opt, string outDir, string plugin, string gameShaders)
        {
            int only = (int)Program.F(opt, "view", -1), frames = (int)Program.F(opt, "frames", 60), shadows = (int)Program.F(opt, "shadows", 2);
            int upTo = (int)Program.F(opt, "upto", only);      // --view N --upto M: those from N to M
            bool pictures = Program.F(opt, "pictures", 1) > 0, waterline = Program.F(opt, "waterline", 0) > 0, flooded = Program.F(opt, "waterline", 0) == 4, holed = Program.F(opt, "waterline", 0) == 7, bursting = holed || Program.F(opt, "waterline", 0) == 5,
                boats = Program.F(opt, "waterline", 0) == 6, room = flooded || bursting || boats || Program.F(opt, "waterline", 0) == 2;
            float covers = waterline ? Program.F(opt, "glass", 0) : 0;       // a pane in the window, drawn after it all as the game does: how much it covers. 2: a black wall there instead
            bool wall = covers > 1;
            float exposure = Program.F(opt, "exposure", 1);     // how many times brighter the picture is shown, as the game's eye gets used to the dark
            float indoor = Program.F(opt, "indoor", 0);     // a closed room, no lamp on: the share of the open sky's light that its walls and the game's near sky map have. 0: as bright as outside
            bool shade = Program.F(opt, "shade", 0) > 0, splash = Program.F(opt, "splash", 0) > 0;
            int lamp = splash ? (int)Program.F(opt, "lamp", 0) : 0;     // night, and one spotlight on the splash: 1 from the left, 2 against the eye, 3 from the eye's side, 4 as 1 but in the water
            var sailing = opt.TryGetValue("ship", out string sailed) ? new Sailed(sailed) : null;
            var views = splash ? waterline ? SplashingBelow : Splashing : boats ? Holds : holed ? Holed : bursting ? Program.F(opt, "high", 0) > 0 ? HighBurst : Bursting : flooded ? Flooded : Program.F(opt, "waterline", 0) > 2 ? Swimmer : room ? Windows : waterline ? Waterline : shade ? Shades : sailing != null ? Sailing : Views;
            int face = (int)Program.F(opt, "place", 0);
            var ctx = gpu.Ctx;
            Texture2D glass = null; ShaderResourceView glassIn = null;      // of --lamp
            // --sweep FROM:TO:N: N moments of the burst instead, from three places in turn, to look for broken pixels
            if (opt.TryGetValue("sweep", out var sweep))
            {
                var s = sweep.Split(':').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                views = Enumerable.Range(0, (int)s[2]).Select(i => (At: s[0] + (s[1] - s[0]) * i / Math.Max(s[2] - 1, 1), Place: i % 3)).Select(v => v.Place == 0 ? Wreck(v.At)
                    : v.Place == 1 ? Burst(v.At, "near", new Vector3(26, 7.6f, 24), new Vector3(20, 4.6f, 12)) : Burst(v.At, "the other side", new Vector3(8, 13, -24), new Vector3(18, 4, 6))).ToArray();
            }
            // --wreck S --handover S: around the moment the box of the sinking ship takes the water over
            if (bursting && opt.ContainsKey("handover"))
            {
                float at = Program.F(opt, "handover", 0);
                if (at > 60) at = Program.F(opt, "wreck", 0) + 0.1f;        // never: to compare
                View Side(float t) => Burst(t, "the other side", new Vector3(8, 13, -24), new Vector3(18, 4, 6));
                views = new[] { Wreck(at - 1 / 30f), Wreck(at), Wreck(at + 1 / 30f), Side(at - 1 / 30f), Side(at), Side(at + 1 / 30f), Wreck(at + 0.4f), Wreck(at + 1), Wreck(at + 2), Side(at + 1), Wreck(at + 4), Wreck(at + 8) };
            }
            // --wreck S --rim 1: across the rim of the hole that the hull leaves, from where the game test's film looks at it (filmblast) and from lower down
            else if (bursting && opt.ContainsKey("wreck") && Program.F(opt, "rim", 0) > 0)
            {
                float at = Program.F(opt, "wreck", 0);
                views = new[] { 0.3f, 0.7f, 1.2f }.SelectMany(t => new[]
                {
                    Burst(at + t, "the film", new Vector3(20, 13.7f, -22), new Vector3(20, 4.7f, 8)),
                    Burst(at + t, "low", new Vector3(8, 8.7f, -9), new Vector3(20, 4.7f, 10)),
                }).ToArray();
            }
            bool plunge = bursting && opt.ContainsKey("plunge");
            // --plunge 4 --sweep FROM:TO:N: N moments of the fall from one place, for a film
            bool filmed = plunge && opt.ContainsKey("sweep");
            if (filmed) views = views.Select(v => Burst(v.At, "from outside", new Vector3(-14, BurstScene.Sea + 7, -38), new Vector3(12.5f, BurstScene.Sea + 5, 5))).ToArray();
            if (plunge && !filmed) views = Program.F(opt, "plunge", 1) > 4 ? FallingLong() : Program.F(opt, "plunge", 1) > 3 ? Falling() : Program.F(opt, "plunge", 1) > 2 ? GoingLong() : Going(Program.F(opt, "plunge", 1) > 1);
            var times_ = views.Where((v, i) => only < 0 || i >= only && i <= upTo).Select(v => v.At).Distinct().ToArray();
            var burst = !bursting ? null : plunge ? new SinkScene(gpu, opt, times_) : new BurstScene(gpu, opt, times_, holed ? times_ : null);
            if (bursting && Program.F(opt, "sink", 0) > 0) return;      // numbers only
            var versions = new List<Version>();
            var wanted = (opt.TryGetValue("of", out var of) ? of : "now").Split(',');
            ComputeShader maskCs = null;
            if (!waterline && shadows > 0)
            {
                var code = gpu.Bytecode(ShaderText.Flatten(Path.Combine(gameShaders, "Shadows", "Shadows.hlsl"), gameShaders), "__compute_shader", "cs_5_0", ShaderFlags.None, ShadowMacros[shadows]);
                maskCs = new ComputeShader(gpu.Device, code); gameMask = new Reflected(code);
            }
            var compiled = new (byte[] vs, byte[] ps, byte[] place, byte[] volume)[wanted.Length];
            var opaque = new bool[wanted.Length];
            System.Threading.Tasks.Parallel.For(0, wanted.Length, i =>
            {
                var p = wanted[i].Split('|');
                string folder = p.Length > 1 && p[1] != "" ? p[1] : plugin;
                var macros = ShadowMacros[shadows].Concat(new[] { ("WATER_REFRACTION", "") }).ToList();
                var rooms = room ? new[] { ("DRY_ROOMS", "") } : new (string, string)[0];
                macros.AddRange(rooms);
                if (p.Length > 2 && p[2] != "") macros.AddRange(p[2].Split('+').Select(x => x.Contains("=") ? (x.Split('=')[0], x.Split('=')[1]) : (x, "1")));
                opaque[i] = macros.RemoveAll(x => x.Item1 == "OPAQUE") > 0;
                if (opaque[i]) macros.RemoveAll(x => x.Item1 == "WATER_REFRACTION");        // the sea of the Low preset
                compiled[i] = (gpu.Bytecode(ShaderText.Flatten(Path.Combine(folder, "WaterVS.hlsl"), gameShaders), "__vertex_shader", "vs_5_0", ShaderFlags.None, macros.ToArray()),
                    gpu.Bytecode(ShaderText.Flatten(Path.Combine(folder, "WaterPS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None, macros.ToArray()),
                    File.Exists(Path.Combine(folder, "SeaPlacePS.hlsl")) ? gpu.Bytecode(ShaderText.Flatten(Path.Combine(folder, "SeaPlacePS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None, rooms) : null,
                    waterline ? gpu.Bytecode(ShaderText.Flatten(Path.Combine(folder, "WaterPS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None, ShadowMacros[shadows].Concat(new[] { ("WATER_REFRACTION", ""), ("WATER_VOLUME", "") }).Concat(rooms).ToArray()) : null);
            });
            for (int i = 0; i < wanted.Length; i++)
            {
                var p = wanted[i].Split('|');
                var v = new Version { Label = p[0], Opaque = opaque[i], Vs = new VertexShader(gpu.Device, compiled[i].vs), Ps = new PixelShader(gpu.Device, compiled[i].ps), Reflection = new Reflected(compiled[i].ps), VsReflection = new Reflected(compiled[i].vs) };
                v.Line = File.ReadAllText(Path.Combine(p.Length > 1 && p[1] != "" ? p[1] : plugin, "WaterPS.hlsl")).Contains("float meniscus");
                if (compiled[i].place != null) v.Place = new PixelShader(gpu.Device, compiled[i].place);
                if (compiled[i].volume != null) { v.Volume = new PixelShader(gpu.Device, compiled[i].volume); v.VolumeReflection = new Reflected(compiled[i].volume); }
                string home = p.Length > 1 && p[1] != "" ? p[1] : plugin;
                v.OldCells = !File.ReadAllText(Path.Combine(home, "DryRooms.hlsli")).Contains("DryLevel");
                v.Panes = File.ReadAllText(Path.Combine(home, "WaterPS.hlsl")).Contains("PaneDepth");
                if (shadows > 0 && File.Exists(Path.Combine(home, "SeaShadePS.hlsl")))
                {
                    var code = gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "SeaShadePS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None);
                    v.Shade = new PixelShader(gpu.Device, code); v.ShadeReflection = new Reflected(code);
                    if (v.Opaque && File.ReadAllText(Path.Combine(home, "SeaShadePS.hlsl")).Contains("SEA_BEHIND"))
                        v.Behind = new PixelShader(gpu.Device, gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "SeaShadePS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None, ("SEA_BEHIND", "1")));
                }
                if (!waterline && shadows > 0 && File.Exists(Path.Combine(home, "SeabedShadePS.hlsl")))
                {
                    var code = gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "SeabedShadePS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None);
                    v.Bed = new PixelShader(gpu.Device, code); v.BedReflection = new Reflected(code);
                    v.BedEdges = new PixelShader(gpu.Device, gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "SeabedShadePS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None, ("SEABED_EDGES", "1")));
                }
                if (shade) v.Scene = Target(gpu, W, H, Format.R11G11B10_Float, BindFlags.ShaderResource);
                if (covers > 0 && !wall && File.Exists(Path.Combine(home, "PaneTintPS.hlsl")))
                    v.Tint = new PixelShader(gpu.Device, gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "PaneTintPS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None));
                v.Over = File.ReadAllText(Path.Combine(home, "WaterPS.hlsl")).Contains("DryHead.w");
                if (room && File.Exists(Path.Combine(home, "RoomLightVS.hlsl")))
                {
                    var code = gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "RoomLightVS.hlsl"), gameShaders), "__vertex_shader", "vs_5_0", ShaderFlags.None);
                    v.Corner = new VertexShader(gpu.Device, code); v.CornerReflection = new Reflected(code);
                }
                if (v.Panes && covers > 0)
                {
                    var code = gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "WaterPS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None,
                        ShadowMacros[0].Concat(new[] { ("WATER_REFRACTION", ""), ("WATER_VOLUME", ""), ("WATER_GLASS", "") }).Concat(room ? new[] { ("DRY_ROOMS", "") } : new (string, string)[0]).ToArray());
                    v.Glass = new PixelShader(gpu.Device, code); v.GlassReflection = new Reflected(code);
                }
                if (bursting && !holed)
                {
                    v.FloodVs = new VertexShader(gpu.Device, gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "BurstVS.hlsl"), gameShaders), "__vertex_shader", "vs_5_0", ShaderFlags.None));
                    v.FloodPs = new PixelShader(gpu.Device, gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "BurstPS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None));
                }
                v.Joined = File.Exists(Path.Combine(home, "RoomMouth.hlsli"));
                bool falls = splash && File.Exists(Path.Combine(home, "Splash.hlsli"));
                if (falls || plunge)
                {
                    var its = falls ? new[] { ("SPLASH", "1") } : new (string, string)[0];
                    byte[] vs = gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "HullSprayVS.hlsl"), gameShaders), "__vertex_shader", "vs_5_0", ShaderFlags.None, its),
                        ps = gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "HullSprayPS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None, its),
                        lit = gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "WaterPS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None, ShadowMacros[shadows].Concat(new[] { ("WATER_SPRAY", "") }).ToArray());
                    v.SprayVs = new VertexShader(gpu.Device, vs); v.SprayPs = new PixelShader(gpu.Device, ps); v.SprayLit = new PixelShader(gpu.Device, lit);
                    v.SprayVsReflection = new Reflected(vs); v.SprayPsReflection = new Reflected(ps); v.SprayReflection = new Reflected(lit);
                }
                if (falls && waterline || bursting && !holed && File.Exists(Path.Combine(home, "HullBubblesVS.hlsl")))
                {
                    var its = falls ? new[] { ("SPLASH", "1") } : new (string, string)[0];
                    var kinds = new[] { its, its.Concat(new[] { ("SINGLE", "1") }).ToArray() };
                    var vs = kinds.Select(x => gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "HullBubblesVS.hlsl"), gameShaders), "__vertex_shader", "vs_5_0", ShaderFlags.None, x)).ToArray();
                    var ps = kinds.Select(x => gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "HullBubblesPS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None, x)).ToArray();
                    var lit = gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "WaterPS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None, ShadowMacros[0].Concat(new[] { ("WATER_BUBBLES", "") }).Concat(room ? new[] { ("DRY_ROOMS", "") } : new (string, string)[0]).ToArray());
                    v.BubblesVs = vs.Select(x => new VertexShader(gpu.Device, x)).ToArray(); v.BubblesPs = ps.Select(x => new PixelShader(gpu.Device, x)).ToArray(); v.BubblesLit = new PixelShader(gpu.Device, lit);
                    v.BubblesVsReflection = new Reflected(vs[0]); v.BubblesPsReflection = new Reflected(ps[0]); v.BubblesReflection = new Reflected(lit);
                }
                if (flooded || holed)
                {
                    v.FloodVs = new VertexShader(gpu.Device, gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "FloodVS.hlsl"), gameShaders), "__vertex_shader", "vs_5_0", ShaderFlags.None));
                    v.FloodPs = new PixelShader(gpu.Device, gpu.Bytecode(ShaderText.Flatten(Path.Combine(home, "FloodPS.hlsl"), gameShaders), "__pixel_shader", "ps_5_0", ShaderFlags.None));
                }
                foreach (var o in p.Skip(3))
                    if (o.StartsWith("cells=")) v.Cells = int.Parse(o.Substring(6));
                    else if (o.StartsWith("mesh=")) v.Mesh = double.Parse(o.Substring(5));
                    else if (o == "burst=0") v.NoBurst = true;
                    else if (o == "light=1") v.Light = true;
                    else if (o.StartsWith("others=")) v.Others = int.Parse(o.Substring(7));
                    else if (o.StartsWith("side=")) v.Side = int.Parse(o.Substring(5));
                foreach (var (prefix, r) in Stages(v))
                    foreach (var b in r.Data) v.Buffers[prefix + b.Key] = Constants(gpu, b.Value.Length);
                versions.Add(v);
            }

            const string own = "SurfaceTest.hlsl";
            var corner = gpu.CompileVertex(own, "TEST_VS");
            PixelShader scenePs = gpu.CompilePixel(own, "TEST_SCENE"), shadowPs = gpu.CompilePixel(own, "TEST_SHADOW"), showPs = gpu.CompilePixel(own, "TEST_SHOW"), airPs = gpu.CompilePixel(own, "TEST_AIR"),
                glassPs = gpu.CompilePixel(own, "TEST_GLASS"), resolvePs = gpu.CompilePixel(own, "TEST_RESOLVE");
            var test = Constants(gpu, 16 * (9 + 2 * MostBoxes + 2));
            const Format hdr = Format.R11G11B10_Float;
            var depthView = new ShaderResourceViewDescription { Format = Format.R32_Float_X8X24_Typeless, Dimension = ShaderResourceViewDimension.Texture2D, Texture2D = { MipLevels = 1 } };
            var depthTarget = new DepthStencilViewDescription { Format = Format.D32_Float_S8X24_UInt, Dimension = DepthStencilViewDimension.Texture2D };
            using (var color = Target(gpu, W, H, hdr, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var colorCopy = Target(gpu, W, H, hdr, BindFlags.RenderTarget | BindFlags.ShaderResource))
            using (var depth = Target(gpu, W, H, Format.R32G8X24_Typeless, BindFlags.DepthStencil | BindFlags.ShaderResource)) using (var depthCopy = Target(gpu, W, H, Format.R32G8X24_Typeless, BindFlags.DepthStencil | BindFlags.ShaderResource))
            using (var seaDepth = Target(gpu, W, H, Format.R32_Float, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var seaSwell = Target(gpu, W, H, Format.R16G16B16A16_Float, BindFlags.RenderTarget | BindFlags.ShaderResource))
            using (var seaDepthIn = new ShaderResourceView(gpu.Device, seaDepth)) using (var seaSwellIn = new ShaderResourceView(gpu.Device, seaSwell))
            using (var seaDepthOut = new RenderTargetView(gpu.Device, seaDepth)) using (var seaSwellOut = new RenderTargetView(gpu.Device, seaSwell))
            using (var notSky = new DepthStencilState(gpu.Device, new DepthStencilStateDescription { IsDepthEnabled = true, DepthWriteMask = DepthWriteMask.Zero, DepthComparison = Comparison.Less }))
            using (var screen = Target(gpu, W, H, Format.B8G8R8A8_UNorm, BindFlags.RenderTarget))
            using (var read = new Texture2D(gpu.Device, new Texture2DDescription { Width = W, Height = H, ArraySize = 1, MipLevels = 1, Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CpuAccessFlags = CpuAccessFlags.Read }))
            using (var dark = Target(gpu, W, H, Format.R16G16B16A16_Float, BindFlags.ShaderResource)) using (var noLight = new ShaderResourceView(gpu.Device, dark))      // no lamp shines, nothing glows
            using (var maps = Target(gpu, ShadowSize, ShadowSize, Format.R32_Typeless, BindFlags.DepthStencil | BindFlags.ShaderResource, 1, Cascades))
            using (var air = Target(gpu, 128, 128, Format.R16G16B16A16_Float, BindFlags.RenderTarget | BindFlags.ShaderResource, 0, 1, ResourceOptionFlags.GenerateMipMaps))
            using (var airIn = new ShaderResourceView(gpu.Device, air)) using (var airOut = new RenderTargetView(gpu.Device, air))
            using (var colorIn = new ShaderResourceView(gpu.Device, color)) using (var colorOut = new RenderTargetView(gpu.Device, color)) using (var copyIn = new ShaderResourceView(gpu.Device, colorCopy))
            using (var shadeMap = Target(gpu, (W + Shade - 1) / Shade, (H + Shade - 1) / Shade, Format.R8G8_UNorm, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var shadeIn = new ShaderResourceView(gpu.Device, shadeMap)) using (var shadeOut = new RenderTargetView(gpu.Device, shadeMap))
            using (var mask = Target(gpu, W, H, Format.R8_UNorm, BindFlags.UnorderedAccess | BindFlags.ShaderResource)) using (var maskIn = new ShaderResourceView(gpu.Device, mask)) using (var maskOut = new UnorderedAccessView(gpu.Device, mask))
            using (var behindMap = Target(gpu, (W + Shade - 1) / Shade, (H + Shade - 1) / Shade, Format.R32_Float, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var behindIn = new ShaderResourceView(gpu.Device, behindMap)) using (var behindOut = new RenderTargetView(gpu.Device, behindMap))
            using (var edges = Target(gpu, (W + Shade - 1) / Shade, (H + Shade - 1) / Shade, Format.R8_UNorm, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var edgesIn = new ShaderResourceView(gpu.Device, edges)) using (var edgesOut = new RenderTargetView(gpu.Device, edges))
            using (var softMask = Target(gpu, W, H, Format.R8_UNorm, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var softIn = new ShaderResourceView(gpu.Device, softMask)) using (var softOut = new RenderTargetView(gpu.Device, softMask))
            using (var tinted = Target(gpu, W, H, hdr, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var tintedIn = new ShaderResourceView(gpu.Device, tinted)) using (var tintedOut = new RenderTargetView(gpu.Device, tinted))
            using (var tintedDepth = Target(gpu, W, H, Format.R32G8X24_Typeless, BindFlags.DepthStencil | BindFlags.ShaderResource)) using (var tintedDepthIn = new ShaderResourceView(gpu.Device, tintedDepth, depthView)) using (var tintedDepthOut = new DepthStencilView(gpu.Device, tintedDepth, depthTarget))
            using (var bare = Target(gpu, W, H, hdr, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var bareIn = new ShaderResourceView(gpu.Device, bare))
            using (var depthOut = new DepthStencilView(gpu.Device, depth, depthTarget)) using (var depthCopyIn = new ShaderResourceView(gpu.Device, depthCopy, depthView)) using (var depthIn = new ShaderResourceView(gpu.Device, depth, depthView))
            using (var pane = Target(gpu, W, H, Format.R32G8X24_Typeless, BindFlags.DepthStencil | BindFlags.ShaderResource)) using (var paneOut = new DepthStencilView(gpu.Device, pane, depthTarget)) using (var paneIn = new ShaderResourceView(gpu.Device, pane, depthView))
            using (var paneRead = new DepthStencilView(gpu.Device, pane, new DepthStencilViewDescription { Format = Format.D32_Float_S8X24_UInt, Dimension = DepthStencilViewDimension.Texture2D, Flags = DepthStencilViewFlags.ReadOnlyDepth }))
            using (var sum = Target(gpu, W, H, Format.R16G16B16A16_Float, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var sumOut = new RenderTargetView(gpu.Device, sum)) using (var sumIn = new ShaderResourceView(gpu.Device, sum))
            using (var cover = Target(gpu, W, H, Format.R8_UNorm, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var coverOut = new RenderTargetView(gpu.Device, cover)) using (var coverIn = new ShaderResourceView(gpu.Device, cover))
            using (var inFront = new DepthStencilState(gpu.Device, new DepthStencilStateDescription { IsDepthEnabled = true, DepthWriteMask = DepthWriteMask.Zero, DepthComparison = Comparison.Greater }))
            using (var screenOut = new RenderTargetView(gpu.Device, screen))
            using (var mapsIn = new ShaderResourceView(gpu.Device, maps, new ShaderResourceViewDescription { Format = Format.R32_Float, Dimension = ShaderResourceViewDimension.Texture2DArray, Texture2DArray = { MipLevels = 1, ArraySize = Cascades } }))
            using (var box = Cube(gpu, 1024, r => { float s = r.Next(400) == 0 ? 1 : 0.004f; return new Vector4(s, s, s * 1.1f, 1); }))
            using (var probe = Cube(gpu, 256, r => new Vector4(0.4f, 0.5f, 0.7f, 1)))
            using (var nearProbe = Cube(gpu, 256, r => new Vector4(new Vector3(0.4f, 0.5f, 0.7f) * (indoor > 0 ? indoor : 1), 1)))
            using (var brdf = Target(gpu, 64, 64, Format.R16G16_Float, BindFlags.ShaderResource)) using (var brdfIn = new ShaderResourceView(gpu.Device, brdf))
            using (var foamMap = Target(gpu, 512, 512, Format.R16G16_Float, BindFlags.ShaderResource)) using (var foamIn = new ShaderResourceView(gpu.Device, foamMap))
            using (var patchMap = Target(gpu, sailing?.Width ?? 192, sailing?.Depth ?? 128, Format.R16G16B16A16_Float, BindFlags.ShaderResource)) using (var patchIn = new ShaderResourceView(gpu.Device, patchMap))
            using (var fleetPatches = Target(gpu, 256, 256, Format.R16G16B16A16_Float, BindFlags.ShaderResource, slices: 8)) using (var fleetPatchesIn = new ShaderResourceView(gpu.Device, fleetPatches))
            using (var fleetFoams = Target(gpu, 512, 512, Format.R16G16_Float, BindFlags.ShaderResource, slices: 8)) using (var fleetFoamsIn = new ShaderResourceView(gpu.Device, fleetFoams))
            using (var noiseMap = new Texture3D(gpu.Device, new Texture3DDescription { Width = CausticNoise.Size, Height = CausticNoise.Size, Depth = CausticNoise.Size, MipLevels = 1, Format = Format.R16_SNorm, BindFlags = BindFlags.ShaderResource }))
            using (var noiseIn = new ShaderResourceView(gpu.Device, noiseMap))
            using (var patternMap = new Texture2D(gpu.Device, new Texture2DDescription { Width = FoamPattern.Size, Height = FoamPattern.Size, ArraySize = FoamPattern.Slices, MipLevels = FoamPattern.Levels, Format = Format.R8G8B8A8_SNorm, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource }))
            using (var patternIn = new ShaderResourceView(gpu.Device, patternMap))
            using (var write = new DepthStencilState(gpu.Device, new DepthStencilStateDescription { IsDepthEnabled = true, DepthWriteMask = DepthWriteMask.All, DepthComparison = Comparison.Greater }))
            using (var always = new DepthStencilState(gpu.Device, new DepthStencilStateDescription { IsDepthEnabled = true, DepthWriteMask = DepthWriteMask.All, DepthComparison = Comparison.Always }))
            using (var bothSides = new RasterizerState(gpu.Device, new RasterizerStateDescription { FillMode = FillMode.Solid, CullMode = CullMode.None }))
            using (var quarter = Target(gpu, (W + 3) / 4, (H + 3) / 4, Format.R16G16B16A16_Float, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var quarterOut = new RenderTargetView(gpu.Device, quarter)) using (var quarterIn = new ShaderResourceView(gpu.Device, quarter))
            using (var half = Target(gpu, (W + 3) / 4 * 2, (H + 3) / 4 * 2, Format.R16G16B16A16_Float, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var halfOut = new RenderTargetView(gpu.Device, half)) using (var halfIn = new ShaderResourceView(gpu.Device, half))
            using (var drops = Target(gpu, (W + 1) / 2, (H + 1) / 2, Format.R16G16B16A16_Float, BindFlags.RenderTarget | BindFlags.ShaderResource)) using (var dropsOut = new RenderTargetView(gpu.Device, drops)) using (var dropsIn = new ShaderResourceView(gpu.Device, drops))
            using (var sprite = new Texture2D(gpu.Device, new Texture2DDescription { Width = SpraySprite.Size, Height = SpraySprite.Size, MipLevels = SpraySprite.Levels, ArraySize = 1, Format = Format.R8G8_UNorm, SampleDescription = new SampleDescription(1, 0), BindFlags = BindFlags.ShaderResource }))
            using (var spriteIn = new ShaderResourceView(gpu.Device, sprite))
            using (var sea = new SeaOnGpu(gpu)) using (var timer = new StageTimer(gpu))
            using (var count = new Query(gpu.Device, new QueryDescription { Type = QueryType.PipelineStatistics })) using (var seen = new Query(gpu.Device, new QueryDescription { Type = QueryType.Occlusion }))
            {
                // light = light * the second output + the first, as WaterRenderer.DrawVolumeInternal
                var dual = BlendStateDescription.Default();
                dual.RenderTarget[0] = new RenderTargetBlendDescription { IsBlendEnabled = true, RenderTargetWriteMask = ColorWriteMaskFlags.All, BlendOperation = BlendOperation.Add, SourceBlend = BlendOption.One, DestinationBlend = BlendOption.SecondarySourceColor,
                    AlphaBlendOperation = BlendOperation.Add, SourceAlphaBlend = BlendOption.Zero, DestinationAlphaBlend = BlendOption.One };
                var overIt = new BlendState(gpu.Device, dual);
                // As the game sums up its glass, as WaterRenderer.DrawBeforeGlass puts water before that sum, and as the game lays it over the picture
                dual.RenderTarget[0].SourceBlend = BlendOption.DestinationAlpha;
                var beforeGlass = new BlendState(gpu.Device, dual);
                var multiply = BlendStateDescription.Default();
                multiply.RenderTarget[0] = new RenderTargetBlendDescription(true, BlendOption.Zero, BlendOption.SourceColor, BlendOperation.Add, BlendOption.Zero, BlendOption.One, BlendOperation.Add, ColorWriteMaskFlags.Red | ColorWriteMaskFlags.Green | ColorWriteMaskFlags.Blue);
                var times = new BlendState(gpu.Device, multiply);
                RenderTargetBlendDescription Blend(BlendOption from, BlendOption to) => new RenderTargetBlendDescription { IsBlendEnabled = true, RenderTargetWriteMask = ColorWriteMaskFlags.All, BlendOperation = BlendOperation.Add, SourceBlend = from,
                    DestinationBlend = to, AlphaBlendOperation = BlendOperation.Add, SourceAlphaBlend = BlendOption.One, DestinationAlphaBlend = BlendOption.One };
                var twice = BlendStateDescription.Default();
                twice.IndependentBlendEnable = true;
                twice.RenderTarget[0] = Blend(BlendOption.One, BlendOption.One); twice.RenderTarget[1] = Blend(BlendOption.Zero, BlendOption.InverseSourceColor);
                var addGlass = new BlendState(gpu.Device, twice);
                var last = BlendStateDescription.Default();
                last.RenderTarget[0] = Blend(BlendOption.One, BlendOption.SourceAlpha);
                var layGlass = new BlendState(gpu.Device, last);
                last.RenderTarget[0] = Blend(BlendOption.One, BlendOption.One);
                var addUp = new BlendState(gpu.Device, last);
                last.RenderTarget[0] = Blend(BlendOption.One, BlendOption.InverseSourceAlpha);
                var layOver = new BlendState(gpu.Device, last);
                if (splash || bursting && !holed)
                {
                    var pictures_ = SpraySprite.Make();
                    for (int m = 0; m < pictures_.Length; m++) ctx.UpdateSubresource(pictures_[m], sprite, m, 2 * (SpraySprite.Size >> m));
                }
                // The room: 12 x 12 x 12 cells of half a metre, all dry, each with its distance to the room's end
                ShaderResourceView RoomCells(int number)
                {
                    var cells = new uint[12 * 12 * 3];
                    for (int i = 0; i < 12 * 12 * 12; i++)
                    {
                        int To(int c) => Math.Min(c, 11 - c);
                        cells[i / 4] |= (uint)(number + 1 + Math.Min(To(i % 12), Math.Min(To(i / 12 % 12), To(i / 144)))) << (i % 4 * 8);
                    }
                    return new ShaderResourceView(gpu.Device, Buffer.Create(gpu.Device, BindFlags.ShaderResource, cells, 0, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
                }
                byte[] Hold()
                {
                    var data = new byte[12 * 7 * 12];
                    for (int i = 0; i < data.Length; i++)
                    {
                        int x = i % 12, y = i / 12 % 7, z = i / 84;
                        data[i] = (byte)(17 + Math.Min(Math.Min(Math.Min(x, 11 - x), Math.Min(z, 11 - z)), Math.Min(y, 6 - y)));
                    }
                    return data;
                }
                ShaderResourceView roomCells = boats ? Cells(Hold()) : plunge ? RoomCells(0) : bursting ? Cells(burst.Volume.Data) : RoomCells((flooded ? 2 : 1) << 4), oldCells = RoomCells(128);
                ShaderResourceView Cells(byte[] data)
                {
                    var cells = new uint[(data.Length + 3) / 4];
                    System.Buffer.BlockCopy(data, 0, cells, 0, data.Length);
                    return new ShaderResourceView(gpu.Device, Buffer.Create(gpu.Device, BindFlags.ShaderResource, cells, 0, ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, 4));
                }
                int floodVertices = 6;
                var floodSquares = Constants(gpu, ClientPlugin.Render.FloodLay.Rows * 16);
                SamplerState Sampler(Filter f, TextureAddressMode a, Comparison c) => new SamplerState(gpu.Device, new SamplerStateDescription
                    { Filter = f, AddressU = a, AddressV = a, AddressW = a, ComparisonFunction = c, MaximumAnisotropy = 1, MaximumLod = float.MaxValue });
                if (lamp > 0)
                {
                    // A glass with bars, as the game's big front light has
                    const int side = 1024;
                    glass = Target(gpu, side, side, Format.R8_UNorm, BindFlags.ShaderResource, 11);
                    var was = Enumerable.Range(0, side * side).Select(i =>
                    {
                        double x = (i % side + 0.5) / side * 2 - 1, y = (i / side + 0.5) / side * 2 - 1, from = Math.Sqrt(x * x + y * y);
                        return Math.Min(1, Math.Max(0, (0.85 - from) / 0.55)) * (Math.Abs(y * 8 - Math.Round(y * 8)) < 0.13 ? 0.3 : 1);
                    }).ToArray();
                    for (int m = 0, w = side; w > 0; m++, w /= 2)
                    {
                        if (m > 0) { var finer = was; int f = 2 * w; was = Enumerable.Range(0, w * w).Select(i => { int a = 2 * (i % w) + 2 * (i / w) * f; return (finer[a] + finer[a + 1] + finer[a + f] + finer[a + f + 1]) / 4; }).ToArray(); }
                        ctx.UpdateSubresource(was.Select(x => (byte)(255 * x)).ToArray(), glass, m, w);
                    }
                    glassIn = new ShaderResourceView(gpu.Device, glass);
                }
                var samplers = new Dictionary<string, SamplerState>
                {
                    ["DefaultSampler"] = Sampler(Filter.MinMagMipLinear, TextureAddressMode.Clamp, Comparison.Never), ["PointSampler"] = Sampler(Filter.MinMagMipPoint, TextureAddressMode.Clamp, Comparison.Never),
                    ["LinearSampler"] = Sampler(Filter.MinMagMipLinear, TextureAddressMode.Clamp, Comparison.Never), ["TextureSampler"] = Sampler(Filter.MinMagMipLinear, TextureAddressMode.Wrap, Comparison.Never),
                    ["ShadowmapSampler"] = Sampler(Filter.ComparisonMinMagMipLinear, TextureAddressMode.Clamp, Comparison.LessEqual),
                };
                var lut = new ushort[64 * 64 * 2];
                for (int i = 0; i < 64 * 64; i++) { lut[2 * i] = Half(1 - i % 64 / 90f); lut[2 * i + 1] = Half(0.05f); }
                ctx.UpdateSubresource(lut, brdf, 0, 64 * 4);
                sea.Update(100 + Program.F(opt, "later", 0));
                ctx.UpdateSubresource(CausticNoise.Build(), noiseMap, 0, CausticNoise.Size * 2, CausticNoise.Size * CausticNoise.Size * 2);
                var baking = System.Diagnostics.Stopwatch.StartNew();
                sbyte[][] pattern = FoamPattern.Build();
                Console.WriteLine($"  the pattern of foam made in {baking.ElapsedMilliseconds} ms, {pattern.Sum(l => (long)l.Length) / 1e6:0.0} MB");
                for (int l = 0; l < pattern.Length; l++) ctx.UpdateSubresource(pattern[l], patternMap, l, 4 * (FoamPattern.Size >> l % FoamPattern.Levels));

                // A ship's water: waves off both sides and foam behind it, in the same places as the plugin's maps
                var foam = new ushort[512 * 512 * 2];
                for (int y = 0; y < 512; y++)
                for (int x = 0; x < 512; x++)
                {
                    float side = Math.Abs(x - 256) * 0.25f, along = (y - 256) * 0.25f + 10, a = along > 0 ? Math.Max(0, 1 - Math.Abs(side - 1 - along * 0.18f) / 2.5f) * (float)Math.Exp(-along / 60) : 0;
                    foam[2 * (y * 512 + x)] = Half(a); foam[2 * (y * 512 + x) + 1] = Half(a * 0.7f);
                }
                if (sailing != null) for (int i = 0; i < foam.Length; i++) foam[i] = Half(sailing.Foam[i]);
                ctx.UpdateSubresource(foam, foamMap, 0, 512 * 4);
                var wake = new ushort[192 * 128 * 4];
                for (int y = 0; y < 128; y++)
                for (int x = 0; x < 192; x++)
                {
                    double r = Math.Sqrt((x - 96) * (x - 96) + (y - 64) * (y - 64)) * 0.25, fade = Math.Max(0, 1 - r / 15);
                    wake[4 * (y * 192 + x)] = Half((float)(0.3 * fade * Math.Sin(r * 2))); wake[4 * (y * 192 + x) + 1] = Half((float)(0.4 * fade * Math.Cos(r * 2) * (x - 96) * 0.25 / Math.Max(r, 0.3)));
                    wake[4 * (y * 192 + x) + 2] = Half((float)(0.4 * fade * Math.Cos(r * 2) * (y - 64) * 0.25 / Math.Max(r, 0.3)));
                }
                if (sailing != null) wake = sailing.Patch.Select(Half).ToArray();
                ctx.UpdateSubresource(wake, patchMap, 0, (sailing?.Width ?? 192) * 8);
                if (sailing != null)
                    for (int i = 0; i < 8; i++)
                    {
                        ctx.UpdateSubresource(foam, fleetFoams, i, 512 * 4);
                        ctx.UpdateSubresource(wake, fleetPatches, i, sailing.Width * 8, 0, new ResourceRegion(0, 0, 0, sailing.Width, sailing.Depth, 1));
                    }

                var indexBuffers = new Dictionary<int, Buffer>();
                foreach (var v in versions)
                {
                    if (indexBuffers.ContainsKey(v.Cells)) continue;
                    var indices = new List<ushort>();
                    int row = v.Cells + 1;
                    for (int y = 0; y < v.Cells; y++)
                    for (int x = 0; x < v.Cells; x++)
                    {
                        ushort a = (ushort)(y * row + x), b = (ushort)(a + 1), c = (ushort)(a + row), d = (ushort)(c + 1);
                        indices.AddRange(new[] { a, b, c, c, b, d });
                    }
                    indexBuffers[v.Cells] = Buffer.Create(gpu.Device, BindFlags.IndexBuffer, indices.ToArray());
                }

                void Screen(PixelShader ps, RenderTargetView to, DepthStencilView z, int w, int h, ShaderResourceView input = null)
                {
                    ctx.InputAssembler.InputLayout = null;
                    ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                    ctx.VertexShader.Set(corner); ctx.PixelShader.Set(ps);
                    ctx.PixelShader.SetConstantBuffer(0, test);
                    ctx.Rasterizer.State = bothSides;
                    ctx.Rasterizer.SetViewport(0, 0, w, h);
                    ctx.OutputMerger.SetDepthStencilState(always);
                    if (to == null) ctx.OutputMerger.SetTargets(z); else ctx.OutputMerger.SetTargets(z, to);
                    ctx.PixelShader.SetShaderResource(0, input);
                    ctx.Draw(3, 0);
                    ctx.PixelShader.SetShaderResource(0, null);
                    ctx.OutputMerger.SetTargets((DepthStencilView)null, (RenderTargetView)null);
                }

                Console.WriteLine($"  {W} x {H}, shadow filter {shadows}, {frames} frames each. ms of the sea's own drawing" + (versions.Count > 1 ? ", the others against \"" + versions[0].Label + "\"" : ""));
                foreach (var v in versions) Console.WriteLine($"  {v.Label}: {v.Reflection.Size}");
                var rows = new List<Image>();
                double[] total = new double[versions.Count], totalEye = new double[versions.Count];
                int brokenViews = 0;
                for (int n = 0; n < views.Length; n++)
                {
                    if (only >= 0 && (n < only || n > upTo)) continue;
                    var view = views[n];
                    view.Swell = Program.F(opt, "swell", view.Swell);
                    // The place: somewhere between the planet's poles, with its own level axes
                    Vector3 up = Vector3.Normalize(face == 0 ? new Vector3(0.25f, 0.85f, -0.46f) : face == 1 ? new Vector3(0.3f, -0.9f, 0.2f) : face == 2 ? new Vector3(0.8f, 0.3f, 0.4f) : face == 3 ? new Vector3(-0.8f, 0.2f, -0.3f) : face == 4 ? new Vector3(0.3f, 0.35f, 0.8f) : new Vector3(-0.2f, -0.3f, -0.8f)), east = Vector3.Normalize(Vector3.Cross(new Vector3(0, 0, 1), up)), north = Vector3.Cross(up, east);
                    Vector3 World(double heading, double pitch)
                    {
                        double a = heading * Math.PI / 180, b = pitch * Math.PI / 180;
                        return Vector3.Normalize(east * (float)(Math.Sin(a) * Math.Cos(b)) + north * (float)(Math.Cos(a) * Math.Cos(b)) + up * (float)Math.Sin(b));
                    }
                    Vector3 ahead = World(view.Heading, view.Pitch), side = Vector3.Normalize(Vector3.Cross(ahead, up)), over = Vector3.Cross(side, ahead), toSun = World(view.SunHeading, view.Sun);
                    float tall = (float)Math.Tan(35 * Math.PI / 180), wide = tall * W / H;
                    Vector3D place = (Vector3D)up; place.Normalize();
                    const double waveScale = 3;
                    double timerNow = plunge ? SinkScene.Timer(view.At) : 1234.5;
                    double t = 100 + Program.F(opt, "later", 0);
                    WaveNoiseMirror.Split(place, Radius, timerNow, waveScale, out var cell, out var offset);
                    if (!double.IsNaN(view.Under)) view.Height = WaveNoiseMirror.NoiseGrad(cell, offset).W * view.Swell - view.Under;
                    Vector3D camera = place * (Radius + view.Height);

                    // The picture before the sea
                    var k = new Vector4[9 + 2 * MostBoxes + 3];
                    k[11 + 2 * MostBoxes] = new Vector4(1, 0, 0, 0);
                    k[3] = new Vector4(east, (float)view.Height); k[4] = new Vector4(up, (float)(0.5 / Radius)); k[5] = new Vector4(north, shade ? 1 : 0);
                    k[9 + MostBoxes].W = (waterline || splash) && lamp == 0 ? 1 : 0;        // a sky behind it all
                    k[6] = new Vector4(view.Shore, view.Steep, view.Hill, 1); k[7] = new Vector4(toSun, 0.35f * exposure);
                    var boxes = new List<(Vector3 lo, Vector3 hi)>();
                    if (burst is SinkScene sinks)
                    {
                        // Among the ship's blocks, about its middle
                        var (height, pitch) = sinks.At(view.At);
                        Vector3 Here(Vector3 p) => new Vector3(p.X - sinks.Its.X, p.Y - sinks.Its.Y, view.Eye.Z - p.Z);
                        foreach (var b in burst.Solids) boxes.Add((Vector3.Min(Here(b.Min), Here(b.Max)), Vector3.Max(Here(b.Min), Here(b.Max))));
                        k[11 + 2 * MostBoxes] = new Vector4((float)Math.Cos(pitch), (float)Math.Sin(pitch), sinks.Its.X - view.Eye.X, (float)height);
                    }
                    else if (bursting)
                    {
                        // The ship's own axes: along it east, across it south
                        Vector3 Here(Vector3 p) => new Vector3(p.X - view.Eye.X, p.Y - BurstScene.Sea, view.Eye.Z - p.Z);
                        foreach (var b in burst.Solids) boxes.Add((Vector3.Min(Here(b.Min), Here(b.Max)), Vector3.Max(Here(b.Min), Here(b.Max))));
                    }
                    else if (boats)
                    {
                        float z = view.Hold;
                        foreach (float at in new[] { z - 0.2f, z + 6 })
                            boxes.AddRange(new[] { (new Vector3(-3.2f, -2.7f, at), new Vector3(-1.5f, 1, at + 0.2f)), (new Vector3(1.5f, -2.7f, at), new Vector3(3.2f, 1, at + 0.2f)), (new Vector3(-1.5f, -2.7f, at), new Vector3(1.5f, -1.7f, at + 0.2f)), (new Vector3(-1.5f, 0.5f, at), new Vector3(1.5f, 1, at + 0.2f)) });
                        boxes.AddRange(new[] { (new Vector3(-3.2f, -2.7f, z), new Vector3(-3, 1, z + 6)), (new Vector3(3, -2.7f, z), new Vector3(3.2f, 1, z + 6)), (new Vector3(-3, -2.7f, z), new Vector3(3, -2.5f, z + 6)) });
                    }
                    else if (room)
                    {
                        float h = (float)view.Height;
                        boxes.AddRange(new[] { (new Vector3(-9, h - 9, 3), new Vector3(-1.5f, h + 9, 3.2f)), (new Vector3(1.5f, h - 9, 3), new Vector3(9, h + 9, 3.2f)), (new Vector3(-1.5f, h - 9, 3), new Vector3(1.5f, h - 1.3f, 3.2f)), (new Vector3(-1.5f, h + 1.3f, 3), new Vector3(1.5f, h + 9, 3.2f)) });
                    }
                    if (flooded)
                    {
                        float h = (float)view.Height;
                        boxes.AddRange(new[] { (new Vector3(-3.2f, h - 3.2f, -3.2f), new Vector3(3.2f, h - 3, 3)), (new Vector3(-3.2f, h - 3, -3.2f), new Vector3(-3, h + 3, 3)), (new Vector3(3, h - 3, -3.2f), new Vector3(3.2f, h + 3, 3)), (new Vector3(-3, h - 3, -3.2f), new Vector3(3, h + 3, -3)) });
                    }
                    if (room) { }
                    else if (view.Ship > 0)       // a hull, a wing across it and a tower
                        boxes.AddRange(new[] { (new Vector3(-2, 3, view.Ship), new Vector3(2, 5, view.Ship + 12)), (new Vector3(-7, 3.5f, view.Ship + 5), new Vector3(7, 4, view.Ship + 7)), (new Vector3(-0.5f, 5, view.Ship + 9), new Vector3(0.5f, 8, view.Ship + 10)) });
                    else if (view.Wreck)
                        boxes.AddRange(new[] { (new Vector3(-5, -8, 14), new Vector3(1, -3, 20)), (new Vector3(4, -8, 13), new Vector3(5, 3, 14)), (new Vector3(-6, -8, 10), new Vector3(-5, -4.2f, 11)) });
                    else if (sailing != null)
                    {
                        float se = view.East, sn = view.North;
                        boxes.AddRange(new[] { (new Vector3(se - 3.75f, -1, sn - 10), new Vector3(se + 3.75f, 1.6f, sn + 10)), (new Vector3(se - 2, 1.6f, sn - 6), new Vector3(se + 2, 4.2f, sn)) });
                        foreach (var beside in Sailed.Beside.Take((int)Program.F(opt, "fleet", 0)))
                            boxes.Add((new Vector3(se + beside.East - 3.75f, -1, sn + beside.North - 10), new Vector3(se + beside.East + 3.75f, 1.6f, sn + beside.North + 10)));
                    }
                    else if (view.Boat)
                        boxes.AddRange(new[] { (new Vector3(1, -1, 4), new Vector3(6, 1.6f, 26)), (new Vector3(1.6f, 1.6f, 9), new Vector3(5.4f, 4.2f, 14)), (new Vector3(3.3f, 1.6f, 15), new Vector3(3.6f, 9, 15.3f)) });
                    else
                        boxes.AddRange(new[] { (new Vector3(20, -2, 50), new Vector3(26, 3, 75)), (new Vector3(22, 3, 55), new Vector3(25, 6, 62)) });
                    for (int i = 0; i < boxes.Count; i++) { k[9 + i] = new Vector4(boxes[i].lo, 0); k[9 + MostBoxes + i] = new Vector4(boxes[i].hi, k[9 + MostBoxes + i].W); }
                    k[9].W = boxes.Count;
                    if (bursting) { k[9 + 2 * MostBoxes] = new Vector4(11.25f - view.Eye.X, 1.25f - BurstScene.Sea, view.Eye.Z - 15.01f, 0); k[10 + 2 * MostBoxes] = new Vector4(16.25f - view.Eye.X, 6.25f - BurstScene.Sea, view.Eye.Z - 15, 0); }
                    else if (boats) { float at = view.Astern ? view.Hold - 0.1f : view.Hold + 6.1f; k[9 + 2 * MostBoxes] = new Vector4(-1.5f, -1.7f, at, 0); k[10 + 2 * MostBoxes] = new Vector4(1.5f, 0.5f, at + 0.01f, 0); }
                    else { k[9 + 2 * MostBoxes] = new Vector4(-1.5f, (float)view.Height - 1.3f, 3.05f, 0); k[10 + 2 * MostBoxes] = new Vector4(1.5f, (float)view.Height + 1.3f, 3.06f, 0); }
                    k[9 + 2 * MostBoxes].W = covers; k[10 + 2 * MostBoxes].W = indoor;
                    k[0] = new Vector4(side, wide); k[1] = new Vector4(over, tall); k[2] = new Vector4(ahead, Near);
                    Fill(gpu, test, Bytes(k));
                    Screen(airPs, airOut, null, 128, 128);
                    ctx.GenerateMips(airIn);
                    if (waterline)
                    {
                        // What the sea gets to see: the game lays the sky's air over the picture after it
                        k[9 + MostBoxes].W = 2; Fill(gpu, test, Bytes(k));
                        Screen(scenePs, colorOut, depthOut, W, H); ctx.CopyResource(color, bare);
                        k[9 + MostBoxes].W = 1; Fill(gpu, test, Bytes(k));
                    }
                    Screen(scenePs, colorOut, depthOut, W, H);
                    if (!waterline) ctx.CopyResource(color, bare);
                    ctx.CopyResource(color, colorCopy); ctx.CopyResource(depth, depthCopy);
                    ctx.ClearDepthStencilView(paneOut, DepthStencilClearFlags.Depth, 0, 0);
                    if (covers > 0 && !wall) Screen(glassPs, null, paneOut, W, H);
                    var eyes = (Vector4[])k.Clone();

                    // The sun's shadow maps
                    var cascade = new Matrix[8];
                    var scales = new float[32];
                    var splits = new float[] { 0, 6, 18, 50, 140, 400, 1e20f, 1e20f };
                    Vector3 sunSide = Vector3.Normalize(Vector3.Cross(toSun, up)), sunUp = Vector3.Cross(sunSide, -toSun);
                    for (int c = 0; c < Cascades; c++)
                    {
                        float r = c < 5 ? splits[c + 1] * 0.75f + 2 : 900, length = 2 * r + 800;
                        Vector3 middle = ahead * (r * 0.8f), from = middle + toSun * (length / 2);
                        k[0] = new Vector4(sunSide, r); k[1] = new Vector4(sunUp, r); k[2] = new Vector4(-toSun, 0); k[8] = new Vector4(from, length);
                        Fill(gpu, test, Bytes(k));
                        using (var slice = new DepthStencilView(gpu.Device, maps, new DepthStencilViewDescription { Format = Format.D32_Float, Dimension = DepthStencilViewDimension.Texture2DArray, Texture2DArray = { FirstArraySlice = c, ArraySize = 1 } }))
                            Screen(shadowPs, null, slice, ShadowSize, ShadowSize);
                        float s = 0.5f / r;
                        cascade[c] = new Matrix(sunSide.X * s, -sunUp.X * s, -toSun.X / length, 0, sunSide.Y * s, -sunUp.Y * s, -toSun.Y / length, 0, sunSide.Z * s, -sunUp.Z * s, -toSun.Z / length, 0,
                            0.5f - Vector3.Dot(middle, sunSide) * s, 0.5f + Vector3.Dot(middle, sunUp) * s, Vector3.Dot(from, toSun) / length, 1);
                        float scale = (6.5f / r + c * 0.3f) * (c < 4 ? 3 : c < 5 ? 2 : 1);
                        for (int i = 0; i < 4; i++) scales[4 * c + i] = scale;
                    }
                    k[8] = Vector4.Zero;

                    // What the game and the plugin tell the shaders
                    var look = new Matrix(side.X, over.X, -ahead.X, 0, side.Y, over.Y, -ahead.Y, 0, side.Z, over.Z, -ahead.Z, 0, 0, 0, 0, 1);
                    var lens = new Matrix(1 / wide, 0, 0, 0, 0, 1 / tall, 0, 0, 0, 0, 0, -1, 0, 0, Near, 0);
                    Matrix viewProj = look * lens;
                    var placement = new SeaPlacement();
                    placement.Move(camera);
                    double noise = waveScale * WaveNoiseMirror.Frequency;
                    float state = MathHelper.Clamp(0.3f + 0.7f * view.Swell, 0.3f, 2f), root = (float)Math.Sqrt(state);
                    var chop = new Vector4[8];
                    for (int i = 0; i < 8; i++) chop[i] = new Vector4(Vector3.Normalize(new Vector3((float)Math.Sin(i * 2.4), (float)Math.Cos(i * 1.7), (float)Math.Sin(i * 3.1 + 1))) * (float)(2 * Math.PI / (2.3 * Math.Pow(1.46, i))), i);
                    var ripple = new Vector4[2]; var rippleAt = new Vector4[2]; var caustic = new Vector4[2]; var causticAt = new Vector4[2]; var shore = new Vector4[3]; var shoreAt = new Vector4[3];
                    for (int i = 0; i < 2; i++)
                    {
                        double f = i == 0 ? 0.8 : 0.3;
                        var drift = camera - (i == 0 ? new Vector3D(0.7, 0.25, -0.35) : new Vector3D(-0.3, 0.55, 0.4)) * t;
                        ripple[i] = Cell(drift, f, out rippleAt[i], (i == 0 ? 0.025f : 0.06f) * root);
                        caustic[i] = Cell(drift, f * (i == 0 ? 1.6 : 2.3), out causticAt[i], 0);
                    }
                    for (int i = 0; i < 3; i++) shore[i] = Cell(camera, i == 0 ? 3.0 : i == 1 ? 0.3 : 7.0, out shoreAt[i], i == 0 ? 7 : 0);
                    Vector3 blue = new Vector3(0.05f, 0.16f, 0.25f), sigma = new Vector3(0.04f) + (Vector3.One - blue / 0.25f) * 0.26f;

                    var moment = bursting ? burst.Moments.First(m => m.Time == view.At) : null;
                    byte[] burstBox = null;
                    if (bursting)
                    {
                        var ship = MatrixD.Identity;
                        ship.Right = east; ship.Up = up; ship.Backward = -north;
                        ship.Translation = camera - Vector3D.TransformNormal((Vector3D)view.Eye, ship);
                        var water = new ClientPlugin.Bridge.WaterSnapshot(1, Vector3D.Zero, Radius, view.Swell, 0.04f, (float)waveScale, 0, 0, Vector3D.Up, Vector3D.Zero, true, true, null, null, null, timerNow, 0, 60, 1, 1);
                        burstBox = Raw(burst.Constants(moment, water, ship, camera));
                    }

                    var splashRows = new Vector4[ClientPlugin.Bridge.SplashFrame.Rows];
                    int splashes = 0;
                    if (view.Splashes.Length > 0)
                    {
                        Vector3 level = World(view.Heading, 0), right = Vector3.Cross(level, up);
                        var fell = view.Splashes.Select((f, i) => new ClientPlugin.Bridge.Splash(1, Vector3D.Normalize(camera + (Vector3D)(level * f.Ahead + right * f.Aside)), f.Size, f.Speed, level * f.Way, 11 + 37 * i, -60 * f.Age)).ToArray();
                        var water = new ClientPlugin.Bridge.WaterSnapshot(1, Vector3D.Zero, Radius, view.Swell, 0.04f, (float)waveScale, 0, 0, Vector3D.Up, Vector3D.Zero, true, true, null, null, null, timerNow, 0, 60, 1, 1);
                        splashes = new ClientPlugin.Bridge.SplashFrame(fell, 0, 60, 0).Lay(water, camera, 0, timerNow, view.Swell, splashRows);
                    }

                    foreach (var v in versions)
                    {
                        foreach (var (_, r) in Stages(v))
                            if (r.Data.TryGetValue("WaterSplashes", out var its)) { var data = Bytes(splashRows); Array.Copy(data, its, Math.Min(data.Length, its.Length)); }
                        foreach (var (_, r) in Stages(v))
                        {
                            const string e = "Frame.frame_.Environment.", l = "Frame.frame_.Light.", g = "WaterGlobals.";
                            r.Set(e + "view_matrix", look); r.Set(e + "projection_matrix", lens); r.Set(e + "projection_matrix_for_skybox", lens); r.Set(e + "view_projection_matrix", viewProj);
                            r.Set(e + "inv_view_matrix", Matrix.Transpose(look)); r.Set(e + "background_orientation", Matrix.Identity);
                            r.Set("Frame.frame_.Screen.resolution", W, H);
                            r.Set(l + "directionalLightColor", 4, 3.7f, 3.3f); r.Set(l + "directionalLightDiffuseFactor", 1); r.Set(l + "directionalLightVec", -toSun);
                            r.Set(l + "directionalLightGlossFactor", 1); r.Set(l + "ambientDiffuseFactor", 1); r.Set(l + "ambientSpecularFactor", 1); r.Set(l + "directionalLightSpecularFactor", 1);
                            r.Set(l + "skyboxBrightness", 1); r.Set(l + "AmbientFarDistance", 1000); r.Set(l + "SkipIBLevels", 0); r.Set(l + "shadowFadeout", 0.05f); r.Set(l + "directionalLightSpecularColor", 1, 1, 1);
                            r.Set("Frame.frame_.Fog.color", 0.5f, 0.6f, 0.8f); r.Set("Frame.frame_.Fog.density", 0.0002f); r.Set("Frame.frame_.Fog.mult", 0.3f);
                            var all = new List<float>();
                            foreach (var m in cascade) all.AddRange(new[] { m.M11, m.M21, m.M31, m.M41, m.M12, m.M22, m.M32, m.M42, m.M13, m.M23, m.M33, m.M43, m.M14, m.M24, m.M34, m.M44 });
                            r.Set("CSM.csm_.CascadeMatrix", all.ToArray()); r.Set("CSM.csm_.CascadeMatrixExtruded", all.ToArray());
                            r.Set("CSM.csm_.SplitDist", splits); r.Set("CSM.csm_.CascadeScale", scales);
                            r.Set("CSM.csm_.ResolutionInv", 1f / ShadowSize); r.Set("CSM.csm_.ZBias", 0.01f); r.Set("CSM.csm_.CascadeCount", Bits(Cascades)); r.Set("CSM.csm_.ValidCascades", Bits(-1));
                            r.Set(g + "ViewProj", viewProj); r.Set(g + "PlanetCenterRadius", new Vector4((Vector3)(-camera), (float)Radius)); r.Set(g + "TideDirHeight", new Vector4(0, 1, 0, 0));
                            r.Set(g + "GridParams", v.Cells, 1f / v.Cells, (float)v.Mesh, 0); r.Set(g + "SunDirAmbient", new Vector4(toSun, 0.04f)); r.Set(g + "SeaColor", new Vector4(blue, v.Behind != null ? 2 : 1)); r.Set(g + "SunColor", 1.2f, 1.1f, 1);
                            r.Set(g + "WaveParams", view.Swell, (float)(Radius * noise), (float)noise, 1); r.Set(g + "DetailParams", Program.F(opt, "ripples", 1), 1, Program.F(opt, "debug", 0), state); r.Set(g + "ShadingParams", 0.3f * 0.6f, 1.5e-3f, 0.75f, (float)t);
                            r.Set(g + "WaterParams", 0.5f, 0.6f, 0.45f, 1); r.Set(g + "Absorption", new Vector4(sigma, 0.06f)); r.Set(g + "ScatterColor", new Vector4(shade ? new Vector3(0.012f, 0.06f, 0.07f) * Program.F(opt, "scatter", 1) : blue * 0.3f, 0)); r.Set(g + "QualityParams", 0, 0, 1, 1);
                            r.Set(g + "CameraCell", Bits(cell.X), Bits(cell.Y), Bits(cell.Z), (float)view.Height); r.Set(g + "CameraFrac", new Vector4(offset, Near)); r.Set(g + "UnderwaterParams", v.Side != 0 ? v.Side : boats ? view.Height > 0.7 ? 1 : 0 : waterline ? Math.Abs(view.Under) > 0.5 ? -Math.Sign(view.Under) : 0 : 1, v.Line ? 0 : (float)(WaveNoiseMirror.NoiseGrad(cell, offset).W * view.Swell - view.Height), waterline ? 1 : 0, Program.F(opt, "fog", 1)); r.Set(g + "UnderwaterColor", new Vector4(blue * 0.9f, 0.02f));
                            r.Set(g + "ChopK", chop); r.Set(g + "ChopSlope", 0.05f * root, 0.05f * root, 0.05f * root, 0.05f * root, 0.05f * root, 0.05f * root, 0.05f * root, 0.05f * root);
                            r.Set(g + "RippleCell", ripple); r.Set(g + "RippleFrac", rippleAt); r.Set(g + "CausticCell", caustic); r.Set(g + "CausticFrac", causticAt); r.Set(g + "ShoreCell", shore); r.Set(g + "ShoreFrac", shoreAt);
                            r.Set(g + "SeaRows", placement.Rows); r.Set(g + "SeaTile", (float)SeaSpectrum.Size[0], (float)SeaSpectrum.Size[1], (float)SeaSpectrum.Size[2], 1);
                            const string bed = "SeabedShade.";
                            r.Set(bed + "Sea", new Vector4((Vector3)(-camera), (float)Radius)); r.Set(bed + "Tide", new Vector4(0, 1, 0, 0)); r.Set(bed + "Rows", placement.Rows);
                            r.Set(bed + "Waves", root, 1, SeaSpectrum.Variance.Sum() + SeaSpectrum.Unresolved, 4.6f / Math.Min(sigma.X, Math.Min(sigma.Y, sigma.Z)));
                            r.Set(bed + "Tile", (float)SeaSpectrum.Size[0], (float)SeaSpectrum.Size[1], (float)SeaSpectrum.Size[2], 1);
                            r.Set(bed + "Rough", SeaSpectrum.Variance[0], SeaSpectrum.Variance[1], SeaSpectrum.Variance[2], SeaSpectrum.Unresolved);
                            r.Set(g + "SeaRough", SeaSpectrum.Variance[0], SeaSpectrum.Variance[1], SeaSpectrum.Variance[2], SeaSpectrum.Unresolved);
                            // What the plugin works out for whole frames (0.8 as in the shader's foam)
                            r.Set(g + "SkyParams", 0, v.Bed != null && shade ? 1 : 0, 0.6f, 0); r.Set(g + "AirUp", new Vector4(up, 1)); r.Set(g + "MirrorPlace", 1, 1, 1, 1);
                            if (room)
                            {
                                r.Set("WaterLights.LightParams", 0, 0, 0, 1); r.Set("Frame.frame_.Post.BloomEmissiveness", 1);       // LocalLights = Full, no lamp near
                                r.Set("WaterDryRooms.DryHead", Bits(1), Bits(1), 0, Bits(1)); r.Set("WaterDryRooms.DrySize", Bits(12), Bits(12), Bits(12), Bits(0));
                                r.Set("WaterDryRooms.DryRow", new[] { new Vector4(east * 2, 6), new Vector4(up * 2, 6), new Vector4(north * 2, 6) });
                                if (boats)
                                {
                                    r.Set("WaterDryRooms.DryHead", Bits(1), Bits(NearHold(view) ? 1 : 0), 0, Bits(view.InHold ? 1 : 0)); r.Set("WaterDryRooms.DrySize", Bits(12), Bits(7), Bits(12), Bits(0));
                                    r.Set("WaterDryRooms.DryRow", new[] { new Vector4(east * 2, 6), new Vector4(up * 2, 2 * (float)view.Height + 5), new Vector4(north * 2, -2 * view.Hold) });
                                }
                                if (bursting && !plunge)
                                {
                                    // As DryWater.Prepare
                                    var volume = burst.Volume; var levels = moment.Levels; int number = volume.Flood.BurstNumber;
                                    if (!holed) levels.Set(number, view.Eye.Y > levels.Of(number) || Program.F(opt, "behind", 0) > 0 ? -ClientPlugin.Bridge.DryLevels.All : ClientPlugin.Bridge.DryLevels.All);
                                    Vector3 q = (view.Eye - volume.Origin) / volume.Cell;
                                    r.Set("WaterDryRooms.DryHead", Bits(1), Bits(volume.IsNear(view.Eye, levels) ? 1 : 0), Bits(1), Bits(volume.IsDry(view.Eye, levels) ? 1 : 0));
                                    r.Set("WaterDryRooms.DrySize", Bits(volume.Size.X), Bits(volume.Size.Y), Bits(volume.Size.Z), Bits(0));
                                    r.Set("WaterDryRooms.DryRow", new[] { new Vector4(east / volume.Cell, q.X), new Vector4(up / volume.Cell, q.Y), new Vector4(-north / volume.Cell, q.Z) });
                                    r.Set("WaterDryRooms.DryUp", new Vector4(levels.Up * volume.Cell, Vector3.Dot(levels.Up, volume.Origin)));
                                    r.Set("WaterDryRooms.DryLevel", new[] { levels.Low, levels.High });
                                    var lit = volume.Flood.Rooms[number - ClientPlugin.Bridge.Flood.FirstNumber];
                                    r.Set("WaterDryRooms.LitLow", new Vector4((lit.Low - volume.Origin) / volume.Cell, number)); r.Set("WaterDryRooms.LitHigh", new Vector4((lit.High - volume.Origin) / volume.Cell, 0.9f * lit.Sky));
                                }
                                if (bursting && burst.Gone) r.Set("WaterDryRooms.DryHead", 0, 0, 0, 0);
                                if (flooded)
                                {
                                    r.Set("WaterDryRooms.DryHead", Bits(1), Bits(view.Level < 0.3 ? 1 : 0), Bits(1), Bits(view.Level < 0 ? 1 : 0));      // as DryVolume.IsNear
                                    r.Set("WaterDryRooms.DryUp", 0, 0.5f, 0, -3); r.Set("WaterDryRooms.DryLevel", (float)view.Level);
                                    r.Set("WaterDryRooms.LitLow", 0, 0, 0, 2); r.Set("WaterDryRooms.LitHigh", 12, 12, 12, 0);
                                }
                            }
                            // The ship's water: its box 48 x 32 m, half a metre a cell, over the boat
                            Vector3 low = east * (3.5f - 16) + north * (15 - 24f) - up * (float)view.Height;
                            r.Set("HullField.PatchParams", 1, view.Wake ? 1 : 0, 0.05f, 0); r.Set("HullField.BoxSize", 96, 0.5f, 64, 0);
                            r.Set("HullField.BoxAxisX", new Vector4(north, -Vector3.Dot(north, low))); r.Set("HullField.BoxAxisY", new Vector4(up, (float)view.Height)); r.Set("HullField.BoxAxisZ", new Vector4(east, -Vector3.Dot(east, low)));
                            if (sailing != null)
                            {
                                if (v.Light) { if (r.Data.TryGetValue("HullField", out var its)) Array.Clear(its, 0, its.Length); }
                                else sailing.Bind(r, view, east, up, north);
                                sailing.BindFleet(r, view, east, up, north, v.Light, v.Others);
                                continue;
                            }
                            if (splash) { if (r.Data.TryGetValue("HullField", out var none)) Array.Clear(none, 0, none.Length); continue; }      // no ship: nothing is bound there
                            r.Set("HullField.FoamAxisU", new Vector4(east * 4, 256 - 3.5f * 4)); r.Set("HullField.FoamAxisV", new Vector4(-north * 4, 256 + 10 * 4)); r.Set("HullField.FoamParams", view.Wake ? 1 : 0, 0, 0, 0); r.Set("HullField.SwellCell", 0, 0, 0, Bits(1 | 1 << 8));
                        }
                        if (bursting)
                            foreach (var (_, r) in Stages(v))
                                if (r.Data.TryGetValue("HullField", out var its)) Array.Copy(burstBox, its, Math.Min(burstBox.Length, its.Length));
                        if (lamp > 0)
                            foreach (var (_, r) in Stages(v))
                                Lamp(r, view, World(view.Heading, 0), up, lamp, Program.F(opt, "bright", 8));
                        OceanQuadtree.RangeFactor = v.Mesh;
                        var tree = new OceanQuadtree();
                        tree.Select(-camera, Radius, Vector3D.Up, 0, view.Swell, timerNow, waveScale, ref viewProj, 0, Program.F(opt, "sight", 400));     // m, WaterOptics.Sight
                        for (int i = 0; i < tree.Count; i++) tree.Instances[i * OceanQuadtree.Stride + 2].W *= OceanQuadtree.GridCells / (float)v.Cells;
                        var bytes = Bytes(tree.Instances);
                        Array.Copy(bytes, v.VsReflection.Data["WaterInstances"], Math.Min(tree.Count, 512) * OceanQuadtree.Stride * 16);
                        foreach (var (prefix, r) in Stages(v))
                            foreach (var b in r.Data) Fill(gpu, v.Buffers[prefix + b.Key], b.Value);
                        v.Reflection.Slot["patches"] = tree.Count;
                    }

                    var inputs = new Dictionary<string, ShaderResourceView>
                    {
                        ["AmbientBRDFTex"] = brdfIn, ["SkyboxTex"] = box, ["SkyboxIBLFarTex"] = probe, ["SkyboxIBLCloseTex"] = nearProbe, ["CSM"] = mapsIn, ["SeaSlopes"] = sea.Srv, ["SeaAirMap"] = airIn,
                        ["SeaDepth"] = seaDepthIn, ["SeaSwell"] = seaSwellIn, ["SceneColor"] = bareIn, ["SceneDepth"] = depthCopyIn, ["HullPatchMap"] = patchIn, ["HullFoamMap"] = foamIn, ["FleetPatches"] = fleetPatchesIn, ["FleetFoams"] = fleetFoamsIn, ["CausticNoise"] = noiseIn, ["FoamPattern"] = patternIn, ["DryCells"] = roomCells,
                        ["Gbuffer0"] = noLight, ["Gbuffer1"] = noLight, ["Gbuffer2"] = noLight, ["WaterLocalLight"] = noLight, ["DepthBuffer"] = depthCopyIn, ["SunMask"] = null, ["PaneDepth"] = paneIn,      // as many and as large as the game's
                    };
                    if (lamp > 0) inputs["SpotMask0"] = glassIn;
                    if (bursting) { inputs["HullFoamMap"] = moment.Foam; inputs["BurstField"] = moment.Surface; }
                    // A version from before the rooms' holes had no sea of the simulation's before them
                    var patchBefore = patchIn;
                    ShaderResourceView Patched(Version v) => bursting && v.Joined && moment.Patch != null ? moment.Patch : patchBefore;
                    if (holed)
                    {
                        // As FloodSurfaces.Square
                        var squares = new Vector4[ClientPlugin.Render.FloodLay.Rows];
                        var ship = MatrixD.Identity; int holes = 0;
                        ship.Right = east; ship.Up = up; ship.Backward = -north;
                        floodVertices = 6;
                        for (int i = 0; i < moment.Flat.Length; i++)
                        {
                            var s = moment.Flat[i];
                            ClientPlugin.Render.FloodLay.Lay(s, Vector3.Up, out Vector3 u, out Vector3 w);
                            Vector3 Turned(Vector3 p) => east * p.X + up * p.Y - north * p.Z;
                            squares[4 * i] = new Vector4(Turned(s.Middle - view.Eye), s.Churn); squares[4 * i + 1] = new Vector4(Turned(u), 0); squares[4 * i + 2] = new Vector4(Turned(w), s.Number);
                            int its = ClientPlugin.Render.FloodLay.LayMouths(moment.Flat, i, 0, Vector3.Up, ship, Vector3D.TransformNormal((Vector3D)view.Eye, ship), squares, 4 * ClientPlugin.Render.FloodLay.Most + ClientPlugin.Render.FloodLay.MouthRows * holes);
                            squares[4 * i + 3] = new Vector4(Turned(s.Inlet - view.Eye), holes + 64 * its);
                            holes += its;
                            floodVertices = Math.Max(floodVertices, 6 + 20 * 12 * 6 * its);
                        }
                        Fill(gpu, floodSquares, Bytes(squares));
                    }
                    if (flooded)
                    {
                        var s = new ClientPlugin.Bridge.FloodSurface { Middle = new Vector3(0, (float)view.Level, 0), Reach = new Vector3(3.5f) };
                        ClientPlugin.Render.FloodLay.Lay(s, Vector3.Up, out Vector3 u, out Vector3 w);
                        Vector3 Turned(Vector3 p) => east * p.X + up * p.Y + north * p.Z;
                        var squares = new Vector4[ClientPlugin.Render.FloodLay.Rows];
                        squares[0] = new Vector4(Turned(s.Middle), view.Churn); squares[1] = new Vector4(Turned(w), 0); squares[2] = new Vector4(Turned(u), 2);     // the other way round: these axes are left-handed, a grid's are not
                        squares[3] = new Vector4(Turned(new Vector3(0, (float)view.Level, 3)), 0);
                        Fill(gpu, floodSquares, Bytes(squares));
                    }
                    ShaderResourceView Its(Version v, string name, ShaderResourceView usual) => name == "SunMask" ? v.SoftIn : name == "DryCells" && v.OldCells ? oldCells : name == "SceneColor" && v.Tint != null ? tintedIn : name == "SceneDepth" && v.Tint != null ? tintedDepthIn : usual;
                    // As GlassMap.Tint, between the sea's two steps
                    void Tint(Version v)
                    {
                        for (int slot = 0; slot < 32; slot++) ctx.PixelShader.SetShaderResource(slot, null);
                        ctx.OutputMerger.SetTargets(tintedDepthOut, tintedOut);
                        ctx.OutputMerger.SetBlendState(times); ctx.OutputMerger.SetDepthStencilState(write);
                        ctx.VertexShader.Set(corner); ctx.PixelShader.Set(v.Tint);
                        ctx.PixelShader.SetShaderResource(4, seaDepthIn); ctx.PixelShader.SetShaderResource(22, seaSwellIn); ctx.PixelShader.SetShaderResource(31, paneIn);
                        ctx.Draw(3, 0);
                        ctx.OutputMerger.SetBlendState(null);
                        ctx.OutputMerger.SetTargets(depthOut, colorOut);
                        foreach (var i in inputs) if (v.Reflection.Slot.TryGetValue(i.Key, out int slot)) ctx.PixelShader.SetShaderResource(slot, i.Key == "HullPatchMap" ? Patched(v) : Its(v, i.Key, i.Value));
                    }
                    // The window's pane, the way the game draws it: over the finished picture, water and all
                    void DrawGlass(Version v)
                    {
                        Fill(gpu, test, Bytes(eyes));
                        ctx.ClearRenderTargetView(sumOut, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0)); ctx.ClearRenderTargetView(coverOut, new SharpDX.Mathematics.Interop.RawColor4(1, 1, 1, 1));
                        ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        ctx.VertexShader.Set(corner); ctx.PixelShader.Set(glassPs); ctx.PixelShader.SetConstantBuffer(0, test);
                        ctx.OutputMerger.SetBlendState(addGlass); ctx.OutputMerger.SetDepthStencilState(inFront);
                        ctx.OutputMerger.SetTargets(depthOut, sumOut, coverOut);
                        ctx.Draw(3, 0);
                        if (v.Panes && (!boats || AtWater(view) && !view.InHold)) DrawVolume(v, true);     // as WaterRenderer.DrawVolume
                        ctx.OutputMerger.SetTargets((DepthStencilView)null, colorOut);
                        ctx.OutputMerger.SetBlendState(layGlass); ctx.OutputMerger.SetDepthStencilState(null);
                        ctx.PixelShader.Set(resolvePs);
                        ctx.PixelShader.SetShaderResource(0, sumIn); ctx.PixelShader.SetShaderResource(1, coverIn);
                        ctx.Draw(3, 0);
                        ctx.PixelShader.SetShaderResource(0, null); ctx.PixelShader.SetShaderResource(1, null);
                        ctx.OutputMerger.SetBlendState(null);
                    }
                    void Triangle(Version v)
                    {
                        ctx.VertexShader.Set(v.Corner ?? corner);
                        if (v.Corner == null) return;
                        var r = v.CornerReflection;
                        foreach (var b in r.Data.Keys) ctx.VertexShader.SetConstantBuffer(r.BufferSlot[b], v.Buffers["corner " + b]);
                        foreach (var i in inputs) if (r.Slot.TryGetValue(i.Key, out int slot)) ctx.VertexShader.SetShaderResource(slot, i.Value);
                        foreach (var s in samplers) if (r.Slot.TryGetValue(s.Key, out int slot)) ctx.VertexShader.SetSampler(slot, s.Value);
                    }
                    // The water around the eye, over the finished sea; or only what of it is before the glass
                    void DrawVolume(Version v, bool before = false)
                    {
                        if (before) ctx.OutputMerger.SetTargets(paneRead, sumOut); else ctx.OutputMerger.SetTargets((DepthStencilView)null, colorOut);
                        ctx.OutputMerger.SetBlendState(before ? beforeGlass : overIt);
                        ctx.OutputMerger.SetDepthStencilState(before ? notSky : null);
                        Triangle(v); ctx.PixelShader.Set(before ? v.Glass : v.Volume);
                        var r = before ? v.GlassReflection : v.VolumeReflection;
                        foreach (var b in r.Data.Keys) ctx.PixelShader.SetConstantBuffer(r.BufferSlot[b], v.Buffers[(before ? "glass " : "volume ") + b]);
                        foreach (var i in inputs) if (r.Slot.TryGetValue(i.Key, out int slot)) ctx.PixelShader.SetShaderResource(slot, i.Key == "HullPatchMap" ? Patched(v) : Its(v, i.Key, i.Value));
                        if (v.Place == null && r.Slot.TryGetValue("SeaDepth", out int sideSlot)) ctx.PixelShader.SetShaderResource(sideSlot, null);
                        if (r.Slot.TryGetValue("MainDepth", out int depthSlot)) ctx.PixelShader.SetShaderResource(depthSlot, before ? paneIn : depthIn);
                        foreach (var s in samplers) if (r.Slot.TryGetValue(s.Key, out int slot)) ctx.PixelShader.SetSampler(slot, s.Value);
                        ctx.Draw(3, 0);
                        for (int slot = 0; slot < 32; slot++) ctx.PixelShader.SetShaderResource(slot, null);
                        ctx.OutputMerger.SetBlendState(null);
                    }
                    // As HullBubbles.Draw
                    void DrawBubbles(Version v)
                    {
                        if (v.BubblesVs == null || !splash && (moment?.Bubbles == null || moment.BubbleCount == 0 || view.Eye.Y > BurstScene.Sea + 1)) return;
                        ctx.OutputMerger.SetBlendState(addUp); ctx.OutputMerger.SetDepthStencilState(null);
                        ctx.InputAssembler.InputLayout = null; ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleStrip;
                        ctx.Rasterizer.State = bothSides;
                        foreach (var b in v.BubblesVsReflection.Data.Keys) ctx.VertexShader.SetConstantBuffer(v.BubblesVsReflection.BufferSlot[b], v.Buffers["bubbles vs " + b]);
                        foreach (var b in v.BubblesPsReflection.Data.Keys) ctx.PixelShader.SetConstantBuffer(v.BubblesPsReflection.BufferSlot[b], v.Buffers["bubbles ps " + b]);
                        ctx.VertexShader.SetShaderResource(0, moment?.Bubbles);
                        if (v.BubblesVsReflection.Slot.TryGetValue("CSM", out int csm)) ctx.VertexShader.SetShaderResource(csm, mapsIn);
                        if (v.BubblesVsReflection.Slot.TryGetValue("ShadowmapSampler", out int smooth)) ctx.VertexShader.SetSampler(smooth, samplers["ShadowmapSampler"]);
                        ctx.PixelShader.SetShaderResource(8, spriteIn); ctx.PixelShader.SetShaderResource(22, depthIn);
                        foreach (var s in samplers) if (v.BubblesPsReflection.Slot.TryGetValue(s.Key, out int slot)) ctx.PixelShader.SetSampler(slot, s.Value);
                        for (int i = 0; i < 2; i++)
                        {
                            var to = i == 0 ? quarterOut : halfOut;
                            ctx.OutputMerger.SetTargets((DepthStencilView)null, (RenderTargetView)null);
                            ctx.ClearRenderTargetView(to, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                            ctx.OutputMerger.SetTargets((DepthStencilView)null, to);
                            ctx.Rasterizer.SetViewport(0, 0, (W + 3) / 4 * (1 + i), (H + 3) / 4 * (1 + i));
                            ctx.VertexShader.Set(v.BubblesVs[i]); ctx.PixelShader.Set(v.BubblesPs[i]);
                            ctx.DrawInstanced(4, splash ? splashes * ClientPlugin.Bridge.Splash.Bubbles : moment.BubbleCount, 0, 0);
                        }
                        ctx.VertexShader.SetShaderResource(0, null);
                        ctx.OutputMerger.SetTargets((DepthStencilView)null, colorOut);
                        ctx.OutputMerger.SetBlendState(layOver); ctx.Rasterizer.SetViewport(0, 0, W, H);
                        ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        Triangle(v); ctx.PixelShader.Set(v.BubblesLit);
                        var r = v.BubblesReflection;
                        foreach (var b in r.Data.Keys) ctx.PixelShader.SetConstantBuffer(r.BufferSlot[b], v.Buffers["bubbles " + b]);
                        foreach (var i in inputs) if (r.Slot.TryGetValue(i.Key, out int slot)) ctx.PixelShader.SetShaderResource(slot, Its(v, i.Key, i.Value));
                        ctx.PixelShader.SetShaderResource(r.Slot["BubbleHaze"], quarterIn); ctx.PixelShader.SetShaderResource(r.Slot["BubbleSingle"], halfIn); ctx.PixelShader.SetShaderResource(r.Slot["MainDepth"], depthIn);
                        foreach (var s in samplers) if (r.Slot.TryGetValue(s.Key, out int slot)) ctx.PixelShader.SetSampler(slot, s.Value);
                        ctx.Draw(3, 0);
                        for (int slot = 0; slot < 32; slot++) ctx.PixelShader.SetShaderResource(slot, null);
                        ctx.OutputMerger.SetBlendState(null);
                    }
                    // As HullSpray.Draw
                    void DrawSpray(Version v)
                    {
                        if (v.SprayVs == null || (splash ? splashes == 0 || view.Under > 0.5 : moment?.Drops == null || moment.DropCount == 0 || view.Eye.Y < BurstScene.Sea - 0.5)) return;      // from under the sea none, as in the game
                        ctx.OutputMerger.SetBlendState(addUp); ctx.OutputMerger.SetDepthStencilState(null);
                        ctx.InputAssembler.InputLayout = null; ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        ctx.Rasterizer.State = bothSides;
                        foreach (var b in v.SprayVsReflection.Data.Keys) ctx.VertexShader.SetConstantBuffer(v.SprayVsReflection.BufferSlot[b], v.Buffers["spray vs " + b]);
                        foreach (var b in v.SprayPsReflection.Data.Keys) ctx.PixelShader.SetConstantBuffer(v.SprayPsReflection.BufferSlot[b], v.Buffers["spray ps " + b]);
                        ctx.OutputMerger.SetTargets((DepthStencilView)null, (RenderTargetView)null);
                        ctx.VertexShader.SetShaderResource(0, moment?.Drops);
                        if (v.SprayVsReflection.Slot.TryGetValue("CSM", out int csm)) ctx.VertexShader.SetShaderResource(csm, mapsIn);
                        if (v.SprayVsReflection.Slot.TryGetValue("ShadowmapSampler", out int smooth)) ctx.VertexShader.SetSampler(smooth, samplers["ShadowmapSampler"]);
                        ctx.PixelShader.SetShaderResource(8, spriteIn); ctx.PixelShader.SetShaderResource(22, depthIn);
                        foreach (var s in samplers) if (v.SprayPsReflection.Slot.TryGetValue(s.Key, out int slot)) ctx.PixelShader.SetSampler(slot, s.Value);
                        ctx.ClearRenderTargetView(dropsOut, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                        ctx.OutputMerger.SetTargets((DepthStencilView)null, dropsOut);
                        ctx.Rasterizer.SetViewport(0, 0, (W + 1) / 2, (H + 1) / 2);
                        ctx.VertexShader.Set(v.SprayVs); ctx.PixelShader.Set(v.SprayPs);
                        ctx.DrawInstanced(6, splash ? splashes * ClientPlugin.Bridge.Splash.Drops : moment.DropCount, 0, 0);
                        ctx.VertexShader.SetShaderResource(0, null);
                        ctx.OutputMerger.SetTargets((DepthStencilView)null, colorOut);
                        ctx.OutputMerger.SetBlendState(layOver); ctx.Rasterizer.SetViewport(0, 0, W, H);
                        ctx.VertexShader.Set(corner); ctx.PixelShader.Set(v.SprayLit);
                        var r = v.SprayReflection;
                        foreach (var b in r.Data.Keys) ctx.PixelShader.SetConstantBuffer(r.BufferSlot[b], v.Buffers["spray " + b]);
                        foreach (var i in inputs) if (r.Slot.TryGetValue(i.Key, out int slot)) ctx.PixelShader.SetShaderResource(slot, Its(v, i.Key, i.Value));
                        ctx.PixelShader.SetShaderResource(r.Slot["SpraySum"], dropsIn);
                        foreach (var s in samplers) if (r.Slot.TryGetValue(s.Key, out int slot)) ctx.PixelShader.SetSampler(slot, s.Value);
                        ctx.Draw(3, 0);
                        for (int slot = 0; slot < 32; slot++) ctx.PixelShader.SetShaderResource(slot, null);
                        ctx.OutputMerger.SetBlendState(null);
                    }
                    void Draw(Version v)
                    {
                        ctx.InputAssembler.InputLayout = null;
                        ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        ctx.InputAssembler.SetIndexBuffer(indexBuffers[v.Cells], Format.R16_UInt, 0);
                        ctx.VertexShader.Set(v.Vs); ctx.PixelShader.Set(v.Place ?? v.Ps);
                        ctx.Rasterizer.State = bothSides;
                        ctx.Rasterizer.SetViewport(0, 0, W, H);
                        ctx.OutputMerger.SetDepthStencilState(write);
                        if (v.Place == null) ctx.OutputMerger.SetTargets(depthOut, colorOut);
                        else
                        {
                            ctx.ClearRenderTargetView(seaDepthOut, new SharpDX.Mathematics.Interop.RawColor4(0, 0, 0, 0));
                            ctx.OutputMerger.SetTargets(depthOut, seaDepthOut, seaSwellOut);
                        }
                        foreach (var b in v.Reflection.Data.Keys) ctx.PixelShader.SetConstantBuffer(v.Reflection.BufferSlot[b], v.Buffers["ps " + b]);
                        foreach (var b in v.VsReflection.Data.Keys) ctx.VertexShader.SetConstantBuffer(v.VsReflection.BufferSlot[b], v.Buffers["vs " + b]);
                        foreach (var i in inputs) if (v.Reflection.Slot.TryGetValue(i.Key, out int slot)) ctx.PixelShader.SetShaderResource(slot, i.Key == "HullPatchMap" ? Patched(v) : Its(v, i.Key, i.Value));
                        if (v.VsReflection.Slot.TryGetValue("HullPatchMap", out int patchSlot)) ctx.VertexShader.SetShaderResource(patchSlot, Patched(v));
                        if (v.VsReflection.Slot.TryGetValue("FleetPatches", out int fleetSlot)) ctx.VertexShader.SetShaderResource(fleetSlot, fleetPatchesIn);
                        foreach (var s in samplers) if (v.Reflection.Slot.TryGetValue(s.Key, out int slot)) ctx.PixelShader.SetSampler(slot, s.Value);
                        ctx.DrawIndexedInstanced(v.Cells * v.Cells * 6, Math.Min(v.Reflection.Slot["patches"], 512), 0, 0, 0);
                        if (flooded || holed)
                        {
                            // As FloodSurfaces.Draw. What it reads of the plugin's constants lies in the sea's own buffers
                            ctx.VertexShader.Set(v.FloodVs); ctx.PixelShader.Set(v.FloodPs);
                            ctx.VertexShader.SetConstantBuffer(11, floodSquares);
                            ctx.PixelShader.SetConstantBuffer(13, floodSquares);
                            ctx.DrawInstanced(holed && v.Joined ? floodVertices : 6, holed ? moment.Flat.Length : 1, 0, 0);
                            ctx.VertexShader.SetConstantBuffer(11, null);
                        }
                        if (bursting && !holed && !v.NoBurst && !burst.Gone)
                        {
                            // As BurstSurface.Draw
                            ctx.VertexShader.Set(v.FloodVs); ctx.PixelShader.Set(v.FloodPs);
                            ctx.PixelShader.SetShaderResource(8, moment.Surface); ctx.PixelShader.SetShaderResource(9, burst.Shut);
                            ctx.Draw(36, 0);
                            ctx.PixelShader.SetShaderResource(8, null); ctx.PixelShader.SetShaderResource(9, null);
                        }
                        if (v.Place == null) return;
                        // The sky's pixels are left out before they start; everything else asks the first step's map
                        ctx.OutputMerger.SetTargets(depthOut, colorOut);
                        if (v.Tint != null) Tint(v);
                        ctx.PixelShader.SetShaderResource(v.Reflection.Slot["SeaDepth"], seaDepthIn);
                        ctx.PixelShader.SetShaderResource(v.Reflection.Slot["SeaSwell"], seaSwellIn);
                        if (v.Shade != null)
                        {
                            // As WaterRenderer.DrawSea
                            ctx.OutputMerger.SetDepthStencilState(null);
                            ctx.Rasterizer.SetViewport(0, 0, (W + Shade - 1) / Shade, (H + Shade - 1) / Shade);
                            ctx.VertexShader.Set(corner);
                            if (v.Behind != null)
                            {
                                // As SeaShade.TakeDepth, but late: here is a copy of the depth before the sea
                                ctx.OutputMerger.SetTargets((DepthStencilView)null, behindOut);
                                ctx.PixelShader.Set(v.Behind);
                                ctx.PixelShader.SetShaderResource(21, depthCopyIn);
                                ctx.Draw(3, 0);
                            }
                            ctx.OutputMerger.SetTargets((DepthStencilView)null, shadeOut);
                            ctx.PixelShader.Set(v.Shade);
                            var r = v.ShadeReflection;
                            foreach (var b in r.Data.Keys) ctx.PixelShader.SetConstantBuffer(r.BufferSlot[b], v.Buffers["shade " + b]);
                            if (v.Opaque && r.Slot.TryGetValue("SceneDepth", out int behind)) ctx.PixelShader.SetShaderResource(behind, v.Behind != null ? behindIn : null);
                            ctx.Draw(3, 0);
                            ctx.OutputMerger.SetTargets(depthOut, colorOut);
                            ctx.Rasterizer.SetViewport(0, 0, W, H);
                            foreach (var b in v.Reflection.Data.Keys) ctx.PixelShader.SetConstantBuffer(v.Reflection.BufferSlot[b], v.Buffers["ps " + b]);
                            if (v.Reflection.Slot.TryGetValue("SeaShade", out int shadeSlot)) ctx.PixelShader.SetShaderResource(shadeSlot, shadeIn);
                        }
                        ctx.OutputMerger.SetDepthStencilState(notSky);
                        Triangle(v); ctx.PixelShader.Set(v.Ps);
                        ctx.Draw(3, 0);
                        if (v.Shade != null) ctx.PixelShader.SetShaderResource(3, null);
                        ctx.PixelShader.SetShaderResource(v.Reflection.Slot["SeaDepth"], null);
                        ctx.PixelShader.SetShaderResource(v.Reflection.Slot["SeaSwell"], null);
                    }
                    // As SeabedShade.Draw: before the game lights the scene
                    void Bed(Version v)
                    {
                        var r = v.BedReflection;
                        ctx.InputAssembler.InputLayout = null; ctx.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
                        ctx.VertexShader.Set(corner); ctx.PixelShader.Set(v.BedEdges);
                        ctx.Rasterizer.State = bothSides; ctx.Rasterizer.SetViewport(0, 0, (W + Shade - 1) / Shade, (H + Shade - 1) / Shade);
                        ctx.OutputMerger.SetDepthStencilState(null); ctx.OutputMerger.SetTargets((DepthStencilView)null, edgesOut);
                        foreach (var b in r.Data.Keys) ctx.PixelShader.SetConstantBuffer(r.BufferSlot[b], v.Buffers["bed " + b]);
                        foreach (var i in inputs) if (r.Slot.TryGetValue(i.Key, out int slot)) ctx.PixelShader.SetShaderResource(slot, i.Value);
                        foreach (var s in samplers) if (r.Slot.TryGetValue(s.Key, out int slot)) ctx.PixelShader.SetSampler(slot, s.Value);
                        ctx.PixelShader.SetShaderResource(r.Slot["Depth"], depthCopyIn);
                        ctx.Draw(3, 0);
                        ctx.PixelShader.Set(v.Bed); ctx.Rasterizer.SetViewport(0, 0, W, H); ctx.OutputMerger.SetTargets((DepthStencilView)null, softOut);
                        ctx.PixelShader.SetShaderResource(r.Slot["Edges"], edgesIn); ctx.PixelShader.SetShaderResource(r.Slot["Mask"], maskIn);
                        ctx.Draw(3, 0);
                        ctx.OutputMerger.SetTargets((DepthStencilView)null, (RenderTargetView)null);
                        for (int slot = 0; slot < 32; slot++) ctx.PixelShader.SetShaderResource(slot, null);
                    }
                    if (maskCs != null)
                    {
                        // As the game: its mask first, for the whole screen
                        var r = gameMask;
                        ctx.ComputeShader.Set(maskCs);
                        foreach (var b in r.Data.Keys) ctx.ComputeShader.SetConstantBuffer(r.BufferSlot[b], versions[0].Buffers["mask " + b]);
                        foreach (var i in inputs) if (r.Slot.TryGetValue(i.Key, out int slot)) ctx.ComputeShader.SetShaderResource(slot, i.Value);
                        foreach (var s in samplers) if (r.Slot.TryGetValue(s.Key, out int slot)) ctx.ComputeShader.SetSampler(slot, s.Value);
                        ctx.ComputeShader.SetUnorderedAccessView(0, maskOut);
                        ctx.Dispatch((W + 15) / 16, (H + 15) / 16, 1);
                        ctx.ComputeShader.SetUnorderedAccessView(0, null);
                        for (int slot = 0; slot < 32; slot++) ctx.ComputeShader.SetShaderResource(slot, null);
                        if (shade)
                            foreach (var v in versions)
                            {
                                if (v.Bed != null) { Bed(v); v.Soft = Target(gpu, W, H, Format.R8_UNorm, BindFlags.ShaderResource); ctx.CopyResource(softMask, v.Soft); v.SoftIn = new ShaderResourceView(gpu.Device, v.Soft); }
                                Fill(gpu, test, Bytes(eyes));
                                Screen(scenePs, colorOut, depthOut, W, H, v.Bed != null ? softIn : maskIn);
                                ctx.CopyResource(color, v.Scene);
                            }
                    }
                    void Lit(Version v) { if (v.Scene != null) { ctx.CopyResource(v.Scene, colorCopy); ctx.CopyResource(v.Scene, bare); } Clean(); }
                    void Clean() { ctx.OutputMerger.SetTargets((DepthStencilView)null, (RenderTargetView)null); ctx.CopyResource(colorCopy, color); ctx.CopyResource(depthCopy, depth); ctx.CopyResource(bare, tinted); ctx.CopyResource(depthCopy, tintedDepth); }

                    // Taking turns, the first ones untimed, until the GPU runs at its full speed
                    timer.Reset();
                    var warm = System.Diagnostics.Stopwatch.StartNew();
                    for (int f = -1; f < frames; f++)
                    {
                        if (f == 0 && frames > 1 && warm.ElapsedMilliseconds < 800) f = -1;
                        if (f == 0) timer.Reset();
                        for (int i = 0; i < versions.Count; i++)
                        {
                            Lit(versions[i]);
                            timer.Begin();
                            if (versions[i].Bed != null) { Bed(versions[i]); timer.Mark(i + " bed"); }
                            Draw(versions[i]);
                            timer.Mark(i.ToString());
                            if (waterline) { if (!boats || versions[i].Over || AtWater(view)) DrawVolume(versions[i]); if (covers > 0 && !wall) DrawGlass(versions[i]); timer.Mark(i + " eye"); if (bursting || splash) { DrawBubbles(versions[i]); timer.Mark(i + " bubbles"); } }
                            if (splash || plunge) { DrawSpray(versions[i]); timer.Mark(i + " spray"); }
                            timer.End();
                        }
                    }
                    var results = new List<uint[]>();
                    var text = new List<string>();
                    double first = 0;
                    for (int i = 0; i < versions.Count; i++)
                    {
                        Lit(versions[i]);
                        ctx.Begin(count); ctx.Begin(seen);
                        Draw(versions[i]);
                        ctx.End(seen); ctx.End(count);
                        QueryDataPipelineStatistics stats; ulong pixelsSeen;
                        while (!ctx.GetData(count, AsynchronousFlags.None, out stats)) { }
                        while (!ctx.GetData(seen, AsynchronousFlags.None, out pixelsSeen)) { }
                        string broken = Broken(gpu, color, "the sea");
                        if (waterline && (!boats || versions[i].Over || AtWater(view))) DrawVolume(versions[i]);
                        if (covers > 0 && !wall) DrawGlass(versions[i]);
                        if (bursting || splash && waterline) DrawBubbles(versions[i]);
                        if (splash || plunge) DrawSpray(versions[i]);
                        if (broken == null) broken = Broken(gpu, color, "the water around the eye");
                        if (broken != null) brokenViews++;
                        double Ms(string stage) => timer.TotalMs[stage] * versions.Count / timer.Frames;      // each turn counts as a frame there
                        double eye = waterline ? Ms(i + " eye") : 0, bubbles = waterline && (bursting || splash) ? Ms(i + " bubbles") : 0, spray = splash || plunge ? Ms(i + " spray") : 0, soft = versions[i].Bed != null ? Ms(i + " bed") : 0, ms = Ms(i.ToString()) + eye + bubbles + spray + soft;
                        totalEye[i] += eye;
                        total[i] += ms;
                        if (i == 0) first = ms;
                        string line = $"  {(i == 0 ? view.Name : ""),-28} {versions[i].Label,-26} {ms,6:0.00} ms" + (i == 0 ? "         " : $"  {ms - first,+6:+0.00;-0.00}");
                        if (waterline) line += $"   the water around the eye {eye:0.00}";
                        if (bubbles > 0.01) line += $", the bubbles {bubbles:0.00}";
                        if (spray > 0.01) line += $", the drops {spray:0.00}";
                        if (soft > 0) line += $"   the seabed's shadows {soft:0.00}";
                        line += $"   {stats.PSInvocationCount / 1e6:0.00} M shaded, {pixelsSeen / 1e6:0.00} M drawn, {versions[i].Reflection.Slot["patches"]} patches";
                        if (broken != null) line += "\n    BROKEN: " + broken;
                        if (pictures)
                        {
                            Fill(gpu, test, Bytes(k));
                            Screen(showPs, screenOut, null, W, H, colorIn);
                            ctx.CopyResource(screen, read);
                            var data = ctx.MapSubresource(read, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                            var px = new uint[W * H];
                            for (int y = 0; y < H; y++) SharpDX.Utilities.Read(data.DataPointer + y * data.RowPitch, px, y * W, W);
                            ctx.UnmapSubresource(read, 0);
                            for (int p = 0; p < px.Length; p++) px[p] |= 0xff000000;
                            results.Add(px);
                            if (i > 0) line += "   " + Compare(results[0], px);
                        }
                        Console.WriteLine(line);
                    }
                    if (!pictures) continue;
                    var picture = new Image(W * Math.Min(versions.Count, 3), H);
                    for (int i = 0; i < Math.Min(versions.Count, 3); i++)
                    {
                        for (int y = 0; y < H; y++) Array.Copy(results[i], y * W, picture.Px, y * picture.W + i * W, W);
                        picture.Labels.Add((i * W, 0, versions[i].Label + ": " + view.Name));
                    }
                    rows.Add(picture);
                }
                Console.WriteLine(brokenViews > 0 ? $"  FAIL {brokenViews} pictures with broken pixels" : "  OK   no broken pixel in any picture");
                Console.WriteLine("  all views: " + string.Join(", ", versions.Select((v, i) => $"{v.Label} {total[i]:0.00} ms" + (waterline ? $", {totalEye[i]:0.00} of it the water around the eye" : ""))));
                if (pictures)
                    for (int i = 0; i < rows.Count; i++)
                    {
                        string file = Path.Combine(outDir, "surface" + (opt.TryGetValue("tag", out var tag) ? "-" + tag : "") + "-" + (only >= 0 ? only + i : i) + ".png");
                        rows[i].Save(file);
                        Console.WriteLine(file);
                    }
            }
        }

        /// <summary>How far two pictures are apart, in steps of 255.</summary>
        static string Compare(uint[] a, uint[] b)
        {
            double sum = 0; int worst = 0, more = 0;
            for (int i = 0; i < a.Length; i++)
            {
                int d = 0;
                for (int s = 0; s < 24; s += 8) d = Math.Max(d, Math.Abs((int)(a[i] >> s & 255) - (int)(b[i] >> s & 255)));
                sum += d; worst = Math.Max(worst, d);
                if (d > 8) more++;
            }
            return $"off by {sum / a.Length:0.000}, at most {worst}, {more} px by more than 8";
        }
    }
}
