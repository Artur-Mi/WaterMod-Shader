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
                Vector4 ship = Rect(), lamps = Rect();
                parts.Cut(w, h, ship, lamps);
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
                        int must = (In(ship, x, y) ? SeaParts.Ship : 0) | (In(lamps, x, y) ? SeaParts.Lamps : 0), have = painted[x + 97 * y] - 8;
                        if (have < 0 || have > 3 || (have & must) != must) wrong++;
                    }
            }
            say("screen cut: pixels missed, drawn twice or without their code", wrong, 0, "px");
            say("screen cut: pieces off the card's squares of 2 x 2", odd, 0, "");
            say("screen cut: most pieces", most, 25, "");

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
                Vector4 rect = SeaParts.None;
                box.Cover(ref rect, true, true, false, eye, ref m, screen);
                if (rect.X <= 0 && rect.Y <= 0 && rect.Z >= screen.X && rect.W >= screen.Y) whole++;
                for (int k = 0; k < 400; k++)
                {
                    // Wherever the sea's shaders would find the box or the map: metres in the box, texels in the map
                    Vector3 p;
                    if (k % 2 == 0)
                        p = (Vector3)(box.Corner + box.X * Between(0, box.Nx * box.Dx) + box.Z * Between(0, box.Nz * box.Dx) + box.Y * (box.Rest + Between(-1.5, 1.5)) - eye);
                    else
                    {
                        Vector4 u = box.H.FoamAxisU, v = box.H.FoamAxisV;
                        double tu = Between(0, HullBox.FoamN) - u.W, tv = Between(0, HullBox.FoamN) - v.W;
                        Vector3D axisU = new Vector3D(u.X, u.Y, u.Z), axisV = new Vector3D(v.X, v.Y, v.Z);
                        double level = Vector3D.Dot(middle - eye, box.Y) + Between(-1.5, 1.5);
                        p = (Vector3)(axisU * (tu / axisU.LengthSquared()) + axisV * (tv / axisV.LengthSquared()) + box.Y * level);
                    }
                    Vector4 at = Vector4.Transform(new Vector4(p, 1), m);
                    if (float.IsNaN(at.W)) outside = double.PositiveInfinity;       // a map that was never placed
                    if (at.W < 0.06f || Math.Abs(at.X) > at.W || Math.Abs(at.Y) > at.W) continue;
                    seen++;
                    float x = (at.X / at.W * 0.5f + 0.5f) * screen.X, y = (0.5f - at.Y / at.W * 0.5f) * screen.Y;
                    outside = Math.Max(outside, Math.Max(Math.Max(rect.X - x, x - rect.Z), Math.Max(rect.Y - y, y - rect.W)));
                }
            }
            say($"a ship's water on the screen: furthest out of its rectangle ({seen} points, {views} views, {whole} of them whole screens)", outside, 0, "px");
        }
    }
}
