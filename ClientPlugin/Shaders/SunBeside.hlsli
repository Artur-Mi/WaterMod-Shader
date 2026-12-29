// The same some metres from a place that SunShadow found, with a single look: for the shade in the water (SeaShadePS.hlsl) and the light on the
// seabed. In the same map, or the first larger one that reaches there.
// How this is written matters: adding the step in the map's own space, which looks cheaper, made the whole shader 10 % slower on a GTX 1050 Ti
// (python tools/fluid.py surface), also where none of it runs.
float SunShadowBeside(float3 worldPosition, int map)
{
#ifdef NO_SHADOWS
    return 1;
#else
    worldPosition *= 1 - csm_.ZBias;
    float3 at = WorldToShadowmap(worldPosition, csm_.CascadeMatrix[map]);
    [loop] while (map < csm_.CascadeCount && any(at != saturate(at)))
    {
        map++;
        at = WorldToShadowmap(worldPosition, csm_.CascadeMatrix[min(map, MAX_SHADOW_CASCADES - 1)]);
    }
    float lit = CSM.SampleCmpLevelZero(ShadowmapSampler, float3(at.xy, map), at.z);
    return map >= csm_.CascadeCount ? 1 : 1 - (1 - lit) * (1 - frame_.Light.shadowFadeout);
#endif
}
