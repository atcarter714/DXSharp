RWTexture2D<float4> Output : register(u0);
struct Payload { float4 Color; };
[shader("raygeneration")] void RayGen() { uint2 p=DispatchRaysIndex().xy; Output[p]=float4((float2(p)+0.5)/float2(DispatchRaysDimensions().xy),0,1); }
[shader("miss")] void Miss(inout Payload payload) { payload.Color=float4(0,0,0,1); }
