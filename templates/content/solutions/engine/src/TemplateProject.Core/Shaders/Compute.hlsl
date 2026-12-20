RWStructuredBuffer<uint> Output : register(u0);
[numthreads(1,1,1)]
void CS(uint3 id : SV_DispatchThreadID) { Output[id.x] = 42; }
