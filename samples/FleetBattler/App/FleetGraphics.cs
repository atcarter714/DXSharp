using DXSharp.Assets;
using DXSharp.Graphics;
using DXSharp.Shaders;
using DXSharp.Samples;

namespace FleetBattler;

// Owns the graphics resources for the duration of the window. The host drains before this scope exits.
static class FleetGraphics {
    internal static int Run( string[] args, GameSettings settings, FleetSimulation fleet, uint seed,
        FleetScenario? scenario, int frameLimit, bool resizeTest, bool viewTest, int trafficCount, int debrisCount ) {
#if DEBUG
        const bool debugLayer = true;
#else
        const bool debugLayer = false;
#endif
        using var device = GraphicsDevice.Create( new( ) {
            UseWarp = args.Contains( "--warp" ),
            UseAgility = !args.Contains( "--system-runtime" ),
            EnableDebugLayer = debugLayer && !args.Contains( "--no-debug" )
        } );
        string models = Path.Combine( AppContext.BaseDirectory, "Models" );
        Console.WriteLine( device.AdapterName );
        // Reported now so the planned fp64 compute path can be checked on each machine; every shader still runs in float.
        Console.WriteLine( $"Shader Model {device.GetHighestShaderModel( )}; fp64 shaders {(device.SupportsDoublePrecisionShaders ? "supported" : "unsupported")}; int64 shaders {(device.SupportsInt64Shaders ? "supported" : "unsupported")}." );
        Console.WriteLine( $"{fleet.Count:N0} ships, {fleet.Count * FleetDraw.InstanceStride:N0} tactical instance bytes per frame." );
        Console.WriteLine( $"{trafficCount:N0} compute-steered traffic ships and {debrisCount:N0} compute-orbiting debris bodies." );
        Console.WriteLine( "Click or drag to select. Shift adds, Ctrl toggles. Right-click a body for survey and orbit orders. Left-click a body to inspect it." );

        using var compiler = new ShaderCompiler( );
        using var bloom = new SceneBloom( device, compiler );
        using var observation = new ShipObservation( device, compiler );
        using var root = device.CreateTextureRootSignature( FleetDraw.MaterialConstants, linearWrap: true );
        using var pipeline = FleetDraw.CreatePipeline( device, root, compiler, depthEnabled: true );
        using var thrustRoot = device.CreateGraphicsConstantsRootSignature( FleetDraw.ThrusterConstants );
        using var thrust = FleetDraw.CreateThrusters( device, thrustRoot, compiler );
        using var battleRoot = device.CreateGraphicsConstantsRootSignature( BattleDraw.ConstantCount );
        using var effects = BattleDraw.CreateEffects( device, battleRoot, compiler );
        using var glows = BattleDraw.CreateGlows( device, battleRoot, compiler );
        using var markers = BattleDraw.CreateMarkers( device, battleRoot, compiler );
        using var traffic = new ComputeTraffic( device, compiler, trafficCount, debrisCount );
        using var orbitTracks = new ComputeOrbitTracks( device, compiler, 2 );
        // The AI's tactical picture is solved on the GPU from here on; every system the campaign opens inherits it.
        using var tactics = new ComputeTactics( device, compiler );
        fleet.TacticalSolver = tactics;
        using var audio = new FleetAudio( settings.Muted );
        using var spaceRoot = device.CreateTextureRootSignature( SpaceDraw.Constants, linearWrap: true );
        using var space = SpaceDraw.CreatePipeline( device, spaceRoot, compiler );
        using var hudRoot = HudRenderer.CreateRoot( device );
        using var hud = HudRenderer.CreatePipeline( device, hudRoot, compiler );
        ulong instanceBytes = (ulong)SystemView.InstanceSlots( fleet.Capacity ) * FleetDraw.InstanceStride;
        using var first = device.CreateBuffer( instanceBytes, BufferMemory.Upload );
        using var second = device.CreateBuffer( instanceBytes, BufferMemory.Upload );
        using var firstObservation = device.CreateBuffer( instanceBytes, BufferMemory.Upload );
        using var secondObservation = device.CreateBuffer( instanceBytes, BufferMemory.Upload );
        using var firstObservationHud = device.CreateBuffer( HudRenderer.BufferBytes, BufferMemory.Upload );
        using var secondObservationHud = device.CreateBuffer( HudRenderer.BufferBytes, BufferMemory.Upload );
        using var firstHud = device.CreateBuffer( HudRenderer.BufferBytes, BufferMemory.Upload );
        using var secondHud = device.CreateBuffer( HudRenderer.BufferBytes, BufferMemory.Upload );
        using var firstEffects = device.CreateBuffer( SystemView.EffectSlots * BattleDraw.EffectStride, BufferMemory.Upload );
        using var secondEffects = device.CreateBuffer( SystemView.EffectSlots * BattleDraw.EffectStride, BufferMemory.Upload );
        using var queue = device.CreateCommandQueue( );
        using var allocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( allocator );
        using var hullMeshes = new HullMeshes( device, commands, HullModel.Read( args ) );
        using var freighters = LoadModel( "--freighter-model=", "Freighter.gltf", 0.05f );
        using var relay = LoadModel( "--station-model=", "MiningRelay.gltf", 0.12f );
        using var habitats = LoadModel( "--habitat-model=", "ONeillHabitat.gltf", 0.05f );
        using var receiver = LoadModel( "--receiver-model=", "ProximaReceiver.gltf", 0.13f );
        string defaultMoon = Path.Combine( AppContext.BaseDirectory, "Celestial", "Moon.jpg" );
        string? moonPath = args.FirstOrDefault( value => value.StartsWith( "--moon-map=", StringComparison.Ordinal ) )?[11..];
        if ( moonPath is null && File.Exists( defaultMoon ) ) moonPath = defaultMoon;
        using var moon = SpaceDraw.LoadMoon( device, commands, moonPath );
        // One descriptor heap for everything the HUD samples, since a draw binds the atlas and the icon sheet together.
        using var hudTextures = new HudTextures( device );
        using var menuArt = FleetHud.LoadMenuArtwork( hudTextures, commands );
        using var atlas = FleetHud.LoadAtlas( hudTextures, commands );
        using var icons = HudSprites.Load( hudTextures, commands );
        using var particles = new SpaceParticles( device, commands, compiler, 2 );
        using var orbitReadback = viewTest && fleet.TrueScale
            ? device.CreateBuffer( ComputeOrbitTracks.QualificationBytes, BufferMemory.Readback ) : null;
        if ( orbitReadback is not null ) orbitTracks.RecordQualification( commands, fleet, orbitReadback );
        commands.Close( );
        queue.Wait( queue.Submit( commands ) );
        if ( orbitReadback is not null ) ComputeOrbitTracks.VerifyQualification( orbitReadback );

        var assets = new SceneAssets( pipeline, thrust, space, hud, effects, glows, markers, moon, moonPath is not null, atlas, icons, menuArt,
            traffic, tactics, orbitTracks, bloom, particles, hullMeshes, freighters, relay, habitats, receiver,
            [first, second], [firstHud, secondHud], [firstEffects, secondEffects], observation, [firstObservation, secondObservation],
            [firstObservationHud, secondObservationHud] );
        var result = FleetWindow.Run( device, assets, audio, fleet, seed, frameLimit, resizeTest, viewTest, settings, args.Contains( "--galaxy" ), scenario );
        var diagnostics = device.GetDiagnostics( );
        foreach ( string message in diagnostics.Messages ) Console.WriteLine( message );
        if ( diagnostics.DeviceRemovedReason < 0 || diagnostics.Messages.Any(
            x => x.Contains( "SEVERITY_ERROR" ) || x.Contains( "SEVERITY_CORRUPTION" ) ) ) return 1;
        if ( frameLimit > 0 && result.Frames != frameLimit || resizeTest && result.Resizes != 2 || viewTest && result.Resizes < 2 ) return 1;
        Console.WriteLine( $"PASS: Fleet Battler presented {result.Frames} frames, {result.Resizes} resizes, {fleet.Tick} simulation ticks." );
        return 0;

        StaticMeshSet LoadModel( string option, string bundled, float bundledScale ) {
            string? custom = args.FirstOrDefault( arg => arg.StartsWith( option, StringComparison.Ordinal ) )?[option.Length..];
            return new( device, commands, GltfModel.Load( custom ?? Path.Combine( models, bundled ) ),
                custom is null ? bundledScale : 1, flattenScene: custom is not null );
        }
    }
}
