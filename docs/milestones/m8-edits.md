# M8 edits: the exact changes, step by step

Companion to [m8-water-interaction.md](m8-water-interaction.md). Every edit below is a literal find-and-replace: find
the first block in the named file (it occurs exactly once) and replace it with the second. Do them in the order given,
only for the step you are on. They were applied to a copy of the repository during planning (2026-12-08): every
anchor matched exactly once, the plugin built with 0 errors and 0 warnings after step 1, 2, 3 and 4, and
`tools/compile_shaders.py` compiled all 14 surface permutations and the 3 compute modes.

The new files of M8 are already in the repository and are not edited here: `ClientPlugin/Shaders/DynWavesCS.hlsl`,
`ClientPlugin/Shaders/DynamicWaves.hlsli`, `ClientPlugin/Render/DynamicWaves.cs`, `ClientPlugin/Bridge/WaterContacts.cs`
and `ClientPlugin/Bridge/ModWakeHiding.cs`.

Line endings: in the working tree some files have CRLF line endings (git `core.autocrlf`) and others LF, and most C#
files start with a UTF-8 byte order mark. The blocks below are written with LF; match the text, not the line
endings, and keep each file's line endings and byte order mark as they are.


## Step 1: Rich foam and the M8 shader constants

**`ClientPlugin/Shaders/WaterCommon.hlsli`**

1.1. Replace

```hlsl
    float4 ShoreFrac[3];               // offsets of the camera from those cells; [0].w foam pulse period (s)
};
```

with

```hlsl
    float4 ShoreFrac[3];               // offsets of the camera from those cells; [0].w foam pulse period (s)
    // M8 (dynamic waves, rich foam): written by WaterRenderer.WriteGlobals after the detail vectors
    float4 DynParams;                  // x 1 = dynamic waves on, y foam display strength, z 1 = FoamStyle Rich, w unused
    float4 DynAxisX;                   // xyz map-x metres per metre of camera-relative offset (tangent at the camera), w unused
    float4 DynAxisY;                   // xyz map-y metres per metre, w unused
    float4 DynCascadeA[3];             // xy storage texel coordinate of the camera's foot point, z texels per metre, w texture size
    float4 DynCascadeB[3];             // xy the foot point's offset from the window centre (texels), z fade end (texels), w 1 / fade width
    float4 FoamPast;                   // xyz swell noise offset to the time of the lingering whitecaps, w that time back (s; 0 = off)
};
```

1.2. Replace

```hlsl
cbuffer WaterInstances : register(b9)
{
    float4 Instances[MAX_INSTANCES * INSTANCE_STRIDE];
};

```

with

```hlsl
cbuffer WaterInstances : register(b9)
{
    float4 Instances[MAX_INSTANCES * INSTANCE_STRIDE];
};

#include "DynamicWaves.hlsli"

```

1.3. Replace

```hlsl
    float swell = SwellNoise(asint(CameraCell.xyz), CameraFrac.xyz + tangent * WaveParams.z).w * WaveParams.x;
    return swell - height;
```

with

```hlsl
    float swell = SwellNoise(asint(CameraCell.xyz), CameraFrac.xyz + tangent * WaveParams.z).w * WaveParams.x;
    // M8: a wake or splash ring passing the camera lifts the waterline with it.
    return swell + DynamicHeightAt(d, float3(1, 1, 1)) - height;
```


**`ClientPlugin/Shaders/WaterVS.hlsl`**

1.4. Replace

```hlsl
#include "WaterCommon.hlsli"

```

with

```hlsl
// M8: the game's wrap sampler at s3, for the dynamic-wave cascades (WaterRenderer.Begin binds it on the vertex stage).
SamplerState DynWaveSamplerVS : register(s3);
#define DYN_SAMPLER DynWaveSamplerVS
#include "WaterCommon.hlsli"

```

1.5. Replace

```hlsl
    float3 pos = originRel + (dir - anchorDir) * radius + dir * height;

```

with

```hlsl
    float3 pos = originRel + (dir - anchorDir) * radius + dir * height;

    // M8: dynamic waves (wakes, splash rings) where the mesh is fine enough for them: a cascade moves the vertex fully up
    // to a vertex spacing of 2 of its texels and not at all from 4. Finer detail stays in the pixel shader's normals.
    float spacing = edge / cells;
    float3 texel = 1 / float3(DynCascadeA[0].z, DynCascadeA[1].z, DynCascadeA[2].z);
    pos += dir * DynamicHeightAt(pos, saturate(2 - spacing / (2 * texel)));

```


