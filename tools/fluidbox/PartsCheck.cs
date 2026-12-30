using System;
using ClientPlugin.Render;
using VRageMath;

namespace FluidBox
{
    /// <summary>
    /// The sea is drawn in rectangles, each with only the code it needs (Render/SeaParts.cs): every pixel once, with a ship's code wherever its
    /// waves or foam can be seen. A mistake here is a hole in the sea, or foam that ends at a straight line.
    /// </summary>
    static class PartsCheck
    {
        public static void Run(HullBox box, int seed, Action<string, double, double, string> say)
        {
            var random = new Random(seed);
            double Between(double a, double b) => a + (b - a) * random.NextDouble();
            var parts = new SeaParts();

            // Rectangles in and around a small screen, also none, thin ones and ones over its edge
            int wrong = 0, most = 0, odd = 0;
            var painted = new int[97 * 63];
            for (int n = 0; n < 4000; n++)
            {
                int w = random.Next(2, 98), h = random.Next(2, 64);
                Vector4 Rect()
                {
                    if (random.Next(5) == 0) return SeaParts.None;
                    float x = (float)Between(-40, 120), y = (float)Between(-40, 90);
                    return new Vector4(x, y, x + (float)Between(0, 90), y + (float)Between(0, 60));
                }
                Vector4 ship = Rect(), other = Rect(), lamps = Rect();
                parts.Start(w, h);
                parts.Mark(ship);
                parts.Mark(other);
                parts.Cut(lamps);
                most = Math.Max(most, parts.Count);
                Array.Clear(painted, 0, painted.Length);
                for (int i = 0; i < parts.Count; i++)
                {
                    var p = parts.Pieces[i];
                    if ((p.X | p.Y) % 2 != 0) odd++;
                    for (int y = p.Y; y < p.Y + p.Height; y++)
                        for (int x = p.X; x < p.X + p.Width; x++)
                            painted[x + 97 * y] += 8 + p.Parts;
                }
                bool In(Vector4 r, int x, int y) => x + 0.5f >= r.X && x + 0.5f <= r.Z && y + 0.5f >= r.Y && y + 0.5f <= r.W;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int must = (In(ship, x, y) || In(other, x, y) ? SeaParts.Ship : 0) | (In(lamps, x, y) ? SeaParts.Lamps : 0), have = painted[x + 97 * y] - 8;
                        if (have < 0 || have > 3 || (have & must) != must) wrong++;
                    }
            }
            say("screen cut: pixels missed, drawn twice or without their code", wrong, 0, "px");
            say("screen cut: pieces off the card's squares of 2 x 2", odd, 0, "");
            say("screen cut: most pieces", most, 200, "");

            box.DropFoam();
            box.PlaceFoam(0.1f);
            // Points on the ship's waves and foam, from eyes around, over and inside them
            int seen = 0, whole = 0, views = 400;
            double outside = 0;
            var screen = new Vector2(1440, 900);
            Vector3D middle = box.Corner + box.X * (0.5 * box.Nx * box.Dx) + box.Z * (0.5 * box.Nz * box.Dx) + box.Y * box.Rest;
            for (int n = 0; n < views; n++)
            {
                double away = Math.Pow(10, Between(0, 3));
                Vector3D eye = middle + (box.X * Between(-1, 1) + box.Z * Between(-1, 1)) * away + box.Y * Between(0.5, 1 + 0.5 * away);
                Vector3D ahead = Vector3D.Normalize(middle + (box.X * Between(-1, 1) + box.Z * Between(-1, 1)) * 40 - eye + box.Y * Between(-3, 3));
                Matrix m = Matrix.CreateLookAt(Vector3.Zero, (Vector3)ahead, (Vector3)box.Y) * Matrix.CreatePerspectiveFieldOfView(1.2f, 1.6f, 0.05f, 1e5f);
                box.SetView(eye);
                parts.Start(1440, 900);
                box.Mark(parts, true, true, false, eye, ref m, screen);
                parts.Cut(SeaParts.None);
                if (parts.ShipShare > 0.999f) whole++;
                for (int k = 0; k < 400; k++)
                {
                    // Wherever the sea's shaders would find the box, where its first foam lies too
                    Vector3 p = (Vector3)(box.Corner + box.X * Between(0, box.Nx * box.Dx) + box.Z * Between(0, box.Nz * box.Dx) + box.Y * (box.Rest + Between(-1.5, 1.5)) - eye);
                    Vector4 at = Vector4.Transform(new Vector4(p, 1), m);
                    if (float.IsNaN(at.W)) outside = double.PositiveInfinity;       // a map that was never placed
                    if (at.W < 0.06f || Math.Abs(at.X) > at.W || Math.Abs(at.Y) > at.W) continue;
                    seen++;
                    float x = (at.X / at.W * 0.5f + 0.5f) * screen.X, y = (0.5f - at.Y / at.W * 0.5f) * screen.Y;
                    if (!HasShip(parts, x, y)) outside++;
                }
            }
            say($"a ship's water on the screen: drawn without its code ({seen} points, {views} views, {whole} of them whole screens)", outside, 0, "points");
        }

