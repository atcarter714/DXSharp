cbuffer Scene : register(b0) { float4x4 WorldViewProjection; }
struct Input { float3 Position : POSITION; float4 Color : COLOR0; };
struct Output { float4 Position : SV_Position; float4 Color : COLOR0; };
Output VS(Input input) { Output o; o.Position = mul(WorldViewProjection, float4(input.Position,1)); o.Color=input.Color; return o; }