**`ClientPlugin/Shaders/WaterPS.hlsl`**

1.6. Replace

```hlsl
#define DEBUG_LOCAL_LIGHTS 11

```

with

```hlsl
#define DEBUG_LOCAL_LIGHTS 11
#define DEBUG_DYNAMIC_WAVES 12

```

1.7. Replace

```hlsl
    return sqrt(float2(d1, d2));
}

```

with

```hlsl
    return sqrt(float2(d1, d2));
}

// M8: bubbly foam for a foam density (about 0..1): the M4 shore-foam sheet, cellular holes that close as the foam
// thickens, with its own warp. Returns the coverage, 0..1. Far away it fades to the average coverage.
float FoamBubbles(float3 P, float density, float footprint)
{
    float d = saturate(density);
    float average = saturate(d * 1.4) * 0.75;
    float detail = saturate(1.5 - footprint * ShoreCell[2].w * 2);
    [branch] if (detail <= 0)
        return average;
    float3 warp = WaveNoiseGrad(asint(ShoreCell[1].xyz), ShoreFrac[1].xyz + P * ShoreCell[1].w).xyz * 0.6;
    float f1 = Worley(asint(ShoreCell[0].xyz), ShoreFrac[0].xyz + P * ShoreCell[0].w + warp).x;
    float f2 = Worley(asint(ShoreCell[2].xyz), ShoreFrac[2].xyz + P * ShoreCell[2].w + warp * 2.3).x;
    float hole = lerp(0.7, 0.05, saturate(d * 1.6));
    float sheet = smoothstep(hole - 0.12, hole + 0.08, f1);
    float fine = smoothstep(hole * 0.9 - 0.1, hole * 0.9 + 0.1, f2);
    float bubbles = sheet * lerp(1, fine, 0.6) * saturate(d * 3);
    return lerp(average, bubbles, detail);
}

```

1.8. Replace

```hlsl
    float3 up = normalize(input.Normal);

    uint debugView
```

with

```hlsl
    float3 up = normalize(input.Normal);
    float3 upWorld = up; // M8: up stays up here; 'up' itself is flipped below the surface

    uint debugView
```

1.9. Replace

```hlsl
    grad *= calm;
    float3 tangentGrad = grad - dot(grad, up) * up;
```

with

```hlsl
    // M8: dynamic waves (wakes, bow waves, splash rings): their slope joins the normal (not the refraction shift); their
    // foam is drawn with the crest foam below.
    float dynFoam;
    float4 dyn = DynamicWavesAt(P, footprint, float3(1, 1, 1), dynFoam);
    grad += dyn.yzw;

    grad *= calm;
    float3 tangentGrad = grad - dot(grad, up) * up;
```

1.10. Replace

```hlsl
    float steep = length(tangentGrad);
    float foam = smoothstep(0.35, 0.8, crestNorm) * saturate(0.4 + steep * 4);
    foam *= saturate(0.45 + 0.9 * rippleBreakup);
    foam *= DetailParams.y * saturate(seaState - 0.3) * calm * (above ? 1 : 0);
    foam = saturate(foam);

```

with

```hlsl
    float steep = length(tangentGrad);
    float foam;
    [branch] if (DynParams.z > 0.5)
    {
        // M8 Rich foam: whitecaps from lower crests than Classic, plus foam that lingers where a crest passed
        // FoamPast.w seconds ago (the swell and chop then), textured with bubbles, and seen from below too.
        float density = smoothstep(0.25, 0.7, crestNorm) * saturate(0.3 + steep * 4) * saturate(0.45 + 0.9 * rippleBreakup);
        [branch] if (FoamPast.w > 0 && dist < 500)
        {
            float past = SwellNoise(input.NoiseCell, input.NoiseOffset + FoamPast.xyz).w * WaveParams.x;
            [unroll]
            for (uint p = 0; p < CHOP_WAVES; p++)
            {
                float3 k = ChopK[p].xyz;
                float kl = length(k);
                float3 kh = k / kl;
                float tangential = 1 - dot(kh, upWorld) * dot(kh, upWorld);
                float s = ChopSlopeAmp(p) * strength * tangential;
                float kf = kl * footprint;
                // The chop's phase FoamPast.w seconds ago: deep-water frequency sqrt(g k).
                float ph = dot(k, P) + ChopK[p].w + sqrt(9.81 * kl) * FoamPast.w;
                past += (s / kl) * exp(-kf * kf * 0.5) * sin(ph);
            }
            float pastNorm = past / max(WaveParams.x + chopAmp, 0.05);
            density = max(density, smoothstep(0.3, 0.75, pastNorm) * 0.55);
        }
        density *= DetailParams.y * saturate((seaState - 0.2) * 1.25) * calm;
        foam = density > 0.005 ? FoamBubbles(P, density * 1.4, footprint) : 0;
    }
    else
    {
        foam = smoothstep(0.35, 0.8, crestNorm) * saturate(0.4 + steep * 4);
        foam *= saturate(0.45 + 0.9 * rippleBreakup);
        foam *= DetailParams.y * saturate(seaState - 0.3) * calm * (above ? 1 : 0);
        foam = saturate(foam);
    }
    // M8: the foam of the dynamic waves (wakes, splashes, breaking bow waves), above and below the surface.
    [branch] if (dynFoam * DynParams.y > 0.005)
        foam = max(foam, FoamBubbles(P, dynFoam * DynParams.y, footprint));

```

