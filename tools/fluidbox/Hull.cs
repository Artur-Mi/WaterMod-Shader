using System;
using System.Collections.Generic;

namespace FluidBox
{
    /// <summary>A hull as a union of boxes and wedges in its own frame (x forward, y up, z to starboard, metres; y = 0
    /// is the rest waterline), placed in the box and moved by the caller each step. Same shape as HullSdf in
    /// HullFluidCS.hlsl: a wedge is a box with its bottom-front half cut off along the diagonal (an armour slope at the bow).
    /// </summary>
    public sealed class Hull
    {
        public struct Prim
        {
            public float Cx, Cy, Cz, Hx, Hy, Hz;
            public bool Wedge;
            public bool Prow;                // a box that runs to a point ahead, seen from above: a ship's stem
            public float Lift, LiftSpeed;   // P6: riding a swell, this slice's height over the flat sea against rest, and its speed
        }

        public const int MaxPrims = 16;
        public const int ConstantFloats = 4 * (3 + 2 * MaxPrims + 1);

        public readonly List<Prim> Prims = new List<Prim>();
        public string Name = "none";
        public float Length, Beam, Draft;

        // State, in box metres: position of the hull frame's origin, heading (yaw), velocity.
        public float X, Y, Z, Yaw, Vx, Vy, Vz, YawRate;

        // P4: how the box moved this step (K_TRANSFORM): x' = R x + t in cells, R about y by (MoveCos, MoveSin).
        public bool Moved;
        public float MoveCos = 1, MoveSin, MoveTx, MoveTz;

        /// <summary>P6: slices the hull across its length so that each can follow its own height over the swell.</summary>
        public void Slice(float length)
        {
            Riding = true;
            var old = Prims.ToArray();
            Prims.Clear();
            foreach (var p in old)
            {
                int n = p.Wedge || p.Prow ? 1 : Math.Max(1, (int)Math.Round(2 * p.Hx / length));
                float h = p.Hx / n;
                for (int i = 0; i < n; i++) { var q = p; q.Hx = h; q.Cx = p.Cx - p.Hx + h * (2 * i + 1); Prims.Add(q); }
            }
        }

        /// <summary>P6: riding a swell (its slices move on their own).</summary>
        public bool Riding;

        public void Add(float x0, float x1, float y0, float y1, float z0, float z1, bool wedge = false) =>
            Prims.Add(new Prim
            {
                Cx = (x0 + x1) / 2, Cy = (y0 + y1) / 2, Cz = (z0 + z1) / 2,
                Hx = (x1 - x0) / 2, Hy = (y1 - y0) / 2, Hz = (z1 - z0) / 2, Wedge = wedge,
            });

        /// <summary>A blocky large-grid hull of 2.5 m blocks: length x beam, 5 m tall, draft below the waterline.
        /// bow: the lowest block row at the bow is an armour slope (the bottom rises over the last 2.5 m).</summary>
        public static Hull Blocky(string name, float length, float beam, float draft, bool bow, float slope = 2.5f, float height = 5)
        {
            var h = new Hull { Name = name, Length = length, Beam = beam, Draft = draft };
            float x0 = -length / 2, x1 = length / 2, y0 = -draft, y1 = height - draft, z0 = -beam / 2, z1 = beam / 2;
            if (!bow)
            {
                h.Add(x0, x1, y0, y1, z0, z1);
                return h;
            }
            float b = slope;
            h.Add(x0, x1 - b, y0, y1, z0, z1);                 // all but the bow row
            h.Add(x1 - b, x1, y0 + b, y1, z0, z1);             // bow row, upper block
            h.Add(x1 - b, x1, y0, y0 + b, z0, z1, true);       // bow row, lower block: the slope
            return h;
        }

        /// <summary>The same size with a pointed bow, `point` metres long.</summary>
        public static Hull Pointed(string name, float length, float beam, float draft, float point, float height = 5)
        {
            var h = new Hull { Name = name, Length = length, Beam = beam, Draft = draft };
            float x0 = -length / 2, x1 = length / 2;
            h.Add(x0, x1 - point, -draft, height - draft, -beam / 2, beam / 2);
            h.Add(x1 - point, x1, -draft, height - draft, -beam / 2, beam / 2);
            var p = h.Prims[1]; p.Prow = true; h.Prims[1] = p;
            return h;
        }

