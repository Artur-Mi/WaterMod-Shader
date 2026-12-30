using System;
using System.Collections.Generic;
using System.Threading;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using VRage.Game;
using VRageMath;

namespace ClientPlugin.Bridge;

/// <summary>
/// One ship that <see cref="HullShape"/> follows, game thread: how it moves, which way it points, and its blocks as a <see cref="HullField"/> (D9). Only
/// the list of blocks is taken on the game thread; the volume is worked out on another one.
/// </summary>
internal sealed class FollowedShip
{
    private const int LookEvery = 30, RebuildEvery = 60;       // ticks

    public readonly MyCubeGrid Grid;
    /// <summary>Unit axes of the grid's frame: the hull's upper side and its bow.</summary>
    public Vector3I Up, Ahead;
    /// <summary>The renderer's root object of the grid.</summary>
    public uint RenderId = uint.MaxValue;
    /// <summary>null until its shape was read.</summary>
    public HullField Field => built?.Field;
    /// <summary>Its shape is being worked out.</summary>
    public bool Reading => building != null;

    private MatrixD lastWorld;
    private bool haveLast;
    private int builtAt;

    // The volume being built, with everything the build needs
    private sealed class Build
    {
        public int Blocks, UpAxis;
        public HullField Field;
        public Exception Error;
        public volatile bool Done;
    }
    private Build building, built;

    public FollowedShip(MyCubeGrid grid) => Grid = grid;

    /// <summary>Every tick, after <see cref="Motion"/>. mayRead: false when another ship's shape goes first.</summary>
    public void Update(MatrixD world, Vector3D seaUp, Vector3 velocity, int tick, bool mayRead)
    {
        TurnAxes(world, seaUp, velocity);
        UpdateField(tick, mayRead);
        if (RenderId == uint.MaxValue || tick % LookEvery == 0)
            RenderId = HullShape.RenderRoot(Grid);
    }

    public void Motion(MatrixD world, out Vector3 velocity, out Vector3 spin)
    {
        MatrixD last = lastWorld;
        bool had = haveLast;
        lastWorld = world;
        haveLast = true;
        if (Grid.Physics != null && !Grid.IsStatic)
        {
            velocity = Grid.Physics.GetVelocityAtPoint(world.Translation);
            spin = Grid.Physics.AngularVelocity;
            return;
        }
        // Moved by something else than the physics: what it did in this tick
        velocity = spin = Vector3.Zero;
        if (!had)
            return;
        double rate = MyEngineConstants.UPDATE_STEPS_PER_SECOND;
        velocity = (Vector3)((world.Translation - last.Translation) * rate);
        spin = (Vector3)((Vector3D.Cross(last.Right, world.Right) + Vector3D.Cross(last.Up, world.Up) +
                          Vector3D.Cross(last.Backward, world.Backward)) * (0.5 * rate));
        if (velocity.LengthSquared() > 300 * 300)
            velocity = spin = Vector3.Zero;         // put somewhere else
    }

    /// <summary>The upper side, and the bow: along the way it moves, else the long way. Kept until clearly wrong.</summary>
    private void TurnAxes(MatrixD world, Vector3D seaUp, Vector3 velocity)
    {
        Vector3 localUp = (Vector3)Vector3D.TransformNormal(seaUp, MatrixD.Transpose(world));
        if (Up == Vector3I.Zero || Vector3.Dot(localUp, new Vector3(Up)) < 0.6f)
        {
            Up = Vector3I.Round(Vector3.DominantAxisProjection(localUp) / localUp.AbsMax());
            Ahead = Vector3I.Zero;
        }
        Vector3 v = (Vector3)Vector3D.TransformNormal(velocity, MatrixD.Transpose(world));
        v -= new Vector3(Up) * Vector3.Dot(v, new Vector3(Up));
        float speed = v.Length();
        if (Ahead != Vector3I.Zero && (speed < 3 || Vector3.Dot(v, new Vector3(Ahead)) > 0.5f * speed))
            return;
        if (speed > 2)
            Ahead = Vector3I.Round(Vector3.DominantAxisProjection(v) / v.AbsMax());
        else if (Ahead == Vector3I.Zero)
        {
            Vector3 size = Grid.PositionComp.LocalAABB.Size * (Vector3.One - Vector3.Abs(new Vector3(Up)));
            Ahead = size.X >= size.Y && size.X >= size.Z ? new Vector3I(1, 0, 0) : size.Y >= size.Z ? new Vector3I(0, 1, 0) : new Vector3I(0, 0, -1);
        }
    }

    private void UpdateField(int tick, bool mayRead)
    {
        int upAxis = Up.X != 0 ? 0 : Up.Y != 0 ? 1 : 2;
        if (building != null && building.Done)
        {
            var b = building;
            building = null;
            if (b.Error != null)
                throw new InvalidOperationException("the hull's volume could not be built", b.Error);
            built = b;
            Log.Info($"Hull water: volume {b.Field.Size.X} x {b.Field.Size.Y} x {b.Field.Size.Z} cells of {b.Field.Cell} m from {b.Blocks} blocks");
        }
        if (building != null || !mayRead || built != null && (built.Blocks == Grid.BlocksCount && built.UpAxis == upAxis || tick - builtAt < RebuildEvery))
            return;
        builtAt = tick;
        float size = Grid.GridSize;
        int sub = Grid.GridSizeEnum == MyCubeSize.Large ? 4 : 1;    // large blocks in quarters, small ones whole
        var blocks = Blocks(sub);
        if (blocks.Count == 0)
            return;
        var job = building = new Build { Blocks = Grid.BlocksCount, UpAxis = upAxis };
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { job.Field = new HullField(blocks, size, sub, upAxis); }
            catch (Exception e) { job.Error = e; }
            job.Done = true;
        });
    }

    private List<HullField.Block> Blocks(int sub)
    {
        var list = new List<HullField.Block>(Grid.BlocksCount);
        foreach (MySlimBlock block in Grid.CubeBlocks)
        {
            if (!block.BlockDefinition.HasPhysics)
                continue;
            var b = new HullField.Block { Min = block.Min, Max = block.Max };
            var topology = block.BlockDefinition.CubeDefinition?.CubeTopology;
            if (topology != null && block.Min == block.Max)
                b.Coverage = HullShape.Coverage(topology.Value, block.Orientation, sub);
            else
            {
                // Anything else as the box around its model, inside its own cells: a lamp is a small box
                float cell = Grid.GridSize;
                Vector3 lo = new Vector3(block.Min) * cell - cell / 2, hi = new Vector3(block.Max) * cell + cell / 2;
                var model = block.FatBlock?.Model;
                if (model != null)
                {
                    var box = model.BoundingBox.Transform(block.FatBlock.PositionComp.LocalMatrixRef);
                    lo = Vector3.Max(lo, box.Min);
                    hi = Vector3.Min(hi, box.Max);
                }
                b.Lo = lo;
                b.Hi = Vector3.Max(lo, hi);
            }
            list.Add(b);
        }
        return list;
    }
}
