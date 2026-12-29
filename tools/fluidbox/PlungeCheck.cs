using System;
using System.Collections.Generic;
using System.Linq;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using VRageMath;

namespace FluidBox
{
    /// <summary>M8 step 7c (D26): when the sea closes over a ship (Plunge), with the hulls and ways down of SinkScene, and what must not count as that.</summary>
    static class PlungeCheck
    {
        const float Tick = 1 / 60f;

        /// <summary>way: s to the middle's height (m), the bow up (rad) and the speed along the sea (m/s). Returns when it starts and ends (s, -1: never) and the largest step of what shows.</summary>
        public static (double from, double to, double jump) Follow(HullField field, Func<double, (double height, double pitch, double speed)> way, double seconds, Action<double, Plunge> see = null)
        {
            var plunge = new Plunge();
            double from = -1, to = -1, jump = 0, before = 0;
            for (double t = Tick; t < seconds; t += Tick)
            {
                var now = way(t); var last = way(t - Tick);
                var turned = MatrixD.CreateRotationZ(now.pitch);
                var up = (Vector3)Vector3D.TransformNormal(Vector3D.Up, MatrixD.Transpose(turned));
                var middle = (field.Min + field.Max) / 2;
                // Its frame's zero, not its middle
                float height = (float)now.height - Vector3.Dot(up, middle), spin = (float)((now.pitch - last.pitch) / Tick);
                Vector3 turn = Plunge.Turning(new Vector3(0, 0, spin), up);
                float rise = (float)((now.height - last.height) / Tick) - Vector3.Dot(turn, middle);
                plunge.Next(field.Upper, up, height, rise, turn, (float)now.speed, Tick);
                if (plunge.Running && from < 0) from = t;
                if (!plunge.Running && from >= 0 && to < 0) to = t;
                jump = Math.Max(jump, Math.Abs(plunge.Strength - before));
                before = plunge.Strength;
                see?.Invoke(t, plunge);
            }
            return (from, to, jump);
        }

        public static void Run(Action<string, double, double, string> say)
        {
            var field = SinkScene.Field();
            // The deck, 27.5 x 12.5 m, with the house and the crates on it
            float deck = 11.25f, off = 0;
            int flat = 0;
            foreach (var p in field.Upper) { off = Math.Max(off, Math.Min(Math.Min(Math.Abs(p.Y - deck), Math.Abs(p.Y - deck - 2.5f)), Math.Abs(p.Y - deck - 5))); if (Math.Abs(p.Y - deck) < 0.1f) flat++; }
            say($"sinks: {field.Upper.Length} points of the upper side", field.Upper.Length == 144 && flat > 110 ? off : 9, 0.05, "m");
            say("sinks: its lower side is the bottom", field.Lower.Length == 144 ? field.Lower.Max(p => Math.Abs(p.Y + 1.25f)) : 9, 0.05, "m");

            float half = deck - (field.Max.Y + field.Min.Y) / 2;       // from its bounds' middle to the deck
            foreach (bool level in new[] { false, true })
            {
                var path = level ? SinkScene.Level : SinkScene.Bow;
                double closed = 0;
                var r = Follow(field, SinkScene.Way(field, path), 40, (t, plunge) =>
                {
                    var (h, p) = SinkScene.At(path, t);
                    if (closed == 0 && h + 13.75 * Math.Abs(Math.Sin(p)) + 11.25 * Math.Cos(p) < 0) closed = t;
                });
                say($"sinks: {(level ? "level" : "by the bow")}, simulated from {r.from:0.0} s to {r.to:0.0} s, all of it under after {closed:0.0} s", r.from > 0 && r.from < 2.5 && r.to > closed + 5 && r.to < closed + 11 ? 0 : 1, 0, "wrong");
                say("sinks: the water comes and goes softly", r.jump, 0.06, "");
            }
            // Its deck 0.6 m over the sea, and every 5 s a wave that it does not follow at all; at anchor, sailing under, and far below
            double Deck(double h) => h - half;
            var bobs = Follow(field, t => (Deck(0.6 + 0.35 * Math.Sin(2 * Math.PI * t / 5)), 0, 0), 60);
            say("sinks: a low ship that bobs does not", bobs.from < 0 ? 0 : 1, 0, "wrong");
            var sails = Follow(field, t => (Deck(2 - 0.8 * t), 0, 12), 20);
            say("sinks: nor one that sails under", sails.from < 0 ? 0 : 1, 0, "wrong");
            var deep = Follow(field, t => (Deck(-10 - 1.5 * t), 0, 0), 20);
            say("sinks: nor one that is under long since", deep.from < 0 ? 0 : 1, 0, "wrong");
            // Awash, it stays so: the sea calms and it costs nothing more
            var stays = Follow(field, t => (Deck(1 - 1.2 * Math.Min(t, 2)), 0, 0), 30);
            say($"sinks: one that stays awash, from {stays.from:0.0} s to {stays.to:0.0} s", stays.from > 0 && stays.to > 0 && stays.to < 12 ? 0 : 1, 0, "wrong");
            // The foam she has left, or a burst in her, lies on in the same place when the box is another one
            {
                const double radius = 60000;
                var water = SinkScene.Calm(radius);
                var turned = MatrixD.CreateRotationZ(-0.3) * MatrixD.CreateRotationY(0.7);
                turned.Translation = new Vector3D(0, radius - 5, 0);
                var ship = new HullState(1, 1, field, 0, turned, new Vector3(0, -1.5f, 0), Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
                var box = new HullBox();
                box.LayOut(ship, water, turned, false, out _, out _, out _);
                box.Place(ship, water, turned);
                box.Step(ship, water, turned, 0);
                box.PlaceFoam(0);
                Vector3D eye = turned.Translation + new Vector3D(20, 9, -14), fleck = turned.Translation + new Vector3D(-7, 5, 11);
                Vector2 Texel()
                {
                    box.SetView(eye);
                    var p = new Vector4((Vector3)(fleck - eye), 1);
                    return new Vector2(Vector4.Dot(p, box.H.FoamAxisU), Vector4.Dot(p, box.H.FoamAxisV));
                }
                Vector2 was = Texel();
                box.LayOutSinking(ship, water, turned, false);
                box.PlaceSinking(ship, water, turned, 0);
                box.Step(ship, water, turned, 0);
                box.PlaceFoam(1 / 30f);
                Vector2 moved = new Vector2(box.H.FoamBoxU.W, box.H.FoamBoxV.W);
                say($"sinks: foam from before lies on where it was (the map moves by {moved.X:0}, {moved.Y:0} texels)", Math.Max(Math.Abs(moved.X), Math.Abs(moved.Y)) < HullBox.FoamN / 2 ? (Texel() + moved - was).Length() * HullBox.FoamTexel : 9, 0.02, "m");
            }
            say("sinks: hulls of 6, 27 and 130 m fit, one of 400 m does not",
                HullBox.MaySink(new Vector3(6, 2.5f, 3)) && HullBox.MaySink(field.Max - field.Min) && HullBox.MaySink(new Vector3(30, 25, 130)) && !HullBox.MaySink(new Vector3(400, 60, 80)) ? 0 : 1, 0, "wrong");
        }
    }
}