        /// <summary>A big ship's hull, hollow and open above, 46 x 16 m: a hold 4.5 m under the waterline with a bulkhead, a doorway in that and
        /// crates. In its starboard side a plate of 5 x 2.5 m, which <see cref="Breach"/> takes out.</summary>
        public static Hull Hollow()
        {
            var h = new Hull { Name = "hold", Length = 46, Beam = 16, Draft = 5.5f, Holed = true };
            h.Add(-23, 15, -5.5f, -4.5f, -8, 8);
            h.Add(-23, 15, -4.5f, 3, -8, -7);
            h.Add(-23, -22, -4.5f, 3, -7, 7);
            h.Add(15, 23, -5.5f, 3, -8, 8);
            var bow = h.Prims[3]; bow.Prow = true; h.Prims[3] = bow;
            h.Add(-23, 4, -4.5f, 3, 7, 8);
            h.Add(9, 15, -4.5f, 3, 7, 8);
            h.Add(4, 9, -4.5f, -3.5f, 7, 8);
            h.Add(4, 9, -1, 3, 7, 8);
            h.Add(-5, -4, -4.5f, 0.5f, -7, -1.5f);
            h.Add(-5, -4, -4.5f, 0.5f, 1.5f, 7);
            h.Add(8.5f, 11, -4.5f, -2, -5, -2.5f);
            h.Add(0, 2.5f, -4.5f, -2, -4.5f, -2);
            h.Add(-12, -9.5f, -4.5f, -2, 1, 3.5f);
            h.Add(-17, -14.5f, -4.5f, -2, -5, -2.5f);
            h.Add(4, 9, -3.5f, -1, 7, 8);
            return h;
        }
        /// <summary>It has a hold that is dry at first, and the plate is the last of its boxes until the breach.</summary>
        public bool Holed;
        public void Breach() => Prims.RemoveAt(Prims.Count - 1);
        /// <summary>In the hold (box metres); the hull lies straight in the box.</summary>
        public bool InHold(float px, float py, float pz) => Holed && px - X > -22.5f && px - X < 15.5f && Math.Abs(pz - Z) < 7.5f && py - Y > -5;

        public float Sdf(float px, float py, float pz)
        {
            if (Prims.Count == 0) return 1e9f;
            float dx = px - X, dy = py - Y, dz = pz - Z;
            float cs = (float)Math.Cos(Yaw), sn = (float)Math.Sin(Yaw);
            float lx = cs * dx + sn * dz, ly = dy, lz = -sn * dx + cs * dz;
            float s = 1e9f;
            foreach (var p in Prims)
            {
                float qx = lx - p.Cx, qy = ly - p.Cy - p.Lift, qz = lz - p.Cz;
                float ax = Math.Abs(qx) - p.Hx, ay = Math.Abs(qy) - p.Hy, az = Math.Abs(qz) - p.Hz;
                float ox = Math.Max(ax, 0), oy = Math.Max(ay, 0), oz = Math.Max(az, 0);
                float sd = (float)Math.Sqrt(ox * ox + oy * oy + oz * oz) + Math.Min(Math.Max(ax, Math.Max(ay, az)), 0);
                if (p.Wedge)
                {
                    float nl = (float)Math.Sqrt(p.Hy * p.Hy + p.Hx * p.Hx);
                    sd = Math.Max(sd, (qx * p.Hy - qy * p.Hx) / nl);
                }
                if (p.Prow) sd = Math.Max(sd, (float)((qx * p.Hz + Math.Abs(qz) * 2 * p.Hx - p.Hz * p.Hx) / Math.Sqrt(p.Hz * p.Hz + 4 * p.Hx * p.Hx)));
                s = Math.Min(s, sd);
            }
            return s;
        }

        /// <summary>The hull as the game gives it: a volume of distances (the plain test boat only).</summary>
        public ClientPlugin.Bridge.HullField Field;
        ClientPlugin.Render.HullBox fieldBox;

        public void AsField(ClientPlugin.Render.HullBox box, FluidSettings s, int sub, bool pointed = false)
        {
            Field = ClientPlugin.Render.HullBox.TestBoat(sub, pointed);
            fieldBox = box;
            box.H.BoxSize = new VRageMath.Vector4(s.Nx, s.Dx, s.Nz, s.RestLevel);
            box.PlaceField(Field, VRageMath.Vector3.Right, VRageMath.Vector3.Up, VRageMath.Vector3.Backward,
                new VRageMath.Vector3(8.75f, 0.25f, 2.5f) - new VRageMath.Vector3(X, Y, Z));
        }

        /// <summary>A volume that lies where the box has put it.</summary>
        public void Use(ClientPlugin.Render.HullBox box, ClientPlugin.Bridge.HullField field)
        {
            fieldBox = box;
            Field = field;
        }

        /// <summary>The box's constants already say how the hull moves (HullBox.Step).</summary>
        public bool Placed;