1.11. Replace

```hlsl
    if (foam > 0)
    {
        float3 foamAlbedo = ShadingParams.z;
        float ln = saturate(dot(-frame_.Light.directionalLightVec, up));
        float3 foamLit = foamAlbedo / M_PI * ln * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow
            + AmbientDiffuse(foamAlbedo, up, ambientFarFactor) * frame_.Light.ambientDiffuseFactor
            + foamAlbedo * localFoam;
        shaded = lerp(shaded, foamLit, foam);
    }

```

with

```hlsl
    if (foam > 0)
    {
        float3 foamAlbedo = ShadingParams.z;
        float3 foamLit;
        if (above)
        {
            float ln = saturate(dot(-frame_.Light.directionalLightVec, up));
            foamLit = foamAlbedo / M_PI * ln * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow
                + AmbientDiffuse(foamAlbedo, up, ambientFarFactor) * frame_.Light.ambientDiffuseFactor
                + foamAlbedo * localFoam;
        }
        else
        {
            // M8: foam seen from below: a rough layer lit through itself by the sun and the sky above it (about half
            // gets through), so it hides the window and shows as pale patches.
            float lnB = saturate(dot(-frame_.Light.directionalLightVec, upWorld));
            foamLit = 0.5 * (foamAlbedo / M_PI * lnB * frame_.Light.directionalLightColor * frame_.Light.directionalLightDiffuseFactor * shadow
                + AmbientDiffuse(foamAlbedo, upWorld, ambientFarFactor) * frame_.Light.ambientDiffuseFactor);
        }
        shaded = lerp(shaded, foamLit, foam);
    }

```

1.12. Replace

```hlsl
    if (debugView == DEBUG_LOCAL_LIGHTS)
        return float4(localDebug, 1);
```

with

```hlsl
    if (debugView == DEBUG_LOCAL_LIGHTS)
        return float4(localDebug, 1);
    if (debugView == DEBUG_DYNAMIC_WAVES) // M8: red crests, blue troughs (0.5 m = full), green foam
        return float4(saturate(dyn.x * 2), saturate(dynFoam), saturate(-dyn.x * 2), 1);
```


**`ClientPlugin/Config.cs`**

1.13. Replace

```csharp
    LocalLights,
}

public enum WaterQuality
```

with

```csharp
    LocalLights,
    DynamicWaves,
}

public enum WaterQuality
```

1.14. Replace

```csharp
public enum LocalLightsMode
{
    Off,
    Surface,
    Full,
}

```

with

```csharp
public enum LocalLightsMode
{
    Off,
    Surface,
    Full,
}

public enum FoamStyle
{
    Classic,
    Rich,
}

```

1.15. Replace

```csharp
    private float lightScatter = 1f;

```

with

```csharp
    private float lightScatter = 1f;
    private FoamStyle foamStyle = FoamStyle.Rich;

```

1.16. Replace

```csharp
    public float Foam
    {
        get => foam;
        set => SetField(ref foam, value);
    }

```

with

```csharp
    public float Foam
    {
        get => foam;
        set => SetField(ref foam, value);
    }

    [Dropdown(description: "Rich: bubbly whitecaps from lower crests, foam that lingers a few seconds after a crest passes, and foam seen from below the surface. Classic: the crest foam of earlier versions.")]
    public FoamStyle FoamStyle
    {
        get => foamStyle;
        set => SetField(ref foamStyle, value);
    }

```


**`ClientPlugin/Render/WaterQualitySettings.cs`**

1.17. Replace

```csharp
    public bool LocalLightShadows;

```

with

```csharp
    public bool LocalLightShadows;
    public FoamStyle FoamStyle; // M8: not driven by the presets; ForPreset uses Rich

```

