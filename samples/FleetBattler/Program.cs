using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Assets;
using DXSharp.Framework.Desktop;
using DXSharp.Graphics;
using DXSharp.Shaders;
using DXSharp.Samples;
using FleetBattler.Engine;

namespace FleetBattler;

internal static class Program {
    [DllImport( "user32.dll", EntryPoint = "SendMessageW" )]
    private static extern nint SendWindowMessage( nint window, uint message, nuint buttons, nint coordinate );

    private const uint MouseMoveMessage = 0x0200, LeftDownMessage = 0x0201, LeftUpMessage = 0x0202;
    private const int StationSlots = 1 + FleetSimulation.FacilityCount * (CelestialSystem.BodyCount - 1);
    private const int EffectSlots = FleetSimulation.EffectCapacity + BattleDraw.RouteCapacity +
        BattleDraw.SolarTrackCapacity + BattleDraw.SiteEffectCapacity + FleetSimulation.FrontierRepairCapacity + 1;

    [STAThread]
    public static int Main( string[] args ) {
        try {
            FleetContent.Configure( args.Where( arg => arg.StartsWith( "--mod=", StringComparison.Ordinal ) ).Select( arg => arg[6..] ) );
            var settings = new GameSettings { Muted = args.Contains( "--mute" ), Fullscreen = args.Contains( "--fullscreen" ) };
            if ( args.Contains( "--validate-content" ) ) {
                _ = ScenarioCatalog.Load( Option( args, "--scenario=", "frontier" ) );
                _ = ResearchCatalog.Current;
                _ = SolarCatalog.Get( 0 );
                GameCatalog.Validate( );
                foreach ( var file in HullModel.Read( args ).Select( model => model.File ).Distinct( ) ) _ = GltfModel.Load( file );
                Console.WriteLine( $"PASS: scenarios, lore, events, {ResearchCatalog.Current.Count} projects and hull models loaded." );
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
            QualifyCampaign();
            if ( frameLimit == 0 ) frameLimit = 15;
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
        using var root = device.CreateTextureRootSignature( FleetDraw.MaterialConstants, linearWrap: true );
        using var pipeline = FleetDraw.CreatePipeline( device, root, compiler, depthEnabled: true );
        using var thrustRoot = device.CreateGraphicsConstantsRootSignature( FleetDraw.ThrusterConstants );
        using var thrust = FleetDraw.CreateThrusters( device, thrustRoot, compiler );
        using var battleRoot = device.CreateGraphicsConstantsRootSignature( BattleDraw.ConstantCount );
        using var effects = BattleDraw.CreateEffects( device, battleRoot, compiler );
        using var markers = BattleDraw.CreateMarkers( device, battleRoot, compiler );
        using var traffic = new ComputeTraffic( device, compiler, trafficCount, debrisCount );
        using var audio = new FleetAudio( settings.Muted );
        using var spaceRoot = device.CreateTextureRootSignature( SpaceDraw.Constants, linearWrap: true );
        using var space = SpaceDraw.CreatePipeline( device, spaceRoot, compiler );
        using var hudRoot = device.CreateTextureRootSignature( 4, linearWrap: true );
        using var hud = FleetHud.CreatePipeline( device, hudRoot, compiler );
        using var first = device.CreateBuffer( (ulong)(Math.Max( fleet.Capacity, 320 ) + StationSlots + 1) * FleetDraw.InstanceStride, BufferMemory.Upload );
        using var second = device.CreateBuffer( (ulong)(Math.Max( fleet.Capacity, 320 ) + StationSlots + 1) * FleetDraw.InstanceStride, BufferMemory.Upload );
        using var firstHud = device.CreateBuffer( FleetHud.BufferBytes, BufferMemory.Upload );
        using var secondHud = device.CreateBuffer( FleetHud.BufferBytes, BufferMemory.Upload );
        using var firstEffects = device.CreateBuffer( EffectSlots * BattleDraw.EffectStride, BufferMemory.Upload );
        using var secondEffects = device.CreateBuffer( EffectSlots * BattleDraw.EffectStride, BufferMemory.Upload );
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
        using var menuArt = FleetHud.LoadMenuArtwork( device, commands );
        using var atlas = FleetHud.LoadAtlas( device, commands );
        using var particles = new SpaceParticles( device, commands, compiler, 2 );
        commands.Close( );
        queue.Wait( queue.Submit( commands ) );

        var result = Present( device, pipeline, thrust, space, moon, moonPath is not null, atlas, menuArt, hud, effects, markers, traffic, audio, bloom, particles, fleet, seed,
            hullMeshes, freighters, relay, habitats, receiver, [first, second], [firstHud, secondHud], [firstEffects, secondEffects],
            frameLimit, resizeTest, viewTest, settings, args.Contains( "--galaxy" ), scenario );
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

    private static void QualifyCampaign() {
        var assembly = new FleetSimulation( FleetSimulation.DefaultShips, 37, frontier: true, battle: false );
        assembly.StartScenario( ScenarioCatalog.Load( "assembly" ) );
        var damaged = new ExpeditionHull( HullRole.Corvette, default, 20, 0, 0, FleetStance.Passive, "SERVICE TEST" );
        int first = assembly.Count;
        assembly.ReceiveTravelHulls( [damaged, damaged], default, survey: false );
        if ( !assembly.OrderService( first, ServiceOrder.Repair ) || !assembly.OrderService( first + 1, ServiceOrder.Repair ) )
            throw new InvalidOperationException( "Repair qualification could not select the precommissioned yard." );
        for ( int tick = 0; tick < 1800 && assembly.CompletedServices < 2; ++tick ) {
            assembly.Step();
            for ( int ship = first; ship <= first + 1; ++ship ) {
                var position = assembly.Positions[ship];
                if ( !float.IsFinite( position.X ) || !float.IsFinite( position.Y ) )
                    throw new InvalidOperationException( "A repair berth produced a non-finite ship position." );
            }
        }
        if ( assembly.CompletedServices != 2 ) throw new InvalidOperationException( "Both corvettes must finish repairs." );

        var frontier = new FleetSimulation( FleetSimulation.DefaultShips, 37, frontier: true, battle: false );
        frontier.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var campaign = new FleetCampaign( frontier, 37 );
        if ( campaign.TravelBlock( frontier, FleetSimulation.Proxima, [true, false, false], false ) != "RESEARCH PULSED FUSION IN SOL" )
            throw new InvalidOperationException( "The galaxy map bypassed the first-crossing prerequisites." );
        frontier.Step();
        var proxima = campaign.System( FleetSimulation.Proxima );
        var scout = new ExpeditionHull( HullRole.Scout, default, 50, 0, 0, FleetStance.Passive, "CHARTER TEST" );
        int solOre = frontier.Ore;
        if ( !proxima.Receive( new( FleetSimulation.Proxima, frontier.Tick, [scout], new( 45, 20 ) ), frontier.Tick ) ||
             proxima.WorldTick != frontier.WorldTick || proxima.Ore != 45 || frontier.Ore != solOre ||
             proxima.RequiresDrive( CelestialSystem.OuterBelt ) || !frontier.RequiresDrive( CelestialSystem.OuterBelt ) ||
             !proxima.BeginSurvey( new( proxima.FirstPlayerSquad() ), CelestialSystem.OuterBelt ) )
            throw new InvalidOperationException( "The arriving scout must be able to survey Proxima's outer belt without Sol's drive unlock." );
        frontier.PlayerFaction.Unlock( ResearchTopic.Drive );
        if ( !proxima.DriveUpgrade ) throw new InvalidOperationException( "Completed technology must be available to the faction in Proxima." );
        proxima.ReceiveTravelHulls( [new( HullRole.Colony, default, 50, 0, 0, FleetStance.Passive, "COLONY TEST" )], default, survey: false );
        if ( proxima.FindColonyShip( FleetSimulation.Homeworld, [] ) is null )
            throw new InvalidOperationException( "An orbiting colony ship must be offered without selecting a hull." );

        var stagingFleet = new FleetSimulation( FleetSimulation.DefaultShips, 37, frontier: true, battle: false );
        var staging = ScenarioCatalog.Load( "frontier" ) with { StartingSites = [PlanetFacility.Yard], Stores = new( 200, 200 ) };
        stagingFleet.StartScenario( staging );
        stagingFleet.PlayerFaction.Unlock( ResearchTopic.Fusion );
        var crew = new CommandSelection( stagingFleet.Capacity );
        if ( stagingFleet.SelectExpedition( crew ) != 2 || stagingFleet.Depart( crew.Ships, stagingFleet.Tick ) is not { Hulls.Length: 2 } )
            throw new InvalidOperationException( "A commissioned yard, fusion, and ready expedition pair must unlock the first crossing." );
        int favorable = 0;
        for ( int system = CelestialSystem.AuthoredCount; system < CelestialSystem.SystemCount; ++system )
            if ( Exoplanets.Get( system ).Habitability >= 70 ) ++favorable;
        var alienSystem = campaign.System( 126 );
        alienSystem.ReceiveTravelHulls( [new( HullRole.Scout, default, 50, 0, 0, FleetStance.Passive, "CHARTER TEST" )], default, survey: false );
        if ( CelestialSystem.MapPositions.Length != 128 || favorable is < 1 or > 10 || alienSystem.FactionCount( FactionId.Asteri ) != 2 )
            throw new InvalidOperationException( $"Procedural galaxy qualification failed with {favorable} favorable worlds." );
        float earth = SolarCatalog.SpinRadians( 360, 1, SolarCatalog.Get( 1 ).RotationHours );
        float venus = SolarCatalog.SpinRadians( 360, 1, SolarCatalog.Get( 6 ).RotationHours );
        if ( earth is < 1.55f or > 1.65f || venus >= 0 || SolarCatalog.SpinRadians( 360, 1, 0 ) != 0 )
            throw new InvalidOperationException( "Expected sidereal Earth rotation, retrograde Venus, and a fixed surface at zero hours." );
        var route = new GalaxyRoute( 0, FleetSimulation.Proxima, "", "RESEARCH PULSED FUSION", 0 );
        var chart = GalaxyView.Overview.ZoomAt( new( .54f, .48f ), 2 ).Pan( new( .05f, -.04f ) );
        var hulls = new int[CelestialSystem.SystemCount];
        bool picked = false;
        for ( int i = CelestialSystem.AuthoredCount; i < CelestialSystem.SystemCount && !picked; ++i ) {
            var node = FleetHud.GalaxyNodePixel( i, 1280, 800, true, chart );
            picked = FleetHud.HitGalaxy( node, 1280, 800, true, hulls, route, chart: chart ) == new GalaxyHit( GalaxyAction.Star, i );
        }
        if ( !picked ) throw new InvalidOperationException( "Generated star markers must remain selectable after map zoom and pan." );
        Console.WriteLine( $"PASS: Two corvettes repaired, 128 systems charted, {favorable} favorable generated worlds, first contact spawned." );
    }

    // Builds the player, view, menu and input objects, then runs the window: each frame draws the menu, the galaxy chart
    // or the system view from PlayerState and records what it drew in FrameView for input to pick against.
    private static DesktopRunResult Present( GraphicsDevice device, PipelineState pipeline, PipelineState thrust, PipelineState space, SampledTexture2D moon, bool useMoonMap,
        SampledTexture2D atlas, SampledTexture2D menuArt, PipelineState hudPipeline, PipelineState effectsPipeline, PipelineState markers, ComputeTraffic traffic, FleetAudio audio, SceneBloom bloom, SpaceParticles particles,
        FleetSimulation initial, uint seed, HullMeshes hullMeshes, StaticMeshSet freighters, StaticMeshSet relay, StaticMeshSet habitats, StaticMeshSet? receiver,
        GpuResource[] uploads, GpuResource[] hudUploads, GpuResource[] effectsUploads, int frameLimit, bool resizeTest, bool viewTest, GameSettings settings, bool startGalaxy, FleetScenario? scenario ) {
        var player = new PlayerState( initial, new FleetCampaign( initial, seed ), scenario, audio, startGalaxy || viewTest );
        var view = new FrameView( StationSlots );
        var instances = new ShipInstance[Math.Max( initial.Capacity, 320 ) + StationSlots + 1];
        var habitatInstances = new ShipInstance[CelestialSystem.BodyCount * 2];
        var hud = new FleetHud( atlas );
        var display = new FullscreenToggle( );
        var effects = new BattleEffect[EffectSlots];
        var systemsVisited = new HashSet<int>();
        bool sawGalaxy = false;
        int slotsUsed = 0;
        var camera = new SystemCamera( initial );
        var work = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size( 1600, 900 );
        var windowSize = new Size( Math.Max( 320, work.Width - 20 ), Math.Max( 240, work.Height - 52 ) );
        using var catalogs = FleetContent.Read( "scenarios", "scenarios" );
        var choices = catalogs.RootElement.GetProperty( "scenarios" ).EnumerateArray( ).Select( row => new ScenarioChoice(
            Id: row.GetProperty( "id" ).GetString( )!, Name: row.GetProperty( "name" ).GetString( )!.ToUpperInvariant( ),
            Description: row.TryGetProperty( "description", out var text ) ? text.GetString( )!.ToUpperInvariant( ) : "EXPLORE SOL AND ESTABLISH AN INTERSTELLAR COLONY." ) )
            .Append( new( "", "FLEET SKIRMISH", "COMMAND A FLEET IN A CONTESTED SYSTEM." ) ).ToArray();
        long audioTestDeadline = Environment.TickCount64 + 35_000;
        TimeSpan? pausePosition = null;
        int firstScenario = Math.Max( 0, Array.FindIndex( choices, entry => entry.Id == (settings.MenuTest ? "assembly" : "frontier") ) );
        var flow = new GameFlow( choices, firstScenario, settings.ShowMenu );
        var archive = new ResearchDesk();
        var names = new RenameDialogs( player, flow );
        var menus = new MenuScreen( flow, audio, display, player, names );
        var input = new InputRouter( flow, audio, display, hud, archive, camera, player, view, menus, names );

        void StartCampaign() {
            var choice = flow.Scenario;
            scenario = choice.Skirmish ? null : ScenarioCatalog.Load( choice.Id );
            var home = new FleetSimulation( FleetSimulation.DefaultShips, seed, rivalPatrol: true,
                battle: scenario?.Raids ?? true, frontier: !choice.Skirmish ) { Scheduler = player.Home.Scheduler };
            if ( scenario is not null ) home.StartScenario( scenario );
            home.PlayerFaction.Name = player.FactionName;
            var campaign = new FleetCampaign( home, seed );
            traffic.Reset();
            player.Restart( home, campaign, scenario );
            flow.FinishLoading();
        }

        var run = DesktopGame.Run( device, new( ) {
            Title = "DXSharp · Fleet Battler", EnableDepth = true, FramesInFlight = uploads.Length, FrameLimit = frameLimit,
            ClientSize = viewTest ? new Size( 780, 490 ) : windowSize, ClearColor = new( 0.017f, 0.025f, 0.048f, 1 )
        }, frame => {
            var viewport = view.Viewport = frame.Size;
            var fleet = player.Fleet;
            var selection = player.Selection;
            slotsUsed |= 1 << frame.FrameSlotIndex;
            var hudUpload = hudUploads[frame.FrameSlotIndex];
            audio.SetSituation( fleet.SystemIndex, player.Galaxy, fleet.MusicContact(), fleet.Won,
                title: flow.IsTitle );
            if ( flow.Screen == GameScreen.ResearchArchive ) {
                hud.ResearchStation( archive, null, viewport.Width, viewport.Height, frame.Commands, hudPipeline, hudUpload );
                return;
            }
            if ( flow.Screen != GameScreen.Flight ) {
                bool pause = flow.Screen == GameScreen.PauseMenu;
                hud.DrawMenu( frame.Commands, hudPipeline, hudUpload, menuArt, viewport.Width, viewport.Height, flow.Screen,
                    pause ? scenario?.Name ?? "SKIRMISH" : flow.Scenario.Name,
                    pause ? "RETURN TO FLIGHT OR ADJUST DISPLAY AND SOUND." : flow.Scenario.Description,
                    menus.Labels( ), flow.Focus, menus.Quote );
                if ( flow.Screen == GameScreen.Loading ) StartCampaign();
                return;
            }
            float elapsed = player.Clock.Advance( player.Home.Frontier ? player.Home : fleet, frame.Elapsed.TotalSeconds, player.Speed, player.Paused || player.Briefings.Count > 0, player.Campaign.Advance );
            player.QueueCampaignBriefings( );
            float interpolation = view.Interpolation = player.Clock.Interpolation;
            if ( !player.Galaxy ) systemsVisited.Add( fleet.SystemIndex );
            player.Alerts.Update( );
            if ( player.Galaxy ) {
                sawGalaxy = true;
                SpaceDraw.RecordGalaxy( frame.Commands, space, moon, viewport.Width, viewport.Height, fleet.Frontier, player.GalaxyView );
                player.UpdateGalaxyHulls( );
                selection.Prune( fleet );
                var route = player.RouteView();
                var hoverHit = input.Mouse is { } chartCursor && player.CurrentBriefing() is null ? FleetHud.HitGalaxy( new( chartCursor.X, chartCursor.Y ),
                    viewport.Width, viewport.Height, fleet.Frontier, player.GalaxyHulls, route, player.GalaxyRoster ? fleet : null, player.RosterPage, player.GalaxyView ) : default;
                hud.RecordGalaxy( frame.Commands, hudPipeline, hudUpload, fleet.SystemIndex, viewport.Width, viewport.Height,
                    fleet.Frontier, player.Home.AstrometryUpgrade, player.GalaxyHulls, route, player.Home.Frontier ? player.Home.Tick : fleet.Tick, player.Speed, player.Paused, player.CurrentBriefing( ), player.GalaxyRoster ? fleet : null, selection, player.RosterPage, player.Campaign.Transfers, player.Notices, Environment.TickCount64, player.Campaign, player.GalaxyView, hoverHit.Action == GalaxyAction.Star ? hoverHit.System : -1 );
                return;
            }

            selection.Prune( fleet );
            var unit = selection.SurveyUnit( fleet );
            var selected = unit ?? selection.Focus( fleet );
            float radius = fleet.BoardRadius;
            float aspect = (float)viewport.Width / viewport.Height;
            float seconds = (float)Math.Clamp( frame.Elapsed.TotalSeconds, 0, .1 );
            camera.Update( fleet, interpolation, seconds );
            var cameraFrame = camera.Frame( radius, aspect );
            float halfHeight = cameraFrame.HalfHeight;
            var viewProjection = view.ViewProjection = cameraFrame.ViewProjection;
            var inverseViewProjection = view.InverseViewProjection = cameraFrame.InverseViewProjection;
            view.Navigator = fleet.Frontier && !fleet.ChartOnly && fleet.Bodies.Length > 1
                ? SystemNavigator.Resolve( fleet, camera.TrackedBody, camera.ViewFocus, interpolation ) : null;
            for ( int i = 0; i < fleet.Bodies.Length; ++i )
                view.ScreenBodies[i] = CelestialSystem.Project( fleet.VisualBody( i, interpolation ), radius, viewProjection, viewport.Width, viewport.Height, halfHeight,
                    fleet.Frontier ? CelestialSystem.FrontierBodyDisplayScale : 1, CelestialSystem.MinBodyPixels( fleet.Solar ) );

            float visualTime = ComputeTraffic.RenderTime( fleet.WorldTick, interpolation );
            particles.Begin( view.ScreenBodies[0], viewport, visualTime );
            var stellarCenter = fleet.VisualBody( 0, interpolation ).Center;
            bool computeActive = traffic.ShipCount != 0 || traffic.DebrisCount != 0;
            if ( computeActive ) traffic.RecordCompute( frame.Commands, fleet, elapsed, interpolation, frame.FrameSlotIndex );
            SpaceDraw.Record( frame.Commands, space, moon, useMoonMap, fleet, selected, viewProjection, inverseViewProjection,
                viewport.Width, viewport.Height, halfHeight, showSelection: unit is not null, interpolation: interpolation );
            if ( computeActive ) {
                traffic.RecordDebris( frame.Commands, viewProjection, viewport.Width, viewport.Height, halfHeight );
                if ( !fleet.Frontier && fleet.CanSeeContacts )
                    traffic.RecordFreighters( frame.Commands, pipeline, freighters, viewProjection, viewport.Height / (2 * halfHeight), stellarCenter );
                traffic.Finish( frame.Commands );
            }

            var active = instances.AsSpan( 0, fleet.CanSeeContacts ? fleet.ActiveCount : 0 );
            Span<int> roleCounts = stackalloc int[hullMeshes.RoleCount];
            if ( !active.IsEmpty ) fleet.FillInstances( active, selected, selection.Ships, interpolation: interpolation, roleCounts: roleCounts );
            view.SiteCount = 0;
            int stationStart = active.Length;
            int nextStation = stationStart, habitatCount = 0;
            ShipInstance? receiverInstance = null;
            if ( !fleet.Frontier ) {
                Vector4 relayTint = fleet.Owner == 0 ? new( 0.48f, 1.5f, 1.8f, 1 ) : fleet.Owner == 1
                    ? new( 2.1f, 0.91f, 0.5f, 1 ) : Vector4.One;
                instances[nextStation++] = new( fleet.Site, Vector2.UnitX, relayTint );
            }
            Vector2? yardPixel = null;
            for ( int body = 1; body < fleet.Bodies.Length; ++body ) {
                if ( !fleet.Frontier ) {
                    if ( fleet.YardAt( body ) < 0 ) continue;
                    var yard = fleet.SitePosition( body, PlanetFacility.Yard, interpolation );
                    yardPixel = CommandSelection.Project( yard, viewProjection, new( viewport.Width, viewport.Height ) );
                    AddStation( yard, 0.77f, fleet.YardAt( body ), FleetSimulation.YardDuration, new( 1.8f, 1.42f, 0.57f, 1 ) );
                    continue;
                }
                foreach ( var facility in FleetSimulation.Facilities ) RecordSite( body, facility );
            }

            void RecordSite( int body, PlanetFacility facility ) {
                int remaining = fleet.SiteRemaining( body, facility );
                bool yard = facility == PlanetFacility.Yard && fleet.CanOpenYard( body );
                if ( FleetSimulation.Facility( facility ).Layer == SiteLayer.Surface || remaining < 0 && !yard ) return;
                var position = fleet.SitePosition( body, facility, interpolation );
                var pixel = CommandSelection.Project( position, viewProjection, new( viewport.Width, viewport.Height ) );
                int duration = fleet.ConstructionDuration( facility );
                int shipRemaining = yard ? fleet.ShipRemaining( body ) : 0;
                bool producing = shipRemaining > 0;
                view.ScreenSites[view.SiteCount++] = new( pixel, body, facility, producing ? shipRemaining : remaining,
                    producing ? fleet.YardQueue( body )[0].Duration : duration, producing );
                var (size, tint) = facility switch {
                    PlanetFacility.Yard => (0.77f, new Vector4( 1.8f, 1.42f, 0.57f, 1 )),
                    PlanetFacility.Mine or PlanetFacility.Skimmer => (0.50f, new Vector4( 1.8f, 1.12f, 0.47f, 1 )),
                    PlanetFacility.Lab or PlanetFacility.Observatory => (0.46f, new Vector4( 0.57f, 1.3f, 1.8f, 1 )),
                    PlanetFacility.Solar => (0.52f, new Vector4( 1.25f, 1.54f, 2f, 1 )),
                    _ => (0.55f, new Vector4( 0.63f, 1.9f, 1.35f, 1 ))
                };
                if ( !fleet.SiteEnRoute( body, facility ) || yard ) {
                    if ( receiver is not null && fleet.SystemIndex == FleetSimulation.Proxima &&
                         body == FleetSimulation.Homeworld && facility == PlanetFacility.Lab )
                        receiverInstance = Station( position, 1, remaining, duration, Vector4.One );
                    else if ( facility == PlanetFacility.Soletta )
                        habitatInstances[habitatCount++] = Station( position, 2.72f, remaining, duration, new( 1.18f, .92f, .62f, 1 ) );
                    else if ( facility == PlanetFacility.Habitat )
                        habitatInstances[habitatCount++] = Station( position, 1.18f, remaining, duration, new( 1.15f, 1.37f, 1.85f, 1 ) );
                    else AddStation( position, size, Math.Max( 0, remaining ), duration, tint );
                }
            }
            var upload = uploads[frame.FrameSlotIndex];
            habitatInstances.AsSpan( 0, habitatCount ).CopyTo( instances.AsSpan( nextStation ) );
            int receiverStart = nextStation + habitatCount;
            if ( receiverInstance is { } station ) instances[receiverStart] = station;
            upload.Write<ShipInstance>( instances.AsSpan( 0, receiverStart + (receiverInstance.HasValue ? 1 : 0) ) );
            FleetDraw.Record( frame.Commands, pipeline, relay, upload, (uint)(nextStation - stationStart), viewProjection, (uint)stationStart, stellarCenter );
            FleetDraw.Record( frame.Commands, pipeline, habitats, upload, (uint)habitatCount, viewProjection, (uint)nextStation, stellarCenter );
            if ( receiverInstance.HasValue )
                FleetDraw.Record( frame.Commands, pipeline, receiver!, upload, 1, viewProjection, (uint)receiverStart, stellarCenter );

            void AddStation( Vector2 position, float size, int remaining, int duration, Vector4 tint ) =>
                instances[nextStation++] = Station( position, size, remaining, duration, tint );

            static ShipInstance Station( Vector2 position, float size, int remaining, int duration, Vector4 tint ) {
                float progress = 1 - Math.Clamp( (float)remaining / duration, 0, 1 );
                return new( position, Vector2.UnitY, remaining > 0 ? new( 0.91f, 0.68f, 0.32f, 1 ) : tint,
                    new( 0, 0, size * (0.38f + 0.62f * progress), remaining > 0 ? -1 : 0 ) );
            }
            if ( !active.IsEmpty ) {
                uint firstInstance = 0;
                for ( int role = 0; role < roleCounts.Length; ++role ) {
                    uint count = (uint)roleCounts[role];
                    if ( count == 0 ) continue;
                    FleetDraw.Record( frame.Commands, pipeline, hullMeshes[role], upload, count, viewProjection, firstInstance, stellarCenter );
                    FleetDraw.RecordThrusters( frame.Commands, thrust, upload, count, viewProjection,
                        (float)(fleet.Tick * FleetSimulation.StepSeconds), firstInstance, hullMeshes.Emitters( role ) );
                    particles.Exhaust( active.Slice( (int)firstInstance, (int)count ), hullMeshes.Emitters( role ), viewProjection,
                        viewport, viewport.Height / (2 * halfHeight), visualTime );
                    firstInstance += count;
                }
            }
            int pulseCount = fleet.FillEffects( effects.AsSpan( 0, FleetSimulation.EffectCapacity ) );
            if ( fleet.Frontier && selection.Primary >= 0 ) {
                int primary = selection.Primary;
                var navigator = unit ?? new FleetSelection( fleet.SquadronOf( primary ), primary );
                pulseCount += BattleDraw.FillRoute( fleet, navigator, effects.AsSpan( pulseCount ), interpolation );
            }
            if ( fleet.Frontier ) {
                float workTime = (fleet.Tick - 1 + interpolation) * (float)FleetSimulation.StepSeconds;
                for ( int body = 1; body < fleet.Bodies.Length; ++body ) {
                    foreach ( var facility in FleetSimulation.Facilities )
                        if ( fleet.SiteWorker( body, facility ) is { } worker && !fleet.SiteEnRoute( body, facility ) )
                            WorkBeam( fleet.VisualCenter( worker, interpolation ), fleet.SitePosition( body, facility, interpolation ), 0 );
                    if ( fleet.ShipRemaining( body ) > 0 ) {
                        var yard = fleet.SitePosition( body, PlanetFacility.Yard, interpolation );
                        var (sine, cosine) = MathF.SinCos( workTime * 2 );
                        WorkBeam( yard, yard + new Vector2( cosine, sine ) * 3, 0 );
                    }
                    if ( fleet.Planet( body ).SurveyUnit is { } scout && fleet.SurveyWorking( body ) ) {
                        var from = fleet.VisualCenter( scout, interpolation );
                        var target = fleet.VisualBody( body, interpolation );
                        var delta = target.Center - from;
                        var sweepAxis = delta.LengthSquared( ) < 1e-6f ? Vector2.UnitX : Vector2.Normalize( new Vector2( -delta.Y, delta.X ) );
                        float sweep = MathF.Sin( workTime * 3.2f ) * target.Radius * 0.63f;
                        WorkBeam( from, target.Center + sweepAxis * (sweep - target.Radius * 0.23f), 0.85f );
                        WorkBeam( from, target.Center + sweepAxis * (sweep + target.Radius * 0.23f), 1 );
                    }
                }

                void WorkBeam( Vector2 from, Vector2 to, float scanner ) =>
                    effects[pulseCount++] = new( new( from.X, from.Y, to.X, to.Y ), new( workTime, 0, 6, scanner ) );
            }
            if ( fleet.ReceiverOnline && receiverInstance is { } transmitter )
                effects[pulseCount++] = BattleDraw.ReceiverSignal( transmitter.Center, fleet.Tick, interpolation );
            if ( fleet.Frontier ) pulseCount += BattleDraw.FillRepairs( fleet, effects.AsSpan( pulseCount ), interpolation );
            pulseCount += BattleDraw.FillSolarTracks( fleet, effects.AsSpan( pulseCount ), interpolation );
            if ( pulseCount != 0 ) {
                var pulses = effectsUploads[frame.FrameSlotIndex];
                pulses.Write<BattleEffect>( effects.AsSpan( 0, pulseCount ) );
                BattleDraw.Record( frame.Commands, effectsPipeline, pulses, (uint)pulseCount, viewProjection,
                    viewport.Width, viewport.Height, halfHeight, effects: true );
            }
            particles.Explosions( effects.AsSpan( 0, pulseCount ), viewProjection, viewport );
            particles.Draw( frame );
            var drag = input.DragBox;
            MapHover hover = default;
            if ( fleet.Frontier && player.Menu is null && !input.Gesturing && input.Mouse is { } pointer &&
                 FleetHud.Hit( new( pointer.X, pointer.Y ), viewport.Width, viewport.Height, fleet, player.Planet, commandTab: player.CommandTab, yardInspector: player.YardInspector, buildCatalog: player.BuildCatalog, hasSelection: selection.Count != 0, dispatch: player.Dispatch, researchBranch: player.ResearchBranch, catalogLayer: player.CatalogLayer, fleetScroll: player.FleetScroll, briefing: player.CurrentBriefing( ), shipDetails: player.ShipDetails, yardPage: player.YardPage ).Action == HudAction.None ) {
                var pixel = new Vector2( pointer.X, pointer.Y );
                var dimensions = new Vector2( viewport.Width, viewport.Height );
                int ship = CommandSelection.Hit( fleet, pixel, viewProjection, dimensions, -1, interpolation );
                if ( ship >= 0 )
                    hover = new( HoverKind.Ship, ship, CommandSelection.Project( fleet.VisualPosition( ship, interpolation ), viewProjection, dimensions ), pixel );
                else if ( view.PickSite( pixel ) is >= 0 and var site )
                    hover = new( HoverKind.Site, site, view.ScreenSites[site].Pixel, pixel );
                else if ( view.PickBody( fleet, pointer ) is >= 0 and var body )
                    hover = new( HoverKind.Body, body, new( view.ScreenBodies[body].X, view.ScreenBodies[body].Y ), pixel );
            }
            Span<Vector2> kuiperLabels = stackalloc Vector2[8];
            if ( fleet.Solar ) {
                float axis = SolarCatalog.Axis( (SolarCatalog.KuiperInnerAu + SolarCatalog.KuiperOuterAu) * 0.5f ) * radius;
                for ( int i = 0; i < kuiperLabels.Length; ++i ) {
                    var (sine, cosine) = MathF.SinCos( i * MathF.Tau / kuiperLabels.Length );
                    kuiperLabels[i] = CommandSelection.Project( new Vector2( cosine, sine ) * axis,
                        viewProjection, new( viewport.Width, viewport.Height ) );
                }
            }
            if ( player.CommandTab == CommandTab.Research && player.CurrentBriefing() is null && !player.Galaxy ) {
                hud.ResearchStation( player.ResearchDesk, fleet, viewport.Width, viewport.Height, frame.Commands, hudPipeline, hudUpload );
                return;
            }
            bloom.Apply( frame, view.ScreenBodies[0] );
            if ( !active.IsEmpty )
                BattleDraw.Record( frame.Commands, markers, upload, (uint)active.Length, viewProjection, viewport.Width, viewport.Height, halfHeight, effects: false );
            hud.Record( frame.Commands, hudPipeline, hudUpload, fleet, selected, viewport.Width, viewport.Height, player.OreShort, view.ScreenBodies.AsSpan( 0, fleet.Bodies.Length ),
                selection.Count, player.Planet, null, drag,
                fleet.Frontier ? null : CommandSelection.Project( fleet.Site, viewProjection, new( viewport.Width, viewport.Height ) ),
                selection.Ships, player.Speed, player.Paused, unit, player.Menu, yardPixel, player.CommandTab, player.Dispatch, view.ScreenSites.AsSpan( 0, view.SiteCount ), hover, player.YardInspector, player.BuildCatalog, player.ResearchBranch, player.CatalogLayer,
                player.Alerts.Banner( Environment.TickCount64 ), player.FleetScroll, player.Designer, player.CurrentBriefing( ), fleet.Solar ? kuiperLabels : default, player.ShipDetails, player.Home.Frontier ? player.Home.Tick : fleet.Tick, player.YardPage,
                input.Mouse is { } cursor ? new Vector2( cursor.X, cursor.Y ) : null, player.Notices, Environment.TickCount64, interpolation: interpolation, navigatorView: view.Navigator,
                depthPerPixel: 2 * halfHeight / viewport.Height / (2 * cameraFrame.EyeDistance + 3.17f * radius - 0.1f) );
            if ( player.CommandTab == CommandTab.Fleet && player.CurrentBriefing() is null && player.Menu is null && !player.Designer.Dragging ) {
                var box = FleetHud.DesignerPreview( viewport.Width, viewport.Height );
                if ( box.W > 0 ) {
                    int role = (int)FleetSimulation.BlueprintRole( player.Designer.Hull );
                    var (center, extent) = hullMeshes.Bounds( role );
                    float angle = (Environment.TickCount64 % 60000) * (MathF.Tau / 60000);
                    var eye = center + extent * new Vector3( 3 * MathF.Sin( angle ), 1.4f, 3 * MathF.Cos( angle ) );
                    float size = 2.1f * extent;
                    var camera = Matrix4x4.CreateLookAt( eye, center, Vector3.UnitY ) *
                        Matrix4x4.CreateOrthographic( size * Math.Max( 1, box.Z / box.W ), size * Math.Max( 1, box.W / box.Z ), extent, 6 * extent );
                    var placement = Matrix4x4.CreateScale( box.Z / viewport.Width, box.W / viewport.Height, 0.00001f ) *
                        Matrix4x4.CreateTranslation( (2*box.X + box.Z)/viewport.Width - 1, 1 - (2*box.Y + box.W)/viewport.Height, 0 );
                    uint slot = (uint)(instances.Length - 1);
                    upload.Write<ShipInstance>( [new( Vector2.Zero, -Vector2.UnitY, Vector4.One, new( 0, 0, 1, 1 ) )],
                        (ulong)slot * FleetDraw.InstanceStride );
                    FleetDraw.Record( frame.Commands, pipeline, hullMeshes[role], upload, 1, camera * placement, slot );
                }
            }
        }, ( window, result ) => {
            if ( result.Frames == 1 ) {
                if ( settings.Fullscreen ) display.Toggle( window );
                window.KeyPreview = true;
                input.Attach( window );
            }
            if ( settings.AudioTest ) {
                if ( Environment.TickCount64 > audioTestDeadline )
                    throw new InvalidOperationException( $"Music did not advance during {flow.Screen}." );
                if ( flow.Screen == GameScreen.MainMenu && audio.MusicPosition > TimeSpan.FromMilliseconds( 500 ) )
                    menus.Activate( window, MenuAction.Launch );
                else if ( flow.Screen == GameScreen.Flight && audio.MusicPosition > TimeSpan.FromMilliseconds( 500 ) ) {
                    pausePosition = audio.MusicPosition;
                    flow.Back();
                } else if ( flow.Screen == GameScreen.PauseMenu && audio.MusicPosition > pausePosition + TimeSpan.FromMilliseconds( 750 ) ) {
                    Console.WriteLine( "PASS: Title music played and the flight soundtrack advanced through pause." );
                    window.Close();
                }
            }
            if ( settings.MenuTest ) {
                switch ( result.Frames ) {
                    case 1: menus.Activate( window, MenuAction.ResearchArchive ); break;
                    case 3:
                        if ( flow.Screen != GameScreen.ResearchArchive || player.Fleet.Tick != 0 )
                            throw new InvalidOperationException( "Browsing the archive must leave the campaign idle." );
                        if ( hud.ResearchStation( archive, null, view.Viewport.Width, view.Viewport.Height,
                             click: FleetHud.ResearchBackPixel( view.Viewport.Width, view.Viewport.Height ) ) ) flow.Back();
                        if ( flow.Screen != GameScreen.MainMenu ) throw new InvalidOperationException( "The archive did not return to the title." );
                        break;
                    case 4: menus.Activate( window, MenuAction.Launch ); break;
                    case 7:
                        if ( flow.Screen != GameScreen.Flight || scenario?.StartingSites.Length == 0 || !player.Fleet.StartResearch( ResearchTopic.Industry ) )
                            throw new InvalidOperationException( "The explicit launch did not start a playable campaign." );
                        flow.Back();
                        break;
                    case 8: menus.Activate( window, MenuAction.Resume ); break;
                    case 9:
                        player.SelectTab( CommandTab.Fleet );
                        player.Designer.Open( player.Fleet, HullBlueprint.Corvette );
                        break;
                    case 10:
                        if ( flow.Screen != GameScreen.Flight || player.CommandTab != CommandTab.Fleet || player.Designer.Hull != HullBlueprint.Corvette )
                            throw new InvalidOperationException( "Designer launch failed." );
                        player.Designer.Click( player.Fleet, new( DesignerControl.Slot, (int)ModuleSlot.Power ) );
                        player.Designer.Click( player.Fleet, new( DesignerControl.Module, 2 ) );
                        player.Designer.Release( new( DesignerControl.Module, 2 ) );
                        player.Designer.Click( player.Fleet, new( DesignerControl.Save ) );
                        if ( player.Fleet.Blueprint( HullBlueprint.Corvette ).Variant( ModuleSlot.Power ) != 2 )
                            throw new InvalidOperationException( "New reactor fit failed to save." );
                        break;
                }
            }
            if ( resizeTest && result.Frames == 2 ) window.ClientSize = new( 800, 520 );
            if ( resizeTest && result.Frames == 4 ) window.ClientSize = new( 710, 575 );
            if ( viewTest ) {
                if ( result.Frames == 2 ) { display.Toggle( window ); player.Enter( 2 ); }
                if ( result.Frames == 4 ) display.Toggle( window );
                if ( result.Frames == 5 ) {
                    player.Enter( 0 );
                    player.Galaxy = player.GalaxyRoster = true;
                }
                if ( result.Frames == 6 ) {
                    player.Enter( 0 );
                    player.OpenYard( FleetSimulation.Homeworld );
                    if ( !player.Fleet.QueueShip( FleetSimulation.Homeworld, HullBlueprint.Miner ) )
                        throw new InvalidOperationException( "View qualification could not place the civilian dock order." );
                }
                if ( result.Frames == 7 ) {
                    player.YardInspector = -1;
                    player.CommandTab = CommandTab.Hidden;
                    float scale = Math.Clamp( MathF.Min( view.Viewport.Height / 500f, view.Viewport.Width / 660f ), 0.8f, 2.5f );
                    ClickWindow( new( (int)(40 * scale), (int)(114 * scale) ) );
                    if ( player.Selection.Count == 0 )
                        throw new InvalidOperationException( "The Fleet Outliner did not select a fleet." );
                    var (start, end) = (new Point( view.Viewport.Width / 2, view.Viewport.Height / 3 ),
                        new Point( view.Viewport.Width / 2 + 24, view.Viewport.Height / 3 + 24 ));
                    SendWindowMessage( window.Handle, LeftDownMessage, 1, EncodePoint( start ) );
                    SendWindowMessage( window.Handle, MouseMoveMessage, 1, EncodePoint( end ) );
                    SendWindowMessage( window.Handle, LeftUpMessage, 0, EncodePoint( end ) );
                    if ( player.Selection.Count != 0 )
                        throw new InvalidOperationException( "World drag could not replace the Fleet Outliner selection." );
                    player.SelectTab( CommandTab.Research );

                    void ClickWindow( Point point ) {
                        SendWindowMessage( window.Handle, LeftDownMessage, 1, EncodePoint( point ) );
                        SendWindowMessage( window.Handle, LeftUpMessage, 0, EncodePoint( point ) );
                    }
                    static nint EncodePoint( Point point ) => (point.Y << 16) | (point.X & 0xffff);
                }
                if ( result.Frames == 8 ) { player.SelectTab( CommandTab.Hidden ); player.BuildCatalog = true; }
                if ( result.Frames == 9 ) {
                    player.BuildCatalog = false;
                    player.SelectTab( CommandTab.Fleet );
                    player.Designer.Open( player.Fleet, HullBlueprint.Frigate );
                }
                if ( result.Frames == 10 ) {
                    var scout = new FleetSelection( player.Fleet.FirstPlayerSquad( ) );
                    if ( !player.Fleet.BeginSurvey( scout, 3 ) )
                        throw new InvalidOperationException( "View qualification could not dispatch the scout." );
                    int scanWindow = player.Fleet.RouteTicks( scout ) + player.Fleet.Planet( 3 ).SurveyRequired + 2;
                    for ( int i = 0; i < scanWindow && !player.Fleet.HasMerchantOffer; ++i ) player.Fleet.Step( );
                    if ( !player.Fleet.HasMerchantOffer ) throw new InvalidOperationException( "View qualification did not reach the merchant offer." );
                    player.Dispatch = player.Fleet.DispatchCount - 1;
                    player.SelectTab( CommandTab.Events );
                }
                if ( result.Frames == 11 ) {
                    player.SelectTab( CommandTab.Hidden );
                    player.Menu = new( new( view.Viewport.Width - 5, view.Viewport.Height - 5 ), 3 );
                }
                if ( result.Frames == 13 ) {
                    player.Galaxy = true;
                    if ( player.PendingStories.FirstOrDefault( s => s.Id == "receiver-cache" ) is { } cache ) {
                        var remote = player.Campaign.System( FleetSimulation.Proxima );
                        var scout = new ExpeditionHull( HullRole.Scout, default, 50, 0, 0, FleetStance.Passive, "SURVEYOR" );
                        if ( player.Campaign.OccupiedSystem( remote.SystemIndex ) is not null ||
                             !remote.Receive( new( remote.SystemIndex, 0, [scout], default ), player.Home.Tick ) )
                            throw new InvalidOperationException( "Proxima stockpile qualification could not establish the expedition." );
                        var homeStores = (player.Home.Ore, player.Home.Energy, player.Home.Science);
                        player.QueueCampaignBriefings();
                        var dispatchOffer = player.Briefings.Single( offer => offer.Text == cache.Briefing );
                        dispatchOffer.Accept!();
                        if ( new ResourceCost( remote.Ore, remote.Energy, remote.Science ) != cache.Accept.Stores ||
                             homeStores != (player.Home.Ore, player.Home.Energy, player.Home.Science) )
                            throw new InvalidOperationException( "The expedition cache must credit Proxima's stockpile only." );
                    }
                    player.Briefings.Enqueue( (new( "EXPEDITION ARRIVED", "PROXIMA / FLIGHT OPERATIONS",
                        "Receiver World is in sensor range.", ContentArt.Receiver, "FOCUS ARRIVAL", "KEEP CURRENT VIEW" ), null, null) );
                }
                if ( result.Frames == 12 ) {
                    player.Menu = null;
                    player.BuildCatalog = true;
                    player.CatalogLayer = SiteLayer.Surface;
                    player.Planet = FleetSimulation.Homeworld;
                    names.Rename( window, forceFleet: false );
                    if ( names.Editor is not { Modal: false, Visible: true } || player.Paused )
                        throw new InvalidOperationException( "Rename qualification did not open a modeless editor with the simulation running." );
                }
                if ( result.Frames == 14 ) {
                    if ( names.Editor is not { Visible: true } || player.Paused )
                        throw new InvalidOperationException( "Rendering did not advance with the rename editor open." );
                    names.Editor.Close( );
                    player.Galaxy = false;
                    player.Briefings.Clear();
                    player.BuildCatalog = false;
                    player.Planet = 0;
                    camera.LookAt( player.Fleet, player.Fleet.Bodies[0].Center );
                    camera.Zoom = .28f;
                    player.Paused = true;
                }
            }
        } );
        if ( resizeTest && slotsUsed != 3 )
            throw new InvalidOperationException( "Resize qualification did not exercise both frame slots." );
        if ( viewTest && (!sawGalaxy || !systemsVisited.SetEquals( [0, 2] ) || display.Active) )
            throw new InvalidOperationException( "View qualification did not exercise the galaxy, both systems, and fullscreen restoration." );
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
