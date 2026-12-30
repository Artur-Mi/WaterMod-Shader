using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ClientPlugin.Bridge;
using ClientPlugin.Render;
using VRageMath;

namespace FluidBox
{
    /// <summary>M8 step 7d (D27): when a small thing splashes and how large (Splash), and what the shaders are told (SplashFrame.Lay).</summary>
    static class SplashCheck
    {
        const float Tick = 1 / 60f;

        /// <summary>way: s to the height of a thing's underside over the sea (m). Returns the splashes' speeds, as SplashWatch asks for them.</summary>
        static float[] Follow(float size, Func<double, double> way, double seconds) => Enumerable.Range(1, (int)(seconds * 60))
            .Select(i => Splash.Through((float)way((i - 1) * Tick), (float)way(i * Tick), size, (float)((way(i * Tick) - way((i - 1) * Tick)) / Tick))).Where(v => v != 0).ToArray();

        public static void Run(Action<string, double, double, string> say)
        {
            double Fall(double t) => 5 - 4.905 * t * t;
            var falls = Follow(0.5f, t => Math.Max(Fall(t), -3), 5);
            say("splash: what falls 5 m makes one", falls.Length == 1 ? Math.Abs(falls[0] - 9.9) : 99, 0.2, "m/s");
            say("splash: what bobs or sinks slowly makes none", Follow(0.5f, t => 0.3 * Math.Sin(2 * t), 20).Length + Follow(0.5f, t => 1 - 0.8 * t, 5).Length, 0, "");
            var out_ = Follow(0.5f, t => -3 + 6 * t, 2);
            say("splash: what shoots out of the water makes one", out_.Length == 1 ? Math.Abs(out_[0] + 6) : 99, 0.1, "m/s");
            say("splash: a jump in and out again is two", Math.Abs(Follow(0.35f, t => 2 - 7 * t + 3.2 * Math.Max(0, t - 0.8) * Math.Max(0, t - 0.8) * 4, 2).Length - 2), 0, "");

            // Faster and larger is more, never faster than what fell
            Splash Made(float size, float speed, float way = 0) => new Splash(1, Vector3D.Normalize(new Vector3D(0.3, 0.8, 0.5)), size, speed, Vector3.Normalize(new Vector3(0.8f, -0.3f, 0)) * way, 5, 0);
            int wrong = 0;
            foreach (float size in new[] { 0.15f, 0.35f, 0.5f, 1.2f, 2.9f })
            {
                Splash last = null;
                foreach (float speed in new[] { 1.5f, 3, 6, 12, 25, 60, 104 })
                {
                    var s = Made(size, speed, 100);
                    if (s.Throw > speed || s.Way.Length() > 1.5f * s.Throw + 0.01f || last != null && (s.Throw < last.Throw || s.Depth < last.Depth || s.Foam < last.Foam || s.Much < last.Much)) wrong++;
                    if (Made(size, -speed).Much > s.Much) wrong++;
                    // The bubble that is left behind last and lives longest (SplashBubble, HullBubblesVS.hlsl)
                    if (-Math.Log(1 - 0.94) * s.Depth / (1.4 * s.Throw + 0.5) + 1.5 + 1.1 * Math.Sqrt(s.Depth) > s.Life + 0.05) wrong++;
                    last = s;
                }
            }
            say("splash: more speed and size, more water", wrong, 0, "");

            // On the sea with its tide and swell, at most as many as fit, and none that is over
            var centre = new Vector3D(1000, -2000, 500);
            var water = new WaterSnapshot(7, centre, 60000, 3, 0.04f, 2, 4, 0, Vector3D.Up, Vector3D.Zero, true, true, null, null, null, 321, 0, 60, 1, 1);
            var up = Vector3D.Normalize(new Vector3D(0.3, 0.8, 0.5)); var camera = centre + up * 60010;
            var list = Enumerable.Range(0, 40).Select(i => new Splash(i == 3 ? 8 : 7, Vector3D.Normalize(up + new Vector3D(i * 1e-4, 0, 0)), 0.5f, 10, Vector3.Zero, i, i < 10 ? -10000 : -30)).ToArray();
            var rows = new Vector4[SplashFrame.Rows];
            int n = new SplashFrame(list, 0, 60, 0).Lay(water, camera, 0, 321, 3, rows);
            double off = 0;
            for (int i = 0; i < n; i++)
            {
                var at = camera + new Vector3D(rows[4 * i + 1].X, rows[4 * i + 1].Y, rows[4 * i + 1].Z) - centre;
                double r = at.Normalize();
                WaveNoiseMirror.Split(at, 60000, 321, 2, out var cell, out var offset);
                off = Math.Max(off, Math.Abs(r - 60000 - 4 * at.Y - 3 * WaveNoiseMirror.NoiseGrad(cell, offset).W));
                off = Math.Max(off, Math.Abs(rows[4 * i + 1].W - 0.5));
            }
            say($"splash: {n} of 40 are drawn, on the swell", n == Splash.Most && rows[0].X == n ? off : 99, 0.02, "m");

            // The shaders count the same
            var folder = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (folder != null && !File.Exists(Path.Combine(folder.FullName, "ClientPlugin", "Shaders", "Splash.hlsli"))) folder = folder.Parent;
            string text = folder == null ? "" : File.ReadAllText(Path.Combine(folder.FullName, "ClientPlugin", "Shaders", "Splash.hlsli"));
            int Defined(string name) => int.TryParse(Regex.Match(text, "#define " + name + " (\\d+)").Groups[1].Value, out int v) ? v : -1;
            say("splash: as many in the shaders", Math.Abs(Defined("SPLASH_MOST") - Splash.Most) + Math.Abs(Defined("SPLASH_DROPS") - Splash.Drops) + Math.Abs(Defined("SPLASH_BUBBLES") - Splash.Bubbles), 0, "");
        }
    }
}
