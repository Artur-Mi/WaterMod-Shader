using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using ClientPlugin.Bridge;
using SharpDX.Direct3D;
using VRage.Render11.RenderContext;
using VRage.Render11.Resources;
using VRage.Render11.Common;
using VRage.Render11.Resources.Textures;
using VRage.Render11.LightingStage.EnvironmentProbe;
using VRageMath;
using VRageRender;

namespace ClientPlugin.Render;

/// <summary>
/// Render-thread side of the water pass (PLAN 5.5, M1). Called from the prefix on
/// MyAtmosphereRenderer.RenderGBuffer, on the context the transparent stage is recorded on.
/// Draws the handled planets' sea into LBuffer with depth test and write, before the
/// atmosphere reads depth: first where it is, then its light, once for each pixel (<see cref="DrawSea"/>).
/// Never throws: the first error switches it off for the session.
/// </summary>
public static class WaterRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Globals
    {
        public Matrix ViewProj;
        public Vector4 PlanetCenterRadius;
        public Vector4 TideDirHeight;
        public Vector4 GridParams;
        public Vector4 SunDirAmbient;
        public Vector4 SeaColor;
        public Vector4 SunColor;
        public Vector4 WaveParams;
        public Vector4 DetailParams;
        public Vector4 ShadingParams;
        public Vector4 WaterParams;
        public Vector4 Absorption;
        public Vector4 ScatterColor;
        public Vector4 QualityParams;
        public Vector4 CameraCell;
        public Vector4 CameraFrac;
        public Vector4 UnderwaterParams;
        public Vector4 UnderwaterColor;
        // followed by DetailVectors (from ChopK on in WaterCommon.hlsli)
    }

    // Visual-only detail waves (PLAN 5.4). Fixed world-axis directions spread over the sphere, so
    // every point of a planet has several waves running roughly along its surface; the shader fades
    // each one by how tangential it is. Wavelengths in metres, slope amplitudes (A*k) at sea state 1.
    private static readonly Vector3D[] ChopDirections =
    {
        Vector3D.Normalize(new Vector3D(1, 0.3, 0.2)),
        Vector3D.Normalize(new Vector3D(-0.4, 1, 0.1)),
        Vector3D.Normalize(new Vector3D(0.2, -0.3, 1)),
        Vector3D.Normalize(new Vector3D(0.8, 0.7, -0.5)),
        Vector3D.Normalize(new Vector3D(-0.6, -0.2, 0.9)),
        Vector3D.Normalize(new Vector3D(0.5, -1, -0.4)),
        Vector3D.Normalize(new Vector3D(-1, 0.5, -0.6)),
        Vector3D.Normalize(new Vector3D(0.1, 0.8, 0.8)),
    };
    private static readonly double[] ChopWavelengths = { 2.3, 3.7, 5.3, 7.9, 11.0, 16.0, 23.0, 33.0 };
    private const float ChopSlope = 0.05f;
    private const int ChopWaves = 8;

    // Ripple layers: noise units per metre, height amplitude (m), drift velocity (m/s, world axes).
    private static readonly double[] RippleFrequency = { 0.8, 0.3 };
    private static readonly float[] RippleHeight = { 0.025f, 0.06f };
    private static readonly Vector3D[] RippleVelocity = { new Vector3D(0.7, 0.25, -0.35), new Vector3D(-0.3, 0.55, 0.4) };
    private const int RippleLayers = 2;

    // Caustic layers (PLAN 5.7): the ripple layers' drift, at a finer noise scale.
    private static readonly double[] CausticScale = { 1.6, 2.3 };

    // Shore foam anchors (static, world-fixed), units per metre: 0 = bubbles, 1 = patches and warp, 2 = fine bubbles.
    private static readonly double[] ShoreAnchorScale = { 3.0, 0.3, 7.0 };
    private const int ShoreAnchors = 3;

    /// <summary>Period of the gentle shore-foam pulse in seconds; the shader clock wraps at a whole number of periods.</summary>
    private const double FoamPulsePeriod = 7.0;
    private const double ShoreClockWrap = FoamPulsePeriod * 512;

    private const int DetailVectorCount = ChopWaves + ChopWaves / 4 + RippleLayers * 4 + ShoreAnchors * 2 + SeaWaves.VectorCount + 3;
    private static readonly Vector4[] detailVectors = new Vector4[DetailVectorCount];

    // Detail-wave clock in seconds: follows the simulation speed and stops on pause.
    private static double detailTime;
    private static long detailStamp;

    private const int GlobalsSlot = 8;
    private const int InstancesSlot = 9;
    private const int InstancesPerDraw = 512; // matches MAX_INSTANCES in WaterCommon.hlsli
    internal static readonly int GlobalsSize = Marshal.SizeOf(typeof(Globals)) + DetailVectorCount * 16;
    internal static readonly int InstancesSize = InstancesPerDraw * OceanQuadtree.Stride * 16;

    private const int SceneColorSlot = 20;
    private const int SceneDepthSlot = 21;
    private const int MainDepthSlot = 22;
    private const int SeaDepthSlot = 4;         // the sea's first step, for its second: only while that draws
    private const int SeaSwellSlot = 22;
    private const int PaneSlot = 31;            // dark glass, for the sea and the water in rooms before it
    private const int SeaSideSlot = 18;         // the first of them again, for the volume pass: which side of the sea is seen
    private static IBorrowedRtvTexture sceneColorCopy;
    private static IBorrowedDepthStencilTexture sceneDepthCopy, paneDepth;
    private static IBorrowedRtvTexture seaDepth, seaSwell, seaSide;
    private static readonly SharpDX.Direct3D11.RenderTargetView[] placeTargets = new SharpDX.Direct3D11.RenderTargetView[2];
    private static IDepthStencilState shadeDepth;
    private static readonly SeaParts parts = new SeaParts();
    private static int surfaceVariant;
    private static bool shadeInWater;           // SeaShade, for the sea of this frame
    private static bool loggedCopySize;

    private static readonly OceanQuadtree quadtree = new OceanQuadtree();

    // Health, read by the game thread to decide which planets are handed over.
    private static volatile bool failed;
    private static volatile bool shadersReady;
    private static volatile string failureMessage;

    /// <summary>Planets handed over this frame (published by the game thread).</summary>
    private static volatile WaterSnapshot[] handled = new WaterSnapshot[0];

    public static bool Failed => failed;

    /// <summary>Patches drawn last frame (all planets), for the GPU timing log.</summary>
    public static volatile int LastPatchCount;

    /// <summary>
    /// M7 fix: the sea was drawn last frame, so the game must not skip shadow cascades that hold no opaque pixels
    /// (<see cref="Patches.ShadowCascadeSkipPatch"/>). Set by <see cref="Draw"/> each frame.
    /// </summary>
    public static volatile bool KeepShadowCascades;

    /// <summary>The quality settings used last frame, for the GPU timing log.</summary>
    public static volatile WaterQualitySettings LastSettings;
    private static WaterQualitySettings frameSettings;

    private static IIndexBuffer patchIndices;
    public static bool ShadersReady => shadersReady;

    /// <summary>Set once when the renderer switches off; the game thread shows it on the HUD.</summary>
    public static string TakeFailureMessage()
    {
        var m = failureMessage;
        failureMessage = null;
        return m;
    }

    public static void PublishHandled(WaterSnapshot[] planets) => handled = planets;

    /// <summary>True while the game thread has candidate planets, so the shaders get compiled.</summary>
    public static volatile bool WantShaders;

    /// <summary>A new session gets a fresh chance (shaders stay compiled in the game's registry).</summary>
    public static void ResetForSession()
    {
        failed = false;
        HullFluid.ResetForSession();
        Fleet.ResetForSession();
        SeaWaves.ResetForSession();
        SeaAir.ResetForSession();
        SeaMirrorMap.ResetForSession();
        HullSpray.ResetForSession();
        HullBubbles.ResetForSession();
        Splashes.ResetForSession();
        DryWater.ResetForSession();
        FloodSurfaces.ResetForSession();
        BurstSurface.ResetForSession();
        GlassMap.ResetForSession();
        SeaShade.ResetForSession();
        SeabedShade.ResetForSession();
        failureMessage = null;
        handled = new WaterSnapshot[0];
    }

    /// <summary>Returns false when the atmosphere pass should be skipped (camera fully under water, M6).</summary>
    public static bool Draw(MyRenderContext rc)
    {
        GlareDimming.Clear(); // set again by DrawInternal when a sea is handled this frame
        KeepShadowCascades = false; // set again by DrawInternal when patches are drawn
        DryWater.Clear();
        dryFrame = false;
        sprayWater = null;
        bubbles = false;
        if (failed)
            return true;
        try
        {
            DrawInternal(rc);
            return !(volumePending && volumeState.Side == -1 && !cameraDry); // a dry room's window may show the sky
        }
        catch (Exception e)
        {
            failed = true;
            KeepShadowCascades = false;
            handled = new WaterSnapshot[0];
            failureMessage = "Water Mod Shader: renderer error, the Water Mod's own sea is back. See the game log.";
            Log.Error(e, "Water renderer failed; switched off for this session, the mod's sea is restored");
            return true;
        }
    }

    private static void DrawInternal(MyRenderContext rc)
    {
        if (!shadersReady)
        {
            if (!WantShaders)
                return;
            if (!ShaderSet.Usable(CostSweep.Override ?? WaterQualitySettings.FromConfig(Config.Current)))
            {
                if (ShaderSet.Failed)
                {
                    failed = true;
                    failureMessage = "Water Mod Shader: shaders failed to compile, using the Water Mod's sea. See the game log.";
                }
                return; // the mod draws its sea meanwhile
            }
            shadersReady = true;
            return; // planets get handed over from the next game tick
        }

        if (volumePending || glassPending)
        {
            // Last frame's volume pass never ran (no atmosphere call), or the glass it waited for never came: give the copies back.
            volumePending = glassPending = false;
            ReleaseCopies();
        }

        var planets = handled;
        LocalLightSplit.WantedNext = false; // armed again below when a sea is drawn and the camera is near it (M7)
        SeabedShade.Disarm();               // and so is this
        if (planets.Length == 0 || !Config.Current.Enabled)
            return;
        if (MyGBuffer.Main == null || MyGBuffer.Main.SamplesCount > 1)
            return;

        Vector3D cameraPos = MyRender11.Environment.Matrices.CameraPosition;
        Matrix viewProj = MyRender11.Environment.Matrices.ViewProjectionAt0;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        AdvanceDetailTime(now, planets[0].TicksPerSecond);
        var settings = frameSettings = CostSweep.Override ?? WaterQualitySettings.FromConfig(Config.Current);
        LastSettings = settings;
        if (!ShaderSet.Usable(settings))
        {
            // Other settings whose shaders nothing can stand in for: the mod's sea until they are there.
            shadersReady = false;
            return;
        }
        OceanQuadtree.RangeFactor = MathHelper.Clamp(settings.MeshDetail, 2.5f, 6f);

        // Where the camera is against each sea (M6). Any sea the camera is in or near forces the scene copies: the
        // surface seen from below needs them, and so does the underwater volume pass.
        if (cameraStates.Length != planets.Length)
            cameraStates = new CameraState[planets.Length];
        int volumePlanet = -1;
        for (int i = 0; i < planets.Length; i++)
        {
            var water = planets[i];
            var st = new CameraState { Waves = water.HasWaveTimer && water.WaveHeight != 0 };
            st.Amplitude = st.Waves ? water.WaveHeight * water.WaveHeightMultiplier : 0.0;
            st.Timer = st.Waves ? water.WaveTimerAt(now) : 0.0;
            MeasureCamera(water, cameraPos, ref st);
            cameraStates[i] = st;
            if (st.Side != 1 && volumePlanet < 0)
                volumePlanet = i;
        }
        LogCameraSide(volumePlanet < 0 ? 1 : cameraStates[volumePlanet].Side);

        int nearest = 0;
        for (int i = 1; i < planets.Length; i++)
        {
            if (Math.Abs(cameraStates[i].Height) < Math.Abs(cameraStates[nearest].Height))
                nearest = i;
        }

        // M7 fix: the game's light glare is drawn after the volume pass; dim it by the water between the camera and
        // each light, with the extinction of the volume pass and the local-light glow (WaterExtinction in the shader).
        {
            var water = planets[nearest];
            Vector3 extinction = WaterOptics.Extinction(WaterOptics.SeaColorLinear(water, Config.Current), Config.Current);
            GlareDimming.Set(water.Center, WaterOptics.SurfaceRadius(water, cameraPos), extinction, cameraPos);
        }

        // M7: the frame's lights near the sea, against the sea the camera is closest to.
        if (settings.LocalLights != LocalLightsMode.Off)
        {
            var ns = cameraStates[nearest];
            float scatter = settings.LocalLights == LocalLightsMode.Full ? Config.Current.LightScatter : 0f;
            WaterLights.Select(planets[nearest], cameraPos, ref viewProj, (int)Math.Round(settings.LocalLightCount),
                settings.LocalLightShadows, scatter, ns.Side == 1, ns.Amplitude);
        }
        else
            WaterLights.Clear();

        // M7: arm the local-light copy for the next frame a little before the camera reaches the water, so the first
        // frame under water already has it.
        // M8 step 4: watertight rooms near the camera. Both passes need their shaders of it, or the plain ones draw both.
        int volumeSet = ShaderSet.Variant(true, settings.Preset) % ShaderSet.ShadowVariants + ShaderSet.VolumeSet * ShaderSet.ShadowVariants;
        dryFrame = settings.DryRooms && ShaderSet.RoomVertexShader != MyVertexShaders.Id.NULL && DryWater.Prepare(cameraPos, volumeSet % ShaderSet.ShadowVariants != 0);
        // From a dry room above the waterline the sea shows through windows below it, with no surface in between.
        int dryPlanet = volumePlanet < 0 && DryWater.CameraDry && cameraStates[nearest].Height < 50 ? nearest : volumePlanet;
        if (dryFrame)
        {
            // Asked for separately, so that both start to compile
            bool surfaceReady = ShaderSet.Ready(ShaderSet.Variant(settings.Refraction || dryPlanet >= 0, settings.Preset), true);
            bool volumeReady = ShaderSet.Ready(volumeSet, true), placeReady = ShaderSet.Ready(ShaderSet.Place, true);
            dryFrame = surfaceReady && volumeReady && placeReady;
            FloodSurfaces.Prepare();
            if (Config.Current.Flooding && Config.Current.SimulatesShips)
                BurstSurface.Prepare();
        }
        Splashes.Place(planets[nearest], cameraPos, cameraStates[nearest], now, ShaderSet.Variant(false, settings.Preset), dryFrame);
        volumeOver = false;
        if (dryFrame)
        {
            volumePlanet = dryPlanet;
            // Nor when the eye is over the sea and looks down through an open hold: the same pass, only where the rooms are on the screen
            if (volumePlanet < 0 && cameraStates[nearest].Height < 50)
            {
                Vector3 up = Vector3.Normalize((Vector3)(cameraPos - planets[nearest].Center));
                var size = MyGBuffer.Main.LBuffer.Size;
                Vector4 rect = DryWater.OnScreen(cameraPos, up, cameraStates[nearest].HeightAboveTide - (float)Math.Abs(cameraStates[nearest].Amplitude), ref viewProj, new Vector2(size.X, size.Y));
                volumeOver = SeaParts.OnScreen(rect, size.X, size.Y, out volumePiece);
                if (volumeOver)
                    volumePlanet = nearest;
            }
        }
        else
            DryWater.Clear();
        cameraDry = DryWater.CameraDry;

        bool nearWater = cameraDry || volumeOver && cameraStates[nearest].Height < 10;
        for (int i = 0; i < planets.Length; i++)
        {
            if (cameraStates[i].Height < Math.Max(2.0, 2 * cameraStates[i].Amplitude))
                nearWater = true;
        }
        LocalLightSplit.WantedNext = settings.LocalLights == LocalLightsMode.Full && !Config.Current.UseModUnderwaterFog && nearWater;
        bool refraction = settings.Refraction || volumePlanet >= 0 && !volumeOver;       // that pass needs no copies of the scene
        volumePending = volumePlanet >= 0 && !Config.Current.UseModUnderwaterFog;

        bool begun = false;
        int patches = 0;
        try
        {
            for (int i = 0; i < planets.Length; i++)
            {
                var water = planets[i];
                var st = cameraStates[i];
                quadtree.Select(water.Center - cameraPos, water.Radius, water.TideDirection, water.TideHeight,
                    st.Amplitude, st.Timer, water.WaveScale, ref viewProj, HullFluid.Reach,
                    Config.Current.UseModUnderwaterFog ? 1e9 : WaterOptics.Sight(WaterOptics.SeaColorLinear(water, Config.Current), Config.Current));
                // From inside a ship there may be no sea in view, but the water in one of its rooms (step 7b)
                bool rooms = i == nearest && dryFrame && DryWater.Flooding;
                if (quadtree.Count == 0 && !rooms)
                    continue;

                patches += quadtree.Count;
                if (!begun)
                {
                    GpuTimer.Begin(rc);
                    HullFluid.EyeLow = volumePending && !volumeOver && cameraStates[volumePlanet].Side < 1 || cameraStates[nearest].Height < 1;
                    Fleet.Update(rc, planets, cameraPos); // first: it goes on with the foam of a ship that is no longer the simulated one
                    HullFluid.Update(rc, planets); // M8: compute only, before the sea's own state is bound
                    SeaWaves.Update(rc, planets[nearest].Center, cameraPos, detailTime); // compute only, too
                    SeaAir.Update(rc, planets[nearest].Center, cameraPos);
                    Begin(rc, Drawable(ShaderSet.Variant(refraction, settings.Preset)), planets[nearest], cameraStates[nearest]);
                    begun = true;
                    SeaWaves.Bind(rc);
                    HullFluid.BindView(rc, cameraPos); // the water a ship pushes, or the debug view; nothing when there is none
                }

                WriteGlobals(rc, water, cameraPos, ref viewProj, st);
                DrawSea(rc, cameraPos, Vector3.Normalize((Vector3)(cameraPos - water.Center)), ref viewProj, rooms, i == nearest);
                if (volumePending && i == volumePlanet)
                {
                    seaSide = seaDepth;     // the volume pass still asks it
                    seaDepth = null;
                }
            }
            if (!begun)
            {
                HullFluid.Skip();
                Fleet.Skip();
            }
            // M8 step 7: after the atmosphere, over the finished picture. Not from under the water.
            bool spray = HullFluid.Spray(out _, out _, out long sprayPlanet);
            for (int i = 0; i < planets.Length; i++)
            {
                if (!(spray && planets[i].PlanetId == sprayPlanet || Fleet.AnyDrops(false, planets[i].PlanetId) || Splashes.On(planets[i].PlanetId) > 0) || cameraStates[i].Side < 0)
                    continue;
                sprayWater = planets[i];
                sprayState = cameraStates[i];
                sprayCamera = cameraPos;
                sprayViewProj = viewProj;
                sprayVariant = ShaderSet.Variant(false, settings.Preset);
            }
            // Deep under water looking down, no surface patch is in view, but the volume pass still needs the copies.
            if (volumePending && !begun && volumeOver)
                volumePending = false;      // no sea in view, so none behind a window either
            if (volumePending && !begun)
            {
                GpuTimer.Begin(rc);
                if (settings.Caustics)
                    SeaWaves.Update(rc, planets[nearest].Center, cameraPos, detailTime);     // for the shadows on the seabed
                SeaAir.Update(rc, planets[nearest].Center, cameraPos);
                Begin(rc, Drawable(ShaderSet.Variant(true, settings.Preset)), null, default);
                begun = true;
            }
            if (volumePending)
            {
                volumeWater = planets[volumePlanet];
                volumeState = cameraStates[volumePlanet];
                volumeCamera = cameraPos;
                volumeViewProj = viewProj;
                volumeVariant = Drawable(volumeSet);
                bubbles = !volumeOver && volumeState.Side < 1;
            }
            if (begun && refraction && settings.Caustics && volumeSet % ShaderSet.ShadowVariants != 0)
                SeabedShade.Arm(planets[nearest], cameraPos, cameraStates[nearest].Height, Config.Current.DetailWaves * (float)Math.Sqrt(SeaState(cameraStates[nearest].Amplitude)));
        }
        catch
        {
            volumePending = false;
            throw;
        }
        finally
        {
            if (begun)
            {
                HullFluid.UnbindView(rc);
                SeaWaves.Unbind(rc);
                if (dryFrame)
                    DryWater.Unbind(rc);
                End(rc);
                GpuTimer.End(rc);
                if (!volumePending)
                    GpuTimer.Finish(rc);
            }
            else
                volumePending = false;
            LastPatchCount = patches;
            KeepShadowCascades = patches > 0;
        }
    }

    /// <summary>The camera against one sea, worked out in double on the CPU once per frame (M6).</summary>
    internal struct CameraState
    {
        public bool Waves;
        public double Amplitude, Timer;
        /// <summary>Camera height above the drawn surface at its own position (m; negative = under water).</summary>
        public double Height;
        /// <summary>Height above radius + tide at the camera, for the shader's per-pixel test.</summary>
        public float HeightAboveTide;
        public Vector3I Cell;
        public Vector3 Frac;
        /// <summary>1 every pixel's near-plane point is above the water, -1 all below, 0 test per pixel.</summary>
        public int Side;
    }

    private static CameraState[] cameraStates = new CameraState[0];

    // M8 step 7: a ship's spray, recorded by the prefix, drawn by the postfix. null: none in this frame.
    private static WaterSnapshot sprayWater;
    private static CameraState sprayState;
    private static Vector3D sprayCamera;
    private static Matrix sprayViewProj;
    private static int sprayVariant;

    // M8 step 6: the bubbles in a ship's water, right after the water around the eye, with what was recorded for that.
    private static bool bubbles;

    public static void DrawBubbles(MyRenderContext rc)
    {
        if (bubbles && !failed)
            HullBubbles.Draw(rc, volumeWater, volumeCamera, ref volumeViewProj, volumeState, dryFrame);
        bubbles = false;
    }

    public static void DrawSpray(MyRenderContext rc)
    {
        var water = sprayWater;
        sprayWater = null;
        if (water != null && !failed)
            HullSpray.Draw(rc, water, sprayCamera, ref sprayViewProj, sprayState, sprayVariant);
    }

    // Underwater volume pass (M6), recorded by the prefix, drawn by the postfix after the atmosphere.
    private static volatile bool volumePending;
    private static WaterSnapshot volumeWater;
    private static CameraState volumeState;
    private static Vector3D volumeCamera;
    private static Matrix volumeViewProj;
    private static int volumeVariant;
    // M8 step 4: that pass for an eye over the sea, only for what shows through a hold's windows, and where on the screen those can be
    private static bool volumeOver;
    private static SeaParts.Piece volumePiece;

    // M8 step 4: this frame has watertight rooms, and the camera is in or beside one.
    private static bool dryFrame, cameraDry;

    /// <summary>The permutation this frame draws with: a dry one is only taken when it is there, a plain one may have a stand-in.</summary>
    private static int Drawable(int variant) => dryFrame ? variant : ShaderSet.Resolve(variant);

    private static IBlendState volumeBlend;

    /// <summary>
    /// Underwater volume pass (M6), from the postfix on MyAtmosphereRenderer.RenderGBuffer: right after the atmosphere,
    /// so the haze it added over underwater paths is attenuated with everything else, and before clouds and particles
    /// (the mod's bubbles and god rays are billboards drawn later, so the volume does not dim them twice).
    /// </summary>
    public static void DrawVolume(MyRenderContext rc)
    {
        if (!volumePending)
            return;
        volumePending = false;
        if (failed)
        {
            ReleaseCopies();
            return;
        }
        try
        {
            TimeLocalLightCopy(rc);
            GpuTimer.VolumeBegin(rc);
            DrawVolumeInternal(rc);
            GpuTimer.VolumeEnd(rc);
        }
        catch (Exception e)
        {
            failed = true;
            handled = new WaterSnapshot[0];
            failureMessage = "Water Mod Shader: renderer error, the Water Mod's own sea is back. See the game log.";
            Log.Error(e, "Underwater pass failed; renderer switched off for this session, the mod's sea is restored");
        }
        finally
        {
            GpuTimer.Finish(rc);
            glassPending = !failed && sceneDepthCopy != null && !volumeOver && !(dryFrame && DryWater.EyeDry) && Config.Current.DebugView == WaterDebugView.None && GlassMap.Any
                && ShaderSet.Ready(ShaderSet.BeforeGlass, dryFrame);
            if (!glassPending)
                ReleaseCopies();
        }
    }

    // The volume pass ran, and the game is about to draw glass
    private static bool glassPending;

    /// <summary>
    /// From the prefix on MyTransparentRendering.ResolveOIT, right after all of the game's glass (D23): that lies over the finished water, so also over
    /// the water between it and the eye, and a dark window under water was a black hole. What the game summed up for the glass gets that
    /// water put before it, before the sum goes into the picture.
    /// </summary>
    public static void DrawBeforeGlass(MyRenderContext rc)
    {
        if (!glassPending)
            return;
        glassPending = false;
        IBorrowedDepthStencilTexture glass = null;
        try
        {
            glass = GlassMap.Draw(rc, false);
            if (glass != null)
                DrawVolumeInternal(rc, glass);
        }
        catch (Exception e)
        {
            GlassMap.Fail(e);
        }
        finally
        {
            glass?.Release();
            ReleaseCopies();
        }
    }

    private static IBlendState glassBlend;

    /// <summary>
    /// M7 cost measurement (PLAN 16.6 step 6): only while a frame is timed and the local-light split ran, the same
    /// clear and LBuffer copy that <see cref="LocalLightSplit"/> does on the lighting job, into a scratch texture,
    /// timed on its own. Bindings are not touched; the extra GPU work exists only with GpuTiming on.
    /// </summary>
    private static void TimeLocalLightCopy(MyRenderContext rc)
    {
        if (!GpuTimer.Recording || !LocalLightSplit.ThisFrame || LocalLightSplit.Texture == null)
            return;
        var lbuffer = MyGBuffer.Main.LBuffer;
        var size = lbuffer.Size;
        var scratch = MyManagers.RwTexturesPool.BorrowRtv("WaterLocalLightTiming", size.X, size.Y, MyGBuffer.LBufferFormat);
        try
        {
            GpuTimer.CopyBegin(rc);
            rc.ClearRtv(scratch, default(SharpDX.Mathematics.Interop.RawColor4));
            rc.CopyResource(lbuffer, scratch);
            GpuTimer.CopyEnd(rc);
        }
        finally
        {
            scratch.Release();
        }
    }

    /// <summary>glass: null for the whole picture, else only the water before that, into the sum of all that is transparent.</summary>
    private static void DrawVolumeInternal(MyRenderContext rc, IBorrowedDepthStencilTexture glass = null)
    {
        if (!volumeOver && (sceneColorCopy == null || sceneDepthCopy == null))
            return;
        if (volumeBlend == null)
        {
            // LBuffer = LBuffer * Transmit (second output) + InScatter (first output); alpha untouched.
            var desc = default(SharpDX.Direct3D11.BlendStateDescription);
            desc.RenderTarget[0].IsBlendEnabled = true;
            desc.RenderTarget[0].RenderTargetWriteMask = SharpDX.Direct3D11.ColorWriteMaskFlags.Red | SharpDX.Direct3D11.ColorWriteMaskFlags.Green | SharpDX.Direct3D11.ColorWriteMaskFlags.Blue;
            desc.RenderTarget[0].BlendOperation = SharpDX.Direct3D11.BlendOperation.Add;
            desc.RenderTarget[0].SourceBlend = SharpDX.Direct3D11.BlendOption.One;
            desc.RenderTarget[0].DestinationBlend = SharpDX.Direct3D11.BlendOption.SecondarySourceColor;
            desc.RenderTarget[0].AlphaBlendOperation = SharpDX.Direct3D11.BlendOperation.Add;
            desc.RenderTarget[0].SourceAlphaBlend = SharpDX.Direct3D11.BlendOption.Zero;
            desc.RenderTarget[0].DestinationAlphaBlend = SharpDX.Direct3D11.BlendOption.One;
            volumeBlend = MyManagers.BlendStates.CreateResource("WaterUnderwaterVolume", ref desc);
            // The game's sum of glass holds colour times weight, and the weights in alpha: sum = sum * Transmit + InScatter * weights
            desc.RenderTarget[0].SourceBlend = SharpDX.Direct3D11.BlendOption.DestinationAlpha;
            glassBlend = MyManagers.BlendStates.CreateResource("WaterBeforeGlass", ref desc);
        }

        int variant = glass == null ? volumeVariant : ShaderSet.BeforeGlass, shadowVariant = glass == null ? volumeVariant % ShaderSet.ShadowVariants : 0;
        rc.PixelShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);
        rc.VertexShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);
        rc.SetScreenViewport();
        if (glass == null)
        {
            rc.SetRtv(MyGBuffer.Main.LBuffer);
            rc.SetDepthStencilState(MyDepthStencilStateManager.IgnoreDepthStencil);
        }
        else
        {
            rc.SetRtv(glass.DsvRoDepth, MyTransparentRendering.m_accumTarget);
            rc.SetDepthStencilState(ShadeDepth());      // the pixels without glass are left out before they start
        }
        rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
        rc.SetBlendState(glass == null ? volumeBlend : glassBlend);
        rc.SetInputLayout(null);
        rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
        rc.PixelShader.Set(ShaderSet.Pixel(variant, dryFrame));
        if (dryFrame)
        {
            DryWater.Bind(rc);
            DryWater.SetTriangle(rc);
        }
        else
            rc.VertexShader.Set(ShaderSet.VolumeVertexShader);
        HullFluid.BindView(rc, volumeCamera);
        HullFluid.BindBurst(rc);
        SeabedShade.Bind(rc, true);
        BindLighting(rc, shadowVariant);
        rc.PixelShader.SetSrv(SceneColorSlot, sceneColorCopy);
        rc.PixelShader.SetSrv(SceneDepthSlot, volumeOver ? MyGBuffer.Main.DepthStencil.SrvDepth : sceneDepthCopy.SrvDepth);     // where it draws there is no sea, so both are the same
        rc.PixelShader.SetSrv(MainDepthSlot, glass == null ? MyGBuffer.Main.DepthStencil.SrvDepth : glass.SrvDepth);
        rc.PixelShader.SetSrv(SeaSideSlot, seaSide);        // null, so 0 everywhere, when none of the sea was in view

        WriteGlobals(rc, volumeWater, volumeCamera, ref volumeViewProj, volumeState);
        // M7: map b10 again; what the surface pass put in a buffer of this size is not reliable any more (PLAN 16.2 (7)).
        // With the local-light copy (taken before the game's directional pass), the shader dims daylight and local light
        // each by its own water path and keeps emissive bright (G-buffer).
        bool split = glass == null && LocalLightSplit.ThisFrame && LocalLightSplit.Texture != null;
        WaterLights.Bind(rc, split);
        if (split)
        {
            rc.PixelShader.SetSrv(31, LocalLightSplit.Texture);
            rc.PixelShader.SetSrvs(0, MyGBuffer.Main);
        }
        if (volumeOver)
            rc.SetViewport(volumePiece.X, volumePiece.Y, volumePiece.Width, volumePiece.Height);
        rc.Draw(3, 0);
        if (volumeOver)
            rc.SetScreenViewport();
        if (split)
            rc.PixelShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);

        rc.DeviceContext.VertexShader.SetConstantBuffer(GlobalsSlot, null);
        rc.DeviceContext.PixelShader.SetConstantBuffer(GlobalsSlot, null);
        rc.PixelShader.SetSrv(MainDepthSlot, null);
        rc.PixelShader.SetSrv(SeaSideSlot, null);
        HullFluid.UnbindView(rc);
        SeabedShade.Unbind(rc, true);
        if (dryFrame)
            DryWater.Unbind(rc);
        UnbindCommon(rc);
    }

    private static void ReleaseCopies()
    {
        sceneColorCopy?.Release();
        sceneColorCopy = null;
        sceneDepthCopy?.Release();
        sceneDepthCopy = null;
        seaSide?.Release();
        seaSide = null;
    }

    /// <summary>
    /// Camera height against the drawn surface (swell + tide, same function as the vertex shader) and the lattice split
    /// at the camera for the shader's per-pixel near-plane test. Every pixel's near-plane point lies within a few near
    /// distances of the camera, so outside a small band the whole frame is on one side and the test is skipped.
    /// </summary>
    private static void MeasureCamera(WaterSnapshot water, Vector3D cameraPos, ref CameraState st)
    {
        Vector3D rel = cameraPos - water.Center;
        double r = rel.Length();
        Vector3D dir = r > 0 ? rel / r : Vector3D.Up;
        double tide = Vector3D.Dot(dir, water.TideDirection) * water.TideHeight;
        double swell = 0;
        if (st.Waves)
        {
            WaveNoiseMirror.Split(dir, water.Radius, st.Timer, water.WaveScale, out st.Cell, out st.Frac);
            swell = WaveNoiseMirror.NoiseGrad(st.Cell, st.Frac).W * st.Amplitude;
        }
        st.HeightAboveTide = (float)(r - water.Radius - tide);
        st.Height = r - (water.Radius + tide + swell);
        double margin = Math.Max(0.5, NearClip() * 8);
        st.Side = st.Height > margin ? 1 : st.Height < -margin ? -1 : 0;
        if (HullFluid.MayWash(cameraPos, st.Height))
            st.Side = 0;
    }

    private static float NearClip() => Math.Max(MyRender11.Environment.Matrices.NearClipping, 0.001f);

    private static int lastSide = 1;

    private static void LogCameraSide(int side)
    {
        if (side == lastSide)
            return;
        lastSide = side;
        Log.Info(side switch
        {
            1 => "Camera above the water",
            -1 => "Camera under the water",
            _ => "Camera at the waterline (above/below decided per pixel)",
        });
    }

    private static void AdvanceDetailTime(long now, double ticksPerSecond)
    {
        if (detailStamp != 0)
        {
            double dt = (now - detailStamp) / (double)System.Diagnostics.Stopwatch.Frequency;
            detailTime += Math.Min(Math.Max(dt, 0), 0.1) * ticksPerSecond / 60.0;
        }
        detailStamp = now;
    }

    /// <summary>sea: the one that mirrors what is on the screen, null for none; st: the camera over it.</summary>
    private static void Begin(MyRenderContext rc, int variant, WaterSnapshot sea, CameraState st)
    {
        int shadowVariant = variant % ShaderSet.ShadowVariants;
        bool refraction = variant >= ShaderSet.ShadowVariants;

        // Drop the G-buffer SRVs a previous pass may have left bound: depth is bound writable
        // below, and D3D would silently unbind it behind the stage caches otherwise.
        rc.PixelShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);
        rc.VertexShader.ResetSrvs(0, MyGBufferSrvFilter.ALL);

        if (refraction)
        {
            GlassMap.Collect();
            // Scene copies (PLAN 5.5 step 1): the lit opaque scene and its depth, before the sea is drawn
            // into them. Same recipe as MyTransparentRendering's decal depth copy. MSAA never gets here.
            var gbuffer = MyGBuffer.Main;
            var size = gbuffer.LBuffer.Size;
            if (!loggedCopySize)
            {
                loggedCopySize = true;
                Log.Info($"Scene copy size {size.X}x{size.Y}, render resolution {MyRender11.ResolutionI.X}x{MyRender11.ResolutionI.Y}");
            }
            sceneColorCopy = MyManagers.RwTexturesPool.BorrowRtv("WaterSceneColor", size.X, size.Y, MyGBuffer.LBufferFormat);
            rc.CopyResource(gbuffer.LBuffer, sceneColorCopy);
            sceneDepthCopy = MyManagers.RwTexturesPool.BorrowDepthStencil("WaterSceneDepth", size.X, size.Y, MyRender11.Settings.User.HqDepth);
            rc.CopyResource(gbuffer.DepthStencil, sceneDepthCopy);
        }
        SeaMirrorMap.Clear();
        if (refraction && frameSettings.Refraction && sea != null && st.Side >= 0)
        {
            var up = Vector3.Normalize((Vector3)(MyRender11.Environment.Matrices.CameraPosition - sea.Center));
            SeaMirrorMap.Update(rc, frameSettings.Reflections, sceneColorCopy, sceneDepthCopy, up, st.HeightAboveTide, (float)st.Amplitude, (float)sea.Radius);
        }

        // The sea hides a window under it, and the water in a room the one behind it, as the game draws glass later: they have to know of dark glass (D23)
        if (refraction && sea != null && (dryFrame && DryWater.Flooding || DryRooms.InTheSea && GlassMap.CanTint()))
            paneDepth = GlassMap.Draw(rc, true);

        surfaceVariant = variant;
        shadeInWater = shadowVariant != 0 && sea != null && SeaShade.Ready() && (refraction || SeaShade.TakeDepth(rc));
        ShaderSet.Prepare(variant, dryFrame, dryFrame && DryWater.Flooding);
        rc.SetRasterizerState(MyRasterizerStateManager.NocullRasterizerState);
        rc.SetBlendState(null);
        rc.SetInputLayout(null);
        rc.SetPrimitiveTopology(PrimitiveTopology.TriangleList);
        if (dryFrame)
            DryWater.Bind(rc);

        BindLighting(rc, shadowVariant);
        if (refraction)
        {
            rc.PixelShader.SetSrv(SceneColorSlot, sceneColorCopy);
            rc.PixelShader.SetSrv(SceneDepthSlot, sceneDepthCopy.SrvDepth);
            if (paneDepth != null)
                rc.PixelShader.SetSrv(PaneSlot, paneDepth.SrvDepth);
            SeaMirrorMap.Bind(rc);
            SeabedShade.Bind(rc, false);
        }
        WaterLights.Bind(rc, false);
    }

    /// <summary>
    /// The sea of one planet, in two steps (docs/decisions.md). First the mesh: where the sea is on the screen, into the main depth and two maps. Then a
    /// triangle over the screen lights each of those pixels once, piece by piece with the shader that has what the piece needs. After
    /// <see cref="Begin"/> and <see cref="WriteGlobals"/>.
    /// </summary>
    private static void DrawSea(MyRenderContext rc, Vector3D cameraPos, Vector3 up, ref Matrix viewProj, bool rooms, bool panes)
    {
        var gbuffer = MyGBuffer.Main;
        var size = gbuffer.LBuffer.Size;
        if (seaDepth == null)       // or the volume pass keeps the last one
            seaDepth = MyManagers.RwTexturesPool.BorrowRtv("WaterSeaDepth", size.X, size.Y, SharpDX.DXGI.Format.R32_Float);
        if (seaSwell == null)
            seaSwell = MyManagers.RwTexturesPool.BorrowRtv("WaterSeaSwell", size.X, size.Y, SharpDX.DXGI.Format.R16G16B16A16_Float);

        rc.ClearRtv(seaDepth, default(SharpDX.Mathematics.Interop.RawColor4));
        placeTargets[0] = seaDepth.Rtv;
        placeTargets[1] = seaSwell.Rtv;
        rc.SetScreenViewport();
        rc.SetRtvs(gbuffer.DepthStencil.Dsv, placeTargets);
        rc.SetDepthStencilState(MyDepthStencilStateManager.DepthTestWrite);
        rc.VertexShader.Set(ShaderSet.VertexShader);
        rc.PixelShader.Set(ShaderSet.Pixel(ShaderSet.Place, dryFrame));
        DrawInstances(rc);
        if (rooms)
        {
            FloodSurfaces.Draw(rc, cameraPos);
            BurstSurface.Draw(rc);
        }

        if (Config.Current.DebugView != WaterDebugView.None)
            parts.Whole(size.X, size.Y, SeaParts.Debug);
        else
        {
            var screen = new Vector2(size.X, size.Y);
            parts.Start(size.X, size.Y);
            HullFluid.Mark(parts, cameraPos, ref viewProj, screen);
            Splashes.Mark(parts, up, ref viewProj, screen);
            parts.Cut(WaterLights.OnScreen());
        }
        panes &= paneDepth != null && sceneColorCopy != null && Config.Current.DebugView == WaterDebugView.None;
        if (panes)
        {
            rc.PixelShader.SetSrv(SceneColorSlot, null);        // it draws into them
            rc.PixelShader.SetSrv(SceneDepthSlot, null);
            rc.SetRtv(sceneDepthCopy.Dsv, sceneColorCopy);      // off the two maps, so that it can read them
        }
        else
            rc.SetRtv(gbuffer.DepthStencil.Dsv, gbuffer.LBuffer);
        rc.PixelShader.SetSrv(SeaDepthSlot, seaDepth);
        rc.PixelShader.SetSrv(SeaSwellSlot, seaSwell);
        if (panes)
        {
            GlassMap.Tint(rc, sceneColorCopy, sceneDepthCopy);
            rc.SetRtv(gbuffer.DepthStencil.Dsv, gbuffer.LBuffer);
            rc.PixelShader.SetSrv(SceneColorSlot, sceneColorCopy);
            rc.PixelShader.SetSrv(SceneDepthSlot, sceneDepthCopy.SrvDepth);
        }
        if (shadeInWater)
        {
            SeaShade.Draw(rc);
            rc.SetRtv(gbuffer.DepthStencil.Dsv, gbuffer.LBuffer);
        }
        rc.SetDepthStencilState(ShadeDepth());
        if (dryFrame)
            DryWater.SetTriangle(rc);
        else
            rc.VertexShader.Set(ShaderSet.VolumeVertexShader);
        Splashes.Bind(rc);
        FoamPatternMap.Bind(rc);
        int falls = Splashes.Any || HullFluid.Rings ? SeaParts.Falls : 0, flood = dryFrame && DryWater.Flooding ? SeaParts.Flood : 0;
        // One shader after the other, not back and forth
        for (int kind = 0; kind < SeaParts.Kinds; kind++)
        {
            bool set = false;
            for (int i = 0; i < parts.Count; i++)
            {
                ref var piece = ref parts.Pieces[i];
                if (piece.Parts != kind)
                    continue;
                if (!set)
                    rc.PixelShader.Set(ShaderSet.Sea(surfaceVariant, dryFrame, kind == SeaParts.Debug ? kind : kind | flood | ((kind & SeaParts.Ship) != 0 ? falls : 0)));
                set = true;
                rc.SetViewport(piece.X, piece.Y, piece.Width, piece.Height);
                rc.Draw(3, 0);
            }
        }
        GpuTimer.Pieces(parts.Count, parts.ShipShare);
        Splashes.Unbind(rc);
        FoamPatternMap.Unbind(rc);
        rc.PixelShader.SetSrv(SeaDepthSlot, null);
        rc.PixelShader.SetSrv(SeaSwellSlot, null);
        SeaShade.Unbind(rc);
        rc.SetScreenViewport();
    }

    /// <summary>Passes where something was drawn: the triangle lies at depth 0, where the sky is.</summary>
    private static IDepthStencilState ShadeDepth()
    {
        if (shadeDepth == null)
        {
            var desc = default(SharpDX.Direct3D11.DepthStencilStateDescription);
            desc.IsDepthEnabled = true;
            desc.DepthWriteMask = SharpDX.Direct3D11.DepthWriteMask.Zero;
            desc.DepthComparison = MyRender11.UseComplementaryDepthBuffer ? SharpDX.Direct3D11.Comparison.Less : SharpDX.Direct3D11.Comparison.Always;
            shadeDepth = MyManagers.DepthStencilStates.CreateResource("WaterSeaShade", ref desc);
        }
        return shadeDepth;
    }

    /// <summary>The game's directional-light inputs, as MyLightsRendering.RenderDirectionalEnvironmentLight binds them.</summary>
    internal static ISrvBindable Skybox() => MyManagers.Textures.GetTempTexture(MyRender11.Environment.Data.Skybox,
        new MyTextureStreamingManager.QueryArgs { SkipQualityReduction = true, TextureType = MyFileTextureEnum.CUBEMAP }, 10000);

    internal static void BindLighting(MyRenderContext rc, int shadowVariant)
    {
        rc.PixelShader.SetConstantBuffer(0, MyCommon.FrameConstants);
        rc.PixelShader.SetSamplers(0, MySamplerStateManager.StandardSamplers);
        rc.PixelShader.SetSrv(10, Skybox());
        SeaAir.Bind(rc);
        CausticMap.Bind(rc, frameSettings.Caustics);
        rc.PixelShader.SetSrv(11, MyManagers.EnvironmentProbe.CloseCubemapFinal);
        rc.PixelShader.SetSrv(17, MyManagers.EnvironmentProbe.FarCubemapFinal);
        rc.PixelShader.SetSrv(15, MyCommon.GetAmbientBrdfLut());
        if (shadowVariant != 0)
        {
            rc.PixelShader.SetConstantBuffer(4, MyManagers.Shadows.ShadowCascades.CascadeConstantBuffer);
            rc.PixelShader.SetSampler(15, MySamplerStateManager.Shadowmap);
            rc.PixelShader.SetSrv(16, MyManagers.Shadows.ShadowCascades.CascadeShadowmapArray);
        }
    }

    private static void End(MyRenderContext rc)
    {
        // Our b8/b9 are bound past the stage caches, so clear them the same way.
        rc.DeviceContext.VertexShader.SetConstantBuffer(GlobalsSlot, null);
        rc.DeviceContext.VertexShader.SetConstantBuffer(InstancesSlot, null);
        rc.DeviceContext.PixelShader.SetConstantBuffer(GlobalsSlot, null);
        UnbindCommon(rc);
        SeabedShade.Unbind(rc, false);
        seaDepth?.Release();
        seaDepth = null;
        seaSwell?.Release();
        seaSwell = null;
        paneDepth?.Release();
        paneDepth = null;
        SeaShade.Release();
        placeTargets[0] = placeTargets[1] = null;
        // With an underwater volume pass to come, the copies stay borrowed until it ran.
        if (!volumePending)
            ReleaseCopies();
    }

    /// <summary>b8, bound past the stage caches by <see cref="WriteGlobals"/>.</summary>
    internal static void UnbindGlobals(MyRenderContext rc)
    {
        rc.DeviceContext.VertexShader.SetConstantBuffer(GlobalsSlot, null);
        rc.DeviceContext.PixelShader.SetConstantBuffer(GlobalsSlot, null);
    }

    internal static void UnbindCommon(MyRenderContext rc)
    {
        rc.SetDepthStencilState(null);
        rc.SetRasterizerState(null);
        rc.SetBlendState(null);
        rc.SetRtvNull();

        rc.PixelShader.SetSrv(10, null);
        rc.PixelShader.SetSrv(11, null);
        rc.PixelShader.SetSrv(15, null);
        rc.PixelShader.SetSrv(16, null);
        rc.PixelShader.SetSrv(17, null);
        SeaAir.Unbind(rc);
        CausticMap.Unbind(rc);
        SeaMirrorMap.Unbind(rc);
        SeaShade.Unbind(rc);
        FoamPatternMap.Unbind(rc);
        rc.PixelShader.SetSrv(SeaDepthSlot, null);      // DrawSea took them off already, unless it failed
        rc.PixelShader.SetSrv(SeaSwellSlot, null);
        rc.PixelShader.SetSrv(SceneColorSlot, null);
        rc.PixelShader.SetSrv(SceneDepthSlot, null);
        // M7: the local lights' b10 (bound past the stage caches) and t23-t31. s15 stays: the transparent stage binds it too.
        rc.DeviceContext.PixelShader.SetConstantBuffer(10, null);
        for (int slot = 23; slot <= 31; slot++)
            rc.PixelShader.SetSrv(slot, null);
        // The transparent stage expects the previous frame's cascades at b4 on every stage.
        rc.AllShaderStages.SetConstantBuffer(4, MyManagers.Shadows.ShadowCascades.CascadeConstantBufferOld);
        // b0 is the frame constants the stage already uses; s0-s5 are the standard samplers, s15 the shadow sampler it sets too.
    }

    internal static void WriteGlobals(MyRenderContext rc, WaterSnapshot water, Vector3D cameraPos, ref Matrix viewProj, CameraState st)
    {
        bool waves = st.Waves;
        double amplitude = st.Amplitude;
        double noisePerMetre = water.WaveScale * WaveNoiseMirror.Frequency;
        var light = MyRender11.Environment.Data.EnvironmentLight;
        Vector3 toSun = -light.SunLightDirection;
        Vector3 sun = light.SunColorRaw * light.SunDiffuseFactor / MathHelper.Pi;
        var config = Config.Current;
        var fog = WaterOptics.SeaColorLinear(water, config);

        var g = new Globals
        {
            ViewProj = Matrix.Transpose(viewProj),
            PlanetCenterRadius = new Vector4((Vector3)(water.Center - cameraPos), (float)water.Radius),
            TideDirHeight = new Vector4((Vector3)water.TideDirection, water.TideHeight),
            GridParams = new Vector4(OceanQuadtree.GridCells, 1f / OceanQuadtree.GridCells, (float)OceanQuadtree.RangeFactor, 0f),
            CameraCell = new Vector4(IntBits(st.Cell.X), IntBits(st.Cell.Y), IntBits(st.Cell.Z), st.HeightAboveTide),
            CameraFrac = new Vector4(st.Frac, NearClip()),
            UnderwaterParams = new Vector4(st.Side, (float)-st.Height, volumePending ? 1f : 0f, MathHelper.Clamp(Config.Current.UnderwaterFog, 0.05f, 10f)),
            SunDirAmbient = new Vector4(toSun, 0.04f),
            SeaColor = new Vector4(fog, !shadeInWater ? 0f : SeaShade.SmallDepth ? 2f : 1f),
            SunColor = new Vector4(sun, 0f),
            WaveParams = new Vector4((float)amplitude, (float)(water.Radius * noisePerMetre), (float)noisePerMetre, waves ? 1f : 0f),
        };

        float seaState = SeaState(amplitude);
        g.DetailParams = new Vector4(config.DetailWaves, config.Foam, (float)config.DebugView, seaState);
        float own = MathHelper.Lerp(1f, BodyLight, MathHelper.Clamp((float)st.Height / BodyLightFrom, 0f, 1f));
        g.ShadingParams = new Vector4(0.3f * own, 1.5e-3f, 0.75f, (float)(detailTime % ShoreClockWrap));
        // x the mirror's looks along the ray (0 = off), y how far it goes (m), z sub-surface glow strength, w ripple layers on
        var q = frameSettings;
        var mirror = SeaMirrorMap.Looks;
        g.QualityParams = new Vector4(mirror.X, mirror.Y, q.Glow, q.Ripples ? 1f : 0f);
        WriteWaterOptics(ref g, fog, config);
        WriteDetailVectors(cameraPos - water.Center, seaState);
        SeaWaves.Write(detailVectors, DetailVectorCount - SeaWaves.VectorCount - 3);
        detailVectors[DetailVectorCount - 3] = new Vector4(mirror.Z, SeabedShade.ThisFrame ? 1 : 0, own, 0);
        detailVectors[DetailVectorCount - 2] = SeaAir.Up;
        detailVectors[DetailVectorCount - 1] = SeaMirrorMap.Place;

        IConstantBuffer cb = rc.GetObjectCB(GlobalsSize);
        var mapping = MyMapping.MapDiscard(rc, cb);
        mapping.WriteAndPosition(ref g);
        mapping.WriteAndPosition(detailVectors, DetailVectorCount, 0);
        mapping.Unmap();
        rc.DeviceContext.VertexShader.SetConstantBuffer(GlobalsSlot, cb.Buffer);
        rc.DeviceContext.PixelShader.SetConstantBuffer(GlobalsSlot, cb.Buffer);
    }

    /// <summary>How rough the small waves are, by the height of the swell.</summary>
    private static float SeaState(double amplitude) => MathHelper.Clamp(0.3f + 0.7f * (float)amplitude, 0.3f, 2f);

    /// <summary>
    /// The light from the water itself, seen from above, of what <see cref="WaterOptics.ScatterColor"/> says. That alone hid the waves:
    /// a real sea shows mostly the sky.
    /// </summary>
    private const float BodyLight = 0.6f;

    /// <summary>
    /// Metres above the water from which <see cref="BodyLight"/> holds in full. With the eye at the water it is 1, as under it: there one sees
    /// both at once, and the sea above the line was a dark band over bright water (a window at the waterline, 2026-12-27).
    /// </summary>
    private const float BodyLightFrom = 3f;

    private static float IntBits(int v) => BitConverter.ToSingle(BitConverter.GetBytes(v), 0);

    /// <summary>
    /// Absorption and scattering (PLAN 5.7) derived from the planet's sea colour: channels the colour lacks are
    /// absorbed faster (red first in a blue sea), so shallow water over a bright seabed reads turquoise and
    /// deep water converges on the sea colour, which is also the in-scattered albedo.
    /// </summary>
    private static void WriteWaterOptics(ref Globals g, Vector3 sea, Config config)
    {
        g.Absorption = WaterOptics.Absorption(sea, config);
        g.ScatterColor = new Vector4(WaterOptics.ScatterColor(sea), 0f);
        Vector3 inside = WaterOptics.InsideColor(sea, config);
        // w: grey loss of the light from above per metre (particles, plankton), so that light is at 1% at DarkDepth.
        g.UnderwaterColor = new Vector4(inside, 4.6f / MathHelper.Clamp(config.DarkDepth, 10f, 5000f));
        // x refraction shift (metres of displacement per unit of surface slope), y shore soft width (m), z shore foam width (m of vertical water depth), w caustics on
        g.WaterParams = new Vector4(0.5f, 0.6f, 0.45f, CausticMap.Bound ? 1f : 0f);
    }

    /// <summary>
    /// Phases and lattice cells are computed in double at the camera, so the shader only adds
    /// small camera-relative offsets: no precision loss on large planets or after long sessions.
    /// </summary>
    private static void WriteDetailVectors(Vector3D cameraFromCenter, float seaState)
    {
        double t = detailTime;
        float slope = ChopSlope * (float)Math.Sqrt(seaState);
        for (int i = 0; i < ChopWaves; i++)
        {
            double k = 2 * Math.PI / ChopWavelengths[i];
            Vector3D kv = ChopDirections[i] * k;
            double omega = Math.Sqrt(9.81 * k);
            double phase = Vector3D.Dot(kv, cameraFromCenter) - omega * t;
            phase -= Math.Floor(phase / (2 * Math.PI)) * 2 * Math.PI;
            detailVectors[i] = new Vector4((Vector3)kv, (float)phase);
        }
        for (int i = 0; i < ChopWaves / 4; i++)
            detailVectors[ChopWaves + i] = new Vector4(slope);

        int cellBase = ChopWaves + ChopWaves / 4;
        float heightScale = (float)Math.Sqrt(seaState);
        for (int r = 0; r < RippleLayers; r++)
        {
            double f = RippleFrequency[r];
            Vector3D p = (cameraFromCenter - RippleVelocity[r] * t) * f;
            var cell = new Vector3D(Math.Floor(p.X), Math.Floor(p.Y), Math.Floor(p.Z));
            Vector3D frac = p - cell;
            detailVectors[cellBase + r] = new Vector4(
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.X), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.Y), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.Z), 0),
                (float)f);
            detailVectors[cellBase + RippleLayers + r] = new Vector4((Vector3)frac, RippleHeight[r] * heightScale);

            // Caustics get their own lattice split at their own scale, so the pattern never jumps when the
            // drifting point (or the camera) crosses a cell boundary.
            double fc = f * CausticScale[r];
            Vector3D pc = (cameraFromCenter - RippleVelocity[r] * t) * fc;
            var cc = new Vector3D(Math.Floor(pc.X), Math.Floor(pc.Y), Math.Floor(pc.Z));
            detailVectors[cellBase + 2 * RippleLayers + r] = new Vector4(
                BitConverter.ToSingle(BitConverter.GetBytes((int)cc.X), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cc.Y), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cc.Z), 0),
                (float)fc);
            detailVectors[cellBase + 3 * RippleLayers + r] = new Vector4((Vector3)(pc - cc), 0f);
        }

        int shoreBase = cellBase + 4 * RippleLayers;
        for (int a = 0; a < ShoreAnchors; a++)
        {
            double f = ShoreAnchorScale[a];
            Vector3D p = cameraFromCenter * f;
            var cell = new Vector3D(Math.Floor(p.X), Math.Floor(p.Y), Math.Floor(p.Z));
            detailVectors[shoreBase + a] = new Vector4(
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.X), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.Y), 0),
                BitConverter.ToSingle(BitConverter.GetBytes((int)cell.Z), 0),
                (float)f);
            detailVectors[shoreBase + ShoreAnchors + a] = new Vector4((Vector3)(p - cell), a == 0 ? (float)FoamPulsePeriod : 0f);
        }
    }

    private static void DrawInstances(MyRenderContext rc)
    {
        int indicesPerPatch = OceanQuadtree.GridCells * OceanQuadtree.GridCells * 6;
        EnsureIndices();
        rc.SetIndexBuffer(patchIndices);
        IConstantBuffer cb = rc.GetObjectCB(InstancesSize);
        for (int first = 0; first < quadtree.Count; first += InstancesPerDraw)
        {
            int count = Math.Min(InstancesPerDraw, quadtree.Count - first);
            var mapping = MyMapping.MapDiscard(rc, cb);
            mapping.WriteAndPosition(quadtree.Instances, count * OceanQuadtree.Stride, first * OceanQuadtree.Stride);
            mapping.Unmap();
            rc.DeviceContext.VertexShader.SetConstantBuffer(InstancesSlot, cb.Buffer);
            rc.DrawIndexedInstanced(indicesPerPatch, count, 0, 0, 0);
        }
        rc.SetIndexBuffer(null);
    }

    /// <summary>One shared patch grid: (cells + 1)^2 vertices, so each vertex runs the wave function once instead of up to six times.</summary>
    private static void EnsureIndices()
    {
        if (patchIndices != null)
            return;
        int cells = OceanQuadtree.GridCells, row = cells + 1;
        var indices = new ushort[cells * cells * 6];
        int k = 0;
        for (int y = 0; y < cells; y++)
        for (int x = 0; x < cells; x++)
        {
            ushort i00 = (ushort)(y * row + x), i10 = (ushort)(i00 + 1), i01 = (ushort)(i00 + row), i11 = (ushort)(i01 + 1);
            indices[k++] = i00; indices[k++] = i10; indices[k++] = i01;
            indices[k++] = i01; indices[k++] = i10; indices[k++] = i11;
        }
        var pin = GCHandle.Alloc(indices, GCHandleType.Pinned);
        try
        {
            patchIndices = MyManagers.Buffers.CreateIndexBuffer("WaterPatchIndices", indices.Length, pin.AddrOfPinnedObject(),
                MyIndexBufferFormat.UShort, SharpDX.Direct3D11.ResourceUsage.Immutable, isGlobal: true);
        }
        finally
        {
            pin.Free();
        }
    }
}