1.18. Replace

```csharp
        LocalLightShadows = c.LocalLightShadows,

```

with

```csharp
        LocalLightShadows = c.LocalLightShadows,
        FoamStyle = c.FoamStyle,

```

1.19. Replace

```csharp
            LocalLightShadows = q >= 2,

```

with

```csharp
            LocalLightShadows = q >= 2,
            FoamStyle = FoamStyle.Rich,

```

1.20. Replace

```csharp
LocalLightShadows {LocalLightShadows})";
```

with

```csharp
LocalLightShadows {LocalLightShadows}, FoamStyle {FoamStyle})";
```

1.21. Replace

```csharp
            high.With("High-NoLightShadows", s => s.LocalLightShadows = false),

```

with

```csharp
            high.With("High-NoLightShadows", s => s.LocalLightShadows = false),
            // M8
            high.With("High-ClassicFoam", s => s.FoamStyle = FoamStyle.Classic),

```


**`ClientPlugin/Render/WaterRenderer.cs`**

1.22. Replace

```csharp
    internal static readonly int GlobalsSize = Marshal.SizeOf(typeof(Globals)) + DetailVectorCount * 16;
```

with

```csharp
    // M8: DynParams .. DynCascadeB[2] (DynamicWaves.WriteConstants) and FoamPast, after the detail vectors (WaterCommon.hlsli).
    private const int M8VectorCount = DynamicWaves.ConstantVectors + 1;
    private static readonly Vector4[] m8Vectors = new Vector4[M8VectorCount];
    /// <summary>M8 Rich foam: how far back in time the lingering whitecaps look (s).</summary>
    private const double FoamLingerSeconds = 3.0;
    internal static readonly int GlobalsSize = Marshal.SizeOf(typeof(Globals)) + (DetailVectorCount + M8VectorCount) * 16;
```

1.23. Replace

```csharp
        WriteDetailVectors(cameraPos - water.Center, seaState);

```

with

```csharp
        WriteDetailVectors(cameraPos - water.Center, seaState);
        // M8: the dynamic waves' constants (DynParams.x is 0 until they run) and the lingering whitecaps' step back in
        // time: the swell's noise point moves WaveScale x 0.01 per unit of WaveTimer along (1, 1, 1).
        bool rich = q.FoamStyle == FoamStyle.Rich;
        DynamicWaves.WriteConstants(m8Vectors, 0, rich);
        float back = waves && rich ? -(float)(water.WaveSpeed * water.TicksPerSecond * FoamLingerSeconds * noisePerMetre) : 0f;
        m8Vectors[DynamicWaves.ConstantVectors] = new Vector4(back, back, back, waves && rich ? (float)FoamLingerSeconds : 0f);

```

1.24. Replace

```csharp
        mapping.WriteAndPosition(detailVectors, DetailVectorCount, 0);

```

with

```csharp
        mapping.WriteAndPosition(detailVectors, DetailVectorCount, 0);
        mapping.WriteAndPosition(m8Vectors, M8VectorCount, 0);

```

1.25. Replace

```csharp
        WaterLights.Bind(rc, false);
    }
```

with

```csharp
        WaterLights.Bind(rc, false);
        DynamicWaves.Bind(rc, true); // M8: t5-t7 for the vertex and pixel shaders (nulls while the waves are off)
    }
```

1.26. Replace

```csharp
        BindLighting(rc, shadowVariant);
        rc.PixelShader.SetSrv(SceneColorSlot, sceneColorCopy);
        rc.PixelShader.SetSrv(SceneDepthSlot, sceneDepthCopy.SrvDepth);
        rc.PixelShader.SetSrv(MainDepthSlot, MyGBuffer.Main.DepthStencil.SrvDepth);
```

with

```csharp
        BindLighting(rc, shadowVariant);
        DynamicWaves.Bind(rc, false); // M8: the near-plane test includes the dynamic waves
        rc.PixelShader.SetSrv(SceneColorSlot, sceneColorCopy);
        rc.PixelShader.SetSrv(SceneDepthSlot, sceneDepthCopy.SrvDepth);
        rc.PixelShader.SetSrv(MainDepthSlot, MyGBuffer.Main.DepthStencil.SrvDepth);
```

1.27. Replace

```csharp
        for (int slot = 23; slot <= 31; slot++)
            rc.PixelShader.SetSrv(slot, null);

```

with

```csharp
        for (int slot = 23; slot <= 31; slot++)
            rc.PixelShader.SetSrv(slot, null);
        DynamicWaves.Unbind(rc); // M8: t5-t7 on the pixel and vertex stages

```


