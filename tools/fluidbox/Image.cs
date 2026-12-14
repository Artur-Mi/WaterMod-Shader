using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace FluidBox
{
    /// <summary>A plain ARGB picture with text labels, saved as PNG.</summary>
    public sealed class Image
    {
        public readonly int W, H;
        public readonly uint[] Px;
        public string Label;
        public List<(int x, int y, string text)> Labels = new List<(int, int, string)>();

        public Image(int w, int h) { W = w; H = h; Px = new uint[w * h]; }

        public void Set(int x, int y, uint c) { if (x >= 0 && y >= 0 && x < W && y < H) Px[x + W * y] = c; }
        public void Fill(uint c) { for (int i = 0; i < Px.Length; i++) Px[i] = c; }
        public void Text(string s) => Label = s;

        /// <summary>Pictures one under the other, 4 px apart, keeping their labels.</summary>
        public static Image Stack(List<Image> list)
        {
            int w = 0, h = 0;
            foreach (var i in list) { w = Math.Max(w, i.W); h += i.H + 4; }
            var o = new Image(w, Math.Max(1, h));
            o.Fill(0xFF000000);
            int y0 = 0;
            foreach (var i in list)
            {
                for (int y = 0; y < i.H; y++) Array.Copy(i.Px, y * i.W, o.Px, (y0 + y) * w, i.W);
                if (i.Label != null) o.Labels.Add((0, y0, i.Label));
                foreach (var (x, y, t) in i.Labels) o.Labels.Add((x, y0 + y, t));
                y0 += i.H + 4;
            }
            return o;
        }

        public void Save(string file)
        {
            using (var bmp = new Bitmap(W, H, PixelFormat.Format32bppArgb))
            {
                var data = bmp.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                var ints = new int[Px.Length];
                Buffer.BlockCopy(Px, 0, ints, 0, Px.Length * 4);
                Marshal.Copy(ints, 0, data.Scan0, ints.Length);
                bmp.UnlockBits(data);
                using (var g = Graphics.FromImage(bmp))
                using (var font = new Font("Consolas", 9))
                using (var shadow = new SolidBrush(Color.FromArgb(160, 0, 0, 0)))
                {
                    var all = new List<(int x, int y, string text)>(Labels);
                    if (Label != null) all.Add((0, 0, Label));
                    foreach (var (x, y, t) in all)
                    {
                        if (t == null) continue;
                        var size = g.MeasureString(t, font);
                        g.FillRectangle(shadow, x + 1, y + 1, size.Width + 2, size.Height);
                        g.DrawString(t, font, Brushes.White, x + 2, y + 1);
                    }
                }
                bmp.Save(file, ImageFormat.Png);
            }
        }
    }
}
