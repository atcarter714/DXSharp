using System.Diagnostics;
using System.Numerics;
using DXSharp.Assets;
using DXSharp.Framework.Desktop;
using DXSharp.Graphics;
using DXSharp.Shaders;
using DXSharp.Samples;
using DXSharp.Framework.Workloads;

namespace FleetBattler;

internal static class Program {
    [STAThread]
    public static int Main( string[] args ) {
        try {
            FleetContent.Configure( args.Where( arg => arg.StartsWith( "--mod=", StringComparison.Ordinal ) ).Select( arg => arg[6..] ) );
            var settings = new GameSettings { Muted = args.Contains( "--mute" ), Fullscreen = args.Contains( "--fullscreen" ) };
            if ( args.Contains( "--validate-content" ) ) {
                _ = ScenarioCatalog.Load( Option( args, "--scenario=", "frontier" ) );
                _ = ResearchCatalog.Current;
                _ = SurveyCatalog.Current[BodyClass.Moon];
                _ = SurfaceCatalog.Current.Hlsl( );
                _ = SolarCatalog.Get( 0 );
                GameCatalog.Validate( );
                foreach ( var file in HullModel.Read( args ).Select( model => model.File ).Distinct( ) ) _ = GltfModel.Load( file );
                Console.WriteLine( $"PASS: scenarios, lore, events, surveys, surfaces, {ResearchCatalog.Current.Count} projects and hull models loaded." );
                return 0;
            }
            if ( int.Parse( Option( args, "--benchmark-ticks=", "0" ) ) > 0 ) return Run( args, settings );
            Application.SetUnhandledExceptionMode( UnhandledExceptionMode.ThrowException );
            ApplicationConfiguration.Initialize( );
            bool menu = !args.Any( a => a.StartsWith( "--scenario=" ) || a.StartsWith( "--ships=" ) || a.StartsWith( "--frames=" ) ||
                a is "--skirmish" or "--view-test" or "--resize-test" or "--galaxy" );
            settings.AudioTest = args.Contains( "--audio-test" );
            settings.ShowMenu = menu || args.Contains( "--menu-test" ) || settings.AudioTest;
            settings.MenuTest = args.Contains( "--menu-test" );
            return Run( args, settings );
        } catch ( Exception error ) {
            Console.Error.WriteLine( error );
            return 1;
        }
    }