**`ClientPlugin/Render/ShaderSet.cs`**

1.28. Replace

```csharp
    private static readonly string[] Files = { "WaterCommon.hlsli", "WaveNoise.hlsli", "WaterLights.hlsli", "WaterVS.hlsl", "WaterPS.hlsl", "UnderwaterVS.hlsl" };
```

with

```csharp
    private static readonly string[] Files = { "WaterCommon.hlsli", "WaveNoise.hlsli", "WaterLights.hlsli", "WaterVS.hlsl", "WaterPS.hlsl", "UnderwaterVS.hlsl", "DynamicWaves.hlsli", "DynWavesCS.hlsl" };
```


## Step 2: contacts on the game thread

**`ClientPlugin/Config.cs`**

2.1. Replace

```csharp
    private FoamStyle foamStyle = FoamStyle.Rich;

```

with

```csharp
    private FoamStyle foamStyle = FoamStyle.Rich;
    private bool dynamicWaves = true;
    private float wakeStrength = 1f;
    private float splashStrength = 1f;
    private float interactionFoam = 1f;
    private float foamLife = 25f;
    private bool hideModWakes = true;

```

2.2. Replace

```csharp
    [Separator("Debug")]
```

with

```csharp
    [Separator("Interaction")]
    [Checkbox(description: "Waves from ships, characters and objects touching the water: bow waves and wakes behind moving hulls, rings where things fall in or come out, and the foam they churn up. Runs a small wave simulation around the camera on the GPU.")]
    public bool DynamicWaves
    {
        get => dynamicWaves;
        set => SetDriven(ref dynamicWaves, value);
    }

    [Slider(0f, 3f, 0.05f, description: "Height of the waves moving hulls and bodies push up: bow waves and wakes.")]
    public float WakeStrength
    {
        get => wakeStrength;
        set => SetField(ref wakeStrength, value);
    }

    [Slider(0f, 3f, 0.05f, description: "Height of the rings from things falling into or coming out of the water, and from explosions at the surface.")]
    public float SplashStrength
    {
        get => splashStrength;
        set => SetField(ref splashStrength, value);
    }

    [Slider(0f, 3f, 0.05f, description: "How much foam wakes, splashes and breaking bow waves leave on the water.")]
    public float InteractionFoam
    {
        get => interactionFoam;
        set => SetField(ref interactionFoam, value);
    }

    [Slider(5f, 120f, 1f, description: "Seconds the foam of wakes and splashes takes to fade to about a third.")]
    public float FoamLife
    {
        get => foamLife;
        set => SetField(ref foamLife, value);
    }

    [Checkbox(description: "Hide the Water Mod's flat foam wake sprites behind grids while Dynamic waves draws the wakes, on the seas this plugin draws.")]
    public bool HideModWakes
    {
        get => hideModWakes;
        set => SetField(ref hideModWakes, value);
    }

    [Separator("Debug")]
```

2.3. Replace

```csharp
            LocalLightShadows = q >= 2;

```

with

```csharp
            LocalLightShadows = q >= 2;
            DynamicWaves = q >= 1;

```

2.4. Replace

```csharp
Local lights, Local light count and Local light shadows. Changing
```

with

```csharp
Local lights, Local light count, Local light shadows and Dynamic waves. Changing
```


**`ClientPlugin/Render/WaterQualitySettings.cs`**

2.5. Replace

```csharp
    public FoamStyle FoamStyle; // M8: not driven by the presets; ForPreset uses Rich

```

with

```csharp
    public FoamStyle FoamStyle; // M8: not driven by the presets; ForPreset uses Rich
    public bool DynamicWaves;

```

2.6. Replace

```csharp
        FoamStyle = c.FoamStyle,

```

with

```csharp
        FoamStyle = c.FoamStyle,
        DynamicWaves = c.DynamicWaves,

```

2.7. Replace

```csharp
            FoamStyle = FoamStyle.Rich,

```

with

```csharp
            FoamStyle = FoamStyle.Rich,
            DynamicWaves = q >= 1,

```

2.8. Replace

```csharp
, FoamStyle {FoamStyle})";
```

with

```csharp
, FoamStyle {FoamStyle}, DynamicWaves {DynamicWaves})";
```

2.9. Replace

```csharp
            high.With("High-ClassicFoam", s => s.FoamStyle = FoamStyle.Classic),

```

with

```csharp
            high.With("High-ClassicFoam", s => s.FoamStyle = FoamStyle.Classic),
            high.With("High-NoDynamicWaves", s => s.DynamicWaves = false),

```


