using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using VRage.Render11.Common;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// HullDetail Light (docs/milestones/contact.md, C7): a ship's waves and foam without the simulation, for graphics cards that cannot pay for it. Its
/// kernels (Shaders/HullLightCS.hlsl) fill the height patch and the pool of drops in the simulation's place, for the same ship in the same box;
/// all that is drawn from them is the same code. There is no water in it that could burst into a room or close over a ship.
/// </summary>
public static partial class HullFluid
{
    private const int LightSlot = 13;           // b13 (compute)
    private const int LightPool = 1 << 17;      // drops; half as many ran out after 3 s and took the wake's foam with them
    private const double AnySpeed = 1000;       // its waves are exact for any step: always the shortest, whatever the ship's speed

    /// <summary>Which of the two is wanted in this frame, and which one the buffers are for.</summary>
    private static bool light, madeLight;
    private static readonly LightLay lay = new LightLay();
    private static ISrvUavBuffer draft, push, bow, lines, heights, waves, churn, churnBefore;

    /// <summary>What both need besides its own kernels.</summary>
    private static bool ForLight(Kernel kernel) => kernel >= Kernel.LightDraft || kernel is Kernel.Swell or Kernel.PatchSlope or Kernel.PatchBlend or Kernel.FoamSplat
        or Kernel.Foam or Kernel.SprayDrops or Kernel.BubbleList;
    private static bool ForSimulation(Kernel kernel) => kernel < Kernel.LightDraft;

    private static void AllocateLight()
    {
        const int n = LightLay.N * LightLay.N;
        draft = Make("LightDraft", n, 4);
        push = Make("LightPush", n, 16);
        bow = Make("LightBow", 2, 4);
        lines = Make("LightLines", n, 8);
        heights = Make("LightHeights", n, 4);
        waves = Make("LightWaves", n, 16);
        churn = Make("LightChurn", n, 4);
        churnBefore = Make("LightChurnBefore", n, 4);
    }

    /// <summary>One step's place of the grid and the ship, after <see cref="HullBox.Step"/>.</summary>
    private static void MoveLight(long now)
    {
        Afloat its = box.Float(ship, shipWater, shipWorld, shipWater.WaveTimerAt(now));
        lay.Step(box.H.BoxMove, k.Dx, its, 1, k.Dt);
    }

    private static void BeginLight(MyRenderContext rc)
    {
        BeginHalf(rc);
        IConstantBuffer cb = rc.GetObjectCB(Marshal.SizeOf(typeof(LightConstants)));
        var m = MyMapping.MapDiscard(rc, cb);
        m.WriteAndPosition(ref lay.K);
        m.Unmap();
        rc.DeviceContext.ComputeShader.SetConstantBuffer(LightSlot, cb.Buffer);
    }

    private static void RunLight(MyRenderContext rc, Kernel kernel, int x, int y, ISrvUavBuffer u0, ISrvUavBuffer u1 = null,
        ISrvUavBuffer t0 = null, ISrvUavBuffer t1 = null, ISrvUavBuffer t2 = null, ISrvUavBuffer t3 = null)
    {
        var cs = rc.ComputeShader;
        cs.SetUav(0, null); cs.SetUav(1, null); cs.SetUav(2, null);
        cs.SetSrv(0, t0); cs.SetSrv(1, t1); cs.SetSrv(2, t2); cs.SetSrv(3, t3); cs.SetSrv(4, null);
        cs.SetUav(0, u0); cs.SetUav(1, u1);
        cs.Set(shaders[(int)kernel]);
        rc.Dispatch(x, y, 1);
    }

    /// <summary>The waves: where the hull pushes, what that raises and lowers, and all of them moved on.</summary>
    private static void FirstHalfLight(MyRenderContext rc)
    {
        const int groups = LightLay.N / 8;
        k.Frame = step++;
        BeginLight(rc);
        MapSwell(rc);
        RunLight(rc, Kernel.LightDraft, groups, groups, draft);
        Clear(rc, bow);
        RunLight(rc, Kernel.LightPush, groups, groups, push, bow, draft);
        RunLight(rc, Kernel.LightSource, groups, groups, lines, null, push, heights, churn, bow);
        RunLight(rc, Kernel.LightRows, LightLay.N, 1, lines);
        RunLight(rc, Kernel.LightColumns, LightLay.N, 1, lines, waves);
        RunLight(rc, Kernel.LightBack, LightLay.N, 1, heights, null, lines);
    }

    /// <summary>The drops, and what is drawn of it all.</summary>
    private static void SecondHalfLight(MyRenderContext rc)
    {
        const int groups = LightLay.N / 8;
        box.PlaceFoam((float)foamSeconds);
        BeginLight(rc);
        (churn, churnBefore) = (churnBefore, churn);
        Clear(rc, churn);
        RunLight(rc, Kernel.LightDrops, Groups(k.NumDiffuse), 1, diffuse, churn, heights, churnBefore, bow);
        RunLight(rc, Kernel.LightThrow, groups, groups, diffuse, whiteCounter, heights, push);
        RunOver(rc, Kernel.LightPatch, 2 * k.Nx, 2 * k.Nz, patches[0], heights);
        RunOver(rc, Kernel.PatchSlope, 2 * k.Nx, 2 * k.Nz, patches[5 - patchNow], patches[0], patches[patchNow]);
        patchNow = 5 - patchNow;
        MakeFoam(rc);
        ListSpray(rc);
        ListBubbles(rc);
        foamSeconds = 0;
    }
}
