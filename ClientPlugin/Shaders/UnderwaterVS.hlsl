// Full-screen triangle for the underwater volume pass (M6): no vertex buffer, no input layout.
float4 __vertex_shader(uint vertexId : SV_VertexID) : SV_Position
{
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
}
