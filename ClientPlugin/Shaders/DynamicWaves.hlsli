// M8: the dynamic-wave cascades (DynWavesCS.hlsl, display mode) read by the water shaders: the surface vertex and pixel
// shaders and the underwater volume pass. Included by WaterCommon.hlsli after the WaterGlobals cbuffer, whose M8 block
// (DynParams, DynAxisX, DynAxisY, DynCascadeA, DynCascadeB) it reads. Written during planning and compile-checked with
// every permutation (docs/milestones/m8-water-interaction.md).
#ifndef DYNAMIC_WAVES_HLSLI
#define DYNAMIC_WAVES_HLSLI

#define DYN_CASCADES 3

// Per texel: x height (m), y and z its gradient along the map axes (m per m), w foam density.
Texture2D<float4> DynWave0 : register(t5);
Texture2D<float4> DynWave1 : register(t6);
Texture2D<float4> DynWave2 : register(t7);

// The game's wrap sampler at s3. The pixel shaders get it as TextureSampler from the game's Common.hlsli; WaterVS.hlsl
// declares its own name for s3 and defines DYN_SAMPLER before it includes WaterCommon.hlsli.
#ifndef DYN_SAMPLER
#define DYN_SAMPLER TextureSampler
#endif

float4 DynSampleCascade(uint i, float2 uv)
{
    if (i == 0)
        return DynWave0.SampleLevel(DYN_SAMPLER, uv, 0);
    if (i == 1)
        return DynWave1.SampleLevel(DYN_SAMPLER, uv, 0);
    return DynWave2.SampleLevel(DYN_SAMPLER, uv, 0);
}

// The cascades at camera-relative point P. Returns x: height of the dynamic waves (m, along the sea's up), yzw: its
// gradient in camera-relative world space (tangential, like the swell's). foam: foam density, the sum of the cascades.
// weight[i] scales cascade i's height and gradient (1 in the pixel shader; the mesh-spacing weights in the vertex
// shader). footprint: metres per pixel, 0 for none: a cascade whose texels are much smaller than a pixel fades out of
// the height and gradient (it would alias), never out of the foam.
float4 DynamicWavesAt(float3 P, float footprint, float3 weight, out float foam)
{
    foam = 0;
    float4 result = 0;
    [branch] if (DynParams.x <= 0)
        return result;
    // Map metres from the camera's foot point: the map is linear over the few hundred metres the cascades cover.
    float2 m = float2(dot(DynAxisX.xyz, P), dot(DynAxisY.xyz, P));
    [unroll] for (uint i = 0; i < DYN_CASCADES; i++)
    {
        float2 offset = m * DynCascadeA[i].z;                 // texels from the foot point
        float2 local = DynCascadeB[i].xy + offset;            // texels from the window centre
        float fade = saturate((DynCascadeB[i].z - max(abs(local.x), abs(local.y))) * DynCascadeB[i].w);
        [branch] if (fade > 0)
        {
            float4 d = DynSampleCascade(i, (DynCascadeA[i].xy + offset) / DynCascadeA[i].w);
            float texel = 1 / DynCascadeA[i].z;
            float g = fade * weight[i] * saturate(2 - footprint / (2 * texel));
            result.x += d.x * g;
            result.yzw += (d.y * DynAxisX.xyz + d.z * DynAxisY.xyz) * g;
            foam += d.w * fade;
        }
    }
    return result;
}

// Height of the dynamic waves for a mesh vertex 'spacing' metres from its neighbours (M8 fix): each cascade is averaged
// over a 3 x 3 box as wide as the spacing, so waves much longer than the spacing lift the mesh fully and the ones the
// mesh cannot carry are mostly filtered out (they stay in the pixel shader's normals). Before, a cascade was switched
// off from a spacing of 4 texels, which removed a ship's waves from the geometry beyond about 250 m.
float DynamicHeightBox(float3 P, float spacing)
{
    [branch] if (DynParams.x <= 0)
        return 0;
    float2 m = float2(dot(DynAxisX.xyz, P), dot(DynAxisY.xyz, P));
    float h = 0;
    [unroll] for (uint i = 0; i < DYN_CASCADES; i++)
    {
        float2 offset = m * DynCascadeA[i].z;
        float2 local = DynCascadeB[i].xy + offset;
        float fade = saturate((DynCascadeB[i].z - max(abs(local.x), abs(local.y))) * DynCascadeB[i].w);
        [branch] if (fade > 0)
        {
            float2 uv = (DynCascadeA[i].xy + offset) / DynCascadeA[i].w;
            float tap = spacing * DynCascadeA[i].z / (3 * DynCascadeA[i].w); // a third of the spacing, in uv
            float sum = 0;
            [unroll] for (int y = -1; y <= 1; y++)
            [unroll] for (int x = -1; x <= 1; x++)
                sum += DynSampleCascade(i, uv + float2(x, y) * tap).x;
            h += sum / 9 * fade;
        }
    }
    return h;
}

// Height of the dynamic waves alone (vertex shader, near-plane test).
float DynamicHeightAt(float3 P, float3 weight)
{
    float foam;
    return DynamicWavesAt(P, 0, weight, foam).x;
}

#endif
