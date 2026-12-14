using DXSharp.Graphics;
using DXSharp.Samples;

namespace FleetBattler;

// The GPU objects the screens draw with: pipelines, meshes, textures, the compute passes, and one upload buffer per frame
// slot for ship instances, HUD vertices and battle effects. Program.Run creates and disposes them; screens only borrow them.
internal sealed record SceneAssets(
    PipelineState Ships, PipelineState Thrusters, PipelineState Space, PipelineState Hud, PipelineState Effects, PipelineState Glows, PipelineState Markers,
    SampledTexture2D Moon, bool UseMoonMap, SampledTexture2D Atlas, SampledTexture2D Icons, SampledTexture2D MenuArt,
    ComputeTraffic Traffic, ComputeTactics Tactics, ComputeOrbitTracks OrbitTracks, SceneBloom Bloom, SpaceParticles Particles,
    HullMeshes Hulls, StaticMeshSet Freighters, StaticMeshSet Relay, StaticMeshSet Habitats, StaticMeshSet? Receiver,
    GpuResource[] ShipUploads, GpuResource[] HudUploads, GpuResource[] EffectUploads, ShipObservation Observation, GpuResource[] ObservationUploads,
    GpuResource[] ObservationHudUploads );
