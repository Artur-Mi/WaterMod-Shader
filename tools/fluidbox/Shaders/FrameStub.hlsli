// Stands in for the game's Frame.hlsli when the prototype checks a shader of the plugin that includes it (Gpu.Source). Written for
// this tool: only the names HullSprayPS.hlsl uses, with a depth buffer of its own kind (near plane / view depth).
cbuffer FrameStub : register(b0) { struct { struct { float2 resolution; } Screen; } frame_; float StubNear; };
SamplerState LinearSampler : register(s1);
float compute_depth(float hw) { return StubNear / hw; }
