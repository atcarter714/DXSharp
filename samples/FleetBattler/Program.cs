using DXSharp.Assets;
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
            FleetBenchmark.Run( fleet, ticks );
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
        int frameSlots = int.Parse( Option( args, "--frames-in-flight=", "2" ) );
        if ( frameSlots is < 1 or > 3 ) throw new ArgumentOutOfRangeException( nameof(frameSlots), "Choose one to three frames in flight." );

        return FleetGraphics.Run( args, settings, fleet, seed, scenario, frameLimit, resizeTest, viewTest, trafficCount, debrisCount, frameSlots );
    }

    private static string Option( string[] args, string prefix, string fallback ) =>
        args.FirstOrDefault( x => x.StartsWith( prefix, StringComparison.Ordinal ) )?[prefix.Length..] ?? fallback;
}
