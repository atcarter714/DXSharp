using DXSharp.Graphics;
using DXSharp.Samples;

namespace FleetBattler;

// The GPU objects the screens draw with: pipelines, meshes, textures, the compute passes, and one upload buffer per frame
// slot for ship instances, HUD vertices and battle effects. FleetGraphics owns them; screens borrow them.
internal sealed record SceneAssets(
    PipelineState Ships, PipelineState Thrusters, PipelineState Space, PipelineState Hud, PipelineState Effects, PipelineState Glows, PipelineState Markers,
    SampledTexture2D Moon, bool UseMoonMap, SampledTexture2D Atlas, SampledTexture2D Icons, SampledTexture2D MenuArt,
    ComputeTraffic Traffic, ComputeTactics? Tactics, ComputeOrbitTracks OrbitTracks, SunFlare SunFlare, SpaceParticles Particles,
    HullMeshes Hulls, StaticMeshSet Freighters, StaticMeshSet Relay, StaticMeshSet Habitats, StaticMeshSet? Receiver,
    FleetFrameUploads Uploads, ShipObservation Observation );
