struct VertexOutput { float4 Position : SV_Position; float3 Color : COLOR0; };
VertexOutput VS(uint id : SV_VertexID) {
    const float2 positions[3] = { float2(0, 0.65), float2(0.65, -0.65), float2(-0.65, -0.65) };
    const float3 colors[3] = { float3(0.15, 0.75, 1), float3(0.25, 1, 0.75), float3(0.72, 0.35, 1) };
    VertexOutput output; output.Position = float4(positions[id], 0, 1); output.Color = colors[id]; return output;
}
float4 PS(VertexOutput input) : SV_Target { return float4(input.Color, 1); }
