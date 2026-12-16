RWStructuredBuffer<float4> Values : register(u0);
[numthreads(64,1,1)]
void CS(uint3 id : SV_DispatchThreadID) { uint count, stride; Values.GetDimensions(count,stride); if(id.x<count) Values[id.x]*=2; }