        static bool HasShip(SeaParts parts, float x, float y)
        {
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts.Pieces[i];
                if (x >= p.X && y >= p.Y && x < p.X + p.Width && y < p.Y + p.Height) return (p.Parts & SeaParts.Ship) != 0;
            }
            return true;        // right on the screen's edge
        }

        /// <summary>Foam that a ship left on her way: wherever her box lay in the last 30 s and the map still has it. lays: the box at each step, dt apart, the last one now.</summary>
        public static void Trail(HullBox box, System.Collections.Generic.List<HullBox.Lay> lays, double dt, string what, Action<string, double, double, string> say)
        {
            var random = new Random(5);
            double Between(double a, double b) => a + (b - a) * random.NextDouble();
            var parts = new SeaParts();
            var screen = new Vector2(1440, 900);
            var now = lays[lays.Count - 1];
            Vector3D Middle(HullBox.Lay l) => l.Corner + l.X * (0.5 * l.Nx * l.Dx) + l.Z * (0.5 * l.Nz * l.Dx) + box.Y * l.Rest;
            int missed = 0, seen = 0, views = 300; double share = 0, map = 0; int most = 0;
            for (int n = 0; n < views; n++)
            {
                Vector3D eye = Middle(now) + (box.X * Between(-1, 1) + box.Z * Between(-1, 1)) * 100 + box.Y * Between(2, 60);
                Vector3D ahead = Vector3D.Normalize(Middle(now) - eye + (box.X * Between(-1, 1) + box.Z * Between(-1, 1)) * 60);
                Matrix m = Matrix.CreateLookAt(Vector3.Zero, (Vector3)ahead, (Vector3)box.Y) * Matrix.CreatePerspectiveFieldOfView(1.2f, 1.6f, 0.05f, 1e5f);
                box.SetView(eye);
                parts.Start(1440, 900);
                box.Mark(parts, true, true, false, eye, ref m, screen);
                parts.Cut(SeaParts.None);
                share += parts.ShipShare / views; most = Math.Max(most, parts.Count);
                Vector4 u = box.H.FoamAxisU, v = box.H.FoamAxisV;
                // All of the foam map, as it was marked before
                Vector3 mapU = new Vector3(u.X, u.Y, u.Z), mapV = new Vector3(v.X, v.Y, v.Z); mapU /= mapU.LengthSquared(); mapV /= mapV.LengthSquared();
                const float half = HullBox.FoamN / 2;
                Vector4 rect = SeaParts.None;
                SeaParts.Cover(ref rect, mapU * (half - u.W) + mapV * (half - v.W) + (Vector3)(box.Y * Vector3D.Dot(Middle(now) - eye, box.Y)), mapU * half, (Vector3)box.Y * 3, mapV * half, ref m, screen);
                parts.Start(1440, 900); parts.Mark(rect); parts.Cut(SeaParts.None); map += parts.ShipShare / views;
                parts.Start(1440, 900); box.Mark(parts, true, true, false, eye, ref m, screen); parts.Cut(SeaParts.None);
                for (int k = 0; k < 400; k++)
                {
                    var l = lays[Math.Max(lays.Count - 1 - random.Next((int)(30 / dt)), 0)];
                    var p = (Vector3)(l.Corner + l.X * Between(0, l.Nx * l.Dx) + l.Z * Between(0, l.Nz * l.Dx) + box.Y * (l.Rest + Between(-1, 1)) - eye);
                    float tu = Vector3.Dot(p, new Vector3(u.X, u.Y, u.Z)) + u.W, tv = Vector3.Dot(p, new Vector3(v.X, v.Y, v.Z)) + v.W;
                    if (tu < 0 || tv < 0 || tu > HullBox.FoamN || tv > HullBox.FoamN) continue;
                    Vector4 at = Vector4.Transform(new Vector4(p, 1), m);
                    if (at.W < 0.06f || Math.Abs(at.X) > at.W || Math.Abs(at.Y) > at.W) continue;
                    seen++;
                    if (!HasShip(parts, (at.X / at.W * 0.5f + 0.5f) * screen.X, (0.5f - at.Y / at.W * 0.5f) * screen.Y)) missed++;
                }
            }
            say($"{what}: foam drawn without a ship's code ({seen} points, {100 * share:0} % of the screen has it, the whole map {100 * map:0} %, at most {most} pieces)", missed, 0, "points");
        }
    }
}