        float[] FieldConstants()
        {
            if (Placed)
            {
                Moved = true;
                MoveCos = fieldBox.H.BoxMove.X; MoveSin = fieldBox.H.BoxMove.Y; MoveTx = fieldBox.H.BoxMove.Z; MoveTz = fieldBox.H.BoxMove.W;
                return Raw(fieldBox.H);
            }
            // At the box's corner: the velocity of the middle, and the turning's part
            fieldBox.SetMotion(new VRageMath.Vector3(Vx, Vy, Vz) + VRageMath.Vector3.Cross(new VRageMath.Vector3(0, -YawRate, 0), new VRageMath.Vector3(-X, -Y, -Z)),
                new VRageMath.Vector3(0, -YawRate, 0));
            fieldBox.H.BoxMove = new VRageMath.Vector4(MoveCos, MoveSin, MoveTx, MoveTz);
            return Raw(fieldBox.H);
        }
        static float[] Raw(ClientPlugin.Render.HullConstants all)
        {
            var bytes = new byte[System.Runtime.InteropServices.Marshal.SizeOf(all)];
            var h = System.Runtime.InteropServices.GCHandle.Alloc(bytes, System.Runtime.InteropServices.GCHandleType.Pinned);
            System.Runtime.InteropServices.Marshal.StructureToPtr(all, h.AddrOfPinnedObject(), false);
            h.Free();
            var c = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, c, 0, bytes.Length);
            return c;
        }

        /// <summary>The Hull constant buffer (b1) of HullFluidCS.hlsl.</summary>
        /// <param name="rigid">as the hull looks (in one piece), not as the box's flat sea sees it</param>
        public float[] Constants(bool rigid = false)
        {
            if (Field != null) return FieldConstants();
            if (Prims.Count > MaxPrims) throw new Exception("too many hull primitives");
            var c = new float[ConstantFloats];
            c[0] = X; c[1] = Y; c[2] = Z; c[3] = Yaw;
            c[4] = Vx; c[5] = Vy; c[6] = Vz; c[7] = YawRate;
            c[8] = BitConverter.ToSingle(BitConverter.GetBytes(Prims.Count), 0);
            c[9] = BitConverter.ToSingle(BitConverter.GetBytes(Riding ? 1 : 0), 0);
            for (int i = 0; i < Prims.Count; i++)
            {
                var p = Prims[i];
                int a = 12 + 4 * i, b = 12 + 4 * MaxPrims + 4 * i;
                c[a] = p.Cx; c[a + 1] = p.Cy + (rigid ? 0 : p.Lift); c[a + 2] = p.Cz; c[a + 3] = p.Prow ? 2 : p.Wedge ? 1 : 0;
                c[b] = p.Hx; c[b + 1] = p.Hy; c[b + 2] = p.Hz; c[b + 3] = p.LiftSpeed;
            }
            int m = 12 + 8 * MaxPrims;
            c[m] = MoveCos; c[m + 1] = MoveSin; c[m + 2] = MoveTx; c[m + 3] = MoveTz;
            return c;
        }

        /// <summary>The hull's corners for drawing: 8 per box; a wedge's two cut corners moved onto the slope.</summary>
        public IEnumerable<(Prim prim, Vec3[] corners)> WorldBoxes()
        {
            float cs = (float)Math.Cos(Yaw), sn = (float)Math.Sin(Yaw);
            foreach (var p in Prims)
            {
                var v = new Vec3[8];
                for (int i = 0; i < 8; i++)
                {
                    float sx = (i & 1) != 0 ? 1 : -1, sy = (i & 2) != 0 ? 1 : -1, sz = (i & 4) != 0 ? 1 : -1;
                    // A wedge's slope runs from the bottom-back edge to the top-front edge: its bottom-front corners
                    // move up onto the top-front edge.
                    if (p.Wedge && sx > 0 && sy < 0) sy = 1;
                    float lx = p.Cx + sx * p.Hx, ly = p.Cy + sy * p.Hy, lz = p.Cz + sz * p.Hz;
                    v[i] = new Vec3(X + cs * lx - sn * lz, Y + ly, Z + sn * lx + cs * lz);
                }
                yield return (p, v);
            }
        }
    }

    public struct Vec3
    {
        public float X, Y, Z;
        public Vec3(float x, float y, float z) { X = x; Y = y; Z = z; }
        public static Vec3 operator +(Vec3 a, Vec3 b) => new Vec3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec3 operator -(Vec3 a, Vec3 b) => new Vec3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec3 operator *(Vec3 a, float s) => new Vec3(a.X * s, a.Y * s, a.Z * s);
        public static float Dot(Vec3 a, Vec3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public static Vec3 Cross(Vec3 a, Vec3 b) => new Vec3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
        public float Length => (float)Math.Sqrt(X * X + Y * Y + Z * Z);
        public Vec3 Normalized => this * (1 / Math.Max(Length, 1e-9f));
    }
}
