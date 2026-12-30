using System;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using VRageMath;

namespace FluidBox
{
    /// <summary>M8 step 7e (D28): when a ship falls into the sea (Fall), with the hull and the ways down of SinkScene, and what must not count as that.</summary>
    static class FallCheck
    {
        const float Tick = 1 / 60f;

        /// <summary>way: s to its lowest and highest point over the sea (m) and its speed along it (m/s). Returns when it starts and ends (s, -1: never), and how many times it started. knows: from when on its shape is known.</summary>
        public static (double from, double to, int starts) Follow(Func<double, (double low, double high, double speed)> way, double seconds, double knows = 0)
        {
            var fall = new Fall();
            double from = -1, to = -1;
            int starts = 0;
            for (double t = Tick; t < seconds; t += Tick)
            {
                if (t < knows) continue;
                var now = way(t);
                bool ran = fall.Running;
                fall.Next((float)now.low, (float)now.high, (float)((now.low + now.high - way(t - Tick).low - way(t - Tick).high) / 2 / Tick), (float)now.speed, Tick);
                if (fall.Running && !ran) starts++;
                if (fall.Running && from < 0) from = t;
                if (fall.Running) to = -1;
                if (!fall.Running && from >= 0 && to < 0) to = t;
            }
            return (from, to, starts);
        }

        /// <summary>The falling ship of SinkScene: its deck and its bottom.</summary>
        public static Func<double, (double, double, double)> Way(double[,] path, double speed = 0, bool large = false) => t =>
        {
            var (h, p) = SinkScene.At(path, t);
            double reach = (large ? 8.75 : 6.25) * Math.Cos(p) + (large ? 100 : 13.75) * Math.Abs(Math.Sin(p));
            return (h - reach, h + reach, speed);
        };

        public static void Run(Action<string, double, double, string> say)
        {
            // In SinkScene.Fall each touches at 1 s
            foreach (var (drop, tilt) in new[] { (1.0, 0.0), (3, 0), (10, 4), (30, 4), (12, -25), (150, 0) })
            {
                var r = Follow(Way(SinkScene.Fall(drop, tilt)), 40);
                say($"falls: from {drop:0} m, {tilt:0} degrees: simulated from {r.from - 1:+0.00;-0.00} s to {r.to - 1:0.0} s after it touches", r.starts == 1 && r.from > 0.6 && r.from < 0.95 && r.to > 6 && r.to < 14 ? 0 : 1, 0, "wrong");
            }
            var late = Follow(Way(SinkScene.Fall(10, 4)), 40, 1.08);
            say("falls: its shape known only as it touches, still", late.from > 1 && late.from < 1.2 ? 0 : 1, 0, "wrong");
            say("falls: known when it is half under, no more", Follow(Way(SinkScene.Fall(10, 4)), 40, 1.5).starts, 0, "times");
            say("falls: along the sea at 20 m/s too", Follow(Way(SinkScene.Fall(10, 4), 20), 1.2).starts == 1 ? 0 : 1, 0, "wrong");
            // A soft landing; a ship at anchor in a high swell that it does not follow; a fast boat that hops from wave to wave
            say("falls: not one that lands at 2 m/s", Follow(t => (Math.Max(5 - 2 * t, -2), Math.Max(5 - 2 * t, -2) + 12, 0), 20).starts, 0, "times");
            say("falls: not one that bobs", Follow(t => (-1 + 0.8 * Math.Sin(2 * Math.PI * t / 5), 6, 0), 60).starts, 0, "times");
            say("falls: not a boat that hops at 25 m/s", Follow(t => (0.6 * Math.Abs(Math.Sin(3 * t)) * 2 - 0.5, 4, 25), 30).starts, 0, "times");
            say("falls: not one that dives on under the sea", Follow(t => (-20 - 5 * t, -8 - 5 * t, 0), 20).starts, 0, "times");
            say("falls: one that pulls up at the last moment lets go again", Follow(t => { double h = t < 1 ? 5 - 5 * t + 0.05 : 0.05 + 3 * (t - 1); return (h, h + 5, 0); }, 40).to > 0 ? 0 : 1, 0, "wrong");
            // How long until it touches: with and without gravity, and what hovers
            say("falls: 10 m, at 2 m/s already", Math.Abs(Fall.Until(10, -2, 9.81) - 1.239), 0.01, "s");
            say("falls: without gravity", Math.Abs(Fall.Until(10, -2, 0) - 5), 0.01, "s");
            say("falls: what hovers does not", double.IsPositiveInfinity(Fall.Until(10, -0.5, 9.81)) && Fall.Until(-1, 3, 9.81) == 0 ? 0 : 1, 0, "wrong");

            var field = SinkScene.Field();
            Vector3 size = field.Max - field.Min, small = new Vector3(8, 2.5f, 5), large = SinkScene.Field(null, true) is var l ? l.Max - l.Min : Vector3.Zero;
            say("falls: hulls of 8, 27 and 200 m fit, one of 400 m does not", HullBox.MaySink(small) && HullBox.MaySink(size) && HullBox.MaySink(large) && !HullBox.MaySink(new Vector3(400, 60, 80)) ? 0 : 1, 0, "wrong");
            // MaySink says so before it is laid out: that must hold, however the ship lies
            var water = SinkScene.Calm(60000);
            int bad = 0;
            foreach (var its in new[] { field, SinkScene.Field(null, true) })
                for (int i = 0; i < 24; i++)
                {
                    var world = MatrixD.CreateRotationZ(i % 6 * 0.3 - 0.75) * MatrixD.CreateRotationX(i / 6 * 0.5);
                    world.Translation = new Vector3D(0, 60010, 0);
                    var box = new HullBox();
                    var ship = new HullState(1, 1, its, 0, world, new Vector3(0, -14, 0), Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0), 1, 1, true);
                    if (!box.LayOutSinking(ship, water, world, false, null, true)) bad++;
                    box.PlaceSinking(ship, water, world, 0);
                    box.Step(ship, water, world, 0);
                    if (box.H.RoomPlane.Z != -1.25f || box.H.RoomLow.W < 8 || box.H.RoomLow.W > 20) bad++;
                }
            say("falls: and get their box, whichever way they lie", bad, 0, "of 48 not");
        }
    }
}
