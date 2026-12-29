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

        /// <summary>way: s to the middle's height (m), the bow up (rad) and the speed along the sea (m/s). Returns when it starts and ends (s, -1: never), the largest step of what shows and how many times it started.</summary>
        public static (double from, double to, double jump, int starts) Follow(HullField field, Func<double, (double height, double pitch, double speed)> way, double seconds, Action<double, Plunge> see = null)
        {
            var plunge = new Plunge();
            double from = -1, to = -1, jump = 0, before = 0;
            int starts = 0;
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
                bool ran = plunge.Running;
                plunge.Next(field.Upper, up, height, rise, turn, (float)now.speed, Tick, Plunge.Boils(field.Max - field.Min));
                if (plunge.Running && !ran) starts++;
                if (plunge.Running) to = -1;
                if (plunge.Running && from < 0) from = t;
                if (!plunge.Running && from >= 0 && to < 0) to = t;
                jump = Math.Max(jump, Math.Abs(plunge.Strength - before));
                before = plunge.Strength;
                see?.Invoke(t, plunge);
            }
            return (from, to, jump, starts);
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
            // As in the game on 2026-12-29: while her second hold fills she nearly stops, and then sinks on
            foreach (double rests in new[] { 3, 5, 6 })
            {
                double[,] path = { { 0, -2.7, -14 }, { 3, -3.5, -19 }, { 6, -4.5, -24 }, { 6.5, -4.55, -24.2 }, { 6 + rests, -4.7, -24.6 }, { 8.5 + rests, -6.5, -34 }, { 12 + rests, -12, -47 }, { 16 + rests, -19, -50 }, { 34 + rests, -53, -50 } };
                double least = 1;
                var halts = Follow(field, SinkScene.Way(field, path), 40, (t, plunge) => { if (t > 6 && t < 12 + rests) least = Math.Min(least, plunge.Strength); });
                say($"sinks: one that rests for {rests} s and then sinks on, {halts.starts} time, {100 * least:0} % of it shown at the least, over after {halts.to:0.0} s", halts.starts == 1 && halts.to > 0 ? 0 : 1, 0, "wrong");
                say("sinks: that comes back softly", halts.jump, 0.06, "");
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
            // A ship of 200 m, the way it went down in the game on 2026-12-29: the sea boils for longer, the box stays over her while her stern swings up, and foam lies on all of it
            var large = SinkScene.Field(null, true);
            {
                double closed = 0;
                var r = Follow(large, SinkScene.Way(large, SinkScene.Long), 80, (t, plunge) =>
                {
                    var (h, p) = SinkScene.At(SinkScene.Long, t);
                    if (closed == 0 && h + 100 * Math.Abs(Math.Sin(p)) + 8.75 * Math.Cos(p) < 0) closed = t;
                });
                say($"sinks: one of 200 m, simulated from {r.from:0.0} s to {r.to:0.0} s, all of it under after {closed:0.0} s", r.starts == 1 && r.from > 3 && r.from < 7 && r.to > closed + 9 && r.to < closed + 18 ? 0 : 1, 0, "wrong");
                say("sinks: her air boils up from deeper than a small one's", Math.Abs(Plunge.Boils(field.Max - field.Min) - 9) + Math.Abs(Plunge.Boils(large.Max - large.Min) - 24), 0.01, "m");
                var world = MatrixD.CreateTranslation(0, 60000 - BurstScene.Sea, 0);
                var water = SinkScene.Calm(60000);
                var box = new HullBox();
                HullState At(double t) => SinkScene.Ship(large, SinkScene.Long, t, world, 1 / 25f);
                box.LayOutSinking(At(r.from), water, At(r.from).World, false);
                double strays = 0;
                for (double t = r.from; t < closed; t += 1 / 25.0)
                {
                    var ship = At(t);
                    box.PlaceSinking(ship, water, ship.World, 1 / 25f);
                    Vector3D way = box.Corner + (box.X * box.Nx + box.Z * box.Nz) * (0.5 * box.Dx) - Vector3D.Transform((large.Min + large.Max) / 2, ship.World);
                    strays = Math.Max(strays, Math.Max(Math.Abs(Vector3D.Dot(way, box.X)), Math.Abs(Vector3D.Dot(way, box.Z))));
                }
                say("sinks: its box stays over its middle", strays, 1.5, "m");
                box.Step(At(closed), water, At(closed).World, 0);
                box.PlaceFoam(1 / 25f);
                double beyond = 0;
                for (int i = 0; i < 4; i++)
                {
                    float x = (i & 1) * box.Nx * box.Dx, z = (i >> 1) * box.Nz * box.Dx;
                    foreach (float at in new[] { x * box.H.FoamBoxU.X + z * box.H.FoamBoxU.Y + box.H.FoamBoxU.Z, x * box.H.FoamBoxV.X + z * box.H.FoamBoxV.Y + box.H.FoamBoxV.Z })
                        beyond = Math.Max(beyond, Math.Max(-at, at - HullBox.FoamN));
                }
                say($"sinks: the foam map, texels of {box.FoamTexel} m, reaches over all of its box", beyond, 0, "texels");
            }
            // The foam she has left, or a burst in her, lies on in the same place when the box is another one, also in a map with larger texels
            foreach (var its in new[] { field, large })
            {
                const double radius = 60000;
                var water = SinkScene.Calm(radius);
                var turned = MatrixD.CreateRotationZ(-0.3) * MatrixD.CreateRotationY(0.7);
                turned.Translation = new Vector3D(0, radius - 5, 0);
                var ship = new HullState(1, 1, its, 0, turned, new Vector3(0, -1.5f, 0), Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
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
                Vector2 was = Texel(), mark = was * box.FoamTexel + new Vector2(box.H.FoamParams.Y, box.H.FoamParams.Z);
                box.LayOutSinking(ship, water, turned, false);
                box.PlaceSinking(ship, water, turned, 0);
                box.Step(ship, water, turned, 0);
                box.PlaceFoam(1 / 30f);
                Vector2 moved = new Vector2(box.H.FoamBoxU.W, box.H.FoamBoxV.W);
                // As K_FOAM looks for it
                float before = 0.25f * (box.H.SwellCell.W >> 8);
                say($"sinks: foam from before lies on where it was (texels of {box.FoamTexel} m, the map moves by {moved.X:0}, {moved.Y:0})", moved.X < HullBox.FoamN && moved.Y < HullBox.FoamN && 0.25f * (box.H.SwellCell.W & 255) == box.FoamTexel
                    ? (Texel() * (box.FoamTexel / before) + moved - was).Length() * before : 9, 0.02, "m");
                say("sinks: and so does its pattern", (Texel() * box.FoamTexel + new Vector2(box.H.FoamParams.Y, box.H.FoamParams.Z) - mark).Length(), 0.02, "m");
            }
            // The box around a hold that was blown open lies turned against the one that takes its water over, and has gone down with the ship
            {
                const double radius = 60000;
                var water = SinkScene.Calm(radius);
                var turned = MatrixD.CreateRotationZ(-0.2) * MatrixD.CreateRotationY(0.9);
                turned.Translation = new Vector3D(0, radius - 4, 0);
                var ship = new HullState(1, 1, field, 0, turned, new Vector3(0, -1, 0), Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
                var box = new HullBox();
                box.LayOut(ship, water, turned, false, out _, out _, out _);
                box.Place(ship, water, turned);
                box.Step(ship, water, turned, 0);
                var was = box.Last;
                was.Corner -= Vector3D.Up * 1.5;
                was.X = Vector3D.TransformNormal(was.X, MatrixD.CreateRotationY(0.4)); was.Z = Vector3D.TransformNormal(was.Z, MatrixD.CreateRotationY(0.4));
                bool fits = box.LayOutSinking(ship, water, turned, false, was);
                box.PlaceSinking(ship, water, turned, 0);
                box.Step(ship, water, turned, 0);
                box.TakeOver(was);
                double off_ = 0; bool all = true;
                foreach (var c in new[] { new Vector3(0, 0, 0), new Vector3(was.Nx, 0, 0), new Vector3(0, 0, was.Nz), new Vector3(was.Nx, was.Rest / was.Dx, was.Nz) })
                {
                    // As HullFluidCS.hlsl, Carried; along the sea it is the same place in the world, and sea level is sea level
                    var a = box.H.RoomLow; var b = box.H.RoomHigh;
                    var x = b.Z * new Vector3(a.X * c.X - a.Y * c.Z, c.Y, a.Y * c.X + a.X * c.Z) + new Vector3(a.Z, b.W, a.W);
                    var here = box.Corner + (box.X * x.X + box.Z * x.Z) * box.Dx; var there = was.Corner + (was.X * c.X + was.Z * c.Z) * was.Dx;
                    var d = here - there; d -= box.Y * Vector3D.Dot(d, box.Y);
                    off_ = Math.Max(off_, Math.Max(d.Length(), Math.Abs((x.Y * box.Dx - box.Rest) - (c.Y * was.Dx - was.Rest))));
                    all &= x.X > -0.01f && x.Z > -0.01f && x.X < box.Nx + 0.01f && x.Z < box.Nz + 0.01f;
                }
                say($"sinks: a box that takes over the water of {was.Nx} x {was.Nz} columns of {was.Dx} m has {box.Nx} x {box.Nz} of {box.Dx} m and covers it", fits && all ? off_ : 9, 0.02, "m");
                box.TakenOver();
                // A ship that broke in two: the hold was in one half, the sea closes over the other
                var steel = new List<HullField.Block>();
                for (int i = 0; i < 125; i++)
                    steel.Add(new HullField.Block { Min = new Vector3I(i % 5, i / 5 % 5, i / 25), Max = new Vector3I(i % 5, i / 5 % 5, i / 25), Coverage = Enumerable.Repeat((byte)16, 64).ToArray() });
                var piece = new HullField(steel, 2.5f, 4, 1);
                HullState Half(double along) => new HullState(2, 1, piece, 0, MatrixD.CreateRotationZ(0.5) * MatrixD.CreateTranslation(was.Middle + was.X * along - Vector3D.Up * 5), Vector3.Zero, Vector3.Zero, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0), 0.1f, 1);
                var other = Half(18);
                var second = new HullBox();
                bool both = second.LayOutSinking(other, water, other.World, true, was);
                second.PlaceSinking(other, water, other.World, 0);
                second.Step(other, water, other.World, 0);
                for (int i = 0; i < 4; i++)
                {
                    var d = was.Corner + was.X * ((i & 1) * was.Nx * was.Dx) + was.Z * ((i >> 1) * was.Nz * was.Dx) - second.Corner;
                    double x = Vector3D.Dot(d, second.X) / second.Dx, z = Vector3D.Dot(d, second.Z) / second.Dx;
                    both &= x > -0.01 && z > -0.01 && x < second.Nx + 0.01 && z < second.Nz + 0.01;
                }
                say($"sinks: the other half of a ship that broke takes the water over, too, in {second.Nx} x {second.Nz} of {second.Dx} m", both && other.SinksBy(was.Middle, was.Reach) ? 0 : 1, 0, "wrong");
                say("sinks: but no ship far from it", Half(80).SinksBy(was.Middle, was.Reach) ? 1 : 0, 0, "wrong");
                say("sinks: and keeps nothing of how that one lay", box.H.RoomLow == Vector4.Zero && box.H.RoomHigh == Vector4.Zero && box.H.RoomPlane.Z < 0 ? 0 : 1, 0, "wrong");
            }
            say("sinks: hulls of 6, 27 and 130 m fit, one of 400 m does not",
                HullBox.MaySink(new Vector3(6, 2.5f, 3)) && HullBox.MaySink(field.Max - field.Min) && HullBox.MaySink(new Vector3(30, 25, 130)) && !HullBox.MaySink(new Vector3(400, 60, 80)) ? 0 : 1, 0, "wrong");
        }
    }
}
