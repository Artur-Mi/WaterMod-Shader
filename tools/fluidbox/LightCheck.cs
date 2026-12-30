using System;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using VRageMath;

namespace FluidBox
{
    /// <summary>field: what the game adds to the cheap ship water of follow --light 1. HullBox.Float must say how the ship lies and goes, and
    /// LightLay's grid of waves must stay with the still water while the box turns and runs with her, or her own waves would drift.</summary>
    static class LightCheck
    {
        public static void Run(Action<string, double, double, string> say)
        {
            Sail(0.35, "a ship in a turn", say);
            Sail(0.03, "a ship going almost straight", say);
        }

        static void Sail(double turn, string what, Action<string, double, double, string> say)
        {
            const double radius = 60000, dt = 1.0 / 30, speed = 12, height = 1.5;
            const float pace = 0.04f, scale = 3;
            var centre = new Vector3D(1e6, -2e6, 5e5);
            var tide = Vector3D.Up;
            var water = new WaterSnapshot(1, centre, radius, (float)height, pace, scale, 2, 0, tide, Vector3D.Zero, true, true, null, null, null, 1234.5, 0, 60, 1, 1);
            var field = TestBoat.Field();
            var solid = new Vector3(8.75f, 1.25f, 2.5f);                 // the middle of the test boat's 20 x 5 x 7.5 m
            double Surface(Vector3D dir, double t)
            {
                WaveNoiseMirror.Split(dir, radius, t, scale, out var cell, out var frac);
                return radius + Vector3D.Dot(dir, tide) * 2 + height * WaveNoiseMirror.NoiseGrad(cell, frac).W;
            }
            // On a circle over the sea, her middle 1 m above it: 1.5 m deep
            Vector3D up0 = Vector3D.Normalize(new Vector3D(0.4, 0.7, 0.5)), east = Vector3D.CalculatePerpendicularVector(up0), north = Vector3D.Cross(up0, east);
            MatrixD At(double t)
            {
                double round = speed / turn, a = turn * t;
                Vector3D up = Vector3D.Normalize(up0 * radius + east * (round * Math.Sin(a)) + north * (round * Math.Cos(a)));
                Vector3D ahead = east * Math.Cos(a) - north * Math.Sin(a);
                ahead = Vector3D.Normalize(ahead - up * Vector3D.Dot(ahead, up));
                var world = MatrixD.Identity;
                world.Right = ahead; world.Up = up; world.Backward = Vector3D.Cross(ahead, up);
                world.Translation = centre + up * (Surface(up, water.WaveTimer + pace * 60 * t) + 1) - Vector3D.TransformNormal(solid, world);
                return world;
            }

            var box = new HullBox();
            var lay = new LightLay();
            Vector3D still = centre + up0 * radius;
            double middle = 0, velocity = 0, draft = 0, drift = 0, jump = 0, sunX = 0, sunZ = 0, movedX = 0, movedZ = 0, furthest = 0;
            Afloat its = default;
            var lays = new System.Collections.Generic.List<HullBox.Lay>();
            for (int i = 0; i < 600; i++)
            {
                double t = i * dt, timer = water.WaveTimer + pace * 60 * t;
                MatrixD world = At(t), later = At(t + 1e-3);
                var v = (Vector3)((later.Translation - world.Translation) / 1e-3);
                var spin = (Vector3)((Vector3D.Cross(world.Right, later.Right) + Vector3D.Cross(world.Up, later.Up) + Vector3D.Cross(world.Backward, later.Backward)) / 2e-3);
                var ship = new HullState(1, 1, field, 0, world, v, spin, new Vector3I(1, 0, 0), new Vector3I(0, 1, 0));
                if (i == 0 && !box.LayOut(ship, water, world, false, out _, out _, out _) || !box.Place(ship, water, world)) { say("the light water has no box", 1, 0, "wrong"); return; }
                box.Step(ship, water, world, timer);
                box.PlaceFoam((float)dt);
                lays.Add(box.Last);
                its = box.Float(ship, water, world, timer);
                Vector3D mid = Vector3D.Transform(solid, world), next = Vector3D.Transform(solid, later), to = mid - box.Corner, way = (next - mid) / 1e-3;
                middle = Math.Max(middle, Math.Max(Math.Abs(Vector3D.Dot(to, box.X) - its.Middle.X), Math.Abs(Vector3D.Dot(to, box.Z) - its.Middle.Y)));
                velocity = Math.Max(velocity, Math.Max(Math.Abs(Vector3D.Dot(way, box.X) - its.Velocity.X), Math.Abs(Vector3D.Dot(way, box.Z) - its.Velocity.Y)));
                draft = Math.Max(draft, Math.Abs(its.Draft - 1.5));

                var was = lay.K.ShipAt;
                lay.Step(box.H.BoxMove, box.Dx, its, 1, (float)dt);
                // Where the grid has a point of the still water, and how far the grid itself has gone
                double px = Vector3D.Dot(still - box.Corner, box.X) / box.Dx, pz = Vector3D.Dot(still - box.Corner, box.Z) / box.Dx;
                movedX += lay.K.GridMove.X; movedZ += lay.K.GridMove.Y;
                double gx = (lay.K.GridAt.X + lay.K.GridAt.Z * px - lay.K.GridAt.W * pz) * box.Dx + movedX, gz = (lay.K.GridAt.Y + lay.K.GridAt.W * px + lay.K.GridAt.Z * pz) * box.Dx + movedZ;
                if (i == 0) { sunX = gx; sunZ = gz; }
                else jump = Math.Max(jump, Math.Max(Math.Abs(lay.K.ShipAt.X - was.X), Math.Abs(lay.K.ShipAt.Y - was.Y)));
                drift = Math.Max(drift, Math.Sqrt((gx - sunX) * (gx - sunX) + (gz - sunZ) * (gz - sunZ)));
                furthest = Math.Max(furthest, Math.Max(Math.Abs(lay.K.ShipAt.X - 128), Math.Abs(lay.K.ShipAt.Y - 128)));
            }
            PartsCheck.Trail(box, lays, dt, what, say);
            if (turn < 0.1) return;
            say($"the light water's ship ({its.Length:0.0} x {its.Beam:0.0} m): length and beam", Math.Abs(its.Length - 20) + Math.Abs(its.Beam - 7.5), 0.6, "m");
            say("the light water's ship: her middle in the box", middle, 0.01, "m");
            say("the light water's ship: how she goes through the water", velocity, 0.1, "m/s");
            say("the light water's ship: how deep she lies", draft, 0.05, "m");
            say("the light water's waves against the still water, 20 s in a turn", drift, 0.25, "m");
            say("the light water's grid: how much further from her in a step", jump, 1, "cells");
            say("the light water's grid: how far she is from its middle", furthest, 64, "cells");
        }
    }
}