**`ClientPlugin/Render/WaterTakeover.cs`**

2.10. Replace

```csharp
    private static Assembly patchedFor;
    private static string lastState;

```

with

```csharp
    private static Assembly patchedFor;
    private static string lastState;

    /// <summary>M8: the planets handed over at the last tick (game thread), for WaterContacts.</summary>
    public static WaterSnapshot[] Handled { get; private set; } = new WaterSnapshot[0];

```

2.11. Replace

```csharp
        WaterRenderer.PublishHandled(new WaterSnapshot[0]);
        BeamTint.Publish(new WaterSnapshot[0]);
        WaterRenderer.WantShaders = false;
```

with

```csharp
        WaterRenderer.PublishHandled(new WaterSnapshot[0]);
        BeamTint.Publish(new WaterSnapshot[0]);
        Handled = new WaterSnapshot[0];
        WaterContacts.Clear();          // M8
        DynamicWaves.ResetForSession(); // M8
        WaterRenderer.WantShaders = false;
```

2.12. Replace

```csharp
        ModSurfaceSuppression.SetHandled(handled);
        WaterRenderer.PublishHandled(handled);
```

with

```csharp
        ModSurfaceSuppression.SetHandled(handled);
        WaterRenderer.PublishHandled(handled);
        Handled = handled;
```


**`ClientPlugin/Plugin.cs`**

2.13. Replace

```csharp
            WaterTakeover.Init();

```

with

```csharp
            WaterTakeover.Init();
            WaterContacts.Init(); // M8

```

2.14. Replace

```csharp
        WaterTakeover.Dispose();
        WaterModBridge.Dispose();
```

with

```csharp
        WaterTakeover.Dispose();
        WaterContacts.Dispose(); // M8
        WaterModBridge.Dispose();
```

2.15. Replace

```csharp
            WaterTakeover.Update();

```

with

```csharp
            WaterTakeover.Update();
            // M8: what touches the sea near the camera, for the dynamic waves.
            WaterContacts.Update(WaterTakeover.Handled, Config.Current.Enabled && Config.Current.DynamicWaves);

```


**`ClientPlugin/DebugView/WaterDebugDraw.cs`**

2.16. Replace

```csharp
                DrawMarkers(w, origin, t1, t2, thickness);
            }

```

with

```csharp
                DrawMarkers(w, origin, t1, t2, thickness);
            }
            DrawContacts();

```

2.17. Replace

```csharp
    private static Vector3D OnSphere(WaterSnapshot w, Vector3D p)
```

with

```csharp
    /// <summary>
    /// M8: the contacts the dynamic waves get: a point per piece of an object that crosses the surface, green when its
    /// centre is at the surface, red when it barely touches, and a white line along its velocity.
    /// </summary>
    private static void DrawContacts()
    {
        var frame = WaterContacts.Current;
        for (int i = 0; i < frame.Count; i++)
        {
            WaterContact k = frame.Contacts[i];
            var color = new Vector4(1f - k.Submerged, k.Submerged, 0.1f, 1f);
            MyTransparentGeometry.AddPointBillboard(Material, color, k.Position, Math.Max(k.Radius * 0.3f, 0.08f), 0f);
            float speed = k.Velocity.Length();
            if (speed > 0.5f)
                Line(k.Position, k.Position + (Vector3D)(k.Velocity / speed) * Math.Min(speed, 20f), Vector4.One, 0.04f);
        }
    }

    private static Vector3D OnSphere(WaterSnapshot w, Vector3D p)
```


## Step 3: the GPU simulation and the waves on the sea

**`ClientPlugin/Render/ShaderSet.cs`**

3.1. Replace

```csharp
        if (ok)
            Log.Info($"Shaders compiled from {sourceDir} in {(DateTime.UtcNow - started).TotalMilliseconds:F0} ms");
```

with

```csharp
        // M8: the dynamic waves' compute shader in its three modes. A failure here switches only the dynamic waves off
        // (DynamicWaves checks the shaders before it runs).
        try
        {
            string csFlat = Path.Combine(flatDir, "DynWavesCS.flat.hlsl");
            Flatten(Path.Combine(sourceDir, "DynWavesCS.hlsl"), csFlat);
            string[] modes = { "DYN_MODE_STEP", "DYN_MODE_DISPLAY", "DYN_MODE_REMAP" };
            for (int i = 0; i < modes.Length; i++)
                DynamicWaves.Shaders[i] = MyComputeShaders.Create(csFlat, new[] { new ShaderMacro(modes[i], null) });
        }
        catch (Exception e)
        {
            Log.Error(e, "Dynamic waves: the compute shaders failed to compile; dynamic waves are off");
        }

        if (ok)
            Log.Info($"Shaders compiled from {sourceDir} in {(DateTime.UtcNow - started).TotalMilliseconds:F0} ms");
```


