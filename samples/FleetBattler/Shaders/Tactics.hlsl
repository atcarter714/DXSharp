// The tactical picture: combat power per faction within each probe's reach. One thread per probe walks every contact in
// tiles shared by its thread group. Every test and sum is integer arithmetic, so the result matches CpuTacticalSolver
// exactly whatever order the contacts are added in. See TacticalPicture.cs.
struct Contact { int x; int y; int faction; int power; };
struct Probe { int x; int y; int reach; int unused; };
RWStructuredBuffer<Contact> Contacts : register(u0);
RWStructuredBuffer<Probe> Probes : register(u1);
RWStructuredBuffer<int4> Readings : register(u2);
cbuffer Counts : register(b0) { uint ContactCount; uint ProbeCount; uint Unused0; uint Unused1; };

#define FACTIONS 8
groupshared Contact Tile[64];

[numthreads(64,1,1)]
void Forces(uint id : SV_DispatchThreadID, uint lane : SV_GroupIndex) {
    Probe probe = (Probe)0;
    if (id < ProbeCount) probe = Probes[id];
    int power[FACTIONS] = { 0, 0, 0, 0, 0, 0, 0, 0 };
    int reach = probe.reach;
    for (uint start = 0; start < ContactCount; start += 64) {
        uint index = start + lane;
        Contact loaded = (Contact)0;
        if (index < ContactCount) loaded = Contacts[index];
        Tile[lane] = loaded;
        GroupMemoryBarrierWithGroupSync();
        uint count = min(64u, ContactCount - start);
        for (uint i = 0; i < count; ++i) {
            Contact contact = Tile[i];
            int dx = contact.x - probe.x, dy = contact.y - probe.y;
            if (abs(dx) <= reach && abs(dy) <= reach && dx * dx + dy * dy <= reach * reach)
                power[clamp(contact.faction, 0, FACTIONS - 1)] += contact.power;
        }
        GroupMemoryBarrierWithGroupSync();
    }
    if (id >= ProbeCount) return;
    Readings[id * 2] = int4(power[0], power[1], power[2], power[3]);
    Readings[id * 2 + 1] = int4(power[4], power[5], power[6], power[7]);
}