    private static int Run( string[] args, GameSettings settings ) {
        int ticks = int.Parse( Option( args, "--benchmark-ticks=", "0" ) );
        ArgumentOutOfRangeException.ThrowIfNegative( ticks );
        int ships = int.Parse( Option( args, "--ships=", FleetSimulation.DefaultShips.ToString( ) ) );
        uint seed = uint.Parse( Option( args, "--seed=", "37" ) );
        bool frontier = ticks == 0 && !args.Contains( "--skirmish" ) &&
            !args.Any( arg => arg.StartsWith( "--ships=", StringComparison.Ordinal ) );
        FleetScenario? scenario = frontier ? ScenarioCatalog.Load( Option( args, "--scenario=", "frontier" ) ) : null;
        if ( frontier ) { _ = ResearchCatalog.Current; GameCatalog.Validate( ); }
        // One scheduler for the process. Every system the campaign opens shares it (see FleetCampaign.System).
        var scheduler = new ThreadPoolWorkScheduler( );
        var fleet = new FleetSimulation( ships, seed, rivalPatrol: ticks == 0, battle: ticks == 0 && (scenario?.Raids ?? true), frontier: frontier ) {
            Scheduler = scheduler
        };
        if ( scenario is not null && !settings.ShowMenu ) fleet.StartScenario( scenario );
        if ( ticks > 0 ) {
            Benchmark( fleet, ticks );
            return 0;
        }

        int frameLimit = settings.MenuTest ? 12 : int.Parse( Option( args, "--frames=", "0" ) );
        ArgumentOutOfRangeException.ThrowIfNegative( frameLimit );
        bool resizeTest = args.Contains( "--resize-test" );
        if ( resizeTest && frameLimit is > 0 and < 6 )
            throw new ArgumentException( "Resize qualification requires at least six frames." );
        if ( resizeTest && frameLimit == 0 ) frameLimit = 6;
        bool viewTest = args.Contains( "--view-test" );
        if ( viewTest && (!frontier || frameLimit is > 0 and < 14) )
            throw new ArgumentException( "View qualification requires the Frontier scenario and at least fourteen frames." );
        if ( viewTest ) {
            CampaignQualification.Run( );
            if ( frameLimit == 0 ) frameLimit = 16;
        }
        int trafficCount = frontier ? 0 : int.Parse( Option( args, "--traffic=", "0" ) );
        int debrisCount = int.Parse( Option( args, "--debris=", ComputeTraffic.DefaultDebris.ToString( ) ) );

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
        var result = Present( device, assets, audio, fleet, seed, frameLimit, resizeTest, viewTest, settings, args.Contains( "--galaxy" ), scenario );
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

    // Wires the app together and runs the window. PlayerState holds what the player is doing; the screens draw it; InputRouter
    // turns window input into PlayerState changes; WindowQualification scripts the test runs. Each frame AppHost picks the
    // screen for the current GameFlow state, and FrameView carries what was drawn back to input for picking.
    private static DesktopRunResult Present( GraphicsDevice device, SceneAssets assets, FleetAudio audio, FleetSimulation initial, uint seed,
        int frameLimit, bool resizeTest, bool viewTest, GameSettings settings, bool startGalaxy, FleetScenario? scenario ) {
        var player = new PlayerState( initial, new FleetCampaign( initial, seed ), scenario, audio, startGalaxy || viewTest );
        var view = new FrameView( SystemView.StationSlots );
        var hud = new FleetHud( assets.Atlas, assets.Icons );
        var display = new FullscreenToggle( );
        var camera = new SystemCamera( initial );
        var work = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size( 1600, 900 );
        var windowSize = new Size( Math.Max( 320, work.Width - 20 ), Math.Max( 240, work.Height - 52 ) );
        using var catalogs = FleetContent.Read( "scenarios", "scenarios" );
        var choices = catalogs.RootElement.GetProperty( "scenarios" ).EnumerateArray( ).Select( row => new ScenarioChoice(
            Id: row.GetProperty( "id" ).GetString( )!, Name: row.GetProperty( "name" ).GetString( )!.ToUpperInvariant( ),
            Description: row.TryGetProperty( "description", out var text ) ? text.GetString( )!.ToUpperInvariant( ) : "EXPLORE SOL AND ESTABLISH AN INTERSTELLAR COLONY." ) )
            .Append( new( "", "FLEET SKIRMISH", "COMMAND A FLEET IN A CONTESTED SYSTEM." ) ).ToArray();
        int firstScenario = Math.Max( 0, Array.FindIndex( choices, entry => entry.Id == (settings.MenuTest ? "assembly" : "frontier") ) );
        var flow = new GameFlow( choices, firstScenario, settings.ShowMenu );
        var archive = new ResearchDesk();
        var names = new RenameDialogs( player, flow );
        var menus = new MenuScreen( flow, audio, display, player, names, hud, assets, view );
        var input = new InputRouter( flow, audio, display, hud, archive, camera, player, view, menus, names );
        var system = new SystemView( assets, hud, player, view, camera, input, initial.Capacity );
        var flight = new FlightScreen( player, view, hud, assets, input, system );
        var host = new AppHost( flow, audio, player, view, assets.Traffic, assets.Tactics, seed, menus, new ArchiveScreen( archive, hud, assets, view ), flight );
        var qualification = new WindowQualification( settings, resizeTest, viewTest, flow, audio, display, hud, archive, camera, player, view, menus, names );

        var run = DesktopGame.Run( device, new( ) {
            Title = "DXSharp · Fleet Battler", EnableDepth = true, FramesInFlight = assets.ShipUploads.Length, FrameLimit = frameLimit,
            ClientSize = viewTest ? new Size( 780, 490 ) : windowSize, ClearColor = new( 0.017f, 0.025f, 0.048f, 1 )
        }, host.Draw, ( window, result ) => {
            if ( result.Frames == 1 ) {
                if ( settings.Fullscreen ) display.Toggle( window );
                window.KeyPreview = true;
                input.Attach( window );
            }
            qualification.AfterFrame( window, result );
        } );
        qualification.Finish( host.FrameSlotsUsed, flight );
        return run;
    }

    private static void Benchmark( FleetSimulation fleet, int ticks ) {
        var instances = new ShipInstance[fleet.Count];
        fleet.Move( 0, Vector2.Zero );
        for ( int squad = 1; squad < fleet.SquadCount; ++squad ) fleet.Move( squad, Vector2.Zero );
        for ( int i = 0; i < 128; ++i ) {
            fleet.Step( );
            fleet.FillInstances( instances, new( 0 ) );
        }

        long elapsedStep = 0, elapsedPack = 0;
        long allocated = GC.GetAllocatedBytesForCurrentThread( );
        for ( int i = 0; i < ticks; ++i ) {
            // Reverse the target periodically so long runs keep exercising movement.
            if ( i % 60 == 0 ) {
                float offset = (i / 60 & 1) == 0 ? fleet.BoardRadius * 0.4f : -fleet.BoardRadius * 0.4f;
                for ( int squad = 0; squad < fleet.SquadCount; ++squad ) {
                    float target = (squad & 1) == 0 ? offset : -offset;
                    fleet.Move( squad, new( target, target ) );
                }
            }
            long start = Stopwatch.GetTimestamp( );
            fleet.Step( );
            long packed = Stopwatch.GetTimestamp( );
            fleet.FillInstances( instances, new( 0 ) );
            elapsedStep += packed - start;
            elapsedPack += Stopwatch.GetTimestamp( ) - packed;
        }
        allocated = GC.GetAllocatedBytesForCurrentThread( ) - allocated;
        double microseconds = 1_000_000.0 / (Stopwatch.Frequency * (double)ticks);
        Console.WriteLine( $"{fleet.Count:N0} ships, {ticks:N0} ticks, simulation {elapsedStep * microseconds:F2} µs/tick, packing {elapsedPack * microseconds:F2} µs/tick." );
        Console.WriteLine( $"{allocated:N0} thread-allocated bytes, {fleet.Count * FleetDraw.InstanceStride:N0} instance bytes per frame, state {fleet.StateHash( ):X16}." );
    }

    private static string Option( string[] args, string prefix, string fallback ) =>
        args.FirstOrDefault( x => x.StartsWith( prefix, StringComparison.Ordinal ) )?[prefix.Length..] ?? fallback;
}