**`ClientPlugin/Render/WaterRenderer.cs`**

3.2. Replace

```csharp
        bool refraction = settings.Refraction || volumePlanet >= 0;
        volumePending = volumePlanet >= 0 && !Config.Current.UseModUnderwaterFog;

        bool begun = false;
        int patches = 0;
```

with

```csharp
        bool refraction = settings.Refraction || volumePlanet >= 0;
        volumePending = volumePlanet >= 0 && !Config.Current.UseModUnderwaterFog;

        // M8: step the dynamic waves first, over the sea the camera is nearest to, inside the frame's GPU timing.
        bool timing = false;
        var dynSettings = new DynamicWavesSettings
        {
            WakeStrength = Config.Current.WakeStrength,
            SplashStrength = Config.Current.SplashStrength,
            InteractionFoam = Config.Current.InteractionFoam,
            FoamLife = Config.Current.FoamLife,
        };
        if (settings.DynamicWaves && !DynamicWaves.Failed)
        {
            GpuTimer.Begin(rc);
            timing = true;
            GpuTimer.DynamicBegin(rc);
            DynamicWaves.Update(rc, planets[nearest], cameraPos, true, ref dynSettings);
            GpuTimer.DynamicEnd(rc);
        }
        else
            DynamicWaves.Update(rc, null, cameraPos, false, ref dynSettings);

        bool begun = false;
        int patches = 0;
```

3.3. Replace

```csharp
                if (!begun)
                {
                    GpuTimer.Begin(rc);
                    Begin(rc, ShaderSet.Variant(refraction, settings.Preset));
```

with

```csharp
                if (!begun)
                {
                    if (!timing)
                        GpuTimer.Begin(rc);
                    Begin(rc, ShaderSet.Variant(refraction, settings.Preset));
```

3.4. Replace

```csharp
            if (volumePending && !begun)
            {
                GpuTimer.Begin(rc);
```

with

```csharp
            if (volumePending && !begun)
            {
                if (!timing)
                    GpuTimer.Begin(rc);
```

3.5. Replace

```csharp
            else
                volumePending = false;
            LastPatchCount = patches;
```

with

```csharp
            else
            {
                volumePending = false;
                if (timing)
                {
                    // M8: only the dynamic waves ran this frame (no sea in view): close their timing bracket.
                    GpuTimer.End(rc);
                    GpuTimer.Finish(rc);
                }
            }
            LastPatchCount = patches;
```

3.6. Replace

```csharp
        double margin = Math.Max(0.5, NearClip() * 8);
```

with

```csharp
        // M8: a wake or splash ring can lift the waterline by up to ~1.5 m: test per pixel in that band too.
        double margin = Math.Max(0.5, NearClip() * 8) + (DynamicWaves.ActiveThisFrame ? 1.5 : 0.0);
```


**`ClientPlugin/Render/GpuTimer.cs`**

3.7. Replace

```csharp
        public Query Disjoint, Start, End, VolumeStart, VolumeEnd, CopyStart, CopyEnd;
        public bool HasVolume, HasCopy;
```

with

```csharp
        public Query Disjoint, Start, End, VolumeStart, VolumeEnd, CopyStart, CopyEnd, DynStart, DynEnd;
        public bool HasVolume, HasCopy, HasDyn;
```

3.8. Replace

```csharp
                    CopyEnd = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                };
```

with

```csharp
                    CopyEnd = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                    DynStart = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                    DynEnd = new Query(device, new QueryDescription { Type = QueryType.Timestamp }),
                };
```

3.9. Replace

```csharp
            slot.HasCopy = false;
            rc.Begin(slot.Disjoint);
```

with

```csharp
            slot.HasCopy = false;
            slot.HasDyn = false;
            rc.Begin(slot.Disjoint);
```

3.10. Replace

```csharp
    private static double copySum;
    private static int copyCount;
```

with

```csharp
    private static double copySum;
    private static int copyCount;
    private static double dynSum;
    private static int dynCount;
```

3.11. Replace

```csharp
    /// <summary>True while a frame is being timed, so a caller can skip work done only for the timing.</summary>
```

with

```csharp
    /// <summary>M8: the dynamic waves' compute passes, timed on their own inside the same disjoint bracket.</summary>
    public static void DynamicBegin(MyRenderContext rc)
    {
        var slot = recording;
        if (slot == null)
            return;
        rc.End(slot.DynStart);
    }

    public static void DynamicEnd(MyRenderContext rc)
    {
        var slot = recording;
        if (slot == null)
            return;
        rc.End(slot.DynEnd);
        slot.HasDyn = true;
    }

    /// <summary>True while a frame is being timed, so a caller can skip work done only for the timing.</summary>
```

3.12. Replace

```csharp
                sum += ms;
                max = Math.Max(max, ms);
```

with

```csharp
                if (slot.HasDyn &&
                    rc.GetData(slot.DynStart, AsynchronousFlags.DoNotFlush, out long y0) &&
                    rc.GetData(slot.DynEnd, AsynchronousFlags.DoNotFlush, out long y1))
                {
                    double yms = (y1 - y0) * 1000.0 / d.Frequency;
                    if (yms >= 0 && yms < 1000)
                    {
                        dynSum += yms;
                        dynCount++;
                    }
                }
                sum += ms;
                max = Math.Max(max, ms);
```

3.13. Replace

```csharp
            copySum = 0;
            copyCount = 0;
            return;
        }
```

with

```csharp
            copySum = 0;
            copyCount = 0;
            dynSum = 0;
            dynCount = 0;
            return;
        }
```

3.14. Replace

```csharp
                 (copyCount > 0 ? $"; local-light copy avg {copySum / copyCount:F3} ms over {copyCount} frames (volume + copy {volumeSum / Math.Max(1, volumeCount) + copySum / copyCount:F3} ms)" : ""));
```

with

```csharp
                 (copyCount > 0 ? $"; local-light copy avg {copySum / copyCount:F3} ms over {copyCount} frames (volume + copy {volumeSum / Math.Max(1, volumeCount) + copySum / copyCount:F3} ms)" : "") +
                 (dynCount > 0 ? $"; dynamic waves avg {dynSum / dynCount:F3} ms over {dynCount} frames (included in the surface pass)" : ""));
        dynSum = 0;
        dynCount = 0;
```


**`tools/compile_shaders.py`**

3.15. Replace

```python
WaterVS and UnderwaterVS (vs_5_0), and WaterPS (ps_5_0) x 3 sets (opaque, WATER_REFRACTION, WATER_VOLUME) x 4 shadow
variants. Prints compiler errors and exits with 1 if any permutation fails.
```

with

```python
WaterVS and UnderwaterVS (vs_5_0), WaterPS (ps_5_0) x 3 sets (opaque, WATER_REFRACTION, WATER_VOLUME) x 4 shadow
variants, and DynWavesCS (cs_5_0) in its 3 modes (M8). Prints compiler errors and exits with 1 if any permutation fails.
```

3.16. Replace

```python
    entry = b"__vertex_shader" if profile.startswith("vs") else b"__pixel_shader"
```

with

```python
    entry = {"vs": b"__vertex_shader", "cs": b"__compute_shader"}.get(profile[:2], b"__pixel_shader")
```

3.17. Replace

```python
            ok &= compile_one(dll, game, "WaterPS.hlsl", "ps_5_0", macros)

```

with

```python
            ok &= compile_one(dll, game, "WaterPS.hlsl", "ps_5_0", macros)
    for mode in ("DYN_MODE_STEP", "DYN_MODE_DISPLAY", "DYN_MODE_REMAP"):  # M8: ShaderSet compiles the same three
        ok &= compile_one(dll, game, "DynWavesCS.hlsl", "cs_5_0", [(mode, None)])

```


## Step 4: hide the mod's wake sprites

**`ClientPlugin/Render/WaterTakeover.cs`**

4.1. Replace

```csharp
            patchedFor = asm;
            ModSurfaceSuppression.Apply(asm);
```

with

```csharp
            patchedFor = asm;
            ModSurfaceSuppression.Apply(asm);
            ModWakeHiding.Apply(asm); // M8
```

4.2. Replace

```csharp
        ModSurfaceSuppression.Remove();
        patchedFor = null;
```

with

```csharp
        ModSurfaceSuppression.Remove();
        ModWakeHiding.Remove(); // M8
        patchedFor = null;
```

4.3. Replace

```csharp
        Handled = handled;
```

with

```csharp
        Handled = handled;
        // M8: our wakes replace the mod's flat wake sprites on the seas we draw.
        ModWakeHiding.Hide = handled.Length > 0 && Config.Current.DynamicWaves && Config.Current.HideModWakes;
```
