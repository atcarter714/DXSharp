using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using FleetBattler;
using DXSharp.Framework.Workloads;
using DXSharp.Framework.Rendering;
using Ephemeris = FleetBattler.Orbits.Ephemeris;
using PilotPhase = FleetBattler.Orbits.PilotPhase;

namespace InteropQualification;

internal static class FleetQualification {
    // The game steps one calendar minute (Pacing.GameMinutesPerTick); VerifyScoutToMars holds Sol to an hour a real
    // second at 1x, and it, VerifyLunarRoute and the pilot checks fly at that step. Checks that play out over months or years of game time (surveys of the outer
    // planets, raids, colonies, long chases) instead run at the step of the 1 DAY/S warp in clock.json: 86,400 game
    // seconds each real second over sixty ticks is 24 calendar minutes a tick. Durations in game days are unchanged; they
    // take a 24th of the ticks, so the qualification checks what a campaign does over years without stepping every minute.
    private const int DayWarpMinutes = 24;

    private static void AtDayWarp( Action check ) {
        using var step = Pacing.Coarse( DayWarpMinutes );
        check( );
    }

    static void VerifyRenderGraph( ) {
        var graph = new RenderGraph<int>();
        graph.AddPass( "HUD", _ => { }, layer: 0 ).After( "Geometry" );
        graph.AddPass( "Geometry", _ => { }, layer: 20 ).After( "Prepare" );
        graph.AddPass( "Prepare", _ => { }, layer: 10 );
        graph.AddPass( "Independent", _ => { }, layer: 5 );
        var compiled = graph.Compile();
        Require( compiled.Order.SequenceEqual( new[] { "Independent", "Prepare", "Geometry", "HUD" } ),
            "render graph honors dependencies before ready-pass layers" );
        graph.AddPass( "Later", _ => { } );
        Require( compiled.Order.Count == 4, "compiled graph is a snapshot of its declarations" );

        var cycle = new RenderGraph<int>();
        cycle.AddPass( "A", _ => { } ).After( "B" );
        cycle.AddPass( "B", _ => { } ).After( "A" );
        bool rejected = false;
        try { cycle.Compile(); } catch ( InvalidOperationException ) { rejected = true; }
        Require( rejected, "render graph rejects dependency cycles" );
    }

    internal static void Run( ) {
        Require( Pacing.CalendarMinutesPerTick == Pacing.GameMinutesPerTick && Pacing.TicksPerDay == SolarCatalog.TicksPerDay,
            "the game steps one calendar minute a tick" );
        var first = Replay( 37, 0 );
        Require( first == Replay( 37, 0 ), "the same seed and orders reproduce all checkpoints" );
        Require( first != Replay( 38, 0 ), "a different seed changes the state" );
        var changed = Replay( 37, 1 );
        Require( first.BeforeOrder == changed.BeforeOrder && first.AfterOrder != changed.AfterOrder,
            "a changed order first diverges after its tick" );

        VerifyRenderGraph( );
        RenderGraphQualification.Run( );
        VerifyFoodInventory( );
        VerifyFreighterPolicy( );
        VerifyFormations( );
        VerifyIndividualOrders( );
        VerifyPropellantSharing( );
        VerifyTankerCargo( );
        VerifyTransitObjectives( );
        VerifySkirmish( );
        VerifySelection( );
        VerifySurveyOrders( );
        VerifyOrbitalSurveys( );
        VerifyPlanetSurfaces( );
        VerifyBodyAxes( );
        VerifyGalacticSky( );
        VerifyTrafficSense( );
        VerifyAttitude( );
        VerifyDrawnAttitude( );
        VerifyClock( );
        VerifyMarsConstruction( );
        VerifyScoutToMars( );
        VerifyBurnsFaceThrust( );
        VerifyLunarRoute( );
        VerifySmallBodyArrivals( );
        VerifyOrderReasons( );
        VerifyDecisionList( );
        VerifyRaiderBands( );
        OrbitQualification.Run( );
        FlightQualification.Run( );
        PilotQualification.Run( );
        VerifyPlanetEconomy( );
        VerifyEconomy( );
        AtDayWarp( VerifyFrontier );
        AtDayWarp( VerifyFleetRecovery );
        AtDayWarp( VerifyOrbitalTransfers );
        AtDayWarp( VerifyNewtonianFlight );
        VerifyMovingMoonAvoidance( );
        AtDayWarp( VerifyDepartureWindow );
        VerifyProjectCancellation( );
        VerifyMerchantChoices( );
        AtDayWarp( VerifyColoniesAndStorage );
        AtDayWarp( VerifyPiracy );
        AtDayWarp( VerifyFoodLoop );
        VerifyCrews( );
        VerifyOutlinerOrders( );
        VerifyFoundingProvisions( );
        AtDayWarp( VerifyFarms );
        AtDayWarp( VerifyPower );
        AtDayWarp( VerifyOreUpkeep );
        AtDayWarp( VerifyScienceBurn );
        AtDayWarp( VerifyResearchShelf );
        AtDayWarp( VerifyColonyOverview );
        VerifyHudLabelsFit( );
        AtDayWarp( VerifyExpansionPressure );
        AtDayWarp( VerifyColonySupplies );
        AtDayWarp( VerifyComputingModel );
        AtDayWarp( VerifyDatacenterRefits );
        AtDayWarp( VerifyComputeStation );
        AtDayWarp( VerifyFreightLanes );
        AtDayWarp( VerifyRivalExpansion );
        AtDayWarp( VerifyProximaColony );
        AtDayWarp( VerifyOrganizations );
        AtDayWarp( VerifyOrganizationContracts );
        AtDayWarp( VerifyCampaignEconomy );
        AtDayWarp( VerifyTankerRescue );
        AtDayWarp( VerifyCivilianAutomation );
        AtDayWarp( VerifyHullFittings );
        AtDayWarp( VerifyResearchTree );
        VerifyEraGates( );
        VerifyStoryChapters( );
        VerifySurveyFieldwork( );
        VerifyTechTree( );
        VerifySiteBadges( );
        VerifyWeaponResearch( );
        VerifyDesignTiers( );
        VerifyHardpoints( );
        AtDayWarp( VerifyLongChase );
        AtDayWarp( VerifyBlockadeRelief );
        AtDayWarp( VerifyHeldOrbit );
        AtDayWarp( VerifySoloRejoin );
        AtDayWarp( VerifyRouteSampling );
        AtDayWarp( VerifyDepartureRoute );
        VerifyFactionAccount( );
        AtDayWarp( VerifyExplorationCampaign );
        VerifyCampaignPacing( );
        VerifySolarPresentation( );
        AtDayWarp( VerifySolarScale );
        AtDayWarp( VerifyWorkScheduler );
        AtDayWarp( VerifyTacticalPicture );
        VerifyTacticalDoctrine( );
        VerifySystemCamera( );
        VerifyShipCamera( );
        VerifyGlowTuning( );
        VerifyGalaxyChart( );
        VerifyPlayerState( );
        VerifySimulationStores( );
        VerifyWorldPoints( );
        VerifySystemNavigator( );
        VerifyCampaignHud( );
        VerifyGalaxyTravelAndDesign( );
        VerifyOrbits( );
        VerifyAudio( );
        VerifyExpedition( );
        VerifyInterstellarVoyage( );
        VerifyProximaTrueScale( );
        VerifyGeneratedSystems( );
        Console.WriteLine( $"PASS: fleet replay, selection modifiers, moving orbits, skirmish casualties, owned surveys, simulation pacing, orbital production, frontier progression, fleet recovery, transfer guidance, site slots, stacked modules, repairs, trade choices, colony ships, storage, piracy, fog of war, shipyard gates, scout-led transfers and return trips, designer fitting, synchronized orbital calendar, and zero-allocation updates ({first.AfterOrder:X16})." );
    }

    internal static void VerifyFoodEconomy( ) {
        VerifyFoodInventory( );
        VerifyFreighterPolicy( );
        AtDayWarp( VerifyFoodLoop );
        VerifyFoundingProvisions( );
        AtDayWarp( VerifyFarms );
        AtDayWarp( VerifyOrganizations );
        AtDayWarp( VerifyBeltContact );
    }

    static void VerifyFreighterPolicy( ) {
        FoodFreightObservation[] worlds = [
            default, new( 200, 8, true, true ), new( 120, 5, true, true ), new( 100, 5, true, true ), new( 30, 1, true, false )
        ];
        Require( FreighterPolicy.Choose( worlds, -1, 26 ) is { Origin: 1, Destination: 2 },
            "a freighter chooses the largest exporter, skips served or unreachable routes and keeps body order on ties" );
        Require( FreighterPolicy.Choose( worlds, 3, 26 ) is { Origin: 3, Destination: 2 } &&
            FreighterPolicy.Choose( worlds, 3, 4 ) is null, "a preferred exporter and shortage horizon constrain autonomous freight" );
        Console.WriteLine( "PASS: deterministic autonomous freight decisions and shortage cutoff." );
    }

    static void VerifyFoodInventory( ) {
        FoodStore food = new( 2 );
        food.InitializeStock( 0, 100 );
        food.InitializeStock( 1, 18 );
        FoodRoute route = new( 0, 0, 1, 0, 2, RouteLeg.Outbound, 0, 0 );
        food.LoadCargo( ref route, 60, 10 );
        food.DeliverCargo( ref route, 20 );
        Require( food.StockAt( 0 ) == 40 && food.StockAt( 1 ) == 20 && route.Aboard == 58 && route.Delivered == 2,
            "cargo leaves the origin once, and food that does not fit stays aboard" );
        food.AdjustCargoForFleetSize( ref route, 1 );
        food.AdjustCargoForFleetSize( ref route, 1 );
        food.ReturnCargo( ref route, 70 );
        food.ReturnCargo( ref route, 70 );
        Require( food.Lost == 29 && food.StockAt( 0 ) == 69 && route.Aboard == 0,
            "losing a hull and returning cargo account for each unit once" );
        food.SettleWeek( 0, demand: 5, production: 6, capacity: 65 );
        food.SettleWeek( 1, demand: 24, production: 0, capacity: 20 );
        Require( food.LastWeek( 0 ) is { Exported: 60, Returned: 29, Produced: 6, Consumed: 5, Overflow: 5 } &&
            food.LastWeek( 1 ) is { Delivered: 2, Consumed: 20, Shortfall: 4 } &&
            food.StockAt( 0 ) + food.StockAt( 1 ) + route.Aboard + food.Lost == 118 + 6 - 5 - 20 - 5,
            "weekly ledgers conserve stock across transfer, production, consumption, overflow, and loss" );
        food.LoadCargo( ref route, 10, 55 );
        food.LoseRoute( ref route );
        Require( !route.Active && food.StockAt( 0 ) == 55 && food.Lost == 39, "closing a wrecked route records its remaining cargo" );
        route = new( 0, 0, 1, 5, 1, RouteLeg.Returning, 0, 0 );
        food.ReturnCargo( ref route, 57, settleWeek: true );
        food.SettleWeek( 0, demand: 0, production: 0, capacity: 57 );
        Require( route.Aboard == 0 && food.StockAt( 0 ) == 57 &&
                 food.LastWeek( 0 ) is { Returned: 5, Overflow: 3 },
            "canceling closes a route with a full warehouse and records the returned overflow" );
        Console.WriteLine( "PASS: food inventory conservation across loading, delivery, returns, loss and weekly settlement." );
    }

    private static void VerifyFormations( ) {
        var fleet = new FleetSimulation( 129, 37 );
        var previous = fleet.Positions.ToArray( );
        var instances = new ShipInstance[fleet.Count];
        int movedCount = fleet.ShipCount( 0 );
        Require( fleet.SquadCount == 12 && Marshal.SizeOf<ShipInstance>( ) == FleetDraw.InstanceStride, "squad count and instance ABI" );
        Require( fleet.FindSquad( fleet.Center( 0 ) ) == 0 && fleet.FindSquad( fleet.Center( 3 ) ) == 3, "independent cyan selection" );
        fleet.Move( 0, new( 8, -20 ) );
        for ( int i = 0; i < 420; ++i ) fleet.Step( );
        fleet.FillInstances( instances, new( 0 ) );
        var moved = fleet.Positions[0] - previous[0];
        Require( moved.X > 35, "move order advances only the selected squad" );
        for ( int i = 0; i < fleet.Count; ++i ) {
            var instance = instances[i];
            Require( instance.Center == fleet.Positions[i].ToVector2( ) && MathF.Abs( instance.Heading.LengthSquared( ) - 1 ) < 1e-5f,
                "instance data preserves position and a normalized heading" );
            if ( i < movedCount ) {
                Require( MathF.Abs( WorldPoint.Distance( fleet.Positions[i], fleet.Positions[0] ) - WorldPoint.Distance( previous[i], previous[0] ) ) < 0.02f,
                    "the ordered squad preserves formation spacing" );
                Require( instance.Tint.Z > instance.Tint.X && instance.Tint.W > 1.4f, "selected squad tint" );
            } else {
                Require( fleet.Positions[i] == previous[i] && instance.Tint.W < 1.4f, "other squads stay in place" );
            }
        }

        int corvettes = fleet.FillInstances( instances, new( 0 ), groupHulls: true );
        Require( corvettes == fleet.Count - fleet.ShipCount( 0 ) - fleet.ShipCount( 3 ) &&
            instances.Take( corvettes ).All( item => item.Motion.Z == 1 ) &&
            instances.Skip( corvettes ).All( item => item.Motion.Z == 0.75f ) &&
            instances[corvettes].Center == fleet.Positions[0].ToVector2( ), "contiguous class batches preserve ship positions" );

        long start = GC.GetAllocatedBytesForCurrentThread( );
        for ( int i = 0; i < 120; ++i ) {
            fleet.Step( );
            fleet.FillInstances( instances, new( 1 ), groupHulls: true );
        }
        Require( GC.GetAllocatedBytesForCurrentThread( ) == start, "steady-state stepping and packing allocate zero bytes" );
    }

    private static void VerifyIndividualOrders( ) {
        var fleet = new FleetSimulation( 72, 37, system: 2 );
        var old = fleet.Positions.ToArray( );
        var selected = fleet.Pick( old[0], group: false, 1 );
        Require( selected == new FleetSelection( 0, 0 ) && fleet.Pick( old[0], group: true, 1 ) == new FleetSelection( 0 ),
            "pick an individual ship or its squad" );
        // Ahead of the formation and just below the star: no ship may fly into a body, so a waypoint inside one would
        // never be reached.
        var waypoint = old[0] + new Vector2( 20, 3 );
        Require( fleet.Bodies.ToArray( ).All( body => WorldPoint.Distance( waypoint, body.Center ) > BodyClearance.KeepRadius( body.Radius ) ),
            "the solo waypoint lies in open space" );
        fleet.Move( selected, waypoint );
        var shipData = new ShipInstance[fleet.Count];
        for ( int i = 0; i < 25; ++i ) fleet.Step( );
        fleet.FillInstances( shipData, selected );
        Require( shipData[0].Motion.X > 0.12f && shipData[1].Motion.X == 0 && shipData[0].Heading.Y > 0.12f,
            "individual steering turns and drives only the selected ship's thrusters" );
        AdvanceUntil( fleet, () => WorldPoint.DistanceSquared( fleet.Positions[0], waypoint ) < 0.01f, "solo ship reaches its waypoint" );
        Require( old.AsSpan( 1 ).SequenceEqual( fleet.Positions[1..] ), "remaining ships hold formation" );

        fleet.Orbit( selected, 1 );
        for ( int i = 0; i < 450; ++i ) fleet.Step( );
        var a = fleet.Positions[0] - fleet.Bodies[1].Center;
        for ( int i = 0; i < 45; ++i ) fleet.Step( );
        var b = fleet.Positions[0] - fleet.Bodies[1].Center;
        float radius = fleet.OrbitRadius( 1, 1 );
        Require( fleet.Orbiting( selected ) && MathF.Abs( b.Length( ) - radius ) < 2.5f &&
            Vector2.Distance( a, b ) > 3, "ship tracks a moving body's orbit" );
        fleet.Rejoin( selected );
        AdvanceUntil( fleet, () => WorldPoint.DistanceSquared( fleet.Positions[0], old[0] ) < 0.01f, "solo ship rejoins its slot" );
        Require( !fleet.Orbiting( selected ), "rejoin clears the orbit order" );

        var group = new FleetSelection( 0 );
        fleet.Orbit( group, 2 );
        for ( int i = 0; i < 600; ++i ) fleet.Step( );
        Require( fleet.Orbiting( group ) &&
            MathF.Abs( WorldPoint.Distance( fleet.Center( group ), fleet.Bodies[2].Center ) - fleet.OrbitRadius( 2, fleet.ShipCount( 0 ) ) ) < 4,
            "squadron steers as a group around the ringed planet" );
    }

    private static void VerifySkirmish( ) {
        var fleet = new FleetSimulation( 18, 37, battle: true );
        int target = 9;
        var selection = new CommandSelection( fleet.Capacity );
        selection.All( fleet );
        selection.Issue( fleet, fleet.Site, hostile: target );
        var pulses = new BattleEffect[FleetSimulation.EffectCapacity];
        AdvanceUntil( fleet, () => fleet.ShotsFired > 0, "explicit attack closes weapon range" );
        Require( fleet.InBattle && fleet.FillEffects( pulses ) > 0, "live weapon pulses" );
        AdvanceUntil( fleet, () => !fleet.Alive( target ), "focused enemy ship is destroyed" );
        Require( fleet.ActiveCount < fleet.Count && fleet.ShipsLost == fleet.Count - fleet.ActiveCount, "stable IDs and casualty accounting" );
        Require( fleet.FillEffects( pulses ) > 0 && pulses.Any( x => x.Style.Z == 1 ), "destruction burst" );
        var data = new ShipInstance[fleet.ActiveCount];
        selection.Prune( fleet );
        fleet.FillInstances( data, selection.Focus( fleet ), selection.Ships );
        Require( selection.Count == fleet.CyanCount && data.All( x => x.Motion.W > 0 ), "dead ships excluded from selection and rendering" );

        var rival = new FleetSimulation( 72, 37, rivalPatrol: true, battle: true );
        var amberStart = rival.Center( 6 );
        rival.Move( 0, rival.Site );
        rival.Move( 2, rival.Site );
        Require( rival.BeginSurvey( new( 4 ), 1 ), "rival skirmish survey assignment" );
        bool mine = false, lab = false, yard = false;
        int launched = 0;
        for ( int tick = 0; tick < 4_800 && !rival.Lost && (rival.WingsBuilt < FleetSimulation.WingGoal || !rival.WeaponUpgrade); ++tick ) {
            rival.Step( );
            if ( !mine ) mine = rival.BuildFacility( 1, PlanetFacility.Mine );
            if ( mine && !lab ) lab = rival.BuildFacility( 1, PlanetFacility.Lab );
            if ( lab && !yard ) yard = rival.BuildYard( 1 );
            if ( yard ) rival.QueueWing( );
            if ( launched != rival.WingsBuilt ) {
                launched = rival.WingsBuilt;
                rival.Move( rival.SquadCount - 1, rival.Site );
            }
            if ( !rival.WeaponUpgrade ) rival.ResearchWeapons( );
            if ( tick == 900 ) rival.Move( 1, rival.Site );
            if ( tick == 1_320 ) rival.Move( 3, rival.Site );
        }
        Require( WorldPoint.DistanceSquared( rival.Center( 6 ), amberStart ) > 30 && rival.ShotsFired > 12 &&
            Enumerable.Range( 0, 36 ).Any( i => rival.Hull( i ) < FleetSimulation.HullCapacity ), "rival squad advances and lands damage" );
        Require( rival.Won && rival.WingsBuilt == FleetSimulation.WingGoal && rival.WeaponUpgrade && rival.ShipsLost > 0,
            "complete the default skirmish while developing a colony and fighting the rival" );
        Require( rival.Withdrawals > 0 && rival.Musters > 0, "the rival pulls back a beaten squad and musters before a strike during the skirmish" );
    }

    private static void VerifySelection( ) {
        var fleet = new FleetSimulation( 72, 37 );
        var selection = new CommandSelection( fleet.Capacity );
        var dimensions = new Vector2( 1_280, 800 );
        var matrix = Matrix4x4.CreateLookAt( new( 0, 145, 80 ), Vector3.Zero, Vector3.UnitY ) *
            Matrix4x4.CreateOrthographic( 250, 165, 0.1f, 380 );
        var p = CommandSelection.Project( fleet.Positions[0], default, matrix, dimensions );
        Require( CommandSelection.Hit( fleet, p, matrix, default, dimensions, 0 ) == 0, "point picking uses camera projection" );
        selection.Box( fleet, new( p.X - 2, p.Y - 2, p.X + 2, p.Y + 2 ), matrix, default, dimensions, SelectionMode.Replace );
        Require( selection.Count == 1 && selection.Primary == 0, "drag replaces selection" );
        selection.Click( fleet, 1, false, SelectionMode.Add );
        selection.Click( fleet, 0, false, SelectionMode.Toggle );
        Require( selection.Count == 1 && selection.Primary == 1, "shift adds and control toggles" );
        selection.Click( fleet, 1, true, SelectionMode.Replace );
        Require( selection.Count == 6 && selection.Focus( fleet ).Squad == 0, "double click selects a squad" );
        selection.Box( fleet, new( 0, 0, dimensions.X, dimensions.Y ), matrix, default, dimensions, SelectionMode.Add );
        Require( selection.Count == fleet.CyanCount, "box selection excludes hostile units" );
        Require( FleetHud.Hit( new( 510, 179 ), 640, 400, fleet, 1 ) == new HudHit( HudAction.Planet, (int)PlanetAction.Mine ) &&
            FleetHud.Hit( new( 30, 94 ), 640, 400, fleet, 1 ) == new HudHit( HudAction.Squad, 0 ) &&
            FleetHud.Hit( new( 256, 23 ), 640, 400, fleet, 1 ).Action == HudAction.Pause &&
            FleetHud.Hit( new( 510, 170 ), 640, 400, fleet, 1 ).Action == HudAction.Panel &&
            FleetHud.Hit( new( 320, 200 ), 640, 400, fleet, 1 ).Action == HudAction.None,
            "HUD routes buttons, squad rows and panel gaps without issuing scene orders" );
        Require( FleetHud.Hit( new( 1_020, 358 ), 1_280, 800, fleet, 1 ) == new HudHit( HudAction.Planet, (int)PlanetAction.Mine ),
            "HUD scales its hit regions with the viewport" );
        var popup = new BodyMenu( new( 320, 200 ), 1 );
        Require( FleetHud.Hit( new( 348, 263 ), 640, 400, fleet, 1, new HudPanels { Menu = popup } ) ==
            new HudHit( HudAction.Context, (int)PlanetAction.Survey ) &&
            FleetHud.Hit( new( 510, 179 ), 640, 400, fleet, 1, new HudPanels { Menu = popup } ).Action == HudAction.None,
            "context menu takes precedence over world and panel input" );
    }

    private static void VerifySurveyOrders( ) {
        var fleet = new FleetSimulation( 72, 37 );
        const int body = 1;
        var selection = new CommandSelection( fleet.Capacity );
        selection.Squadron( fleet, 0, SelectionMode.Replace );
        Require( selection.SurveyUnit( fleet ) == new FleetSelection( 0 ), "whole squad is a survey unit" );
        selection.Squadron( fleet, 1, SelectionMode.Add );
        Require( selection.SurveyUnit( fleet ) is null, "multi-squad selection needs an explicit survey unit" );
        selection.Click( fleet, 0, false, SelectionMode.Replace );
        Require( selection.SurveyUnit( fleet ) == new FleetSelection( 0, 0 ), "single ship is a survey unit" );

        fleet.Orbit( new( 2 ), body );
        AdvanceUntil( fleet, () => WorldPoint.Distance( fleet.Center( 2 ), fleet.Bodies[body].Center ) < fleet.OrbitRadius( body, fleet.ShipCount( 2 ) ) + 2,
            "unassigned bystander arrives near the world" );
        Require( fleet.Planet( body ).Survey == 0, "orbiting alone earns no progress" );

        var scout = new FleetSelection( 0, 0 );
        Require( fleet.BeginSurvey( scout, body ) && fleet.Plan( scout ) is { Order: FlightOrder.Survey, Body: body } &&
            fleet.Planet( body ).SurveyUnit == scout && !fleet.BeginSurvey( new( 2 ), body ),
            "survey owns one explicit ship and an immediate flight plan" );
        fleet.Step( );
        Require( fleet.Planet( body ).Survey == 0, "an orbiting bystander cannot scan for an assigned scout" );
        AdvanceUntil( fleet, () => fleet.Planet( body ).Survey > 0, "assigned scout arrives" );
        int progress = fleet.Planet( body ).Survey;
        fleet.Step( );
        Require( fleet.Planet( body ).Survey == progress + 2, "scout scans at twice the normal rate" );
        fleet.Move( scout, Vector2.Zero );
        Require( fleet.Planet( body ).SurveyUnit is null && fleet.Plan( scout ).Order == FlightOrder.Move, "overriding a survey releases its assignment" );
        int retained = fleet.Planet( body ).Survey;
        for ( int i = 0; i < 30; ++i ) fleet.Step( );
        Require( fleet.Planet( body ).Survey == retained, "unassigned survey progress remains paused" );
        Require( fleet.BeginSurvey( new( 2 ), body ) && fleet.CancelSurvey( body ) &&
            fleet.Plan( new( 2 ) ).Order == FlightOrder.Orbit && fleet.Planet( body ).SurveyUnit is null, "explicit cancellation retains orbit only" );
        Require( fleet.BeginSurvey( new( 2 ), body ), "reassignment resumes survey progress" );
        AdvanceUntil( fleet, () => fleet.Planet( body ).Surveyed, "assigned corvette squad completes the survey" );
        Require( fleet.CompletedSurveys == 1 && fleet.LastSurveyBody == body && fleet.LastSurveyUnit == new FleetSelection( 2 ) &&
            fleet.Planet( body ).SurveyUnit is null && fleet.Ore == 40, "completion is attributed once and pays the reward" );
    }

    private static void VerifyPlanetSurfaces( ) {
        // Every Sol body and every archetype has a style, and the table fits the six bits the shaders read.
        var catalog = SurfaceCatalog.Current;
        Require( catalog.Count == CelestialSystem.BodyCount + Enum.GetValues<SurfaceArchetype>( ).Length && catalog.Count <= SurfaceCatalog.SlotCount,
            "the surface table holds every Sol body and archetype within the shader's slots" );
        Require( catalog[1].Pattern == SurfacePattern.Ocean && catalog[1].Lights > 0 && catalog[2].Pattern == SurfacePattern.Banded &&
            catalog[2].Storm.Z > 0 && catalog[8].Rings.Opacity > 0 && catalog[2].Rings.Opacity == 0 && catalog[7].Pattern == SurfacePattern.Desert &&
            catalog[SolarCatalog.Europa].Pattern == SurfacePattern.Icy && catalog[SolarCatalog.Titan].Pattern == SurfacePattern.Hazy,
            "Sol's worlds wear their own surfaces" );
        // A moon without a row of its own wears the cratered-moon archetype in its catalog color, with its own noise.
        const int mimas = 24, tethys = 26;
        var moonArchetype = catalog[SurfaceCatalog.ArchetypeSlot( SurfaceArchetype.CrateredMoon )];
        Require( catalog[mimas].Pattern == moonArchetype.Pattern && catalog[mimas].High == Vector3.Min( SolarCatalog.Get( mimas ).Color * 1.08f, Vector3.One ) &&
            catalog[mimas].Seed != catalog[tethys].Seed, "a body without a row takes its class archetype in its own color and noise" );

        // The four backdrop slots pack into a word a float carries exactly.
        Require( SurfaceCatalog.Solar.Packed == (1u | 2u << 6 | 3u << 12 | 4u << 18), "Sol paints Earth, Jupiter, the Moon and the belt body" );
        for ( int system = 0; system < CelestialSystem.SystemCount; ++system ) {
            var slots = SurfaceCatalog.ForSystem( system );
            uint packed = slots.Packed;
            float seed = SurfaceCatalog.SystemSeed( system );
            Require( packed < 1u << 24 && (uint)(float)packed == packed && slots == SurfaceCatalog.ForSystem( system ) &&
                seed is >= 0 and < 1 && (system >= CelestialSystem.AuthoredCount || seed == 0) &&
                (packed & 63) == slots.Rocky && (packed >> 18 & 63) == slots.Site, $"system {system} surface slots" );
            if ( system < CelestialSystem.AuthoredCount ) continue;
            ref readonly var profile = ref Exoplanets.Get( system );
            Require( (slots.Rocky == SurfaceCatalog.ArchetypeSlot( SurfaceArchetype.OceanWorld )) == (profile.Habitability >= 70) &&
                (slots.Giant == SurfaceCatalog.ArchetypeSlot( SurfaceArchetype.IceGiant )) == (profile.OuterClass == BodyClass.IceGiant),
                $"system {system} dresses its worlds from its profile" );
        }
        Require( SurfaceCatalog.ForSystem( 0 ) == SurfaceCatalog.Solar && SurfaceCatalog.ForSystem( 1 ) == SurfaceCatalog.Proxima &&
            SurfaceCatalog.ForSystem( 2 ) == SurfaceCatalog.Classic &&
            Enumerable.Range( CelestialSystem.AuthoredCount, 40 ).Select( SurfaceCatalog.SystemSeed ).Distinct( ).Count( ) > 30,
            "Sol keeps its bodies, Proxima paints its measured worlds, other authored systems keep the classic look, and generated systems differ" );

        // The shader table always holds every slot, with no trailing comma or bad number.
        string hlsl = catalog.Hlsl( );
        int rows = hlsl.Split( "float4(" ).Length - 1;
        Require( rows == SurfaceCatalog.SlotCount * SurfaceCatalog.RowsPerStyle && hlsl.Contains( $"SurfaceTable[{rows}]" ) &&
            !hlsl.Contains( ",\n};" ) && !hlsl.Contains( "NaN" ) && !hlsl.Contains( "E+" ) && !hlsl.Contains( "E-" ), "the generated surface table is well formed" );

        // Content mistakes are caught when the catalog loads.
        string archetypes = string.Join( ",", Enum.GetValues<SurfaceArchetype>( ).Select( archetype =>
            $$"""{"id":"{{SurfaceCatalog.ArchetypeId( archetype )}}","pattern":"Cratered","low":[0,0,0],"high":[1,1,1]}""" ) );
        Require( !Throws( ( ) => ParseSurfaces( $$$"""{"surfaces":[{{{archetypes}}}]}""" ) ), "the archetypes alone make a catalog" );
        Require( Throws( ( ) => ParseSurfaces( """{"surfaces":[{"id":"gas-giant","pattern":"Banded","low":[0,0,0],"high":[1,1,1]}]}""" ) ) &&
            Throws( ( ) => ParseSurfaces( $$$"""{"surfaces":[{{{archetypes}}},{"id":"vulcan","pattern":"Desert","low":[0,0,0],"high":[1,1,1]}]}""" ) ) &&
            Throws( ( ) => ParseSurfaces( $$$"""{"surfaces":[{{{archetypes}}},{"id":"sun","pattern":"Hazy","low":[0,0,0],"high":[1,1,1]}]}""" ) ) &&
            Throws( ( ) => ParseSurfaces( $$$"""{"surfaces":[{{{archetypes}}},{"id":"mars","pattern":"Desert","low":[0,0,2],"high":[1,1,1]}]}""" ) ) &&
            Throws( ( ) => ParseSurfaces( $$$"""{"surfaces":[{{{archetypes}}},{"id":"mars","pattern":"Swamp","low":[0,0,0],"high":[1,1,1]}]}""" ) ) &&
            Throws( ( ) => ParseSurfaces( $$$"""{"surfaces":[{{{archetypes}}},{"id":"saturn","pattern":"Banded","low":[0,0,0],"high":[1,1,1],"rings":{"inner":2,"outer":1.9}}]}""" ) ),
            "surface content rejects a missing archetype, an unknown body, the Sun, a bad color, an unknown pattern and inverted rings" );

        static void ParseSurfaces( string json ) {
            using var document = JsonDocument.Parse( json );
            SurfaceCatalog.Parse( document.RootElement, id => id switch { "sun" => 0, "mars" => 7, "saturn" => 8, _ => -1 } );
        }
        static bool Throws( Action action ) {
            try { action( ); } catch ( InvalidDataException ) { return true; }
            return false;
        }
    }

    // Bodies are solid spheres with real axes: each pole leans by its body's tilt, each frame is a proper rotation, and a
    // moon that keeps one face to its planet does so as it moves.
    private static void VerifyGalacticSky( ) {
        const float Degrees = MathF.PI / 180;
        var pole = GalacticSky.Pole;
        var center = GalacticSky.Center;
        var measured = GalacticSky.Ecliptic( GalacticSky.CenterLongitude, GalacticSky.CenterLatitude );
        float leaning = MathF.Acos( Vector3.Dot( pole, BodyAxes.North ) ) / Degrees;
        Require( MathF.Abs( pole.Length( ) - 1 ) < 1e-5f && MathF.Abs( center.Length( ) - 1 ) < 1e-5f && MathF.Abs( Vector3.Dot( measured, pole ) ) < .01f &&
            Vector3.Dot( measured, center ) > MathF.Cos( .6f * Degrees ) && MathF.Abs( leaning - 60.19f ) < .05f,
            "the Milky Way's plane leans 60.2 degrees to the ecliptic, its measured centre lying in that plane" );
        Require( MathF.Abs( MathF.Asin( Vector3.Dot( center, BodyAxes.North ) ) / Degrees + 5.5f ) < .6f &&
            MathF.Abs( MathF.Atan2( center.Z, center.X ) / Degrees + 360 - 266.84f ) < .6f,
            "the galactic centre sits 5.5 degrees south of the ecliptic at longitude 266.8, in Sagittarius" );
        var sol = GalacticSky.Frame( 0 );
        bool square = true, turned = true;
        var seen = new List<Vector3>( );
        foreach ( float seed in new[] { .13f, .5f, .87f, .999f } ) {
            var (p, c) = GalacticSky.Frame( seed );
            square &= MathF.Abs( p.Length( ) - 1 ) < 1e-5f && MathF.Abs( c.Length( ) - 1 ) < 1e-5f && MathF.Abs( Vector3.Dot( p, c ) ) < 1e-5f;
            turned &= Vector3.Dot( p, pole ) < MathF.Cos( 5 * Degrees ) || Vector3.Dot( c, center ) < MathF.Cos( 5 * Degrees );
            foreach ( var other in seen ) turned &= Vector3.Distance( other, c ) > .05f;
            seen.Add( c );
        }
        string hlsl = GalacticSky.Hlsl;
        Require( sol.Pole == pole && sol.Center == center && square && turned && hlsl.Contains( "float2x3 GalacticFrame(float seed)" ) &&
            hlsl.Contains( FormattableString.Invariant( $"GalacticPole = float3({pole.X:0.0######}," ) ),
            "Sol keeps the measured galaxy, and each generated system turns it to a sky of its own, still square" );
    }

    private static void VerifyBodyAxes( ) {
        static float Tilt( Vector3 pole ) => MathF.Acos( Math.Clamp( Vector3.Dot( pole, BodyAxes.North ), -1, 1 ) ) * 180 / MathF.PI;
        for ( int i = 0; i < CelestialSystem.BodyCount; ++i ) {
            var pole = SolarCatalog.Get( i ).Pole;
            Require( MathF.Abs( pole.Length( ) - 1 ) < 1e-4f && MathF.Abs( Tilt( pole ) - SolarCatalog.Get( i ).AxialTilt * 180 / MathF.PI ) < .01f,
                $"body {i}'s pole is a unit vector at its axial tilt" );
        }
        const int earth = 1, moon = 3, venus = 6, mars = 7, saturn = 8, uranus = 9, phobos = 19, hyperion = 29;
        Require( MathF.Abs( Tilt( SolarCatalog.Get( earth ).Pole ) - 23.44f ) < .05f && MathF.Abs( Tilt( SolarCatalog.Get( saturn ).Pole ) - 26.73f ) < .05f &&
            Tilt( SolarCatalog.Get( uranus ).Pole ) > 80 && Tilt( SolarCatalog.Get( venus ).Pole ) < 3 && SolarCatalog.Get( venus ).RotationHours < 0,
            "Earth, Saturn, Uranus and Venus lean as they really do" );
        // Earth's pole leans toward ecliptic longitude 90 degrees: along +z, the way the planets move from +x.
        var lean = SolarCatalog.Get( earth ).Pole - BodyAxes.North * Vector3.Dot( SolarCatalog.Get( earth ).Pole, BodyAxes.North );
        Require( lean.Z > .39f && MathF.Abs( lean.X ) < 1e-3f, "Earth's pole leans toward its solstice longitude" );

        // Every frame is a right-handed rotation with the pole as its y axis, and a body-fixed point turns east with spin.
        foreach ( int body in new[] { earth, moon, saturn, uranus, SolarCatalog.Pluto } )
            for ( float spin = -3; spin <= 3; spin += .7f ) {
                var pole = SolarCatalog.Get( body ).Pole;
                var (x, y, z) = BodyAxes.Frame( pole, spin );
                var (_, _, later) = BodyAxes.Frame( pole, spin + .01f );
                Require( MathF.Abs( x.Length( ) - 1 ) < 1e-4f && MathF.Abs( z.Length( ) - 1 ) < 1e-4f && y == pole &&
                    MathF.Abs( Vector3.Dot( x, y ) ) < 1e-4f && MathF.Abs( Vector3.Dot( y, z ) ) < 1e-4f && MathF.Abs( Vector3.Dot( x, z ) ) < 1e-4f &&
                    Vector3.Distance( Vector3.Cross( x, y ), z ) < 1e-4f && Vector3.Dot( later - z, x ) > 0,
                    $"body {body}'s frame at spin {spin:F1} is a rotation that turns east" );
            }

        // Locked moons: the Moon, Phobos, Charon and Triton (which orbits backward) turn once per orbit; Earth and
        // tumbling Hyperion don't.
        Require( SolarCatalog.Get( moon ).Synchronous && SolarCatalog.Get( phobos ).Synchronous && SolarCatalog.Get( SolarCatalog.Charon ).Synchronous &&
            SolarCatalog.Get( SolarCatalog.Triton ).Synchronous && SolarCatalog.Get( SolarCatalog.Titan ).Synchronous &&
            !SolarCatalog.Get( earth ).Synchronous && !SolarCatalog.Get( mars ).Synchronous && !SolarCatalog.Get( hyperion ).Synchronous,
            "moons that keep one face to their planet are recognised" );
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        Require( fleet.IsSol && fleet.TrueScale, "the campaign opens in Sol, at true scale" );
        float worst = 1;
        for ( int check = 0; check < 9; ++check ) {
            foreach ( int body in new[] { moon, phobos, SolarCatalog.Charon, SolarCatalog.Triton } ) {
                int parent = SolarCatalog.Get( body ).Parent;
                var toPlanet = fleet.VisualBody( parent, 1 ).Center - fleet.VisualBody( body, 1 ).Center;
                var facing = Vector3.Normalize( new Vector3( (float)toPlanet.X, 0, (float)toPlanet.Y ) );
                var (_, _, longitudeZero) = BodyAxes.Frame( SolarCatalog.Get( body ).Pole, fleet.BodySpin( body, 1, 0 ) );
                worst = MathF.Min( worst, Vector3.Dot( longitudeZero, facing ) );
            }
            for ( int step = 0; step < 277; ++step ) fleet.Step( );
        }
        // The Moon's eccentric orbit lets it librate about six degrees, as the real Moon does.
        Require( worst > MathF.Cos( 9 * MathF.PI / 180 ), $"locked moons keep their near side toward their planet (worst {MathF.Acos( worst ) * 180 / MathF.PI:F1} degrees off)" );

        // Archetypes lean by their own tilt and the shader table is well formed; a Sol body's tilt lives in bodies.json.
        var surfaces = SurfaceCatalog.Current;
        Require( MathF.Abs( surfaces[SurfaceCatalog.ArchetypeSlot( SurfaceArchetype.RingedGasGiant )].AxialTilt * 180 / MathF.PI - 27 ) < .01f,
            "a ringed giant archetype leans by its row's tilt" );
        string table = BodyAxes.Hlsl( surfaces );
        Require( table.Split( "float4(" ).Length - 1 == SurfaceCatalog.SlotCount && table.Contains( $"SurfacePoles[{SurfaceCatalog.SlotCount}]" ) &&
            !table.Contains( ",\n};" ) && !table.Contains( "NaN" ) && !table.Contains( "E+" ) && !table.Contains( "E-" ), "the generated pole table is well formed" );
        string archetypes = string.Join( ",", Enum.GetValues<SurfaceArchetype>( ).Select( archetype =>
            $$"""{"id":"{{SurfaceCatalog.ArchetypeId( archetype )}}","pattern":"Cratered","low":[0,0,0],"high":[1,1,1]}""" ) );
        bool rejected = false;
        try {
            using var document = JsonDocument.Parse( $$$"""{"surfaces":[{{{archetypes}}},{"id":"mars","pattern":"Desert","low":[0,0,0],"high":[1,1,1],"axialTilt":25}]}""" );
            SurfaceCatalog.Parse( document.RootElement, id => id == "mars" ? 7 : -1 );
        } catch ( InvalidDataException ) { rejected = true; }
        Require( rejected, "surfaces.json refuses an axial tilt on a Sol body's row" );
    }

    private static void VerifyOrbitalSurveys( ) {
        // The catalog covers every class of body but the star, and a faster scanner needs fewer orbits but never none.
        var catalog = SurveyCatalog.Current;
        for ( var bodyClass = BodyClass.Terrestrial; bodyClass <= BodyClass.SmallBody; ++bodyClass ) {
            var profile = catalog[bodyClass];
            Require( profile.Class == bodyClass && profile.Finds.Length > 0 && profile.OrbitsAt( 1 ) == profile.Orbits &&
                profile.OrbitsAt( 2 ) == (profile.Orbits + 1) / 2 && profile.OrbitsAt( 99 ) == 1 &&
                profile.Draw( 0 ) == 0 && profile.Draw( .999999 ) == profile.Finds.Length - 1, $"{bodyClass} survey profile" );
        }
        Require( Throws( ( ) => ParseSurveys( """{"surveys":[{"id":"Star","orbits":1,"finds":[{"name":"Flare","weight":1}]}]}""" ) ) &&
            Throws( ( ) => ParseSurveys( """{"surveys":[{"id":"Moon","orbits":1,"finds":[{"name":"Ice","weight":1}]}]}""" ) ) &&
            Throws( ( ) => ParseSurveys( """{"surveys":[{"id":"Moon","orbits":0,"finds":[]}]}""" ) ),
            "survey content rejects a star, a missing class and an empty row" );
        Require( new SurveyFind( "SEAM", new( 30, 0, 15 ), 1 ).RewardText == "+30 ORE +15 SCIENCE" &&
            new SurveyFind( "DUST", default, 1 ).RewardText == "NOTHING TO RECOVER", "find rewards read as the notice shows them" );
        Require( new PlanetStatus( 0, -1, -1, null, 100, 3 ).SurveyOrbit == 1 && new PlanetStatus( 34, -1, -1, null, 100, 3 ).SurveyOrbit == 2 &&
            new PlanetStatus( 100, -1, -1, null, 100, 3 ).SurveyOrbit == 3 && new PlanetStatus( 50, -1, -1, null, 100 ).SurveyOrbit == 0,
            "the orbit counter starts at one and stops at the last orbit" );

        // On the campaign calendar a survey completes when the scout closes its last orbit, not after a fixed time.
        var sol = Campaign( );
        const int moon = 3;
        var scout = new FleetSelection( 0 );
        int orbits = SurveyCatalog.Current[BodyClass.Moon].OrbitsAt( sol.ScoutScanRate );
        Require( sol.Role( 0 ) == HullRole.Scout && sol.BodyClassOf( moon ) == BodyClass.Moon && sol.SurveyOrbits( moon ) == orbits &&
            new FleetSimulation( 3, 37, frontier: true ).SurveyOrbits( moon ) == 0 && sol.SurveyOrbits( 0 ) == 0,
            "campaign surveys need the moon's orbits, while the sandbox keeps timed scans" );
        var before = (sol.Ore, sol.Energy, sol.Science);
        Require( sol.BeginSurvey( scout, moon ), "the campaign scout takes the survey" );
        AdvanceUntil( sol, ( ) => sol.SurveyWorking( moon ), "the scout reaches its survey orbit", sol.RouteTicks( scout ) + 2 );
        int scoutShip = -1;
        for ( int i = 0; i < sol.Count && scoutShip < 0; ++i ) if ( sol.Alive( i ) && sol.SquadronOf( i ) == 0 ) scoutShip = i;
        Require( sol.CameraSubject( scoutShip ) == (moon, -1), $"the scout's camera watches the moon it surveys ({sol.CameraSubject( scoutShip )})" );
        int left = sol.SurveyTicksLeft( moon );
        AdvanceUntil( sol, ( ) => sol.Planet( moon ).SurveyOrbit == orbits, "the scout begins its last orbit", left );
        Require( !sol.Planet( moon ).Surveyed && sol.Planet( moon ).SurveyProgress < 1 && sol.Planet( moon ).Find is null &&
            left - sol.SurveyTicksLeft( moon ) > 0, "the last orbit must close before the survey completes" );
        AdvanceSurvey( sol, moon, "the scout closes its last orbit" );
        var status = sol.Planet( moon );
        Require( status.Surveyed && status.Find is { } find && Array.IndexOf( SurveyCatalog.Current[BodyClass.Moon].Finds, find ) >= 0 &&
            sol.LastSurveyFind == find && sol.CompletedSurveys == 1 && sol.LastSurveyBody == moon &&
            sol.Energy >= before.Energy + find.Reward.Energy && sol.Science >= before.Science + find.Reward.Science &&
            sol.Ore >= before.Ore + find.Reward.Ore, "a completed survey draws one find from its body class and adds its reward to stores" );
        var replay = Campaign( );
        Require( replay.BeginSurvey( scout, moon ), "the replay scout takes the survey" );
        AdvanceSurvey( replay, moon, "the replay survey completes" );
        Require( replay.Planet( moon ).Find == status.Find && replay.Tick == sol.Tick && replay.StateHash( ) == sol.StateHash( ),
            "the same orders find the same thing on the same tick" );

        static FleetSimulation Campaign( ) {
            var fleet = new FleetSimulation( 3, 37, frontier: true );
            fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
            return fleet;
        }
        static void ParseSurveys( string json ) {
            using var document = JsonDocument.Parse( json );
            SurveyCatalog.Parse( document.RootElement );
        }
        static bool Throws( Action action ) {
            try { action( ); } catch ( InvalidDataException ) { return true; }
            return false;
        }
    }

    private static void VerifyTransitObjectives( ) {
        var fuel = FleetBattler.Orbits.TransitObjective.Fuel;
        var time = FleetBattler.Orbits.TransitObjective.Time;
        var balanced = FleetBattler.Orbits.TransitObjective.Balanced;
        Require( FleetBattler.Orbits.Pilot.ScoreCourse( fuel, 2, 100, 100, 10 ) <
            FleetBattler.Orbits.Pilot.ScoreCourse( fuel, 4, 50, 100, 10 ), "fuel objective prefers lower delta-v" );
        Require( FleetBattler.Orbits.Pilot.ScoreCourse( time, 4, 50, 100, 10 ) <
            FleetBattler.Orbits.Pilot.ScoreCourse( time, 2, 100, 100, 10 ), "time objective prefers earlier arrival" );
        Require( FleetBattler.Orbits.Pilot.ScoreCourse( balanced, 11, 1, 100, 10 ) >
            FleetBattler.Orbits.Pilot.ScoreCourse( balanced, 4, 100, 100, 10 ), "feasible routes outrank infeasible routes" );
        Require( FleetBattler.Orbits.Pilot.ScoreCourse( balanced, 9.9, 1, 100, 10 ) >
            FleetBattler.Orbits.Pilot.ScoreCourse( balanced, 8, 300, 100, 10 ), "routes that keep a propellant reserve outrank ones that arrive dry" );
    }

    private static void VerifyTankerCargo( ) {
        var flight = new FleetBattler.Orbits.FlightStore( 2 );
        var tanker = FleetBattler.Orbits.Drive.Hulls["Tanker"];
        var scout = FleetBattler.Orbits.Drive.Hulls["Scout"];
        int donor = flight.Add( tanker, 1, new( 10000, 0, 0 ), new( 0, 5, 0 ) );
        int recipient = flight.Add( scout, 1, new( 10000, 5, 0 ), new( 0, 5, 0 ) );
        flight.Tons[recipient] = scout.DryTons;
        double engineFuel = flight.Tons[donor] - flight.InertTons( donor );
        double initialDeltaV = flight.DeltaVLeft( donor );
        double total = flight.Tons[donor] + flight.Tons[recipient];
        Require( FleetSimulation.SharePropellant( flight, donor, recipient, scout.FullTons ) == scout.PropellantTons,
            "tanker fills recipient from cargo" );
        Require( flight.CargoTons[donor] == tanker.CargoCapacity - scout.PropellantTons &&
            flight.Tons[donor] - flight.InertTons( donor ) == engineFuel &&
            flight.Tons[donor] + flight.Tons[recipient] == total &&
            flight.DeltaVLeft( donor ) > initialDeltaV, "cargo transfer preserves engine fuel and total mass" );
        var copy = new FleetBattler.Orbits.FlightStore( 1 );
        copy.AddCopy( flight, donor );
        Require( copy.CargoTons[0] == flight.CargoTons[donor] && copy.DeltaVLeft( 0 ) == flight.DeltaVLeft( donor ),
            "trajectory trial copies preserve cargo mass" );
        copy.Tons[0] = copy.InertTons( 0 );
        double strandedMass = copy.Tons[0];
        double reserve = copy.CargoTons[0] / 2;
        Require( FleetSimulation.FeedDriveFromHold( copy, 0, tanker.PropellantTons, reserve ) == reserve &&
                 copy.CargoTons[0] == reserve && copy.Tons[0] == strandedMass && copy.DeltaVLeft( 0 ) > 0,
            "a tanker can feed its empty drive while preserving mass and an outstanding delivery's reserve" );
    }

    private static void VerifyPropellantSharing( ) {
        var flight = new FleetBattler.Orbits.FlightStore( 2 );
        var drive = new FleetBattler.Orbits.Drive( 10, 20, 1, 9 );
        var position = new DXSharp.Mathematics.Vector3d( 10000, 0, 0 );
        var velocity = new DXSharp.Mathematics.Vector3d( 0, 5, 0 );
        int donor = flight.Add( drive, 1, position, velocity );
        int recipient = flight.Add( drive, 1, position + new DXSharp.Mathematics.Vector3d( 0, 30, 0 ), velocity );
        flight.Tons[recipient] = 10;
        Require( FleetSimulation.SharePropellant( flight, donor, recipient, 30 ) == 0, "no fuel transfer at distance" );
        flight.Position[recipient] = position + new DXSharp.Mathematics.Vector3d( 0, 5, 0 );
        flight.Velocity[recipient] = velocity + new DXSharp.Mathematics.Vector3d( 0, .03, 0 );
        Require( FleetSimulation.SharePropellant( flight, donor, recipient, 30 ) == 0, "no fuel transfer with unmatched velocity" );
        flight.Velocity[recipient] = velocity;
        flight.Body[recipient] = 2;
        Require( FleetSimulation.SharePropellant( flight, donor, recipient, 30 ) == 0, "no transfer across reference frames" );
        flight.Body[recipient] = 1;
        Require( FleetSimulation.SharePropellant( flight, donor, recipient, 30 ) == 10 &&
            flight.Tons[donor] == 20 && flight.Tons[recipient] == 20, "fuel transfer conserves mass and retains donor reserve" );
        flight.Tons[recipient] = 29;
        Require( FleetSimulation.SharePropellant( flight, donor, recipient, 30 ) == 1 &&
            flight.Tons[recipient] == 30 && flight.Tons[donor] == 19, "fuel transfer respects recipient capacity" );
    }

    internal static void VerifyClock( ) {
        var fleet = new FleetSimulation( 12, 37 );
        var clock = new FleetClock( );
        fleet.Move( new FleetSelection( 0, 0 ), Vector2.Zero );
        for ( int frame = 0; frame < 120; ++frame ) clock.Advance( fleet, 1.0 / 60, 1, paused: false );
        Require( fleet.Tick == 120 && clock.Interpolation is >= 0 and <= 1 &&
            fleet.VisualPosition( 0, 0 ) != fleet.VisualPosition( 0, 1 ), "1x advances 60 ticks per second with a presentation interval" );
        int before = fleet.Tick;
        float interpolation = clock.Interpolation;
        clock.Advance( fleet, 1, 4, paused: true );
        Require( fleet.Tick == before && clock.Interpolation == interpolation, "pause freezes both simulation and interpolated presentation" );
        for ( int frame = 0; frame < 120; ++frame ) clock.Advance( fleet, 1.0 / 60, 4, paused: false );
        Require( fleet.Tick - before is 479 or 480, "4x advances four times as many ticks" );
        before = fleet.Tick;
        for ( int frame = 0; frame < 120; ++frame ) clock.Advance( fleet, 1.0 / 60, FleetClock.MaxSpeed, paused: false );
        Require( fleet.Tick - before is 30719 or 30720 && SolarCatalog.CalendarDays( 60 ) == 1d / 24 &&
            FleetClock.Change( FleetClock.DefaultSpeed, faster: false ) == .75f && FleetClock.Change( 16, faster: true ) == 32 && FleetClock.Change( 32, faster: true ) == 64 &&
            FleetClock.Change( 64, faster: true ) == 128 && FleetClock.Change( 128, faster: true ) == 256 &&
            FleetClock.Change( 256, faster: true ) == 256 && FleetClock.Change( 256, faster: false ) == 128,
            "one real second advances one campaign hour with fractional and high-speed controls" );
        clock.Reset( );
        before = fleet.Tick;
        clock.Advance( fleet, 1.0 / 60, FleetClock.MaxSpeed, paused: false,
            afterStep: () => Thread.SpinWait( 100 ), workBudget: TimeSpan.FromTicks( 1 ) );
        Require( fleet.Tick == before + 1, "a busy frame yields after finishing its current simulation tick" );
        Require( clock.Sample is { AchievedWarp: 1, PendingTicks: >= 254, DiscardedTicks: 0, Behind: true },
            "warp reporting distinguishes requested speed from the step completed and the pending work" );
        clock.Advance( fleet, 0, FleetClock.MaxSpeed, paused: false );
        Require( fleet.Tick - before is 255 or 256, "yielding keeps the unprocessed ticks available for the next frame" );
        // A world too busy to keep up at 256x is held to a steady pace and banks no backlog, so bringing the speed down
        // takes hold on the next frame instead of racing on through a thousand banked ticks.
        var busy = new FleetClock( );
        int behind = 0;
        for ( int frame = 0; frame < 30; ++frame ) {
            before = fleet.Tick;
            busy.Advance( fleet, 1.0 / 60, FleetClock.MaxSpeed, paused: false, afterStep: () => Thread.SpinWait( 5000 ),
                workBudget: TimeSpan.FromMilliseconds( .5 ) );
            behind += fleet.Tick - before < 256 ? 1 : 0;
        }
        before = fleet.Tick;
        busy.Advance( fleet, 1.0 / 60, FleetClock.DefaultSpeed, paused: false, workBudget: TimeSpan.FromMilliseconds( 6 ) );
        Require( behind > 20 && fleet.Tick - before <= 2,
            $"slowing down from a run behind the clock takes hold at once ({behind} of 30 frames behind, {fleet.Tick - before} ticks after)" );
        Require( busy.Sample.DiscardedTicks > 0, "dropping accumulated time reports work that was discarded rather than queued" );
        Console.WriteLine( $"PASS: warp pacing through 256x; {behind} of 30 budgeted frames behind, then {busy.Sample.AchievedWarp:F1}x after slowing." );
    }

    private static void VerifyMarsConstruction( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        int mars = SolarCatalog.Find( "mars" );
        FleetSelection scout = new( 0 ), constructor = new( 1 );
        Require( fleet.BeginSurvey( scout, mars ) && fleet.Orbit( constructor, mars ), "the scout and constructor depart for Mars" );
        AdvanceUntil( fleet, () => fleet.Planet( mars ).Surveyed && fleet.RoutePhase( constructor ) == NavigationPhase.Parked,
            "Mars is surveyed and its constructor reaches parking orbit", Pacing.Ticks( 1000 ) );
        double fuelAtMars = fleet.SolDeltaV( 1 );
        Require( fleet.BuildFacility( mars, PlanetFacility.Skimmer, constructor ),
            "the Mars constructor accepts an orbital extraction order" );
        Require( !fleet.SiteEnRoute( mars, PlanetFacility.Skimmer ),
            "the new orbital extraction site is within working range of the parked constructor" );
        Require( fleet.HasFieldwork( ResearchFieldwork.FrontierSurvey ) && !fleet.HasFieldwork( ResearchFieldwork.OffworldExtraction ),
            "surveying Mars qualifies field science while a queued rig does not yet qualify as operating extraction" );
        int deadline = fleet.Tick + fleet.ConstructionDuration( PlanetFacility.Skimmer ) + Pacing.Ticks( 30 );
        while ( fleet.Tick < deadline && fleet.SiteRemaining( mars, PlanetFacility.Skimmer ) > 0 &&
                fleet.RoutePhase( constructor ) != NavigationPhase.Stranded ) fleet.Step( );
        Require( fleet.SiteRemaining( mars, PlanetFacility.Skimmer ) == 0,
            $"Mars orbital extraction comes online ({fleet.SiteRendezvousDiagnostic( constructor, mars, PlanetFacility.Skimmer )})" );
        Require( fleet.SolBody( 1 ) == mars && fleet.SolDeltaV( 1 ) == fuelAtMars,
            "a constructor can assemble the site from its parking orbit without spending propellant" );
        Require( fleet.HasFieldwork( ResearchFieldwork.OffworldExtraction ), "an operating Mars rig qualifies industrial fieldwork" );
        Console.WriteLine( "PASS: parked Mars constructor commissions orbital extraction." );
    }

    // A ship turns to face a burn before it lights it. Departure and capture burns were already planned well ahead; the
    // mid-course corrections were planned ten minutes out, so a scout fired them with its nose pointing the other way.
    // Every burn of a Mars transfer now lights with the hull lined up on it.
    private static void VerifyBurnsFaceThrust( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        FleetSelection scout = new( 0 );
        int mars = SolarCatalog.Find( "mars" );
        Require( fleet.BeginSurvey( scout, mars ), "the scout takes the Mars survey" );
        var flight = fleet.SolFlight!;
        int burns = 0, cruising = 0, misaligned = 0, limit = fleet.Tick + Pacing.Ticks( 900 );
        float worst = 1;
        // The unpowered fall in towards Mars reads as an approach with the capture burn counting down, and its drawn
        // route swings smoothly past the planet into the orbit the burn makes, with no line on into the planet.
        int approaches = 0;
        double kink = 0, nearest = double.MaxValue;
        var route = new WorldPoint[FleetSimulation.SolRoutePoints];
        while ( fleet.Tick < limit && !fleet.Planet( mars ).Surveyed && fleet.RoutePhase( scout ) != NavigationPhase.Stranded ) {
            fleet.Step( );
            if ( fleet.Tick % 97 == 0 && fleet.SolBody( 0 ) == mars && fleet.RoutePhase( scout ) == NavigationPhase.Approach ) {
                var arrival = fleet.ArrivalForShip( 0 );
                Require( arrival.Status == ArrivalStatus.Approach && arrival.Ticks > 0 && arrival.Body == mars,
                    $"an approach counts down to its capture burn ({arrival.Status}, {arrival.Ticks} ticks)" );
                int count = fleet.SampleRoute( scout, route, out _, out _ );
                var center = fleet.Bodies[mars].Center;
                // The first segment joins the hull's drawn position to the forecast; the rest is the forecast itself.
                for ( int k = 2; k + 1 < count; ++k ) {
                    double ax = route[k].X - route[k - 1].X, ay = route[k].Y - route[k - 1].Y;
                    double bx = route[k + 1].X - route[k].X, by = route[k + 1].Y - route[k].Y;
                    double la = Math.Sqrt( ax * ax + ay * ay ), lb = Math.Sqrt( bx * bx + by * by );
                    if ( la > 1e-6 && lb > 1e-6 ) kink = Math.Max( kink, Math.Acos( Math.Clamp( (ax * bx + ay * by) / (la * lb), -1, 1 ) ) * 180 / Math.PI );
                }
                for ( int k = 1; k < count; ++k ) nearest = Math.Min( nearest, WorldPoint.Distance( route[k], center ) );
                ++approaches;
            }
            if ( flight.Mode[0] != FleetBattler.Orbits.FlightMode.Burn ) continue;
            var velocity = flight.Velocity[0];
            var aim = flight.BurnSteer[0] switch {
                FleetBattler.Orbits.Steering.Prograde => velocity, FleetBattler.Orbits.Steering.Retrograde => -velocity, _ => flight.BurnAxis[0] };
            var flat = new Vector2( (float)aim.X, (float)aim.Y );
            if ( flat.LengthSquared( ) < 1e-12f ) continue;
            float facing = Vector2.Dot( Vector2.Normalize( fleet.SimulatedHeadingForTest( 0 ) ), Vector2.Normalize( flat ) );
            ++burns;
            if ( fleet.SolPhase( 0 ) == PilotPhase.Cruising ) ++cruising;
            if ( facing < .9f ) ++misaligned;
            worst = MathF.Min( worst, facing );
        }
        Require( fleet.Planet( mars ).Surveyed && cruising > 0 && misaligned == 0,
            $"every burn of the Mars transfer, corrections included, lights with the hull facing it ({misaligned} of {burns} off line, worst cosine {worst:F2})" );
        double marsRadius = Ephemeris.Sol.Radius[mars];
        Require( approaches > 3 && kink < 8 && nearest > marsRadius,
            $"the Mars approach route swings smoothly into orbit and never into the planet ({approaches} looks, sharpest turn {kink:F1} degrees, closest {nearest:F0} km of {marsRadius:F0})" );
        Console.WriteLine( $"PASS: burns face their thrust (Frontier, seed 37: {burns} burn ticks to Mars, {cruising} in mid-course corrections, worst cosine {worst:F2}); approach route sharpest turn {kink:F1} degrees." );
    }

    // Choices wait in a list under the flight plan instead of the log: each row opens its briefing, LATER puts it back,
    // a choice that can't be carried out stays, and offers drop off when they lapse or stop applying. The merchants'
    // offer is one of them.
    private static void VerifyDecisionList( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        var player = new PlayerState( fleet, new FleetCampaign( fleet, 37 ), null, new RecordedCues( ), galaxy: false );
        bool taken = false;
        int tries = 0;
        var text = new Briefing( "A TEST OFFER", "QUALIFICATION", "A choice for the list.", ContentArt.Lab, "TAKE IT", "TRY THE OTHER" );
        player.Offer( new( "test", HudIcon.Science, "TEST OFFER / TAKE IT", text, ( ) => taken = true, ( ) => { ++tries; return false; } ) );
        player.RefreshDecisions( );
        Require( player.Panels.Decisions is [{ Summary: "TEST OFFER / TAKE IT", Fresh: true, TicksLeft: -1 }] &&
            player.Notices[0].Text == "DECISION WAITING / TEST OFFER / TAKE IT", "a new choice is listed under the flight plan with a notice" );
        int row = -1;
        foreach ( var (w, h) in new[] { (1280, 720), (1600, 900), (1920, 1080) } ) {
            row = -1;
            for ( int y = 0; y < h && row < 0; y += 2 )
                if ( FleetHud.Hit( new( w * .045f, y ), w, h, fleet, -1, player.Panels ) is { Action: HudAction.Decision, Index: 0 } ) row = y;
            Require( row >= 0, $"a decision row takes a click under the flight plan at {w}x{h}" );
        }
        player.OpenDecision( 0 );
        Require( player.CurrentBriefing( ) is { Later: true, Title: "A TEST OFFER" } && player.Briefings.Count == 1,
            "a row opens its full briefing with a LATER choice" );
        player.DeferBriefing( );
        player.RefreshDecisions( );
        Require( player.Briefings.Count == 0 && player.Panels.Decisions is [{ Fresh: false }], "LATER puts the choice back, marked as seen" );
        player.OpenDecision( 0 );
        player.ResolveBriefing( accept: false );
        Require( tries == 1 && player.Decisions.Count == 1, "a choice that can't be carried out stays listed" );
        player.OpenDecision( 0 );
        player.ResolveBriefing( accept: true );
        Require( taken && player.Decisions.Count == 0 && player.Panels.Decisions.Count == 0, "making the choice clears it" );

        bool applies = true;
        player.Offer( new( "lapse", HudIcon.Log, "LAPSING OFFER", text, null, null, Expires: fleet.Tick + 3 ) );
        player.Offer( new( "valid", HudIcon.Log, "STANDING OFFER", text, null, null, ( ) => applies ) );
        player.RefreshDecisions( );
        Require( player.Panels.Decisions is [{ TicksLeft: 3 }, { TicksLeft: -1 }], "an offer shows how long until it lapses" );
        for ( int i = 0; i < 3; ++i ) fleet.Step( );
        player.RefreshDecisions( );
        Require( player.Decisions is [{ Key: "valid" }] && player.Notices[0].Text == "OFFER LAPSED / LAPSING OFFER", "a lapsed offer drops off with a notice" );
        applies = false;
        player.RefreshDecisions( );
        Require( player.Decisions.Count == 0, "a choice that no longer applies drops off" );

        Require( fleet.BeginSurvey( new( 0 ), 3 ), "the scout surveys for the merchants' prospect" );
        AdvanceUntil( fleet, ( ) => fleet.HasMerchantOffer, "a prospect brings the merchants' offer", SurveyLimit( fleet, 3 ) );
        player.QueueCampaignBriefings( );
        int offer = player.Decisions.FindIndex( decision => decision.Key == "merchants" ), ore = fleet.Ore;
        Require( offer >= 0, "the merchant offer waits in the decisions list, not only in the log" );
        player.OpenDecision( offer );
        player.ResolveBriefing( accept: true );
        Require( fleet.MerchantAgreement == MerchantDecision.Trade && fleet.Ore == ore + 25 && !player.Decisions.Exists( decision => decision.Key == "merchants" ),
            "accepting signs the trade route and clears the offer" );
        Console.WriteLine( "PASS: choices wait in the decisions list, open as briefings, can wait for later and lapse when they no longer apply." );
    }

    // The raiders carry a band's name drawn from the campaign seed, and the first raid warning names that band, the
    // route it watches and a patrol from someone Sol knows: the Free Merchants near Earth until Sol has met the Combine.
    private static void VerifyRaiderBands( ) {
        var bands = RaiderCatalog.Bands;
        var firsts = new HashSet<string>( );
        for ( uint seed = 1; seed <= 40; ++seed ) firsts.Add( new FleetSimulation( 3, seed, frontier: true ).RaidingBand.Id );
        Require( bands.Length >= 4 && bands.Select( band => band.Name ).Distinct( ).Count( ) == bands.Length && firsts.Count >= 3,
            $"raiders.json names {bands.Length} bands, and forty campaign seeds open with {firsts.Count} different ones" );
        var watch = ScenarioCatalog.Load( "frontier" ).Events.Single( story => story.Id == "the-second-watch" );
        Require( watch.Body == SolarCatalog.Ceres, "the Ceres relay dispatch waits for Sol to survey Ceres" );

        const int body = 2;
        var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true );
        var campaign = new FleetCampaign( fleet, 37 );
        var player = new PlayerState( fleet, campaign, null, new RecordedCues( ), galaxy: false );
        var band = fleet.RaidingBand;
        Require( fleet.FactionName( FactionId.Raiders ) == band.Name && band.Name != "BREAKWATER FREEHOLDS",
            $"this campaign's raiders are the {band.Title}" );
        fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
        Require( fleet.BeginSurvey( new( 0 ), body ), "the raid fixture surveys a prospect" );
        AdvanceSurvey( fleet, body, "survey completes" );
        Require( fleet.BuildFacility( body, PlanetFacility.Skimmer, new( 1 ) ), "the raid fixture opens a trade route" );
        AdvanceUntil( fleet, () => fleet.RaidWarningTicks > 0, "mining draws the raiders' attention", ConstructionLimit( fleet, new( 1 ), PlanetFacility.Skimmer ) );
        campaign.Advance( );
        player.QueueCampaignBriefings( );
        int offer = player.Decisions.FindIndex( decision => decision.Key == "patrol" ), energy = fleet.Energy;
        Require( offer >= 0 && !fleet.CombinePatrol && player.Decisions[offer] is { Summary: "CONVOY ESCORT OFFER", Text: var text } &&
            text.Title == band.Name && text.Body.Contains( band.Title ) && text.Body.Contains( band.Haunt ) && text.Body.Contains( "Free Merchants" ) &&
            text.Body.Contains( "Jupiter" ) && !text.Body.Contains( "Ceres" ),
            $"the raid warning names the {band.Title}, the Jupiter route and a convoy escort from the Free Merchants, not Ceres" );
        player.OpenDecision( offer );
        player.ResolveBriefing( accept: true );
        Require( fleet.PaidPatrol && fleet.Energy == energy - 15 && player.Notices[0].Text == "CONVOY ESCORTS HIRED / RAID DELAYED" &&
            !player.Decisions.Exists( decision => decision.Key == "patrol" ), "hiring the escorts delays the raid and clears the offer" );
        Console.WriteLine( $"PASS: raider bands ({firsts.Count} first bands over forty seeds; seed 37 meets the {band.Title} from {band.Haunt}, warned through the Free Merchants)." );
    }

    // The Combine and Helix quarrel over Vesta from the start, but the quarrel becomes a dispute, and the dispute a choice
    // for the player, only once a Sol ship has reached their worlds.
    private static void VerifyBeltContact( ) {
        var table = FleetSimulation.Belt;
        var scenario = ScenarioCatalog.Load( "belt-exchange" );
        Require( scenario.BeltContact, "the Belt Exchange opens with Sol already trading in the belt" );
        var sim = new FleetSimulation( 3, 37, frontier: true );
        sim.StartScenario( scenario with { BeltContact = false } );
        Require( sim.OrganizationsActive && !sim.BeltContact && !sim.CombinePatrol, "a campaign that has not been to the belt has not met its organizations" );
        sim.PlayerFaction.Unlock( ResearchTopic.Drive );
        int envoy = Enumerable.Range( 0, sim.SquadCount ).First( i => sim.Role( i ) is HullRole.Scout or HullRole.Freighter );
        Require( sim.Orbit( new( envoy ), SolarCatalog.Ceres ), "a ship sets out for Ceres" );
        int week = Pacing.Table.ProductionCycleTicks, pressed = 0, contact = 0, opened = 0;
        for ( int w = 1; w <= 160 && opened == 0; ++w ) {
            for ( int i = 0; i < week; ++i ) sim.Step( );
            Require( sim.BeltContact || !sim.DisputeOpen && sim.DisputesOpened == 0, $"no dispute opens in week {w}, before Sol has reached the belt" );
            if ( pressed == 0 && sim.ClaimTension == table.TensionLimit ) pressed = w;
            if ( contact == 0 && sim.BeltContact ) contact = w;
            if ( sim.DisputeOpen ) opened = w;
        }
        Require( pressed > 0 && pressed < contact && opened >= contact && sim.Reached( SolarCatalog.Ceres ) && sim.MetOrganization( 0 ) && sim.CombinePatrol,
            $"the claim is pressed to its limit by week {pressed}, but the dispute waits for the ship to reach Ceres in week {contact}" );

        var player = new PlayerState( sim, new FleetCampaign( sim, 37 ), null, new RecordedCues( ), galaxy: false );
        player.QueueCampaignBriefings( );
        int dispute = player.Decisions.FindIndex( decision => decision.Key.StartsWith( "dispute:" ) ), energy = sim.Energy;
        Require( dispute >= 0 && player.Decisions[dispute] is { Summary: "VESTA DISPUTE", Text.Title: "WHO HOLDS VESTA?" },
            "the dispute waits in the decisions list with its full story" );
        player.OpenDecision( dispute );
        player.ResolveBriefing( accept: true );
        player.QueueCampaignBriefings( );
        Require( !sim.DisputeOpen && sim.Energy == energy - table.MediateCost && !player.Decisions.Exists( decision => decision.Key.StartsWith( "dispute:" ) ),
            $"mediating from the list costs {table.MediateCost} energy, closes the dispute and is not offered again" );
        Console.WriteLine( $"PASS: belt contact (seed 37: Vesta pressed to the limit in week {pressed}, a ship reached Ceres in week {contact}, dispute in week {opened}, mediated from the decisions list)." );
    }

    // An order the ships can't carry out says why: an out-of-reach target names the propellant it needs, the drive gate
    // names the research, and a repeated refusal shows again rather than doing nothing.
    private static void VerifyOrderReasons( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var player = new PlayerState( fleet, new FleetCampaign( fleet, 37 ), null, new RecordedCues( ), galaxy: false );
        FleetSelection scout = new( 0 );
        int pallas = SolarCatalog.Find( "pallas" ), ceres = SolarCatalog.Find( "ceres" );
        Require( fleet.OrbitBlock( scout, CelestialSystem.OuterBelt ) is { } belt && belt.Contains( "LONG BURN DRIVE" ) &&
            fleet.OrbitBlock( scout, ceres ) is null,
            $"the drive gate names the research it needs ({fleet.OrbitBlock( scout, CelestialSystem.OuterBelt )})" );
        player.Selection.Clear( );
        player.Selection.Squadron( fleet, 0, SelectionMode.Replace );
        player.PlanetOrder( PlanetAction.Orbit, CelestialSystem.OuterBelt );
        Require( player.Notices[0].Text is { } refused && refused.Contains( "LONG BURN DRIVE" ) && fleet.RouteTicks( scout ) == 0,
            $"a refused orbit order says why instead of a generic notice ({player.Notices[0].Text})" );
        player.PlanetOrder( PlanetAction.Orbit, pallas );
        string pallasNotice = player.Notices[0].Text ?? "";
        Require( pallasNotice.Contains( "CAN'T REACH PALLAS" ) && pallasNotice.Contains( "KM/S" ) &&
            fleet.RouteExceedsRange( scout ),
            $"Pallas's inclined orbit is past the scout's propellant, and the order says so at once ({player.Notices[0].Text})" );
        player.PlanetOrder( PlanetAction.Orbit, ceres );
        Require( player.Notices[0].Text is { } ceresNotice && ceresNotice.Contains( "CERES" ) && !ceresNotice.Contains( "CAN'T" ),
            $"a reachable target is ordered and named ({player.Notices[0].Text})" );
        Console.WriteLine( $"PASS: order reasons ({pallasNotice})." );
    }

    // Lays out the command tabs of a settled campaign at common window sizes and lists every label cut short.
    private static List<string> HudCuts( FleetSimulation fleet, int width, int height ) {
        var hud = new FleetHud( );
        var cuts = new List<string>( );
        hud.Canvas.Cuts = cuts;
        var bodies = new Vector4[CelestialSystem.BodyCount];
        var labels = new Vector4[CelestialSystem.BodyCount];
        var badges = new Vector4[4096];
        foreach ( var tab in new[] { CommandTab.Hidden, CommandTab.Economy, CommandTab.Research, CommandTab.Orders, CommandTab.Events } ) {
            int views = tab == CommandTab.Economy ? FleetHud.WorldsView + 1 : tab == CommandTab.Research ? (int)ResearchBranch.Count : 1;
            for ( int view = 0; view < views; ++view ) {
                var panels = new HudPanels { CommandTab = tab, LedgerView = tab == CommandTab.Economy ? view : 0,
                    ResearchBranch = tab == CommandTab.Research ? (ResearchBranch)view : ResearchBranch.Industry };
                int before = cuts.Count;
                hud.Compose( new FlightHudFrame { Fleet = fleet, Width = width, Height = height, Bodies = bodies, BodyLabels = labels,
                    SiteBadges = badges, Planet = FleetSimulation.Homeworld, Selected = new( 0 ), SelectionCount = -1 }, panels );
                for ( int i = before; i < cuts.Count; ++i ) cuts[i] = $"{width}x{height} {tab}/{view}: {cuts[i]}";
            }
        }
        // The planet panel's pages for each worked world.
        for ( int body = 1; body < fleet.Bodies.Length; ++body ) {
            if ( body != FleetSimulation.Homeworld && !fleet.SuppliesHome( body ) && fleet.Colony( body ).Population == 0 ) continue;
            foreach ( var panels in new[] { new HudPanels( ), new HudPanels { BuildCatalog = true }, new HudPanels { BuildCatalog = true, CatalogLayer = SiteLayer.Surface },
                         new HudPanels { ColonyView = true } } ) {
                int before = cuts.Count;
                hud.Compose( new FlightHudFrame { Fleet = fleet, Width = width, Height = height, Bodies = bodies, BodyLabels = labels,
                    SiteBadges = badges, Planet = body, Selected = new( 0 ), SelectionCount = -1 }, panels );
                for ( int i = before; i < cuts.Count; ++i ) cuts[i] = $"{width}x{height} planet {fleet.BodyName( body )}: {cuts[i]}";
            }
        }
        // The research desk's three views, on every project.
        var desk = new ResearchDesk( );
        for ( int view = 0; view < 3; ++view )
            for ( int topic = 0; topic < ResearchCatalog.Current.Count; ++topic ) {
                desk.View = (ResearchView)view;
                desk.Select( (ResearchTopic)topic );
                int before = cuts.Count;
                hud.ResearchStation( desk, fleet, width, height );
                for ( int i = before; i < cuts.Count; ++i ) cuts[i] = $"{width}x{height} desk {(ResearchView)view}: {cuts[i]}";
            }
        return cuts;
    }

    // Every HUD label fits its box at the common window sizes: tabs, the outliner, the ledgers, the planet pages and the
    // research desk, with a project running and another paused, so nothing is cut short.
    private static void VerifyHudLabelsFit( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
        for ( int i = 0; i < 400; ++i ) fleet.Step( );
        var sizes = new[] { (1280, 720), (1600, 900), (1920, 1080), (2560, 1440) };
        var cuts = new List<string>( );
        foreach ( var (w, h) in sizes ) cuts.AddRange( HudCuts( fleet, w, h ) );
        // One project paused on the shelf and another running.
        int started = 0;
        for ( int topic = 0; topic < ResearchCatalog.Current.Count && started < 2; ++topic )
            if ( fleet.CanResearch( (ResearchTopic)topic ) && fleet.StartResearch( (ResearchTopic)topic ) ) ++started;
        foreach ( var (w, h) in sizes ) cuts.AddRange( HudCuts( fleet, w, h ) );
        var unique = cuts.Distinct( ).ToList( );
        Require( started > 0 && unique.Count == 0,
            $"every HUD label fits at 1280x720 to 2560x1440 ({started} started; {unique.Count} cut: {string.Join( "; ", unique.Take( 12 ) )})" );
    }

    internal static void VerifyScoutToMars( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        double start = fleet.SolNow;
        var clock = new FleetClock( );
        for ( int frame = 0; frame < 60; ++frame ) clock.Advance( fleet, FleetSimulation.StepSeconds, 1, paused: false );
        Require( fleet.SolNow - start == 3600 && fleet.CalendarTick( fleet.WorldTick ) == 60,
            "Sol and the campaign date advance one hour in one real second at 1x" );

        int mars = SolarCatalog.Find( "mars" );
        FleetSelection scout = new( 0 );
        int moonAtEarth = SolarCatalog.Find( "moon" );
        var startingFuel = fleet.Propellant( scout );
        Require( fleet.RefuelsAt( FleetSimulation.Homeworld ) && fleet.RefuelsAt( moonAtEarth ) &&
            !fleet.RefuelsAt( mars ) && startingFuel is { Fraction: > .95f, DeltaV: > 0 },
            $"the scout starts fueled and Earth and Luna are supplied ({startingFuel}, Luna {fleet.RefuelsAt( moonAtEarth )}, Mars {fleet.RefuelsAt( mars )})" );
        Require( fleet.BeginSurvey( scout, mars ) &&
            fleet.RoutePhase( scout ) == NavigationPhase.Window && fleet.DepartureTicks( scout ) > 0,
            "a Mars order immediately shows a pending departure" );
        var sol = Ephemeris.Sol;
        int phobos = SolarCatalog.Find( "phobos" );
        double phobosRadius = sol.Orbits[phobos].SemiMajorAxis;
        double phobosPeriod = sol.Period( phobos );
        Require( !FleetHud.OrbitLabelStationary( phobosRadius, phobosPeriod, 100, 1 ) &&
            FleetHud.OrbitLabelStationary( phobosRadius, phobosPeriod, 100, 2 ) &&
            !FleetHud.OrbitLabelStationary( phobosRadius, phobosPeriod, 10_000, 32 ),
            "Phobos keeps a host-relative label only when its orbit sweeps across the map quickly" );
        int departure = fleet.DepartureTicks( scout );
        AdvanceUntil( fleet, () => fleet.SolRouteBurning( scout ),
            "the first Mars departure burn begins", departure + Pacing.Ticks( 10 ) );
        ulong beforeReturn = fleet.StateHash( );
        int beforeArrival = fleet.ScheduledArrivalTicks( scout );
        int earth = FleetSimulation.Homeworld;
        Require( !fleet.Orbit( scout, earth ) && fleet.StateHash( ) == beforeReturn &&
            fleet.Plan( scout ).Body == mars && fleet.ScheduledArrivalTicks( scout ) == beforeArrival && fleet.SolRouteBurning( scout ),
            "an Earth reroute rejected during a finite burn preserves the Mars trajectory" );
        Require( fleet.Orbit( scout, mars ) && fleet.Plan( scout ).Body == mars &&
            fleet.ScheduledArrivalTicks( scout ) == beforeArrival && fleet.SolRouteBurning( scout ) &&
            fleet.BeginSurvey( scout, mars ), "reissuing the current Mars orbit keeps the finite burn and arrival plan" );
        Console.WriteLine( "PASS: the rejected Earth reroute and Mars orbit reissue preserve the active Mars departure." );
        AdvanceUntil( fleet, () => fleet.SolHost( fleet.Center( scout ) ) == 0,
            "the starting scout leaves Earth's sphere after the launch window", departure + Pacing.Ticks( 20 ) );
        AdvanceUntil( fleet, () => fleet.RouteTicks( scout ) == 0 || fleet.RoutePhase( scout ) == NavigationPhase.Stranded,
            "the starting scout finishes its Mars transfer", Pacing.Ticks( 730 ) );
        Require( fleet.RoutePhase( scout ) == NavigationPhase.Parked && fleet.SolHost( fleet.Center( scout ) ) == mars,
            "the starting scout settles into Mars orbit" );
        AdvanceUntil( fleet, () => fleet.Planet( mars ).Surveyed, "the starting scout completes its Mars survey", Pacing.Ticks( 5 ) );
        foreach ( int moon in new[] { phobos, SolarCatalog.Find( "deimos" ) } ) {
            Require( fleet.BeginSurvey( scout, moon ), $"the scout takes a {fleet.BodyName( moon )} survey order from Mars space" );
            int limit = fleet.Tick + Pacing.Ticks( 20 );
            while ( fleet.Tick < limit && !fleet.Planet( moon ).Surveyed && fleet.RoutePhase( scout ) != NavigationPhase.Stranded ) fleet.Step( );
            Require( fleet.Planet( moon ).Surveyed && fleet.SolBody( 0 ) == mars,
                $"the scout completes the {fleet.BodyName( moon )} survey ({fleet.StrandedStatus( scout )}, {fleet.SolDeltaV( 0 ):F2} km/s left)" );
        }
        Require( fleet.Propellant( scout ) is { Fraction: > 0 and < 1, DeltaV: >= .5 },
            $"the scout has a maneuvering reserve after surveying both moons ({fleet.SolDeltaV( 0 ):F2} km/s)" );
        Console.WriteLine( $"Mars, Phobos and Deimos surveyed with {fleet.SolDeltaV( 0 ):F2} km/s of delta-v remaining." );
    }

    private static void VerifyLunarRoute( ) {
        VerifyLunarRoute( 0 );
        VerifyLunarRoute( 1 );
        VerifyLunarRoute( Pacing.Ticks( 14 ) );
    }

    private static void VerifyLunarRoute( int orderTick ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        for ( int tick = 0; tick < orderTick; ++tick ) fleet.Step( );
        int moon = SolarCatalog.Find( "moon" );
        FleetSelection scout = new( 0 );
        const int earth = FleetSimulation.Homeworld;
        var camera = new SystemCamera( fleet );
        camera.TrackUnit( fleet, scout, 1 );
        camera.Zoom = SystemCamera.ClosestZoom( fleet );
        var earthCenter = fleet.Bodies[earth].Center;
        var dock = fleet.SitePosition( earth, PlanetFacility.Yard, 1 ) - earthCenter;
        double dockRadius = dock.Length( );
        Require( dockRadius > fleet.OrbitRadius( earth, 1 ) && dockRadius < Ephemeris.Sol.SphereOfInfluence[earth] * .25,
            "the civilian dock has its own orbit above ship parking inside Earth's sphere" );
        Require( fleet.BeginSurvey( scout, moon ), "the scout accepts a survey at Luna" );
        camera.Update( fleet, 1, .016f );
        Require( camera.FollowAnchor == earth && camera.Focus == fleet.Bodies[earth].Center,
            "the camera holds on Earth at close zoom while the departing scout still circles Earth" );
        var points = new WorldPoint[FleetSimulation.RouteResolution + 1];
        double worstMilliseconds = 0, totalMilliseconds = 0;
        int forecasts = 0;
        for ( int tick = 0; tick < Pacing.Ticks( 20 ) && !fleet.SurveyWorking( moon ); ++tick ) {
            if ( tick % 12 == 0 ) {
                long start = System.Diagnostics.Stopwatch.GetTimestamp( );
                int count = fleet.SampleRoute( scout, points, out var destination, out float along, 1 );
                double elapsed = System.Diagnostics.Stopwatch.GetElapsedTime( start ).TotalMilliseconds;
                worstMilliseconds = Math.Max( worstMilliseconds, elapsed );
                totalMilliseconds += elapsed;
                ++forecasts;
                if ( count < 2 || count > points.Length || points[count - 1] != destination || !float.IsFinite( along ) )
                    throw new InvalidOperationException( $"Invalid Luna route at tick {fleet.Tick}: {count} points, distance {along}, {fleet.SolPhase( 0 )}, target {destination}." );
            }
            fleet.Step( );
            if ( tick == 0 ) {
                var dockNext = fleet.SitePosition( earth, PlanetFacility.Yard, 1 ) - fleet.Bodies[earth].Center;
                double dockSpeed = Vector2.Distance( dock, dockNext ) / 60;
                Require( Math.Abs( dockSpeed / Math.Sqrt( Ephemeris.Sol.Mu[earth] / dockRadius ) - 1 ) < .01,
                    "the dock follows the circular speed at its orbital radius" );
            }
        }
        Require( fleet.SurveyWorking( moon ), "the scout begins surveying Luna after its transfer" );
        Require( fleet.Propellant( scout ) is { Fraction: > .99f, Body: var at } && at == moon,
            "the arriving scout automatically tops up at Luna" );
        camera.Update( fleet, 1, .016f );
        Require( camera.FollowAnchor == moon && camera.Focus == fleet.Bodies[moon].Center,
            "the camera holds on Luna as the scout surveys from a local orbit" );
        double lunaRadius = WorldPoint.Distance( fleet.Center( scout ), fleet.Bodies[moon].Center );
        Require( lunaRadius >= Ephemeris.Sol.Radius[moon] + 300 && lunaRadius < Ephemeris.Sol.Radius[moon] + 500,
            $"the scout surveys Luna from the higher survey orbit ({lunaRadius - Ephemeris.Sol.Radius[moon]:F0} km altitude)" );
        Console.WriteLine( $"Luna order at tick {orderTick}: {forecasts} forecasts, {totalMilliseconds / forecasts:F3} ms mean, {worstMilliseconds:F2} ms worst." );
    }

    private static void VerifyPlanetEconomy( ) {
        var fleet = new FleetSimulation( 12, 37 );
        const int body = 1;
        Require( !fleet.BuildFacility( body, PlanetFacility.Mine ), "construction needs exploration" );
        Require( fleet.BeginSurvey( new( 2 ), body ), "ship group receives survey order" );
        AdvanceUntil( fleet, () => fleet.Planet( body ).Surveyed, "survey completes while the team follows the planet" );
        Require( fleet.Ore == 40 && !fleet.BuildFacility( 0, PlanetFacility.Mine ), "survey payout and star construction exclusion" );
        Require( fleet.BuildFacility( body, PlanetFacility.Mine ) && !fleet.BuildFacility( body, PlanetFacility.Mine ) &&
            fleet.Ore == 5 && fleet.Planet( body ).MineRemaining == FleetSimulation.FacilityDuration, "mine cost and construction queue" );
        AdvanceUntil( fleet, () => fleet.Ore >= FleetSimulation.LabCost, "active mine generates ore" );
        Require( fleet.BuildFacility( body, PlanetFacility.Lab ) && fleet.Science == 0, "lab begins construction" );
        AdvanceUntil( fleet, () => fleet.Science >= FleetSimulation.UpgradeCost, "active lab produces science" );
        int bank = fleet.Science;
        Require( fleet.ResearchWeapons( ) && fleet.WeaponUpgrade && fleet.Science == bank - FleetSimulation.UpgradeCost &&
            !fleet.ResearchWeapons( ), "one-time science-funded weapons upgrade" );
    }

    private static void VerifyFrontier( ) {
        const int home = FleetSimulation.Homeworld, prospect = 2;
        var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true );
        var scout = new FleetSelection( 0, 0 );
        var miner = new FleetSelection( 1, 1 );
        Require( fleet.Established && fleet.CyanCount == 3 && fleet.AmberCount == 0 && !fleet.Won &&
            fleet.Planet( home ).Surveyed && fleet.Role( 0 ) == HullRole.Scout && fleet.Role( 1 ) == HullRole.Miner &&
            fleet.Role( 2 ) == HullRole.Miner && fleet.Dispatch( 0 ) == FrontierEvent.Arrival && fleet.Energy == 25 && fleet.SurfaceWorkLimit( home ) == 2,
            "Sol starts with the homeworld, scout, two constructors, and energy" );
        for ( int system = 1; system < CelestialSystem.MapPositions.Length; ++system ) {
            var remote = new FleetSimulation( 3, 37, system: system, battle: true, frontier: true );
            for ( int i = 0; i < 180; ++i ) remote.Step( );
            Require( !remote.Established && remote.CyanCount == 0 && remote.FirstPlayerSquad( ) == -1 &&
                !fleet.CanChartSystem( system ) && !remote.CanSeeContacts && remote.MerchantCount == (system >= 3 ? 2 : 1) && remote.ActiveCount == remote.MerchantCount && remote.Relationship( FactionId.Sol, remote.FactionOf( 0 ) ) == Disposition.Neutral &&
                remote.Ore == 0 && remote.Energy == 0 && remote.DispatchCount == 0 && !remote.Planet( home ).Surveyed &&
                !remote.CanOpenYard( home ), "uncolonized systems have neutral traffic and no player assets" );
        }
        Require( Factions.Attitude( FactionId.Sol, FactionId.Merchants ) == Disposition.Neutral &&
            Factions.Attitude( FactionId.Sol, FactionId.Raiders ) == Disposition.Hostile &&
            Factions.Attitude( FactionId.Sol, FactionId.Rival ) == Disposition.Hostile, "factions distinguish neutral shipping from opponents" );

        Require( !fleet.QueueShip( home, HullBlueprint.Corvette ) && fleet.QueueShip( home, HullBlueprint.Miner ) &&
            fleet.YardQueue( home ).Length == 1 && fleet.CyanCount == 3 && fleet.NavalReserved == 0 &&
            !fleet.BeginSurvey( miner, prospect ) && fleet.BeginSurvey( scout, prospect ),
            "the Earth dock builds civilian hulls while the scout discovers deposits" );
        AdvanceSurvey( fleet, prospect, "the scout reaches and surveys the hidden deposit" );
        Require( fleet.DepositYield( prospect ) == 12 && fleet.Dispatch( 1 ) == FrontierEvent.Prospect &&
            !fleet.BuildFacility( prospect, PlanetFacility.Skimmer, scout ), "the survey reveals a specific yield and scouts cannot construct" );
        // At true scale a constructor's nuclear-thermal drive is short of Jupiter: the Long Burn Drive is what reaches it,
        // and the refit takes effect at the Earth port the constructor is parked at.
        Require( fleet.SolDeltaV( 1 ) < 9, "a constructor starts without the delta-v for Jupiter" );
        fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
        Require( fleet.Slots( home ) is { Surface: 3 } && fleet.Slots( prospect ) is { Surface: 0, Orbit: 5 } &&
            fleet.Slots( 3 ) is { Surface: 1, Orbit: 3 } && !fleet.BuildFacility( prospect, PlanetFacility.Mine, miner ) &&
            fleet.BuildFacility( prospect, PlanetFacility.Skimmer, miner ), "gas giants permit orbital extraction and reject surface construction" );
        var campaign = new FleetCampaign( fleet, 37 );
        _ = campaign.System( FleetSimulation.Proxima );
        AdvanceUntil( fleet, () => fleet.Planet( prospect ).MineRemaining == 0, "rendezvous starts and completes construction",
            ConstructionLimit( fleet, miner, PlanetFacility.Skimmer ) );
        campaign.Advance( );
        Require( campaign.TryTakeEvent( out var distress ) && distress == new CampaignEvent( CampaignEventKind.Distress, fleet ) &&
            !campaign.TryTakeEvent( out _ ), "the raid decision is delivered once, even with a remote chart open" );
        Require( fleet.ActiveMiners( ) == 3 && fleet.YardQueue( home ).IsEmpty && fleet.Dispatch( 3 ) == FrontierEvent.Distress,
            "the Earth order launches one constructor and mining triggers a warning" );
        AdvanceUntil( fleet, () => fleet.CanAfford( FleetSimulation.Facility( PlanetFacility.Yard ).Cost ), "operating mine pays for an orbital yard" );
        Require( fleet.BuildYard( home, new( 2 ) ) && fleet.YardRemaining == FleetSimulation.YardDuration &&
            !fleet.QueueShip( home, HullBlueprint.Corvette ), "shipyard construction gates naval production" );
        fleet.SetWeapon( WeaponKind.Rail );
        ShipDesign design = fleet.Design;
        AdvanceUntil( fleet, () => fleet.ShipOrderBlock( home, HullBlueprint.Corvette ) is null, "mine funds the first corvette" );
        int before = fleet.CyanCount;
        var hull = fleet.Hull( HullBlueprint.Corvette );
        Require( fleet.QueueShip( home, HullBlueprint.Corvette ) && fleet.NavalReserved == 1 &&
            fleet.ShipRemaining( home ) == hull.Duration && fleet.CyanCount == before &&
            fleet.YardQueue( home )[0].Design == design, "purchase snapshots the design and reserves exactly one hull" );
        fleet.SetWeapon( WeaponKind.Pulse );
        fleet.SetPlating( true );
        AdvanceUntil( fleet, () => fleet.CorvettesLaunched == 1, "first queued corvette launches" );
        int corvette = fleet.LastLaunch.Ship;
        Require( fleet.Loadout( corvette ) == design && fleet.ShipCount( fleet.SquadronOf( corvette ) ) == 1 &&
            fleet.Shield( corvette ) == 34 && fleet.Armor( corvette ) == 10, "the launch uses the purchased loadout" );
        foreach ( var facility in FleetSimulation.Facilities )
            if ( FleetSimulation.Facility( facility ).Layer == SiteLayer.Orbit )
                Require( fleet.ConstructionBlock( home, facility, new( fleet.SquadronOf( corvette ), corvette ) ) is not null,
                    "corvettes cannot construct orbital facilities" );

        bool sawRaiders = false, sawRival = false, sawRailBypass = false, sawMovingIntercept = false, sawHeldOrbit = false;
        // When a corvette's attack ends at a planet, it takes up orbit there and stays with the planet as it moves on,
        // rather than holding the point where the fight ended.
        var attacking = new bool[fleet.SquadCount * 2];
        var settled = new (int Host, int Tick)[attacking.Length];
        // Corvettes fly out to Jupiter's mine and back to the yard, and at true scale each way can take four years with
        // the wait for its launch window.
        int trip = 4 * 365 * Pacing.TicksPerDay;
        // On top of the two trips, about 167 days for the fights themselves (the 10,000 ticks this allowed when a tick was
        // 24 calendar minutes).
        int combatLimit = fleet.Tick + Pacing.Ticks( 167 ) + 2 * trip;
        while ( !fleet.Won && fleet.Tick < combatLimit ) {
            if ( fleet.ShipOrderBlock( home, HullBlueprint.Corvette ) is null )
                Require( fleet.QueueShip( home, HullBlueprint.Corvette ), "the yard can reinforce the defense" );
            if ( fleet.Tick % 30 == 0 && fleet.AmberCount > 0 ) {
                int target = Enumerable.Range( 0, fleet.Count ).First( ship => fleet.Alive( ship ) &&
                    Factions.Attitude( FactionId.Sol, fleet.FactionOf( ship ) ) == Disposition.Hostile );
                for ( int squad = 0; squad < fleet.SquadCount; ++squad )
                    if ( fleet.IsPlayerSquad( squad ) && fleet.Role( squad ) == HullRole.Corvette && fleet.ShipCount( squad ) > 0 )
                        fleet.Attack( new( squad ), target );
                var unit = new FleetSelection( fleet.SquadronOf( corvette ), corvette );
                if ( fleet.Alive( corvette ) && fleet.TrackedRouteTarget( unit, 0 ) is { } prior &&
                     fleet.TrackedRouteTarget( unit, 1 ) is { } current && prior != current ) sawMovingIntercept = true;
            }
            fleet.Step( );
            RecordAttackEndings( );
            for ( int ship = 0; ship < fleet.Count; ++ship ) {
                if ( !fleet.Alive( ship ) ) continue;
                var faction = fleet.FactionOf( ship );
                var loadout = fleet.Loadout( ship );
                sawRaiders |= faction == FactionId.Raiders;
                sawRival |= faction == FactionId.Rival;
                sawRailBypass |= fleet.Role( fleet.SquadronOf( ship ) ) == HullRole.Corvette &&
                    fleet.Armor( ship ) < loadout.Armor && fleet.Shield( ship ) == loadout.Shield;
            }
        }
        void RecordAttackEndings( ) {
            for ( int squad = 0; squad < Math.Min( fleet.SquadCount, attacking.Length ); ++squad ) {
                if ( !fleet.IsPlayerSquad( squad ) || fleet.Role( squad ) != HullRole.Corvette || fleet.ShipCount( squad ) == 0 ) continue;
                var plan = fleet.Plan( new( squad ) );
                if ( plan.Order == FlightOrder.Attack ) settled[squad] = default;
                else if ( attacking[squad] ) {
                    int host = fleet.LocalHost( fleet.Center( squad ) );
                    Require( host == 0 || plan.Order == FlightOrder.Orbit && plan.Body == host,
                        "a corvette whose attack ends at a planet takes up orbit there" );
                    settled[squad] = (host, fleet.Tick);
                }
                attacking[squad] = plan.Order == FlightOrder.Attack;
            }
        }
        // Half a minute on, each corvette still in the orbit it took up after its last fight is still at that planet.
        for ( int i = 0; i < 1800; ++i ) {
            fleet.Step( );
            RecordAttackEndings( );
        }
        for ( int squad = 0; squad < Math.Min( fleet.SquadCount, settled.Length ); ++squad ) {
            int at = settled[squad].Host;
            if ( at == 0 || fleet.ShipCount( squad ) == 0 || fleet.Plan( new( squad ) ) is not { Order: FlightOrder.Orbit } plan || plan.Body != at ) continue;
            Require( WorldPoint.Distance( fleet.Center( squad ), fleet.Bodies[at].Center ) <= SolarCatalog.SystemReach( at ) * fleet.BoardRadius,
                "a corvette in orbit after a fight keeps pace with its planet" );
            sawHeldOrbit = true;
        }
        if ( !fleet.Won ) {
            Console.WriteLine( $"Frontier combat at tick {fleet.Tick} with {fleet.ShotsFired} shots, {fleet.Ore} ore, {fleet.Energy} energy, and {fleet.ShipsLaunched} ships launched." );
            for ( int ship = 0; ship < fleet.Count; ++ship ) {
                if ( !fleet.Alive( ship ) ) continue;
                int squad = fleet.SquadronOf( ship );
                var unit = new FleetSelection( squad, ship );
                Console.WriteLine( $"  {ship}/{squad} {fleet.FactionOf( ship )} {fleet.Role( squad )} {fleet.SolPhase( ship )} in {fleet.SolBody( ship )}, deltaV {fleet.SolDeltaV( ship ):F2}, HP {fleet.Hull( ship )}, {fleet.Plan( unit )}" );
            }
        }
        Require( sawHeldOrbit, $"a corvette settles into orbit at the planet where its fight ended (won {fleet.Won}, raids {fleet.ActiveRaids}, hostile hulls {fleet.AmberCount})" );
        Require( sawRaiders && sawRival && sawRailBypass && sawMovingIntercept && fleet.Won && fleet.ActiveRaids == 2 &&
            fleet.Dispatch( fleet.DispatchCount - 1 ) == FrontierEvent.Secured,
            "pirates and rival military participate in both raids, piercing weapons work, and the frontier can be secured" );
        AdvanceUntil( fleet, () => fleet.ActiveRaids == 3, "piracy returns after local victory", FleetSimulation.PatrolInterval + 1 );
        Require( fleet.FactionCount( FactionId.Raiders ) > 0 && fleet.Dispatch( fleet.DispatchCount - 1 ) == FrontierEvent.Interdiction,
            "the first recurring patrol posts an interdiction dispatch" );
    }

    private static void VerifyFleetRecovery( ) {
        const int home = FleetSimulation.Homeworld, prospect = 2;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        Require( fleet.BeginSurvey( new( 0 ), prospect ), "recovery test begins a survey" );
        AdvanceSurvey( fleet, prospect, "recovery prospect surveyed" );
        // As in the frontier test, only the Long Burn Drive carries a constructor to Jupiter at true scale.
        fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
        var constructor = new FleetSelection( 1 );
        var skimmer = PlanetFacility.Skimmer;
        Require( fleet.BuildFacility( prospect, skimmer, constructor ), "recovery funding" );
        AdvanceUntil( fleet, () => fleet.SiteRemaining( prospect, skimmer ) == 0, "recovery skimmer commissions",
            ConstructionLimit( fleet, constructor, skimmer ) );
        AdvanceUntil( fleet, () => fleet.Ore >= 235, "mine funds fleet and infrastructure", Pacing.Ticks( 60 ) );
        Require( fleet.BuildYard( home, new( 2 ) ) && !fleet.BuildYard( prospect, new( 1 ) ) &&
            !fleet.BuildFacility( home, PlanetFacility.Depot, new( 2 ) ) && fleet.NavalCapacity == 0,
            "uninhabited worlds cannot staff yards, pending yards grant no capacity, and builders cannot double-book" );
        AdvanceUntil( fleet, () => fleet.YardCount == 1, "home yard constructed" );
        Require( fleet.BuildFacility( home, PlanetFacility.Depot, new( 2 ) ), "the free constructor can build logistics infrastructure" );
        AdvanceUntil( fleet, () => fleet.DepotCount == 1, "logistics depot constructed" );
        Require( fleet.NavalCapacity == 9 && !fleet.QueueShip( prospect, HullBlueprint.Corvette ) &&
            fleet.QueueShip( home, HullBlueprint.Corvette ) && fleet.QueueShip( home, HullBlueprint.Corvette ) && fleet.NavalReserved == 2,
            "a staffed yard reserves two independent hull orders" );
        for ( int ship = 0; ship < fleet.Count; ++ship )
            if ( fleet.SideOf( ship ) == 0 ) fleet.ApplyHullDamage( ship, FleetSimulation.HullCapacity );
        Require( fleet.Recovering && !fleet.Lost && fleet.NavalReserved == 2, "total loss leaves infrastructure and queued orders intact" );
        AdvanceUntil( fleet, () => fleet.ShipsLaunched == 2, "both yards can fulfill work after a fleet wipe", 1300 );
        Require( fleet.NavalUsed == 2 && fleet.NavalReserved == 0 && !fleet.Recovering, "launch converts reserved capacity to live hulls" );
        var chosen = new CommandSelection( fleet.Capacity );
        chosen.All( fleet );
        int first = fleet.FirstPlayerSquad( );
        Require( fleet.MergeFleets( chosen.Ships ) && fleet.FleetStrength( first ) == 2, "two combat groups merge" );
        chosen.Squadron( fleet, first, SelectionMode.Replace );
        Require( chosen.Count == 2 && fleet.SplitFleets( chosen.Ships ) && fleet.FleetStrength( first ) == 1,
            "selecting a merged fleet selects its members and split restores independent commands" );
        int damaged = fleet.LastLaunch.Ship;
        var damagedUnit = new FleetSelection( fleet.SquadronOf( damaged ), damaged );
        fleet.SetStance( chosen.Ships, FleetStance.Passive );
        Require( fleet.SelectionStance( chosen.Ships ) == FleetStance.Passive, "selected ships accept a fleet stance" );
        // At true scale a hull launched from the Earth yard is already parked beside it, so the damaged ship first goes to
        // the Moon and its repair order plots the trip back.
        Require( fleet.Orbit( damagedUnit, 3 ) && fleet.RouteTicks( damagedUnit ) > 0, "the launched hull plots a trip to the Moon" );
        AdvanceUntil( fleet, () => fleet.RouteTicks( damagedUnit ) == 0 && fleet.SolPhase( damaged ) == PilotPhase.Arrived, "the hull settles in lunar orbit" );
        fleet.ApplyHullDamage( damaged, 27 );
        Require( fleet.OrderService( damaged, ServiceOrder.Repair ) && fleet.RouteTicks( damagedUnit ) > 0 &&
            fleet.TrackedRouteTarget( damagedUnit, 1 ) is not null, "repair plots a berth beside an orbiting shipyard" );
        AdvanceUntil( fleet, () => fleet.CompletedServices == 1, "the shipyard restores the damaged hull" );
        Require( fleet.Hull( damaged ) == FleetSimulation.HullCapacity && fleet.Service( damagedUnit ) == ServiceOrder.None &&
            !fleet.OrderService( damaged, ServiceOrder.Repair ), "service ends when fully repaired" );
        fleet.CycleModule( ModuleSlot.Shield );
        fleet.CycleModule( ModuleSlot.Computer );
        fleet.CycleModule( ModuleSlot.Drive );
        Require( !fleet.Design.Valid && !fleet.QueueShip( home, HullBlueprint.Corvette ) &&
            !fleet.OrderService( damaged, ServiceOrder.Refit ), "over-budget loadouts cannot be built or refitted" );
        fleet.CycleModule( ModuleSlot.Power );
        Require( fleet.Design.Valid && fleet.OrderService( damaged, ServiceOrder.Refit ), "a stronger reactor unlocks the selected fit" );
        var approved = fleet.Design;
        fleet.CycleModule( ModuleSlot.Computer );
        AdvanceUntil( fleet, () => fleet.CompletedServices == 2, "refit completes" );
        Require( fleet.Loadout( damaged ) == approved && fleet.Loadout( damaged ) != fleet.Design,
            "a refit retains the requested modules while the draft changes" );
        var refitPick = new bool[fleet.Count];
        refitPick[damaged] = true;
        Require( fleet.RefitWanted( refitPick ), "the FIT button lights for a ship whose loadout is older than its blueprint" );
        Require( fleet.OrderService( damaged, ServiceOrder.Retreat ) &&
            fleet.SelectionStance( chosen.Ships ) == FleetStance.Passive, "retreat switches the selected combat ship to passive" );
        fleet.CycleModule( ModuleSlot.Drive );
        fleet.CycleModule( ModuleSlot.Drive );
        fleet.CycleModule( ModuleSlot.Shield );
        fleet.CycleModule( ModuleSlot.Shield );
        fleet.CycleModule( ModuleSlot.Computer );
        fleet.CycleModule( ModuleSlot.Power );
        int storage = fleet.Count;
        for ( int iteration = 0; iteration < 35; ++iteration ) {
            for ( int ship = 0; ship < fleet.Count; ++ship )
                if ( fleet.SideOf( ship ) == 0 ) fleet.ApplyHullDamage( ship, FleetSimulation.HullCapacity );
            AdvanceUntil( fleet, () => fleet.CanAfford( fleet.Hull( HullBlueprint.Corvette ).Cost ), "replacement is funded" );
            Require( fleet.NavalUsed == 0 && fleet.Recovering && fleet.QueueShip( home, HullBlueprint.Corvette ),
                "losses release naval capacity for every replacement" );
            int built = fleet.ShipsLaunched;
            AdvanceUntil( fleet, () => fleet.ShipsLaunched > built, "replacement hull launches" );
        }
        chosen.Prune( fleet );
        Require( chosen.Count == 0 && fleet.Count == storage && fleet.NavalUsed == 1 && fleet.ShipsLaunched == 37,
            "replacement recycles storage without inheriting a dead hull's selection" );
        AdvanceUntil( fleet, () => fleet.CanAfford( fleet.Hull( HullBlueprint.Scout ).Cost ), "new scout is funded" );
        Require( fleet.QueueShip( home, HullBlueprint.Scout ), "destroyed scout can be ordered from the homeworld" );
        AdvanceUntil( fleet, () => fleet.YardQueue( home ).IsEmpty, "replacement scout launches" );
        Require( fleet.CyanCount == 2 && fleet.Role( fleet.SquadronOf( fleet.LastLaunch.Ship ) ) == HullRole.Scout,
            "replacement civilian restores scouting without occupying naval capacity" );
    }

    private static void VerifyOrbitalTransfers( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        var scout = new FleetSelection( 0 );
        const int belt = CelestialSystem.OuterBelt;
        Require( fleet.Bodies.Length == CelestialSystem.BodyCount && fleet.BodyName( 1 ) == "EARTH" && fleet.BodyName( 10 ) == "NEPTUNE" &&
            SolarCatalog.Get( 3 ).Parent == FleetSimulation.Homeworld && !fleet.Orbit( scout, belt ) && !fleet.BeginSurvey( scout, belt ) &&
            !fleet.Move( scout, fleet.Bodies[belt].Center ), "base drive rejects out-of-range orders without changing the orbit" );
        Require( fleet.BuildFacility( FleetSimulation.Homeworld, PlanetFacility.Lab, new( 1 ) ), "homeworld lab funds navigation research" );
        AdvanceUntil( fleet, () => fleet.Science >= FleetSimulation.DriveCost, "lab produces drive research" );
        Require( fleet.StartResearch( ResearchTopic.Drive ) && !fleet.DriveUpgrade && !fleet.BeginSurvey( scout, belt ),
            "the drive does not unlock at purchase time" );
        AdvanceUntil( fleet, () => fleet.DriveUpgrade, "long-burn drive finishes research", 1800 );
        Require( fleet.BeginSurvey( scout, belt ), "long-burn drive unlocks belt rendezvous" );
        Span<WorldPoint> route = stackalloc WorldPoint[17];
        // The destination is the rendezvous the pilot planned: where the belt will be when the scout arrives, not where it
        // is now. Until the scout leaves, the drawn route is the parking orbit it waits on.
        var arrivalPose = Ephemeris.Sol.PositionOf( belt, fleet.SolSeconds( fleet.WorldTick + fleet.RouteTicks( scout ) ) );
        WorldPoint endpoint = default;
        Require( fleet.RoutePhase( scout ) is NavigationPhase.Burn or NavigationPhase.Window or NavigationPhase.Coast && fleet.CopyRoute( scout, route, out endpoint ) &&
            route[0] == fleet.Center( scout ) && fleet.Plan( scout ).Destination == endpoint &&
            WorldPoint.Distance( endpoint, new( arrivalPose.X, arrivalPose.Y, arrivalPose.Z ) ) < 1e-3f * WorldPoint.Distance( route[0], endpoint ) &&
            WorldPoint.Distance( endpoint, fleet.Bodies[belt].Center ) > 0.05f * WorldPoint.Distance( route[0], endpoint ),
            "displayed route and destination use the actual rendezvous calculation" );
        // While the scout waits for its window nothing is drawn but a marker on its destination (see the campaign's own
        // check): the parking orbit is not the route. The drawn route is checked once the scout is under way, below.
        Span<BattleEffect> preview = stackalloc BattleEffect[BattleDraw.RouteCapacity];
        Require( fleet.RoutePhase( scout ) != NavigationPhase.Window || BattleDraw.FillRoute( fleet, scout, preview, default, 1 ) == 0,
            "a scout waiting for its window draws no route" );
        // Arrokoth lies in the Kuiper belt, forty-odd astronomical units out: an economical transfer there takes most of a
        // lifetime, as it would for a real nuclear-thermal ship.
        Require( fleet.RouteTicks( scout ) > 40 * 365 * Pacing.TicksPerDay,
            $"a rendezvous in the Kuiper belt takes decades ({fleet.RouteTicks( scout ) / (365.0 * Pacing.TicksPerDay):F0} years)" );

        // The whole voyage is flown to Ceres in the main belt instead, a year or so out.
        const int ceres = 11;
        Require( fleet.BodyName( ceres ) == "CERES" && fleet.BeginSurvey( scout, ceres ), "the scout is retasked to survey Ceres" );
        int end = fleet.Tick + fleet.RouteTicks( scout );
        WorldPoint expected = fleet.Plan( scout ).Destination;
        var originalCeres = fleet.Bodies[ceres].Center;
        bool sawCoast = false, sawBrake = false;
        Span<ShipInstance> visual = stackalloc ShipInstance[3];
        fleet.FillInstances( visual, scout );
        Vector2 previousHeading = visual[0].Heading;
        int arrived = -1;
        bool sawRoute = false;
        for ( int limit = end + 365 * Pacing.TicksPerDay; fleet.Tick < limit && arrived < 0; fleet.Step( ) ) {
            if ( !sawRoute && fleet.RoutePhase( scout ) == NavigationPhase.Coast && fleet.SolBody( 0 ) == 0 ) {
                // Under way, the drawn route ends at the rendezvous the pilot planned and marks apart where Ceres is now.
                sawRoute = true;
                int segments = BattleDraw.FillRoute( fleet, scout, preview, default, 1 );
                var rendezvous = fleet.Plan( scout ).Destination;
                Require( segments > 3 && preview[segments - 1].Segment.X == (float)rendezvous.X &&
                    preview[segments - 2].Style.Z == 8 && preview[segments - 2].Segment.X == (float)fleet.Bodies[ceres].Center.X &&
                    WorldPoint.Distance( rendezvous, fleet.Bodies[ceres].Center ) > 1e6f,
                    "rendered route distinguishes the moving host from the predicted rendezvous" );
            }
            sawCoast |= fleet.RoutePhase( scout ) is NavigationPhase.Coast or NavigationPhase.Correction;
            sawBrake |= fleet.RoutePhase( scout ) == NavigationPhase.Brake;
            fleet.FillInstances( visual, scout );
            float minimumAlignment = MathF.Cos( FleetSimulation.OrbitalTurnStep ) - 1e-5f;
            Require( Vector2.Dot( previousHeading, visual[0].Heading ) >= minimumAlignment,
                "heading remains rate limited through turnover and insertion" );
            previousHeading = visual[0].Heading;
            if ( fleet.RouteTicks( scout ) == 0 ) arrived = fleet.Tick;
        }
        // The forecast holds to within a couple of days on a trip of over a year, and the rendezvous it named is where Ceres
        // turned out to be: the scout ends in orbit about Ceres, inside its sphere, near the forecast point.
        var meet = Ephemeris.Sol.PositionOf( ceres, fleet.SolSeconds( fleet.WorldTick ) );
        float trip = WorldPoint.Distance( originalCeres, expected );
        Require( sawCoast && sawRoute && sawBrake && arrived >= 0 && Math.Abs( arrived - end ) <= 2 * Pacing.TicksPerDay &&
            fleet.RoutePhase( scout ) == NavigationPhase.Parked && fleet.SolBody( 0 ) == ceres &&
            WorldPoint.Distance( expected, fleet.Bodies[ceres].Center ) < 0.01f * trip && trip > 1e7f,
            "burn, coast, brake and moving-body insertion match the forecast" );
        // The order reads as arrived once the capture is done; the pilot then trims the orbit round at its goal height
        // (a long capture burn arrives a little high, clear of the surface), and from then on the height holds.
        AdvanceUntil( fleet, () => fleet.SolPhase( 0 ) == PilotPhase.Arrived, "the scout settles at its goal height", 30 * Pacing.TicksPerDay );
        float radius = WorldPoint.Distance( fleet.Center( scout ), fleet.Bodies[ceres].Center );
        AdvanceUntil( fleet, () => fleet.HasDeposit( ceres ), "survey completes from orbit" );
        // A captured orbit is trimmed round, so the scout keeps its height about Ceres while it surveys.
        Require( fleet.DepositYield( ceres ) > 0 && fleet.SolBody( 0 ) == ceres &&
            MathF.Abs( WorldPoint.Distance( fleet.Center( scout ), fleet.Bodies[ceres].Center ) - radius ) < 0.05f * radius &&
            fleet.Orbit( scout, FleetSimulation.Homeworld ), "scout remains in host-relative orbit and can plot a return" );
        Require( FleetHud.Hit( new( 465, 249 ), 660, 500, fleet, belt ).Action == HudAction.Panel &&
            FleetHud.Hit( new( 600, 215 ), 660, 500, fleet, belt ).Action == HudAction.ToggleBuildCatalog &&
            FleetHud.Hit( new( 465, 249 ), 660, 500, fleet, belt, new HudPanels { BuildCatalog = true } ) == new HudHit( HudAction.BuildSite, (int)PlanetFacility.Skimmer ),
            "only the separate catalog offers orbital extraction on the belt" );
        // The catalog's two layers are tabs: a click on either picks that layer rather than flipping whichever is shown.
        Require( FleetHud.Hit( new( 400, 215 ), 660, 500, fleet, belt, new HudPanels { BuildCatalog = true } ) == new HudHit( HudAction.BuildLayer, 1 + (int)SiteLayer.Surface ) &&
            FleetHud.Hit( new( 470, 215 ), 660, 500, fleet, belt, new HudPanels { BuildCatalog = true } ) == new HudHit( HudAction.BuildLayer, 1 + (int)SiteLayer.Orbit ),
            "the surface and orbit tabs each select their own layer" );
        // Eleven orbital types now fill the catalog. With no slot footer under a build list, its rows close up to fit them
        // all, and a click finds each row in the order the list is built, the compute station last.
        Span<PlanetFacility> orbital = stackalloc PlanetFacility[FleetSimulation.FacilityCount];
        var listed = orbital[..fleet.CatalogSites( belt, SiteLayer.Orbit, orbital )].ToArray( );
        var clicked = new List<PlanetFacility>( );
        for ( int y = 200; y < 500; ++y )
            if ( FleetHud.Hit( new( 465, y ), 660, 500, fleet, belt, new HudPanels { BuildCatalog = true } ) is { Action: HudAction.BuildSite } row &&
                 !clicked.Contains( (PlanetFacility)row.Index ) )
                clicked.Add( (PlanetFacility)row.Index );
        Require( listed.Length == 11 && listed[^2] == PlanetFacility.Hydroponics && listed[^1] == PlanetFacility.ComputeStation &&
            clicked.SequenceEqual( listed ),
            $"every orbital type, the compute station last, gets a row that a click finds ({string.Join( ",", clicked )})" );

        // Sol's pilots fly true conics, so the scripted pass is refused there and in every true-scale system; a system on
        // the classic board still flies it.
        Require( !new FleetSimulation( 3, 37, frontier: true ).FlyPast( scout, FleetSimulation.Homeworld ) &&
            !new FleetSimulation( 3, 37, frontier: true, system: 2 ).FlyPast( scout, FleetSimulation.Homeworld ),
            "Sol and the true-scale systems refuse a scripted flyby" );
        var flyby = new FleetSimulation( 3, 37, frontier: true, system: 2, classicBoard: true );
        Require( flyby.FlyPast( scout, FleetSimulation.Homeworld ), "plot a powered approach, ballistic assist and capture" );
        int flightTicks = flyby.RouteTicks( scout );
        bool gravityAssist = false, braking = false;
        for ( int i = 0; i < flightTicks; ++i ) {
            gravityAssist |= flyby.RoutePhase( scout ) == NavigationPhase.GravityAssist;
            braking |= flyby.RoutePhase( scout ) == NavigationPhase.Brake;
            flyby.Step();
        }
        Require( gravityAssist && braking && flyby.Plan( scout ).Body == 3 && flyby.RoutePhase( scout ) == NavigationPhase.Parked,
            "the assist includes a ballistic segment and arrives in Luna orbit" );
    }

    // On the campaign a ship flies on its own engines. Between ticks its velocity changes only by gravity and by a burn
    // no stronger than its hull's acceleration, including when it slows into an orbit, and it never enters a body as drawn.
    // On its true-scale orbit the Moon swings hundreds of units around Earth while a ship crosses to it, far more than
    // a straight line between two checks of the route can follow. The planned route still keeps clear of the Moon at
    // every moment of the trip, checked against an untouched copy of the campaign at the same ticks.
    private static void VerifyMovingMoonAvoidance( ) {
        const int Samples = 256;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var scout = new FleetSelection( 0 );
        Require( fleet.BeginSurvey( scout, 3 ), "a scout plots a survey of the Moon" );
        var plan = new WorldPoint[Samples + 1];
        fleet.CopyRoute( scout, plan, out _ );
        int trip = fleet.RouteTicks( scout ), start = fleet.Tick;
        var reference = new FleetSimulation( 3, 37, frontier: true );
        reference.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        float closest = float.MaxValue;
        for ( int i = 1; i <= Samples; ++i ) {
            while ( reference.Tick < start + (int)((long)i * trip / Samples) ) reference.Step( );
            closest = MathF.Min( closest, (float)WorldPoint.Distance( plan[i], reference.Bodies[3].Center ) - reference.Bodies[3].Radius );
        }
        Require( closest > 0, $"the route to the Moon keeps clear of the Moon as it moves (closest {closest:F1} above its surface)" );
    }

    // A ship leaves its parking orbit on its own engines from any point of the orbit. It rides the orbit to the point
    // where a prograde burn throws it out along the departure it wants, so the burn waits a different time from each
    // point and never carries the ship down through the planet.
    private static void VerifyDepartureWindow( ) {
        const int jupiter = 2, phases = 8;
        var waits = new HashSet<int>( );
        for ( int phase = 0; phase < phases; ++phase ) {
            var fleet = new FleetSimulation( 3, 37, frontier: true );
            fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
            fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
            var scout = new FleetSelection( 0 );
            // A parked ship circles on a true Kepler orbit, so one lap of the berth takes its orbital period: an hour and a
            // half in low Earth orbit, a few ticks of the campaign calendar.
            double berth = fleet.OrbitRadius( FleetSimulation.Homeworld, 1 );
            double period = Math.Tau * Math.Sqrt( berth * berth * berth / Ephemeris.Sol.Mu[FleetSimulation.Homeworld] );
            double tick = fleet.SolSeconds( fleet.WorldTick + 1 ) - fleet.SolSeconds( fleet.WorldTick );
            for ( int i = 0; i < (int)(phase * period / phases / tick); ++i ) fleet.Step( );
            var log = new FlightLog( fleet, scout );
            Require( fleet.Orbit( scout, jupiter ), "the scout plots a transfer to Jupiter" );
            int ordered = fleet.Tick, burn = -1;
            double alignment = double.NaN, middle = double.NaN;
            // The departure is the part under test: fly until the scout has left Earth's sphere and is cruising.
            for ( int i = 0; i < 2 * 365 * Pacing.TicksPerDay && fleet.SolPhase( 0 ) is not (PilotPhase.Cruising or PilotPhase.Capturing or PilotPhase.Arrived or PilotPhase.Stranded); ++i ) {
                log.Fly( 1 );
                // A burn is planned on the velocity's line at its midpoint, and a long one lights half its length earlier,
                // while the ship is still a way back round its orbit, so its line is read at the midpoint. (With ticks of
                // a minute, the first burning tick can come half an hour before it.)
                if ( !double.IsNaN( fleet.SolPlannedBurn( 0 ) ) ) middle = fleet.SolPlannedBurn( 0 );
                if ( burn < 0 && !double.IsNaN( fleet.SolBurnAlignment( 0 ) ) && !(fleet.SolNow < middle) ) {
                    burn = fleet.Tick - ordered;
                    alignment = fleet.SolBurnAlignment( 0 );
                }
            }
            log.Fly( 60 );
            if ( burn >= 0 ) waits.Add( burn );
            Require( burn >= 0 && alignment > 0.9 && fleet.SolBody( 0 ) == 0 && log.WorstBurn <= 1.01f && log.Closest > 0,
                $"the scout leaves Earth orbit with a prograde burn within its drive and outside Earth (phase {phase}, burn after {burn} ticks, " +
                $"alignment {alignment:F2}, delta-v {log.WorstBurn:F2} of its drive, closest {log.Closest:F2}, worst at {log.Worst})" );
        }
        Require( waits.Count > 1, $"the departure burn waits for its point on the parking orbit, so its start depends on where the scout was ({waits.Count} distinct starts)" );
    }

    private static void VerifyNewtonianFlight( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        const int moon = 3;
        var scout = new FleetSelection( 0 );
        var log = new FlightLog( fleet, new( 0, 0 ) );
        Require( fleet.BeginSurvey( scout, moon ), "the flight scout heads out to survey the Moon" );
        log.Arrive( scout, 120 );
        Require( fleet.SurveyWorking( moon ) && log.WorstBurn <= 1.01f && log.Closest > 0,
            $"the scout burns within its drive to reach and join its survey orbit, outside every body (burn {log.WorstBurn:F2} of its drive, " +
            $"closest {log.Closest:F2}, surveying {fleet.SurveyWorking( moon )}, {fleet.RoutePhase( scout )}, worst at {log.Worst})" );
        Require( fleet.Orbit( scout, FleetSimulation.Homeworld ), "the scout heads back to Earth" );
        log.Arrive( scout, 120 );
        Require( fleet.RouteTicks( scout ) == 0 && log.WorstBurn <= 1.01f && log.Closest > 0,
            $"the scout leaves the Moon and slows into Earth orbit on its own engines, outside every body (burn {log.WorstBurn:F2} of its drive, " +
            $"closest {log.Closest:F2}, {fleet.RouteTicks( scout )} ticks left, worst at {log.Worst})" );
        const int jupiter = 2, ganymede = 22;
        // Jupiter and then Ganymede take the Long Burn Drive at true scale; the scout refits to it at its Earth port.
        fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
        Require( fleet.BodyName( jupiter ) == "JUPITER" && fleet.BodyName( ganymede ) == "GANYMEDE" && fleet.Orbit( scout, jupiter ),
            "the scout heads out to Jupiter" );
        log.Arrive( scout, 120 );
        Require( fleet.RouteTicks( scout ) == 0 && fleet.Orbit( scout, ganymede ), "the scout reaches Jupiter orbit and heads for Ganymede" );
        log.Arrive( scout, 120 );
        Require( fleet.RouteTicks( scout ) == 0 && log.WorstBurn <= 1.01f && log.Closest > 0,
            $"from Jupiter to Ganymede the scout stays outside Jupiter and burns within its drive to match the moon's orbit (burn {log.WorstBurn:F2} " +
            $"of its drive, closest {log.Closest:F2}, {fleet.RouteTicks( scout )} ticks left, worst at {log.Worst})" );
    }

    // Watches one ship tick by tick. The burn is what changed its velocity beyond gravity, as a share of its hull's
    // acceleration, read off three positions in a row; Closest is how near it came to any body's drawn surface.
    private sealed class FlightLog( FleetSimulation fleet, FleetSelection ship ) {
        private WorldPoint _before = fleet.Center( ship ), _last = fleet.Center( ship );
        private int _seen;
        internal float WorstBurn { get; private set; }
        internal float Closest { get; private set; } = float.MaxValue;
        internal string Worst { get; private set; } = "";

        // Flies until the order reads arrived, then a settling margin more. A pilot learns its arrival time only once its
        // leg is planned, so a trip is flown to its end rather than for the ticks forecast when it was ordered. The trip is
        // capped at six years, longer than any transfer in Sol takes with its wait for a window.
        internal void Arrive( FleetSelection unit, int margin ) {
            int ship = unit.IsShip ? unit.Ship : fleet.FirstShip( unit.Squad );
            for ( int i = 0; i < 6 * 365 * Pacing.TicksPerDay && fleet.RouteTicks( unit ) > 0 && fleet.SolPhase( ship ) != PilotPhase.Stranded; ++i ) Fly( 1 );
            Fly( margin );
        }

        internal void Fly( int ticks ) {
            if ( fleet.TrueScale ) {
                FlySol( ticks );
                return;
            }
            const float dt = (float)FleetSimulation.StepSeconds;
            float limit = fleet.Flight( ship.Squad ).Acceleration;
            for ( int i = 0; i < ticks; ++i ) {
                var gravity = ((IMotionField)fleet).GravityAt( _last );
                fleet.Step( );
                var now = fleet.Center( ship );
                if ( ++_seen > 1 ) {
                    var burn = ((now - _last) - (_last - _before)) / (dt * dt) - gravity;
                    if ( burn.Length( ) / limit > WorstBurn ) {
                        WorstBurn = burn.Length( ) / limit;
                        Worst = $"tick {fleet.Tick} {fleet.RoutePhase( ship )} left {fleet.RouteTicks( ship )} gravity {gravity.Length( ):F4} limit {limit:F4}";
                    }
                }
                _before = _last;
                _last = now;
                foreach ( var body in fleet.Bodies )
                    if ( body.Radius > 0 ) Closest = MathF.Min( Closest, WorldPoint.Distance( now, body.Center ) - body.Radius );
            }
        }

        // At true scale a tick is a quarter hour or more of real flight, far too long to read a burn off three positions
        // under gravity. The engine's work shows in the propellant instead: the delta-v a ship spends in a tick can be no
        // more than its thrust at the tick's lighter, end mass can give over the tick's seconds. An impulsive change of
        // velocity, such as braking at arrival with no burn, spends more than that and reads as over 100%.
        private void FlySol( int ticks ) {
            int row = ship.IsShip ? ship.Ship : fleet.FirstShip( ship.Squad );
            double left = fleet.SolDeltaV( row );
            for ( int i = 0; i < ticks; ++i ) {
                double seconds = fleet.SolSeconds( fleet.WorldTick + 1 ) - fleet.SolSeconds( fleet.WorldTick );
                fleet.Step( );
                double now = fleet.SolDeltaV( row ), spent = left - now, most = fleet.SolAcceleration( row ) * seconds;
                left = now;
                // A refuel at a port raises delta-v instead of spending it.
                if ( spent > 0 && most > 0 && spent / most > WorstBurn ) {
                    WorstBurn = (float)(spent / most);
                    Worst = $"tick {fleet.Tick} {fleet.RoutePhase( ship )} left {fleet.RouteTicks( ship )} spent {spent:F4} km/s of {most:F4}";
                }
                var position = fleet.Positions[row];
                foreach ( var body in fleet.Bodies )
                    if ( body.Radius > 0 ) Closest = MathF.Min( Closest, WorldPoint.Distance( position, body.Center ) - body.Radius );
            }
        }
    }

    private static void VerifyProjectCancellation( ) {
        const int home = FleetSimulation.Homeworld, moon = 3;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        var scout = new FleetSelection( 0 );
        var miner = new FleetSelection( 1 );
        int originalOre = fleet.Ore, originalEnergy = fleet.Energy;
        Require( FleetHud.Hit( new( 300, 205 ), 660, 500, fleet, home, new HudPanels { YardInspector = home } ).Action == HudAction.BuildShip &&
            FleetHud.Hit( new( 357, 205 ), 660, 500, fleet, home, new HudPanels { YardInspector = home } ).Action == HudAction.Panel,
            "the shipyard design Add button and independent queue row have distinct hit regions" );
        Span<HullBlueprint> civilian = stackalloc HullBlueprint[(int)HullBlueprint.Count], warships = stackalloc HullBlueprint[(int)HullBlueprint.Count];
        int civilianCount = FleetSimulation.YardHulls( false, civilian ), warshipCount = FleetSimulation.YardHulls( true, warships );
        Require( civilianCount + warshipCount == (int)HullBlueprint.Count &&
            civilian[..civilianCount].SequenceEqual( [HullBlueprint.Scout, HullBlueprint.Miner, HullBlueprint.Colony, HullBlueprint.MiningShip, HullBlueprint.Tanker, HullBlueprint.Freighter] ) &&
            warships[..warshipCount].SequenceEqual( [HullBlueprint.Corvette, HullBlueprint.Frigate, HullBlueprint.Destroyer, HullBlueprint.Cruiser, HullBlueprint.Battleship, HullBlueprint.Carrier, HullBlueprint.Titan] ),
            "the shipyard splits every hull into a civilian tab and a warship tab" );
        var militaryTab = new HudPanels { YardInspector = home, YardMilitary = true };
        var yardGame = new FleetSimulation( 3, 37, frontier: true );
        yardGame.StartScenario( ScenarioCatalog.Load( "assembly" ) );
        Require( FleetHud.Hit( new( 150, 125 ), 660, 500, fleet, home, new HudPanels { YardInspector = home } ) == new HudHit( HudAction.YardTab, 0 ) &&
            FleetHud.Hit( new( 250, 125 ), 660, 500, fleet, home, new HudPanels { YardInspector = home } ) == new HudHit( HudAction.YardTab, 1 ) &&
            fleet.ShipOrderBlock( home, HullBlueprint.Corvette ) == "REQUIRES AN ORBITAL SHIPYARD" &&
            FleetHud.Hit( new( 300, 160 ), 660, 500, fleet, home, militaryTab ).Action == HudAction.Panel &&
            yardGame.ShipOrderBlock( home, HullBlueprint.Corvette ) is null &&
            FleetHud.Hit( new( 300, 160 ), 660, 500, yardGame, home, militaryTab ) == new HudHit( HudAction.BuildShip, (int)HullBlueprint.Corvette ) &&
            FleetHud.Hit( new( 300, 160 ), 660, 500, fleet, home, new HudPanels { YardInspector = home } ) == new HudHit( HudAction.BuildShip, (int)HullBlueprint.Scout ),
            "the shipyard tabs switch between civilian hulls and warships; Add orders the hull on the row, and a dock without an orbital yard offers no warship" );
        Require( fleet.QueueShip( home, HullBlueprint.Miner ) && fleet.CancelShip( home, 0 ) &&
            fleet.YardQueue( home ).IsEmpty && fleet.Ore == originalOre && fleet.Energy == originalEnergy &&
            !fleet.CancelShip( home, 0 ), "civilian cancellation refunds ore and energy and releases the slot" );
        Require( !fleet.BuildFacility( home, PlanetFacility.Lab ) && !fleet.BuildFacility( home, PlanetFacility.Lab, scout ) &&
            fleet.BuildFacility( home, PlanetFacility.Lab, miner ) &&
            fleet.CancelSite( home, PlanetFacility.Lab ) && fleet.Ore == originalOre && fleet.Energy == originalEnergy,
            "a lab needs a constructor and cancellation refunds both resources" );

        Require( fleet.BeginSurvey( scout, moon ), "survey the Moon to discover a construction site" );
        AdvanceSurvey( fleet, moon, "Moon survey completes" );
        originalOre = fleet.Ore;
        Require( fleet.ConstructionBlock( moon, PlanetFacility.Mine, miner ) == "FOUND A COLONY FIRST" &&
            fleet.BuildFacility( moon, PlanetFacility.Skimmer, miner ) && fleet.SiteEnRoute( moon, PlanetFacility.Skimmer ),
            "a worker travels to build orbital extraction while the surface awaits colonists" );
        fleet.Step( );
        Require( fleet.SiteRemaining( moon, PlanetFacility.Skimmer ) == FleetSimulation.FacilityDuration,
            "travel does not consume orbital construction time" );
        Require( fleet.Duty( miner ) == FleetDuty.Construct && fleet.AssignedSite( miner.Squad ) == new SiteOrder( moon, PlanetFacility.Skimmer ),
            "the outliner shows a constructor on its way to a site as busy building" );
        Require( fleet.Orbit( miner, home ), "the constructor is called back to Earth" );
        fleet.Step( );
        int paidOre = fleet.Ore;
        for ( int i = 0; i < 30; ++i ) fleet.Step( );
        Require( fleet.SitePaused( moon, PlanetFacility.Skimmer ) && fleet.PausedConstruction == 1 &&
            fleet.SiteRemaining( moon, PlanetFacility.Skimmer ) == FleetSimulation.FacilityDuration &&
            paidOre < originalOre && fleet.Ore == paidOre && fleet.Duty( miner ) != FleetDuty.Construct,
            "a new order pauses unfinished orbital construction: the site keeps its progress and payment" );
        Require( fleet.BuildFacility( moon, PlanetFacility.Skimmer, miner ) && fleet.Ore == paidOre &&
            !fleet.SitePaused( moon, PlanetFacility.Skimmer ) && fleet.Duty( miner ) == FleetDuty.Construct,
            "a paused site resumes at no new cost" );
        // The Moon sits sixty Earth radii out, so the constructor's trip sets how long to wait.
        AdvanceUntil( fleet, () => fleet.StartedConstruction == 1, "orbital extraction starts when its constructor reaches the site",
            fleet.RouteTicks( miner ) + Pacing.Ticks( 2 ) );
        var site = fleet.SitePosition( moon, PlanetFacility.Skimmer, 1 );
        // Reaching the right orbit is only the first leg of the trip. Work starts beside the moving site.
        Require( fleet.SiteWorker( moon, PlanetFacility.Skimmer ) == miner && fleet.SolBody( 1 ) == moon &&
            WorldPoint.Distance( site, fleet.Center( miner ) ) <= 24 &&
            fleet.CancelSite( moon, PlanetFacility.Skimmer ) && fleet.SiteWorker( moon, PlanetFacility.Skimmer ) is null &&
            fleet.Ore == originalOre && !fleet.CancelSite( moon, PlanetFacility.Skimmer ), "orbital extraction stays near its builder and can be canceled" );
        Require( fleet.BuildFacility( moon, PlanetFacility.Skimmer, miner ), "canceled extraction can be rebuilt" );
        AdvanceUntil( fleet, () => fleet.Ore >= 205, "orbital extraction funds production and research", 6800 );
        Require( fleet.BuildYard( home, new( 2 ) ) && fleet.BuildFacility( home, PlanetFacility.Solar, miner ), "build yard and solar array" );
        // The constructor comes back from the Moon before the array goes up.
        AdvanceUntil( fleet, () => fleet.YardCount == 1 && fleet.EnergyIncome == 11, "the yard and additional energy income come online",
            fleet.RouteTicks( miner ) + 900 );
        Require( fleet.ExpeditionReadyInOrbit( 1 ) && fleet.ExpeditionReadyInOrbit( 2 ), "completed orbital projects release builders for expeditions" );
        Require( fleet.BuildFacility( home, PlanetFacility.Lab, new( 2 ) ), "build research lab" );
        AdvanceUntil( fleet, () => fleet.CanResearch( ResearchTopic.Industry ), "lab produces science for timed research" );
        int science = fleet.Science;
        originalEnergy = fleet.Energy;
        Require( fleet.StartResearch( ResearchTopic.Industry ) && !fleet.IndustryUpgrade &&
            fleet.ResearchRemaining == FleetSimulation.Tech( ResearchTopic.Industry ).Duration &&
            !fleet.StartResearch( ResearchTopic.Weapons ) && fleet.CancelResearch( ) && fleet.Science == science &&
            fleet.Energy == originalEnergy, "research is timed, a locked project cannot start, and cancellation releases its budget" );

        fleet.SetPlating( true );
        Require( fleet.QueueShip( home, HullBlueprint.Corvette ), "armored order queued" );
        var armored = fleet.YardQueue( home )[0];
        fleet.SetPlating( false );
        Require( fleet.QueueShip( home, HullBlueprint.Corvette ) && fleet.YardQueue( home )[1].Cost.Ore == 20 &&
            fleet.StartResearch( ResearchTopic.Industry ), "orders preserve purchase prices while research runs" );
        originalOre = fleet.Ore;
        originalEnergy = fleet.Energy;
        Require( fleet.CancelShip( home, 0 ) && fleet.Ore == originalOre + armored.Cost.Ore &&
            fleet.Energy == originalEnergy + armored.Cost.Energy && fleet.NavalReserved == 1 &&
            fleet.ShipRemaining( home ) == 160 && fleet.YardQueue( home )[0].Cost.Ore == 20,
            "canceling active work refunds its snapshot and starts the next job" );
        Require( fleet.CancelShip( home, 0 ) && fleet.NavalReserved == 0 && fleet.YardQueue( home ).IsEmpty &&
            !fleet.CancelShip( home, 0 ) && !fleet.CancelSite( home, PlanetFacility.Yard ),
            "completed infrastructure and empty queues reject cancellation" );
        AdvanceUntil( fleet, () => fleet.IndustryUpgrade, "industrial research completes", 1050 );
        var fireControl = FleetSimulation.Tech( ResearchTopic.Weapons ).Cost;
        string? shortfall = fleet.Energy >= fireControl.Energy && fleet.Science >= fireControl.Science && fleet.Ore >= fireControl.Ore ? null :
            "NEED " + string.Join( ", ", new[] { (fireControl.Ore - fleet.Ore, "ORE"), (fireControl.Energy - fleet.Energy, "ENERGY"),
                (fireControl.Science - fleet.Science, "SCIENCE") }.Where( lack => lack.Item1 > 0 ).Select( lack => $"{lack.Item1} {lack.Item2}" ) );
        Require( fleet.ResearchUnlocked( ResearchTopic.Weapons ) && !fleet.ResearchUnlocked( ResearchTopic.Escorts ) &&
            fleet.ResearchBlock( ResearchTopic.Weapons ) == shortfall && fleet.CanResearch( ResearchTopic.Weapons ) == (shortfall is null) &&
            fleet.Shortfall( new( fleet.Ore, fleet.Energy + 2, fleet.Science + 10 ) ) == "NEED 2 ENERGY, 10 SCIENCE" &&
            fleet.Shortfall( new( fleet.Ore, fleet.Energy, fleet.Science ) ) is null,
            "a finished prerequisite unlocks its project, and a short store names exactly what is missing" );
        Require( fleet.Hull( HullBlueprint.Corvette ).Cost.Ore == 14 && fleet.Hull( HullBlueprint.Corvette ).Duration == 100,
            "completed industry research reduces cost and time for new orders" );
        Require( fleet.ConstructionBlock( home, PlanetFacility.Habitat, miner ) == "REQUIRES HABITAT ENGINEERING" &&
            fleet.ConstructionBlock( moon, PlanetFacility.Observatory, miner ) == "FOUND A COLONY FIRST",
            "an uncolonized surface and locked habitat cannot accept construction" );
        Require( fleet.BuildFacility( home, PlanetFacility.Observatory, miner ), "an observatory uses a separate surface slot" );
        AdvanceUntil( fleet, () => fleet.ResearchRate >= 2 && fleet.CanResearch( ResearchTopic.Habitation ), "observatory increases research output" );
        Require( fleet.StartResearch( ResearchTopic.Habitation ) && fleet.ResearchRemaining < FleetSimulation.Tech( ResearchTopic.Habitation ).Duration,
            "additional science facilities shorten research time" );
        AdvanceUntil( fleet, () => fleet.HabitationUpgrade && fleet.CanAfford( FleetSimulation.Facility( PlanetFacility.Habitat ).Cost ),
            "habitat research and construction materials are ready" );
        int capacity = fleet.NavalCapacity;
        Require( fleet.BuildFacility( home, PlanetFacility.Habitat, miner ), "an O Neill habitat can be commissioned after research" );
        AdvanceUntil( fleet, () => fleet.SiteRemaining( home, PlanetFacility.Habitat ) == 0, "the orbital habitat completes" );
        Require( fleet.NavalCapacity == capacity + FleetSimulation.HabitatNavalCapacity, "the active habitat expands capacity" );
    }

    private static void VerifyMerchantChoices( ) {
        var trade = NewOffer( );
        var research = NewOffer( );
        int ore = trade.Ore, energy = trade.Energy, science = trade.Science;
        Require( trade.AcceptContract( MerchantDecision.Trade ) && trade.Ore == ore + 25 && trade.Energy == energy - 12 &&
            trade.Relationship( FactionId.Sol, FactionId.Merchants ) == Disposition.Allied && trade.MerchantCount == 1 &&
            !trade.AcceptContract( MerchantDecision.Research ), "trade signs one exclusive alliance and charges energy" );
        AdvanceUntil( trade, () => trade.MerchantShipments == 1, "the merchant agreement ships ore on a schedule" );
        Require( trade.Ore == ore + 37 && research.AcceptContract( MerchantDecision.Research ) &&
            research.Ore == ore - 15 && research.Science == science + 18 &&
            research.Relationship( FactionId.Sol, FactionId.Merchants ) == Disposition.Neutral,
            "the survey-data choice exchanges ore for science with no trade alliance" );
        var stacked = StatModifier<float>.FlatBonus( 4 ) + StatModifier<float>.Multiplier( 0.5f ) + StatModifier<float>.Multiplier( 2 );
        Require( stacked.Apply( 12 ) == 16, "flat modifiers fold before stacked factors" );
        var baseline = new ShipDesign( WeaponKind.Pulse, false );
        var normal = FleetSimulation.Flight( HullRole.Corvette, baseline, false );
        Require( FleetSimulation.Flight( HullRole.Scout, baseline, false ).Cruise >
            FleetSimulation.Flight( HullRole.Miner, baseline, false ).Cruise &&
            FleetSimulation.Flight( HullRole.Corvette, baseline with { Plating = true }, false ).TurnRate < normal.TurnRate &&
            FleetSimulation.Flight( HullRole.Corvette, baseline with { Drive = DriveModule.HighThrust }, true ).Acceleration > normal.Acceleration,
            "hull classes, mass, drive modules and tech all affect handling" );

        static FleetSimulation NewOffer( ) {
            var fleet = new FleetSimulation( 3, 37, frontier: true );
            Require( !fleet.AcceptContract( MerchantDecision.Trade ) && fleet.BeginSurvey( new( 0 ), 3 ),
                "merchant event requires a discovered prospect" );
            AdvanceUntil( fleet, () => fleet.HasMerchantOffer, "a prospect triggers a story choice", SurveyLimit( fleet, 3 ) );
            Require( fleet.Dispatch( fleet.DispatchCount - 1 ) == FrontierEvent.MerchantOffer,
                "the merchant choice appears in the dispatch log" );
            return fleet;
        }
    }

    private static void VerifyColoniesAndStorage( ) {
        const int home = FleetSimulation.Homeworld, giant = 2, moon = 3;
        const uint seed = 37;
        var fleet = new FleetSimulation( 3, seed, frontier: true );
        var campaign = new FleetCampaign( fleet, seed );
        var chart = campaign.System( FleetSimulation.Proxima );
        // At true scale the Moon is days away and Jupiter years, so the scout surveys the Moon first, then goes out to
        // Jupiter and prospects its moons while the constructor follows to build. With no aerobraking, coming home from
        // Jupiter to the Moon costs more than a nuclear-thermal tank holds, so the fleet carries the fusion drive.
        fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
        fleet.PlayerFaction.Unlock( ResearchTopic.Fusion );
        const int europa = SolarCatalog.Europa;
        Require( !fleet.QueueShip( home, HullBlueprint.Colony ) && fleet.BeginSurvey( new( 0 ), moon ),
            "a civilian dock cannot produce a colony ship" );
        AdvanceSurvey( fleet, moon, "survey the Moon for a settlement" );
        campaign.Advance( );
        Require( campaign.TryTakeEvent( out var program ) && program.Kind == CampaignEventKind.EconomicCharter &&
            fleet.AdoptCharter( EconomicCharter.Power ) && !fleet.AdoptCharter( EconomicCharter.Extraction ),
            "the first survey posts a choice that permanently selects one economy effect" );
        Require( fleet.BeginSurvey( new( 0 ), giant ), "the scout heads out to Jupiter" );
        AdvanceSurvey( fleet, giant, "survey the giant for orbital extraction" );
        Require( fleet.BuildFacility( giant, PlanetFacility.Skimmer, new( 1 ) ) &&
            fleet.BeginSurvey( new( 0 ), europa ), "prospecting and orbital construction can proceed together" );
        AdvanceUntil( fleet, () => fleet.HasDeposit( europa ) && fleet.Ore >= 250, "colony program funding", Voyage( fleet, new( 1 ) ) + 4500 );
        Require( fleet.BuildYard( home, new( 2 ) ) && fleet.BuildFacility( home, PlanetFacility.SurfaceStore ) &&
            fleet.SiteWorker( home, PlanetFacility.SurfaceStore ) is null && fleet.ResourceCapacity.Ore == 400,
            "surface crews begin a warehouse while the space constructor builds the yard" );
        AdvanceUntil( fleet, () => fleet.YardCount == 1, "orbital yard opens" );
        Require( fleet.ResourceCapacity is { Ore: 650, Energy: 500, Science: 450 } &&
            fleet.BuildFacility( home, PlanetFacility.OrbitalStore, new( 2 ) ) &&
            fleet.ColonyShipHint( ) == "BUILD A COLONY SHIP AT A SHIPYARD" && fleet.QueueShip( home, HullBlueprint.Colony ) &&
            fleet.ColonyShipHint( ) == "COLONY SHIP IN THE YARD QUEUE",
            "completed surface storage lifts caps and the orbital yard builds a colony hull" );
        AdvanceUntil( fleet, () => fleet.LastLaunch.Hull == HullBlueprint.Colony, "colony ship is commissioned" );
        int ship = fleet.LastLaunch.Ship, squad = fleet.SquadronOf( ship );
        var unit = new FleetSelection( squad, ship );
        Require( fleet.RenameShip( ship, " sunrise " ) && fleet.RenameFleetById( fleet.FleetId( squad ), "Survey Group" ) &&
            fleet.RenameBody( moon, "New Selene" ) && fleet.ShipName( ship ) == "SUNRISE" &&
            fleet.FleetName( squad ) == "SURVEY GROUP" && fleet.BodyName( moon ) == "NEW SELENE" &&
            !fleet.RenameShip( ship, "??" ), "names are validated and tied to live objects" );
        Require( fleet.ConstructionBlock( moon, PlanetFacility.Yard, new( 1 ) ) == "SHIPYARD NEEDS 6 POPULATION" &&
            fleet.ColonyBlock( moon, unit ) == "BUILD A LANDING DEPOT FIRST" &&
            fleet.BuildFacility( moon, PlanetFacility.Depot, new( 1 ) ), "survey alone cannot establish a colony or an orbital shipyard" );
        int depotLimit = ConstructionLimit( fleet, new( 1 ), PlanetFacility.Depot );
        for ( int step = 0; step < depotLimit && fleet.DepotAt( moon ) != 0; ++step ) {
            if ( step % Math.Max( 1, depotLimit / 16 ) == 0 )
                Console.WriteLine( "Lunar depot: " + fleet.SiteRendezvousDiagnostic( new( 1 ), moon, PlanetFacility.Depot ) );
            fleet.Step( );
        }
        Require( fleet.DepotAt( moon ) == 0, "landing depot supplies the colony: " +
            fleet.SiteRendezvousDiagnostic( new( 1 ), moon, PlanetFacility.Depot ) );
        Span<PlanetFacility> catalog = stackalloc PlanetFacility[FleetSimulation.FacilityCount];
        int catalogRows = fleet.CatalogSites( moon, SiteLayer.Orbit, catalog );
        Require( fleet.ColonyShipHint( ) is null && fleet.ColonyBlock( moon, null ) == "SELECT A COLONY SHIP" &&
            catalog[..catalogRows].IndexOf( PlanetFacility.Depot ) == catalogRows - 1 &&
            catalog[..catalogRows].IndexOf( PlanetFacility.Lab ) is >= 0 and var lab && lab < catalogRows - 1,
            "a built depot stays in the build list after the types still to build, and settling asks for the ship in service" );
        Require( fleet.ResourceCapacity is { Ore: 830, Energy: 750, Science: 500 } &&
            !fleet.BeginColony( giant, unit ) && fleet.BeginColony( moon, unit ) &&
            fleet.SiteRemaining( moon, PlanetFacility.Mine ) < 0 && fleet.Colony( moon ).WorkRemaining == FleetSimulation.ColonyDuration,
            "orbital storage expands caps and settlement requires a surveyed solid body" );
        int losses = fleet.ShipsLost, retiredFleet = fleet.FleetId( squad );
        AdvanceUntil( fleet, () => fleet.ColoniesFounded == 1, "colony ship lands after its transfer", Voyage( fleet, unit ) + 2000 );
        Require( !fleet.Alive( ship ) && fleet.ShipsLost == losses && !fleet.IsFleetLeader( squad ) &&
            fleet.FleetName( squad ) is null && fleet.Colony( moon ).Population == FleetSimulation.ColonyLandingPopulation &&
            fleet.SurfaceWorkLimit( moon ) == 1 && fleet.BuildFacility( moon, PlanetFacility.Mine ) &&
            fleet.SiteWorker( moon, PlanetFacility.Mine ) is null && fleet.ColonyShipHint( ) == "BUILD A COLONY SHIP AT A SHIPYARD",
            "founding consumes the ship, unlocks local surface crews, and the next colony needs a new hull" );
        AdvanceUntil( fleet, () => fleet.Colony( moon ).Population > FleetSimulation.ColonyLandingPopulation,
            "a settlement grows while housing remains", 1500 );
        Require( fleet.SiteRemaining( moon, PlanetFacility.Mine ) == 0 &&
            fleet.ConstructionBlock( moon, PlanetFacility.Observatory, null ) == "NO FREE SITE SLOTS",
            "a small body's physical capacity remains binding after population grows" );
        Require( fleet.QueueShip( home, HullBlueprint.Colony ), "another colony ship can be ordered" );
        AdvanceUntil( fleet, () => fleet.ActiveColonyShips( ) == 1, "replacement colony ship arrives" );
        Require( fleet.LastLaunch.Ship == ship && fleet.ShipName( ship ) is { } successor && successor != "SUNRISE" && fleet.FleetName( squad ) is null &&
            !fleet.RenameFleetById( retiredFleet, "Gone" ),
            "replacement ships have catalog names and never inherit the prior custom name" );

        Require( fleet.BuildFacility( home, PlanetFacility.Lab, new( 2 ) ), "the colony program can support a lab" );
        foreach ( var topic in new[] { ResearchTopic.Industry, ResearchTopic.Weapons, ResearchTopic.Escorts,
            ResearchTopic.Habitation, ResearchTopic.Drive, ResearchTopic.Astrometry, ResearchTopic.Fusion } ) {
            // Drive and Fusion were granted at the start so the hulls could fly to Jupiter and home again on real drives.
            if ( fleet.Researched( topic ) ) continue;
            AdvanceUntil( fleet, () => fleet.CanResearch( topic ), $"afford {topic}", 2500 );
            Require( fleet.StartResearch( topic ), $"start {topic}" );
            CampaignUntil( () => fleet.Researched( topic ), $"complete {topic}", 2500 );
            Require( campaign.TryTakeEvent( out var notice ) &&
                notice == new CampaignEvent( CampaignEventKind.ResearchComplete, fleet, topic ) &&
                !campaign.TryTakeEvent( out _ ), "research queues exactly one briefing for its originating system" );
        }
        Require( fleet.CanChartSystem( FleetSimulation.Proxima ) && fleet.EscortsUpgrade && fleet.FusionUpgrade,
            "completed research charts Proxima and unlocks expeditions and frigates" );
        fleet.CycleModule( ModuleSlot.Shield, frigate: true );
        var frigate = fleet.FrigateDesign;
        Require( frigate != fleet.Design && fleet.QueueShip( home, HullBlueprint.Frigate ) && fleet.NavalReserved == 2 &&
            fleet.YardQueue( home )[0].Design == frigate, "frigate uses a separate fit and two naval slots" );
        AdvanceUntil( fleet, () => fleet.LastLaunch.Hull == HullBlueprint.Frigate, "escort frigate launches" );
        int escort = fleet.LastLaunch.Ship;
        Require( fleet.Hull( escort ) == 124 && fleet.Loadout( escort ) == frigate && fleet.NavalUsed == 2 && fleet.NavalReserved == 0,
            "frigate reserves and launches one heavier hull" );

        FleetSelection homewardScout = new( 0 ), homewardConstructor = new( 2 );
        Require( fleet.Orbit( homewardScout, home ) && fleet.Orbit( homewardConstructor, home ),
            "scout and constructor return to the departure port" );
        // The scout starts at a Jovian moon. Let it leave the moon and plan the interplanetary leg before timing its return.
        AdvanceUntil( fleet, () => fleet.ScheduledArrivalTicks( homewardScout ) > 0 || fleet.SolBody( 0 ) == home,
            "scout plans the Earth transfer", Voyage( fleet, homewardScout ) );
        int homeward = Math.Max( fleet.ScheduledArrivalTicks( homewardScout ), fleet.RouteTicks( homewardConstructor ) );
        AdvanceUntil( fleet, () => fleet.SolBody( 0 ) == home && fleet.SolBody( 2 ) == home &&
            fleet.RouteTicks( homewardScout ) == 0 && fleet.RouteTicks( homewardConstructor ) == 0,
            "expedition ships dock in Earth orbit", homeward + Pacing.Ticks( 30 ) );
        var selected = new bool[fleet.Capacity];
        selected[0] = selected[2] = selected[escort] = true;
        int originShips = fleet.CyanCount;
        Require( campaign.Depart( selected ) && campaign.InTransit is { Hulls.Length: 3 } &&
            fleet.CyanCount == originShips - 3 && fleet.NavalUsed == 0 &&
            !campaign.Depart( selected ), "departure atomically removes the expedition from Sol and prevents a duplicate" );
        var expedition = campaign.InTransit.GetValueOrDefault( );
        // Sol's work changes the faction's shared stores, so the chart's own state is compared without them.
        ulong chartBeforeArrival = chart.StateHash( account: false );
        CampaignUntil( () => fleet.Tick == expedition.ArrivalTick - 1, "expedition is approaching Proxima", FleetSimulation.ExpeditionDuration );
        Require( chart.StateHash( account: false ) == chartBeforeArrival && !chart.CanSeeContacts && campaign.HullsAt( FleetSimulation.Proxima ) == 0 &&
            !campaign.TryTakeEvent( out _ ), "visiting a remote chart cannot advance remote state or reveal the expedition before arrival" );
        fleet.Step( );
        campaign.Advance( );
        var destination = campaign.System( FleetSimulation.Proxima );
        var unviewed = new FleetCampaign( new FleetSimulation( 3, seed, frontier: true ), seed ).System( FleetSimulation.Proxima );
        unviewed.AttachFaction( fleet.PlayerFaction );
        Require( campaign.InTransit is null && campaign.Arrived && campaign.HullsAt( FleetSimulation.Proxima ) == 3 &&
            destination.Tick == 0 && unviewed.Receive( expedition, fleet.Tick ) && destination.StateHash( ) == unviewed.StateHash( ) &&
            campaign.TryTakeEvent( out var arrival ) && arrival == new CampaignEvent( CampaignEventKind.Arrival, destination ) &&
            !destination.Receive( expedition, fleet.Tick ), "arrival is independent of chart viewing and emits a single briefing" );
        int scout = destination.FirstPlayerSquad( );
        Require( destination.BeginSurvey( new( scout ), home ), "the expedition scout can survey the receiver world" );
        CampaignUntil( () => destination.Planet( home ).Surveyed, "receiver surveyed" );
        Require( destination.BuildFacility( home, PlanetFacility.Lab, new( scout + 1 ) ), "the expedition constructor repairs the receiver" );
        CampaignUntil( () => destination.ReceiverOnline, "receiver restored" );
        Require( destination.Tick == fleet.Tick - expedition.ArrivalTick && campaign.TryTakeEvent( out var charter ) &&
            charter == new CampaignEvent( CampaignEventKind.ReceiverDecision, destination ) && !campaign.TryTakeEvent( out _ ),
            "both systems progress offscreen and the restored receiver posts one decision" );
        Require( !destination.ReceiverSecured && destination.CommissionReceiver( ReceiverCharter.Shared ) &&
            destination.ReceiverSecured && !destination.CommissionReceiver( ReceiverCharter.Independent ) &&
            destination.Relationship( FactionId.Sol, FactionId.Consortium ) == Disposition.Allied,
            "choosing a charter resolves the receiver and changes the faction relationship" );
        CampaignUntil( () => campaign.TryTakeEvent( out var ending ) &&
            ending == new CampaignEvent( CampaignEventKind.CrossingComplete, destination ), "the campaign posts the shared ending" );
        fleet.Step( );
        campaign.Advance( );
        Require( !campaign.TryTakeEvent( out _ ), "ending does not repeat" );

        foreach ( var topic in new[] { ResearchTopic.FleetLogistics, ResearchTopic.SurfaceEngineering, ResearchTopic.OrbitalEngineering,
                     ResearchTopic.HeavyFrames, ResearchTopic.CapitalFrames } ) {
            CampaignUntil( () => fleet.CanResearch( topic ), $"fund {topic}", 4000 );
            Require( fleet.StartResearch( topic ), $"start {topic}" );
            CampaignUntil( () => fleet.Researched( topic ), $"complete {topic}", 4000 );
        }
        Require( fleet.ResearchBlock( ResearchTopic.HeavyIndustry ) == "SPECIALIZED IN FLEET LOGISTICS" &&
            !fleet.StartResearch( ResearchTopic.HeavyIndustry ), "mutually exclusive doctrines lock after completion" );
        int capacity = fleet.NavalCapacity;
        Require( fleet.UpgradeSite( home, PlanetFacility.Yard ) && fleet.NavalCapacity == capacity &&
            !fleet.UpgradeSite( home, PlanetFacility.Yard ), "orbital upgrades reserve one order without granting capacity early" );
        int stock = fleet.OreIncome;
        Require( fleet.UpgradeSite( moon, PlanetFacility.Mine ), "surface extraction can be upgraded in place" );
        CampaignUntil( () => fleet.SiteUpgradeRemaining( home, PlanetFacility.Yard ) == 0 &&
            fleet.SiteUpgradeRemaining( moon, PlanetFacility.Mine ) == 0, "both structure upgrades complete" );
        Require( fleet.NavalCapacity > capacity && fleet.OreIncome > stock && fleet.QueueShip( home, HullBlueprint.Destroyer ),
            "finished upgrades improve real outputs and the researched ship tier queues" );
        VerifyMassDriver( fleet, moon );

        var independent = new FleetSimulation( 3, 37, frontier: true, system: FleetSimulation.Proxima );
        Require( independent.Receive( expedition, expedition.ArrivalTick ), "alternate charter starts from the same expedition" );
        int independentScout = independent.FirstPlayerSquad( );
        Require( independent.BeginSurvey( new( independentScout ), home ), "independent expedition surveys the receiver" );
        AdvanceUntil( independent, () => independent.Planet( home ).Surveyed, "alternate receiver surveyed" );
        Require( independent.BuildFacility( home, PlanetFacility.Lab, new( independentScout + 1 ) ), "independent crew restores the receiver" );
        AdvanceUntil( independent, () => independent.ReceiverOnline, "alternate receiver restored" );
        Require( independent.CommissionReceiver( ReceiverCharter.Independent ) && independent.AmberCount > 0 && !independent.ReceiverSecured,
            "an independent charter brings in Rival Command and gates the campaign ending" );
        for ( int enemy = 0; enemy < independent.Count; ++enemy )
            if ( independent.FactionOf( enemy ) == FactionId.Rival ) independent.ApplyHullDamage( enemy, FleetSimulation.HullCapacity );
        Require( independent.ReceiverSecured, "the independent route completes after defeating the rival fleet" );

        void CampaignUntil( Func<bool> condition, string name, int limit = 900 ) {
            for ( int i = 0; i < limit; ++i ) {
                if ( condition( ) ) return;
                fleet.Step( );
                campaign.Advance( );
            }
            Require( condition( ), name );
        }
    }

    // Crews on the Lunar Larder playtest: Earth's spacefarers man its lab, array and yard, Luna's settlers man their own
    // depot, and a structure nobody can crew falls back to food.json's uncrewed share of its output, which the inspector
    // names. Earth's crews away from Earth are what its export store feeds, and a skirmish ignores crews altogether.
    private static void VerifyCrews( ) {
        var table = FleetSimulation.Food;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
        int moon = SolarCatalog.Find( "moon" );
        const int earth = FleetSimulation.Homeworld;
        fleet.Step( );
        int people = fleet.Colony( earth ).Population;
        Require( fleet.CrewsActive && fleet.HomeworldCrewPool == people * table.HomeworldCrewPerPopulation &&
            fleet.CrewOf( earth, PlanetFacility.Lab ) == CrewSource.Homeworld && fleet.CrewOf( earth, PlanetFacility.Solar ) == CrewSource.Homeworld &&
            fleet.CrewOf( earth, PlanetFacility.Yard ) == CrewSource.Homeworld && fleet.CrewOf( moon, PlanetFacility.Depot ) == CrewSource.Local &&
            fleet.UncrewedStructures == 0 && fleet.HomeworldCrewDeployed == 0 && fleet.FoodDemand( earth ) == 0 &&
            fleet.CrewWorking == FleetSimulation.CrewNeed( PlanetFacility.Lab ) + FleetSimulation.CrewNeed( PlanetFacility.Solar ) +
                FleetSimulation.CrewNeed( PlanetFacility.Yard ) + FleetSimulation.CrewNeed( PlanetFacility.Depot ),
            $"Earth crews its own structures and Luna its depot ({fleet.CrewWorking}/{fleet.CrewAvailable})" );
        int science = fleet.ScienceIncome, solar = fleet.SiteOutput( earth, PlanetFacility.Solar );

        // One head of population on Earth crews only the lab; the array and the yard run on automation.
        fleet.SetPopulationForTest( earth, 1 );
        Require( fleet.HomeworldCrewPool == table.HomeworldCrewPerPopulation && fleet.Crewed( earth, PlanetFacility.Lab ) &&
            !fleet.Crewed( earth, PlanetFacility.Solar ) && fleet.UncrewedStructures == 2 && fleet.ScienceIncome == science &&
            fleet.SiteOutput( earth, PlanetFacility.Solar ) == solar * table.UncrewedPercent / 100 &&
            fleet.CrewShortfall( earth, PlanetFacility.Solar ) is { } reason && reason.StartsWith( "NO CREW" ) &&
            fleet.CrewShortfall( earth, PlanetFacility.Lab ) is null,
            $"structures nobody can crew make {table.UncrewedPercent}% and say why" );

        // With Luna empty, Earth crews the depot too, and the export store feeds that crew.
        fleet.SetPopulationForTest( earth, people );
        fleet.SetPopulationForTest( moon, 0 );
        Require( fleet.CrewOf( moon, PlanetFacility.Depot ) == CrewSource.Homeworld && fleet.HomeworldCrewDeployed == FleetSimulation.CrewNeed( PlanetFacility.Depot ) &&
            fleet.FoodDemand( earth ) == fleet.HomeworldCrewDeployed * table.Consumption && fleet.GrowthLimit( earth ) is not "CREWS HUNGRY",
            "Earth's crews away from Earth eat from its export store" );

        var skirmish = new FleetSimulation( 3, 37, frontier: true );
        Require( !skirmish.CrewsActive && skirmish.Crewed( FleetSimulation.Homeworld, PlanetFacility.Solar ) && skirmish.CrewAvailable == 0,
            "a game without the campaign calendar keeps every structure crewed" );
    }

    // The outliner reads each fleet's order and readiness: hull share, and the propellant of the ship that limits its
    // range. Picking a fleet opens a quick-order strip under its row whose buttons hit as that fleet's orders.
    private static void VerifyOutlinerOrders( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
        fleet.Step( );
        int squad = fleet.FirstPlayerSquad( );
        Require( squad >= 0, "the scenario starts with a player fleet" );
        var readiness = fleet.Readiness( squad );
        Require( readiness.Hull > 0 && readiness.Hull <= 1 && (!fleet.TrueScale || readiness.Fuelled && fleet.Alive( readiness.LimitingShip )),
            $"a fleet reports its hull ({readiness.Hull:P0}) and its limiting ship's propellant ({readiness.Propellant:P0})" );
        float lowest = 1;
        for ( int ship = 0; ship < fleet.Count; ++ship ) {
            if ( !fleet.Alive( ship ) || fleet.FleetId( fleet.SquadronOf( ship ) ) != fleet.FleetId( squad ) ) continue;
            var single = fleet.Readiness( squad, ship );
            if ( single.Fuelled ) lowest = MathF.Min( lowest, single.Propellant );
        }
        Require( !readiness.Fuelled || readiness.Propellant == lowest, "the fleet's propellant gauge is its emptiest ship's" );
        var before = fleet.Duty( new( squad ) );
        Require( before is FleetDuty.Orbiting or FleetDuty.Holding or FleetDuty.Auto, $"a fleet at rest reads as parked ({before})" );
        int mars = SolarCatalog.Find( "mars" ), moon = SolarCatalog.Find( "moon" );
        int body = fleet.Orbit( new( squad ), mars ) ? mars : fleet.Orbit( new( squad ), moon ) ? moon : -1;
        Require( body >= 0 && fleet.Duty( new( squad ) ) == FleetDuty.Transfer && fleet.Plan( new( squad ) ).Body == body,
            "an orbit order elsewhere reads as a transfer to that body" );

        var panels = new HudPanels { OrderFleet = fleet.FleetId( squad ) };
        const int width = 1600, height = 900;
        float scale = HudCanvas.ScaleFor( width, height );
        int row = 0, strip = -1;
        foreach ( var entry in FleetHud.OutlinerRowsForTest( fleet, panels ) ) {
            if ( entry.Squad == squad && entry.Ship == -2 ) { strip = row; break; }
            ++row;
        }
        Require( strip >= 1, "the picked fleet's quick orders sit under its row" );
        // Every quick-order word, and the longest panel button words, show whole from a laptop to a 4K screen.
        foreach ( var (w, h) in new[] { (1280, 800), (1920, 1080), (2560, 1440), (3840, 2160) } ) {
            float at = HudCanvas.ScaleFor( w, h );
            foreach ( string word in new[] { "HOME", "FUEL", "FIX", "AUTO", "AGGR", "PASV", "NORM" } )
                Require( HudCanvas.Fits( word.Length, FleetHud.StripWidth - 4, .8f, at ), $"the quick order {word} shows whole at {w}x{h}" );
            Require( HudCanvas.Fits( "MORE FITTINGS".Length, 112 - 12, 1.04f, at ), $"the designer's MORE FITTINGS button shows whole at {w}x{h}" );
            float detail = Math.Clamp( w / at * .27f, 170, 250 ) - 12;
            string reason = HudCanvas.ShortReason( "OPENS WITH 2 MORE CISLUNAR PROJECTS, 1 MORE SURVEY", detail, 1.04f, at );
            Require( HudCanvas.Fits( reason.Length, detail, 1.04f, at ) && reason.Contains( "2 CISLUNAR" ) && reason.Contains( "1 SURV" ),
                $"a long research block reason is worded shorter to fit the detail button at {w}x{h} ({reason})" );
        }
        float y = 106 + strip * 24 + 10;
        var home = FleetHud.Hit( new Vector2( 40, y ) * scale, width, height, fleet, -1, panels );
        var duty = FleetHud.Hit( new Vector2( 140, y ) * scale, width, height, fleet, -1, panels );
        Require( home == new HudHit( HudAction.QuickOrder, squad * (int)QuickOrder.Count + (int)QuickOrder.Home ) &&
            duty == new HudHit( HudAction.QuickOrder, squad * (int)QuickOrder.Count + (int)QuickOrder.Duty ),
            $"the strip's buttons send that fleet's orders ({home}, {duty})" );
        Require( FleetHud.OutlinerRowsForTest( fleet, new HudPanels( ) ).All( entry => entry.Ship != -2 ),
            "no strip shows before a fleet is picked" );
    }

    // The Sol food loop on the Lunar Larder playtest: Luna's settlers eat down their stores, go short, lose a settler
    // after the grace weeks, and recover on a freighter route from Earth. Every weekly settlement balances per world,
    // and food in stores, in holds and lost to a destroyed freighter always sums to what was grown less what was eaten
    // or spoiled, through reroutes, full stores, cancellation and loss.
    private static void VerifyFoodLoop( ) {
        var table = FleetSimulation.Food;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
        int moon = SolarCatalog.Find( "moon" ), mars = SolarCatalog.Find( "mars" );
        const int earth = FleetSimulation.Homeworld;
        int week = Pacing.Table.ProductionCycleTicks;
        Require( fleet.FoodActive && fleet.Colony( moon ).Population == 3 && fleet.FoodStock( moon ) == 12 && fleet.FoodStock( earth ) == table.HomeworldOpeningStock &&
            fleet.FoodDemand( moon ) == 3 * table.Consumption && fleet.FoodDemand( earth ) == 0 && fleet.FoodProduction( earth ) == table.HomeworldSurplus &&
            fleet.FoodCapacity( moon ) == table.BaseStorage + table.Storage[(int)PlanetFacility.Depot] &&
            fleet.FoodCapacity( earth ) == table.HomeworldStorage && fleet.GrowthLimit( moon ) == "NEEDS RELIABLE FOOD",
            "Lunar Larder starts with a hungry three-settler Luna and Earth's opening export store" );

        int bodies = fleet.Bodies.Length;
        var settled = new int[bodies];
        for ( int body = 0; body < bodies; ++body ) settled[body] = fleet.FoodStock( body );
        long grown = 0, eaten = 0, spoiled = 0;
        long start = Holdings( );
        long Holdings( ) {
            long sum = fleet.FoodInTransit + fleet.FoodLostInTransit;
            for ( int body = 0; body < bodies; ++body ) sum += fleet.FoodStock( body );
            return sum;
        }
        void Step( ) {
            fleet.Step( );
            if ( fleet.Tick % week == 0 ) {
                for ( int body = 0; body < bodies; ++body ) {
                    if ( !fleet.FoodAccount( body ) && settled[body] == 0 ) continue;
                    var ledger = fleet.FoodWeek( body );
                    int expected = settled[body] + ledger.Produced + ledger.Delivered + ledger.Returned - ledger.Exported - ledger.Consumed - ledger.Overflow;
                    if ( fleet.FoodStock( body ) != expected || ledger.Consumed + ledger.Shortfall != ledger.Demand || fleet.FoodStock( body ) > fleet.FoodCapacity( body ) )
                        throw new InvalidOperationException( $"Fleet qualification failed: week ending {fleet.Tick} at {fleet.BodyName( body )} settles {ledger} from {settled[body]} to {fleet.FoodStock( body )}." );
                    settled[body] = fleet.FoodStock( body );
                    grown += ledger.Produced;
                    eaten += ledger.Consumed;
                    spoiled += ledger.Overflow;
                }
            }
            if ( Holdings( ) != start + grown - eaten - spoiled )
                throw new InvalidOperationException( $"Fleet qualification failed: food is not conserved at tick {fleet.Tick} ({Holdings( )} held, {start} + {grown} - {eaten} - {spoiled})." );
        }
        void Weeks( int count ) {
            for ( int i = 0; i < count * week; ++i ) Step( );
        }
        void Until( Func<bool> condition, string name, int limit ) {
            for ( int i = 0; i < limit && !condition( ); ++i ) Step( );
            Require( condition( ), name );
        }

        // The first week lands on a production boundary: the stores and ledgers settle exactly once.
        Until( () => fleet.Tick % week == 0, "the campaign reaches its first weekly settlement", week );
        Require( fleet.FoodWeek( moon ) is { Demand: 3, Consumed: 3, Shortfall: 0, Produced: 0 } && fleet.FoodStock( moon ) == 9 &&
            fleet.FoodWeek( earth ) is { Produced: var surplus, Consumed: 0 } && surplus == table.HomeworldSurplus && fleet.FoodStock( earth ) == table.HomeworldOpeningStock + surplus,
            "the first week feeds Luna from its stores and adds the surplus to Earth's export store" );
        Require( fleet.FoodWarning( moon ) && fleet.FoodRunway( moon ) == 3 && fleet.FoodCoverTenths( moon ) == 30 &&
            fleet.FoodWarningsRaised == 1 && fleet.LastFoodWarningBody == moon,
            "Luna raises one warning of a shortage with three weeks of cover and no route" );

        // Rations stretch the stores and stop growth; lifting them restores the full demand.
        Require( fleet.SetRationing( moon, true ) && fleet.FoodDemand( moon ) == 2 && fleet.GrowthLimit( moon ) == "ON RATIONS" &&
            fleet.SetRationing( moon, false ) && fleet.FoodDemand( moon ) == 3 && !fleet.SetRationing( earth, true ),
            "the recovery order cuts Luna's demand by a quarter and only colonies take it" );

        // With no route the stores run out, the shortage counts up, and the grace weeks pass before anyone leaves.
        Until( () => fleet.FoodShortageWeeks( moon ) > 0, "Luna runs short", 6 * week );
        Require( fleet.FoodStock( moon ) == 0 && fleet.FoodWeek( moon ).Shortfall > 0 && fleet.GrowthLimit( moon ) == "FOOD SHORTAGE" &&
            fleet.Colony( moon ).Population == 3, "an empty store leaves Luna unfed and stops its growth" );
        Weeks( table.GraceWeeks - 1 );
        Require( fleet.FoodShortageWeeks( moon ) == table.GraceWeeks && fleet.Colony( moon ).Population == 3 && fleet.ColonistsDeparted == 0,
            "nobody leaves during the grace weeks" );
        Weeks( 1 );
        Require( fleet.Colony( moon ).Population == 2 && fleet.ColonistsDeparted == 1 && fleet.LastDepartureBody == moon && fleet.FoodWarningsRaised == 1,
            "one settler leaves Luna each week once the grace weeks run out" );

        // A freighter route from Earth: blocks first, then a recovery order that reserves food at dispatch.
        int freighter = fleet.IdleFreighter( ), exportStore = fleet.FoodStock( earth );
        Require( freighter >= 0 && fleet.FoodRouteBlock( 0, earth, moon ) == "NEEDS A FREIGHTER" &&
            fleet.FoodRouteBlock( freighter, moon, moon ) == "PICK ANOTHER DESTINATION" &&
            fleet.FoodRouteBlock( freighter, earth, mars ) == "DESTINATION NEEDS A COLONY" &&
            fleet.FoodRouteBlock( freighter, earth, earth ) == "PICK ANOTHER DESTINATION",
            "food routes need a freighter and a colony to feed" );
        Require( fleet.SetFoodRoute( freighter, earth, moon ) && fleet.FoodRouteTo( moon ) >= 0,
            "the freighter takes a food route from Earth to Luna" );
        Until( () => fleet.FoodInTransit > 0, "the freighter loads Earth's export store", Pacing.Ticks( 2 ) );
        int aboard = fleet.FoodInTransit;
        Require( aboard == Math.Min( fleet.FoodCargo( freighter ), exportStore ) && fleet.FoodStock( earth ) == exportStore - aboard &&
            fleet.FoodRoutes[fleet.FoodRouteOf( freighter )].Leg == RouteLeg.Outbound,
            "the hold takes up to its cargo from Earth and sets out for Luna" );

        // Sending the freighter elsewhere holds its cargo; setting the route again sends the same cargo on.
        Require( fleet.Orbit( new( freighter ), mars ), "the freighter accepts a diversion" );
        Step( );
        Require( fleet.FoodRoutes[fleet.FoodRouteOf( freighter )] is { Leg: RouteLeg.Held } held && held.Aboard == aboard &&
            fleet.FoodRouteTo( moon ) < 0, "a diverted freighter holds its cargo and stops counting as Luna's supply" );
        Require( fleet.SetFoodRoute( freighter, earth, moon ) && fleet.FoodRoutes[fleet.FoodRouteOf( freighter )] is { Leg: RouteLeg.Outbound } resumed &&
            resumed.Aboard == aboard, "resetting the route sends the held cargo on to Luna" );
        Until( () => fleet.FoodRoutes[fleet.FoodRouteOf( freighter )].Delivered > 0, "the freighter delivers to Luna", Pacing.Ticks( 20 ) );
        int population = fleet.Colony( moon ).Population;
        Until( () => fleet.FoodShortageWeeks( moon ) == 0, "Luna's shortage ends after a delivery", 2 * week );
        Require( fleet.Colony( moon ).Population == population && fleet.FoodWeek( moon ).Delivered > 0,
            "a fed colony stops losing settlers" );

        // Luna's store fills; what no longer fits rides home and goes back into Earth's store.
        Until( () => fleet.FoodWeek( earth ).Returned > 0, "a full Luna sends surplus cargo back to Earth", 30 * week );
        Require( fleet.FoodFreeSpace( moon ) < fleet.FoodCargo( freighter ) && fleet.GrowthLimit( moon ) is null or "HOUSING FULL",
            "a well-stocked Luna grows again" );

        // Cancelling with food aboard brings it home; the route closes once it is unloaded.
        Until( () => fleet.FoodInTransit > 0 && fleet.FoodRoutes[fleet.FoodRouteOf( freighter )].Leg == RouteLeg.Outbound,
            "the freighter sets out loaded again", 4 * week );
        Require( fleet.CancelFoodRoute( freighter ) && fleet.FoodRoutes[fleet.FoodRouteOf( freighter )].Leg == RouteLeg.Returning,
            "a cancelled route with cargo turns for home" );
        int returningAt = fleet.Tick;
        var returningShip = fleet.FirstShip( freighter );
        for ( int i = 0; i < Pacing.Ticks( 20 ) + week && fleet.FoodRouteOf( freighter ) >= 0; ++i ) Step( );
        int currentRoute = fleet.FoodRouteOf( freighter );
        Require( currentRoute < 0, $"the returning freighter unloads and closes its route (from {returningAt} to {fleet.Tick}: {(currentRoute < 0 ? "CLOSED" : fleet.FoodRoutes[currentRoute].ToString())}; host {fleet.SolBody( returningShip )}, phase {fleet.SolPhase( returningShip )}, target {fleet.Plan( new( freighter ) ).Body}, Earth stock {fleet.FoodStock( earth )}/{fleet.FoodCapacity( earth )}, next settlement in {week - fleet.Tick % week})" );
        Require( fleet.FoodInTransit == 0 && fleet.FoodLostInTransit == 0, "cancellation accounts for every unit it carried" );

        // A destroyed freighter loses its cargo, once.
        Require( fleet.SetFoodRoute( freighter, earth, moon ), "the route restarts" );
        Until( () => fleet.FoodInTransit > 0, "the restarted route loads", Pacing.Ticks( 20 ) );
        int lost = fleet.FoodInTransit;
        fleet.ApplyHullDamage( fleet.FirstShip( freighter ), FleetSimulation.HullCapacity );
        Step( );
        Require( fleet.FoodRouteOf( freighter ) < 0 && fleet.FoodInTransit == 0 && fleet.FoodLostInTransit == lost,
            "a destroyed freighter's cargo is written off exactly once" );
        Weeks( 1 );
        Require( fleet.FoodLostInTransit == lost, "lost cargo is not counted again" );

        // With nothing exporting, Earth's store fills and the surplus beyond it is sold on the home market.
        Until( () => fleet.FoodWeek( earth ).Overflow > 0, "Earth's export store overflows", 30 * week );
        Require( fleet.FoodStock( earth ) == fleet.FoodCapacity( earth ), "overflow leaves Earth's store exactly full" );
        Console.WriteLine( $"PASS: food loop on Lunar Larder ({grown} grown, {eaten} eaten, {spoiled} over capacity, {lost} lost, week {week} ticks)." );
    }

    // The three farms: orbital hydroponics and bioreactors draw energy and grow anywhere; surface greenhouses are free to
    // run but grow in proportion to sunlight and cannot be built where it is too faint. Lunar Larder gains a seeded
    // Europa colony for the outer-system case.
    private static void VerifyFarms( ) {
        var table = FleetSimulation.Food;
        var scenario = ScenarioCatalog.Load( "lunar-larder" );
        int moon = SolarCatalog.Find( "moon" ), mars = SolarCatalog.Find( "mars" ), europa = SolarCatalog.Find( "europa" );
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( scenario with { Colonies = [.. scenario.Colonies, new( europa, 3, 30, [PlanetFacility.Depot, PlanetFacility.Hydroponics] )] } );
        Require( fleet.Sunlight( moon ) == 100 && fleet.Sunlight( mars ) is >= 40 and <= 46 && fleet.Sunlight( europa ) is > 0 and < 10,
            $"sunlight falls with the square of distance and a moon takes its planet's (Mars {fleet.Sunlight( mars )}%, Europa {fleet.Sunlight( europa )}%)" );
        int hydroponics = fleet.SiteOutput( europa, PlanetFacility.Hydroponics );
        Require( fleet.SiteRemaining( europa, PlanetFacility.Hydroponics ) == 0 && hydroponics == FleetSimulation.Facility( PlanetFacility.Hydroponics ).Output &&
            fleet.FoodProduction( europa ) == hydroponics && fleet.FarmOutput( europa, PlanetFacility.Hydroponics ) == hydroponics,
            "orbital hydroponics grows its full output under grow lights in the outer system" );
        Require( fleet.ConstructionBlock( europa, PlanetFacility.Greenhouse, null ) == "TOO LITTLE SUNLIGHT" &&
            fleet.ConstructionBlock( moon, PlanetFacility.Greenhouse, null ) is null && fleet.ConstructionBlock( europa, PlanetFacility.Bioreactor, null ) is null,
            "greenhouses need sunlight; bioreactors do not" );
        int upkeep = fleet.EnergyUpkeep;
        Require( fleet.BuildFacility( moon, PlanetFacility.Greenhouse ) && fleet.BuildFacility( europa, PlanetFacility.Bioreactor ),
            "Luna's settlers raise greenhouses and Europa's raise bioreactors" );
        AdvanceUntil( fleet, () => fleet.SiteRemaining( moon, PlanetFacility.Greenhouse ) == 0 && fleet.SiteRemaining( europa, PlanetFacility.Bioreactor ) == 0,
            "both colony farms come online", Pacing.Ticks( 100 ) );
        int greenhouse = fleet.SiteOutput( moon, PlanetFacility.Greenhouse ), bioreactor = fleet.SiteOutput( europa, PlanetFacility.Bioreactor );
        Require( greenhouse == FleetSimulation.Facility( PlanetFacility.Greenhouse ).Output && fleet.FoodProduction( moon ) == greenhouse &&
            bioreactor == FleetSimulation.Facility( PlanetFacility.Bioreactor ).Output && fleet.FoodProduction( europa ) == hydroponics + bioreactor,
            "a fully lit greenhouse and a bioreactor add their output to their colonies' weekly food" );
        Require( fleet.EnergyUpkeep == upkeep + table.Energy[(int)PlanetFacility.Bioreactor] && table.Energy[(int)PlanetFacility.Greenhouse] == 0,
            $"a bioreactor draws its weekly energy and a greenhouse draws none ({upkeep} to {fleet.EnergyUpkeep})" );
        int week = Pacing.Table.ProductionCycleTicks;
        AdvanceUntil( fleet, () => fleet.Tick % week == 0, "a weekly settlement follows", week );
        Require( fleet.FoodWeek( moon ).Produced == greenhouse && fleet.FoodWeek( europa ).Produced == hydroponics + bioreactor,
            "each settlement credits the farms' output" );
        Console.WriteLine( $"PASS: farms (greenhouse {greenhouse}, Mars light {fleet.Sunlight( mars )}%, Europa light {fleet.Sunlight( europa )}%, hydroponics {hydroponics}, bioreactor {bioreactor})." );
    }

    // A full science store speeds research up: each week the running project burns economy.json's share of the science its
    // funding no longer needs into research work. Earth's own grid is a starting bonus that tapers to its floor.
    // Pausing or switching research keeps its progress, resuming costs nothing, and only abandoning a project refunds it.
    private static void VerifyResearchShelf( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        Require( fleet.BuildFacility( FleetSimulation.Homeworld, PlanetFacility.Lab, new( 1 ) ), "a homeworld lab is ordered" );
        AdvanceUntil( fleet, () => fleet.ScienceIncome > 0, "the lab comes online" );
        fleet.PlayerFaction.Ore = fleet.ResourceCapacity.Ore;
        fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
        fleet.PlayerFaction.Science = fleet.ResourceCapacity.Science;
        Require( fleet.StartResearch( ResearchTopic.Industry ), "start Industry" );
        ResearchTopic? other = ResearchTopic.Drive;
        Require( fleet.CanResearch( ResearchTopic.Drive ) && fleet.ResearchBlock( ResearchTopic.Industry ) == "IN PROGRESS",
            $"a second project can be started beside the running one ({fleet.ResearchBlock( ResearchTopic.Drive )})" );
        fleet.PlayerFaction.Science = fleet.ResourceCapacity.Science;
        int week = Pacing.Table.ProductionCycleTicks;
        for ( int tick = 0; tick < week + 1; ++tick ) fleet.Step( );
        int remaining = fleet.ResearchRemaining, funded = fleet.ResearchScienceFunded;
        Require( remaining > 0 && remaining < FleetSimulation.Tech( ResearchTopic.Industry ).Duration * 4, "Industry makes progress" );
        fleet.PlayerFaction.Ore = fleet.ResourceCapacity.Ore;
        fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
        var before = (fleet.Ore, fleet.Energy);
        var cost = fleet.ResearchStartCost( FleetSimulation.Tech( other!.Value ) );
        Require( fleet.StartResearch( other.Value ) && fleet.ActiveResearch == other && fleet.ResearchShelved( ResearchTopic.Industry ) &&
            fleet.PausedResearch == 1 && fleet.ShelvedProgress( ResearchTopic.Industry ) > 0 &&
            fleet.Ore == before.Ore - cost.Ore && fleet.Energy == before.Energy - cost.Energy,
            "switching focus sets the running project aside with its progress and pays only for the new one" );
        before = (fleet.Ore, fleet.Energy);
        Require( fleet.StartResearch( ResearchTopic.Industry ) && fleet.ResumedResearch == 1 && fleet.ResearchShelved( other.Value ) &&
            fleet.ResearchRemaining == remaining && fleet.ResearchScienceFunded == funded && fleet.Ore == before.Ore && fleet.Energy == before.Energy,
            $"switching back resumes Industry free, exactly where it stopped ({remaining} ticks left)" );
        Require( fleet.PauseResearch( ) && fleet.ActiveResearch is null && fleet.ResearchDraw == 0 && fleet.ResearchShelved( ResearchTopic.Industry ) &&
            !fleet.PauseResearch( ),
            "pausing stops the draw and keeps the project on the shelf" );
        before = (fleet.Ore, fleet.Energy);
        Require( fleet.CancelResearch( other.Value ) && !fleet.ResearchShelved( other.Value ) &&
            fleet.Ore == Math.Min( fleet.ResourceCapacity.Ore, before.Ore + cost.Ore ) && !fleet.CancelResearch( other.Value ),
            "abandoning a shelved project refunds its start and forgets its progress" );
        Console.WriteLine( $"PASS: research shelf ({other} switched in and out, Industry resumed at {remaining} ticks)." );
    }

    private static void VerifyScienceBurn( ) {
        var table = FleetSimulation.Economy;
        Require( table.HomeworldEnergyOn( 0 ) == table.HomeworldEnergy && table.HomeworldEnergyOn( table.HomeworldTaperDays ) == table.HomeworldFloor &&
            table.HomeworldEnergyOn( table.HomeworldTaperDays / 2 ) is var middle && middle < table.HomeworldEnergy && middle > table.HomeworldFloor &&
            table.HomeworldFloor < table.HomeworldEnergy,
            $"Earth's grid share tapers from {table.HomeworldEnergy} to {table.HomeworldFloor} over {table.HomeworldTaperDays} days" );
        FleetSimulation Start( int science ) {
            var fleet = new FleetSimulation( 3, 37, frontier: true );
            fleet.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
            fleet.PlayerFaction.Ore = fleet.ResourceCapacity.Ore;
            fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
            Require( fleet.StartResearch( ResearchTopic.Industry ), "start Industry" );
            fleet.PlayerFaction.Science = science;
            return fleet;
        }
        var full = Start( 0 );
        full.PlayerFaction.Science = full.ResourceCapacity.Science;
        var empty = Start( 0 );
        Require( full.Science == full.ResourceCapacity.Science && full.BurnSpeedPercent > 0 && empty.BurnSpeedPercent == 0,
            $"a full store offers a burn and an empty one doesn't (+{full.BurnSpeedPercent}%)" );
        int week = Pacing.Table.ProductionCycleTicks;
        for ( int tick = 0; tick < week + 1; ++tick ) { full.Step( ); empty.Step( ); }
        Require( full.ScienceBurned > 0 && empty.ScienceBurned == 0 && full.ResearchRemaining < empty.ResearchRemaining &&
            full.Science < full.ResourceCapacity.Science,
            $"a week's burn spends {full.ScienceBurned} stored science and shortens the project ({full.ResearchRemaining} against {empty.ResearchRemaining} ticks left)" );
        Console.WriteLine( $"PASS: science burn ({full.ScienceBurned} science a week, {full.ResearchRemaining} against {empty.ResearchRemaining} ticks; Earth grid {table.HomeworldEnergy} to {table.HomeworldFloor})." );
    }

    // The colony overview's books: every stockpile's lines add up to the week the settlement pays, the weekly history
    // records each store as it settles, the cards pick a stockpile or the worlds list, and the panel fits the screen.
    // Growth costs something besides ore: every finished project makes the next one dearer, so the labs a young frontier
    // gets by on stop being enough, and each off-world colony's settlers draw power, so a growing colony needs arrays.
    private static void VerifyExpansionPressure( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
        fleet.Step( );
        var table = FleetSimulation.Economy;
        int moon = SolarCatalog.Find( "moon" );
        int settlers = fleet.Colony( moon ).Population;
        int draw = (settlers + table.SettlersPerPower - 1) / table.SettlersPerPower;
        Require( settlers == 3 && fleet.ColonyPower( moon ) == draw && draw > 0 && fleet.ColonyPower( FleetSimulation.Homeworld ) == 0,
            $"the Moon's {settlers} settlers draw {fleet.ColonyPower( moon )} power a week and Earth's people draw none from the frontier" );
        Span<LedgerLine> lines = stackalloc LedgerLine[FleetSimulation.LedgerLimit];
        int count = fleet.Ledger( Stockpile.Energy, lines );
        decimal listed = 0, net = 0;
        for ( int i = 0; i < count; ++i ) {
            if ( lines[i].Source == LedgerSource.Settlers && lines[i].Body == moon ) listed += lines[i].Amount;
            if ( lines[i].Source != LedgerSource.Overflow ) net += lines[i].Amount;
        }
        Require( listed == -fleet.ProductionRate( draw ) && net == fleet.WeeklyPowerBalance,
            $"the energy books list the settlers' draw ({listed}) and still add up to the week ({net} against {fleet.WeeklyPowerBalance})" );

        var topic = Enum.GetValues<ResearchTopic>( ).First( t => t < ResearchTopic.Count && !fleet.Researched( t ) &&
            FleetSimulation.Tech( t ).Cost.Science > 0 );
        var tech = FleetSimulation.Tech( topic );
        int listedPrice = fleet.ResearchScience( tech ), known = fleet.PlayerFaction.Discoveries;
        Require( known == 0 && fleet.ResearchEscalation == 100, "a new campaign's research is at its listed price" );
        var other = Enum.GetValues<ResearchTopic>( ).First( t => t < ResearchTopic.Count && t != topic && !fleet.Researched( t ) );
        fleet.PlayerFaction.Discover( other );
        fleet.PlayerFaction.Discover( other );
        int dearer = fleet.ResearchScience( tech );
        Require( fleet.PlayerFaction.Discoveries == 1 && fleet.ResearchEscalation == 100 + table.EscalationPercent &&
                 dearer == EconomyTable.Percent( listedPrice, 100 + table.EscalationPercent ) && dearer > listedPrice,
            $"one finished project raises the next one's price from {listedPrice} to {dearer} science, and learning it twice counts once" );
    }

    private static void VerifyColonyOverview( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
        Require( fleet.StartResearch( ResearchTopic.Industry ), "start Industry" );
        fleet.Step( );
        Span<LedgerLine> lines = stackalloc LedgerLine[FleetSimulation.LedgerLimit];
        decimal Net( Stockpile kind, Span<LedgerLine> lines, bool overflow ) {
            int count = fleet.Ledger( kind, lines );
            decimal net = 0;
            for ( int i = 0; i < count; ++i ) if ( overflow || lines[i].Source != LedgerSource.Overflow ) net += lines[i].Amount;
            return net;
        }
        int incomes = 0, expenses = 0;
        int energyLines = fleet.Ledger( Stockpile.Energy, lines );
        for ( int i = 0; i < energyLines; ++i ) if ( FleetHud.Income( lines[i] ) ) ++incomes; else ++expenses;
        Require( incomes > 0 && expenses > 0, $"the energy books list income and expenses ({incomes} and {expenses} lines)" );
        Require( Net( Stockpile.Ore, lines, false ) == fleet.WeeklyOreBalance && Net( Stockpile.Energy, lines, false ) == fleet.WeeklyPowerBalance &&
            Net( Stockpile.Food, lines, false ) == fleet.FoodNet,
            $"each stockpile's lines add up to its weekly balance (ore {Net( Stockpile.Ore, lines, false )} against {fleet.WeeklyOreBalance}, " +
            $"energy {Net( Stockpile.Energy, lines, false )} against {fleet.WeeklyPowerBalance}, food {Net( Stockpile.Food, lines, false )} against {fleet.FoodNet})" );
        decimal science = 0;
        int scienceLines = fleet.Ledger( Stockpile.Science, lines );
        for ( int i = 0; i < scienceLines; ++i ) if ( lines[i].Source == LedgerSource.World ) science += lines[i].Amount;
        Require( science == fleet.ProductionRate( fleet.ScienceIncome ), $"the labs' lines add up to the science income ({science})" );
        // A full store shows the week's surplus as lost rather than as growth.
        fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
        if ( fleet.WeeklyPowerBalance > 0 ) Require( Net( Stockpile.Energy, lines, true ) == 0, "a full energy store throws the week's surplus away" );

        int week = Pacing.Table.ProductionCycleTicks;
        for ( int tick = 0; tick < 3 * week; ++tick ) fleet.Step( );
        var history = fleet.History;
        Require( history.Count == 3 && history.Stock( Stockpile.Ore, 2 ) == fleet.Ore && history.Stock( Stockpile.Energy, 2 ) == fleet.Energy &&
            history.Net( Stockpile.Ore, 2 ) == history.Stock( Stockpile.Ore, 2 ) - history.Stock( Stockpile.Ore, 1 ),
            $"three weeks of stores recorded ({history.Count})" );

        var panels = new HudPanels { CommandTab = CommandTab.Economy };
        Require( FleetHud.Hit( new( 200, 150 ), 660, 500, fleet, -1, panels ) == new HudHit( HudAction.LedgerView, (int)Stockpile.Energy ) &&
            FleetHud.Hit( new( 560, 150 ), 660, 500, fleet, -1, panels ) == new HudHit( HudAction.LedgerView, FleetHud.WorldsView ),
            "the overview's cards pick the energy books and the worlds list" );
        // Under the energy books, Earth's commodity desk offers a lot of ore for energy.
        var energyBooks = new HudPanels { CommandTab = CommandTab.Economy, LedgerView = (int)Stockpile.Energy };
        bool desk = false;
        for ( int py = 0; py < 500 && !desk; py += 2 )
            for ( int px = 0; px < 660 && !desk; px += 4 )
                desk = FleetHud.Hit( new( px, py ), 660, 500, fleet, -1, energyBooks ) ==
                    new HudHit( HudAction.DeskTrade, (int)Stockpile.Ore * (int)Stockpile.Count + (int)Stockpile.Energy );
        Require( desk, "the energy books offer the commodity desk's ore-for-energy trade" );
        foreach ( var (w, h) in new[] { (660, 500), (1280, 720), (1920, 1080), (3840, 2160) } )
            for ( int view = 0; view <= FleetHud.WorldsView; ++view ) {
                float scale = HudCanvas.ScaleFor( w, h );
                Require( 61 + FleetHud.OverviewHeight( w, h, fleet, view ) <= h / scale - 64,
                    $"the overview's page {view} fits above the bottom bar at {w}x{h} ({FleetHud.OverviewHeight( w, h, fleet, view ):0})" );
            }
        Console.WriteLine( $"PASS: colony overview ({energyLines} energy lines, energy {fleet.WeeklyPowerBalance:+0.#;-0.#}/wk, {history.Count} weeks charted)." );
    }

    // Spare parts in a campaign: every warship and every finished structure away from Earth consumes economy.json's
    // weekly ore, settled with production, so one extraction rig keeps a small outpost going instead of filling the stores,
    // and an empty store with a weekly deficit reads as a shortage.
    private static void VerifyOreUpkeep( ) {
        var table = FleetSimulation.Economy;
        const int home = FleetSimulation.Homeworld;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
        fleet.Step( );
        Require( table.OreFleetUpkeep > 0 && table.OreSiteUpkeep > 0, "economy.json charges ore for warships and off-world sites" );
        int offworld = 0, earth = 0;
        for ( int body = 1; body < fleet.Bodies.Length; ++body )
            foreach ( var facility in Enum.GetValues<PlanetFacility>( ) )
                if ( (int)facility < SiteStore.FacilityCount && fleet.SiteRemaining( body, facility ) == 0 ) {
                    if ( body == home ) ++earth; else ++offworld;
                }
        Require( offworld > 0 && earth > 0 && fleet.OreUpkeep == fleet.NavalUsed * table.OreFleetUpkeep + offworld * table.OreSiteUpkeep,
            $"the Moon's sites and the fleet draw parts and Earth's own structures don't ({fleet.OreUpkeep} ore: {offworld} off-world sites, naval {fleet.NavalUsed})" );
        Require( fleet.WeeklyOreBalance == fleet.ProductionRate( fleet.OreIncome - fleet.OreUpkeep ), "the weekly ore balance nets parts from extraction" );
        // A year of settlements moves the store by the weekly balance, whatever the sign.
        fleet.PlayerFaction.Ore = 200;
        int week = Pacing.Table.ProductionCycleTicks, start = fleet.Ore, net = fleet.OreIncome - fleet.OreUpkeep;
        for ( int tick = 0; tick < week * 8; ++tick ) fleet.Step( );
        int expected = Math.Clamp( start + net * 8 * Pacing.Table.ProductionPercent / 100, 0, fleet.ResourceCapacity.Ore );
        Require( Math.Abs( fleet.Ore - expected ) <= 2 || fleet.OreIncome - fleet.OreUpkeep != net,
            $"eight weeks of settlements move the store by the net balance ({start} to {fleet.Ore}, expected about {expected})" );
        // Parts with no extraction at all: an empty store stays at zero and reads as a shortage.
        fleet.PlayerFaction.Ore = 0;
        for ( int tick = 0; tick < week * 2; ++tick ) fleet.Step( );
        Require( fleet.Ore >= 0 && fleet.OreShortage == (fleet.Ore == 0 && fleet.OreIncome < fleet.OreUpkeep),
            $"an empty store never goes negative and a deficit reads as a shortage ({fleet.Ore} ore, {fleet.OreIncome} in, {fleet.OreUpkeep} out)" );
        var sandbox = new FleetSimulation( 12, 37 );
        Require( sandbox.OreUpkeep == 0 && !sandbox.OreShortage, "a skirmish charges no parts" );
        Console.WriteLine( $"PASS: ore upkeep ({offworld} off-world sites and naval {fleet.NavalUsed} draw {fleet.OreUpkeep} ore against {fleet.OreIncome} mined each week)." );
    }

    // Power in a campaign: economy.json's homeworld grid and solar yield set the income, every online structure and the
    // fleet draw an upkeep, and a datacenter burns the most of it for compute and faster builds, until the grid browns out.
    private static void VerifyPower( ) {
        var table = FleetSimulation.Economy;
        var catalog = ResearchCatalog.Current;
        const int home = FleetSimulation.Homeworld;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
        Require( fleet.FrontierProgression && fleet.Established, "Lunar Larder runs on the campaign economy from an established Earth" );
        int moon = SolarCatalog.Find( "moon" ), mercury = SolarCatalog.Find( "mercury" ), marsBody = SolarCatalog.Find( "mars" ), ceres = SolarCatalog.Find( "ceres" );
        int lunar = fleet.SiteOutput( moon, PlanetFacility.Solar );
        Require( lunar > 0 && fleet.SolarIncome == fleet.SolarYield( lunar, moon ) && fleet.SolarYield( lunar, moon ) == lunar * table.SolarYieldPercent / 100,
            $"the Moon's array, in Earth's sunlight, delivers economy.json's share of its rating ({fleet.SolarIncome} of {lunar})" );
        Require( fleet.EnergyIncome == table.HomeworldEnergy + fleet.SolarIncome + (fleet.CharterEconomy == EconomicCharter.Power ? 1 : 0),
            $"a campaign's income is Earth's grid plus what its arrays deliver ({fleet.EnergyIncome})" );
        // Sunlight falls off with the square of the distance from the Sun: arrays near Mercury earn more, out past Mars far
        // less, and economy.json caps the gain close in.
        Require( fleet.ArraySunlight( moon ) == 100 && fleet.ArraySunlight( mercury ) == table.SunlightMaxPercent &&
            fleet.ArraySunlight( marsBody ) is > 30 and < 60 && fleet.ArraySunlight( ceres ) < fleet.ArraySunlight( marsBody ) &&
            fleet.SolarYield( 10, mercury ) > fleet.SolarYield( 10, moon ) && fleet.SolarYield( 10, moon ) > fleet.SolarYield( 10, marsBody ),
            $"arrays earn by their sunlight (Mercury {fleet.ArraySunlight( mercury )}%, Mars {fleet.ArraySunlight( marsBody )}%, Ceres {fleet.ArraySunlight( ceres )}%)" );
        // Research and work in progress draw power: the running project its share of its energy cost, each build a little.
        Require( fleet.ResearchDraw == 0, "no research project, no research draw" );
        fleet.PlayerFaction.Ore = fleet.ResourceCapacity.Ore;
        fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
        fleet.PlayerFaction.Science = fleet.ResourceCapacity.Science;
        Require( fleet.StartResearch( ResearchTopic.Industry ) && fleet.ActiveResearch is { } running &&
            fleet.ResearchDraw == EconomyTable.Percent( FleetSimulation.Tech( running ).Cost.Energy, table.ResearchDrawPercent ) && fleet.ResearchDraw > 0,
            $"the running research project draws economy.json's share of its energy cost ({fleet.ResearchDraw})" );
        int idleDraw = fleet.ConstructionDraw, drawUpkeep = fleet.EnergyUpkeep;
        fleet.PlayerFaction.Ore = fleet.ResourceCapacity.Ore;
        fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
        var site = new[] { PlanetFacility.Observatory, PlanetFacility.Greenhouse, PlanetFacility.Bioreactor }
            .First( f => fleet.SiteRemaining( home, f ) < 0 && fleet.ConstructionBlock( home, f, null ) is null );
        Require( fleet.BuildFacility( home, site ) && fleet.SiteRemaining( home, site ) > 0 && fleet.ConstructionDraw == idleDraw + table.SiteDraw &&
            fleet.EnergyUpkeep == drawUpkeep + table.SiteDraw, $"a structure under construction draws power until it is built ({site}: {idleDraw} to {fleet.ConstructionDraw})" );
        Require( fleet.CancelSite( home, site ) && fleet.ConstructionDraw == idleDraw, "a cancelled site stops drawing power" );
        Require( table.StructureUpkeep[(int)PlanetFacility.Datacenter] > table.StructureUpkeep[(int)PlanetFacility.Lab] &&
            table.StructureUpkeep[(int)PlanetFacility.Solar] == 0 && table.FleetUpkeep > 0,
            "datacenters draw the most power, arrays draw none and warships draw their weight" );
        fleet.PlayerFaction.Ore = fleet.ResourceCapacity.Ore;
        fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
        Require( fleet.ConstructionBlock( home, PlanetFacility.Datacenter, null ) is { } locked && locked.StartsWith( "REQUIRES", StringComparison.Ordinal ),
            "a datacenter waits for Parallel Computing" );
        fleet.PlayerFaction.Unlock( catalog.Resolve( "ParallelComputing" ) );
        // The running project may finish and the Moon's settlers grow or go hungry while the datacenter goes up, so their
        // draws are set aside.
        int rigTime = fleet.ConstructionDuration( PlanetFacility.Mine ), upkeep = fleet.EnergyUpkeep - fleet.ResearchDraw - fleet.ColonyPowerDraw;
        string? block = fleet.ConstructionBlock( home, PlanetFacility.Datacenter, null );
        Require( block is null && fleet.BuildFacility( home, PlanetFacility.Datacenter ), $"Earth builds a datacenter ({block})" );
        AdvanceUntil( fleet, () => fleet.SiteRemaining( home, PlanetFacility.Datacenter ) == 0, "the datacenter comes online",
            fleet.ConstructionDuration( PlanetFacility.Datacenter ) + Pacing.Ticks( 30 ) );
        fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
        int compute = FleetSimulation.Facility( PlanetFacility.Datacenter ).Output;
        Require( fleet.EnergyUpkeep - fleet.ResearchDraw - fleet.ColonyPowerDraw == upkeep + table.StructureUpkeep[(int)PlanetFacility.Datacenter] && fleet.DatacentersOnline == 1 &&
            fleet.ComputeOutput == compute && fleet.DatacenterCompute( home ) == compute && fleet.ManufacturingPercent == table.ManufacturingPercent &&
            fleet.ConstructionDuration( PlanetFacility.Mine ) == Math.Max( 1, rigTime * (100 - table.ManufacturingPercent) / 100 ),
            $"a powered datacenter draws its upkeep, adds its compute and shortens construction ({upkeep} to {fleet.EnergyUpkeep}, rig {rigTime} to {fleet.ConstructionDuration( PlanetFacility.Mine )} ticks)" );
        fleet.PlayerFaction.Unlock( catalog.Resolve( "sol.optical-interconnects" ) );
        Require( fleet.ComputeOutput == compute + 1, "Optical Interconnects adds compute to every datacenter" );
        fleet.PlayerFaction.Energy = 0;
        Require( fleet.PowerShortage == fleet.EnergyIncome < fleet.EnergyUpkeep, "a brownout is an empty store and a weekly deficit" );

        // Two more datacenters, at Mars and Europa, outrun Earth's grid: with nothing stored, all three stand idle.
        var scenario = ScenarioCatalog.Load( "lunar-larder" );
        int mars = SolarCatalog.Find( "mars" ), europa = SolarCatalog.Find( "europa" );
        var grid = new FleetSimulation( 3, 37, frontier: true );
        grid.StartScenario( scenario with { Colonies = [.. scenario.Colonies,
            new( mars, 3, 30, [PlanetFacility.Depot, PlanetFacility.Datacenter, PlanetFacility.Bioreactor] ), new( europa, 3, 30, [PlanetFacility.Depot, PlanetFacility.Datacenter] )] } );
        int stacked = grid.ManufacturingPercent;
        Require( grid.DatacentersOnline == 2 && stacked == Math.Min( table.ManufacturingMax, 2 * table.ManufacturingPercent ) &&
            grid.EnergyUpkeep > grid.EnergyIncome, $"two datacenters stack their build cut and outdraw the grid ({grid.EnergyIncome} in, {grid.EnergyUpkeep} out)" );
        int powered = grid.ConstructionDuration( PlanetFacility.Mine ), research = grid.ResearchRate;
        int farm = grid.FoodProduction( mars );
        grid.PlayerFaction.Energy = 0;
        Require( farm > 0 && grid.FoodProduction( mars ) == farm / 2, "a brownout halves a powered farm's food output" );
        Require( grid.PowerShortage && grid.ComputeOutput == 0 && grid.ManufacturingPercent == 0 &&
            grid.ConstructionDuration( PlanetFacility.Mine ) > powered, "a browned-out grid leaves datacenters idle" );
        Require( research > 1 && grid.ResearchRate <= Math.Max( 1, research / 2 ),
            $"a browned-out grid runs research at half speed or less ({research} to {grid.ResearchRate})" );
        // The way out of a brownout: the notice names the structure whose power-down saves the most, and powering it down
        // ends its draw and its output while keeping it built.
        string remedy = grid.BrownoutRemedy( );
        Require( remedy.Contains( "POWER DOWN", StringComparison.Ordinal ), $"the brownout notice names a structure to power down ({remedy})" );
        int drawing = grid.EnergyUpkeep, saving = grid.PowerSaving( mars, PlanetFacility.Datacenter );
        Require( saving > 0 && grid.SetSitePower( mars, PlanetFacility.Datacenter, false ) && grid.SitePoweredDown( mars, PlanetFacility.Datacenter ) &&
            grid.SiteRemaining( mars, PlanetFacility.Datacenter ) == 0 && grid.EnergyUpkeep == drawing - saving &&
            grid.DatacentersOnline == 1 && grid.DatacenterCompute( mars ) == 0 && !grid.SetSitePower( mars, PlanetFacility.Datacenter, false ),
            $"powering a datacenter down stops its draw and its compute but keeps it built ({drawing} to {grid.EnergyUpkeep})" );
        Require( grid.PowerBlock( home, PlanetFacility.Solar ) == "DRAWS NO POWER" &&
            grid.SetSitePower( mars, PlanetFacility.Datacenter, true ) && grid.EnergyUpkeep == drawing && grid.DatacentersOnline == 2,
            "an array can't be switched off, and a powered-down structure comes back as it was" );
        // Earth's commodity desk sells ore for energy at a loss, dearer with every lot, and the price eases off week by week.
        var desk = table.Desk;
        grid.PlayerFaction.Ore = 5 * desk.Lot;
        int first = grid.DeskYield( Stockpile.Ore, Stockpile.Energy );
        Require( first > 0 && first * desk.Worth[(int)Stockpile.Energy] < desk.Lot * desk.Worth[(int)Stockpile.Ore] &&
            grid.DeskTrade( Stockpile.Ore, Stockpile.Energy ) && grid.Energy == first && grid.Ore == 4 * desk.Lot &&
            grid.DeskYield( Stockpile.Ore, Stockpile.Energy ) < first && grid.DeskBlock( Stockpile.Ore, Stockpile.Science ) is not null,
            $"the commodity desk buys energy with ore at a loss and raises its price ({desk.Lot} ore for {first}, then {grid.DeskYield( Stockpile.Ore, Stockpile.Energy )})" );
        grid.PlayerFaction.Ore = 0;
        Require( grid.DeskBlock( Stockpile.Ore, Stockpile.Energy ) == $"NEED {desk.Lot} ORE", "the desk needs a full lot to trade" );
        AdvanceUntil( grid, () => grid.DeskPressure( Stockpile.Energy ) < desk.Pressure, "the desk's price eases back after a week",
            Pacing.Table.ProductionCycleTicks + 2 );
        Console.WriteLine( $"PASS: power (income {fleet.EnergyIncome}, upkeep {fleet.EnergyUpkeep}, datacenter compute {compute + 1}, " +
            $"builds -{table.ManufacturingPercent}%, two datacenters -{stacked}%, brownout at {grid.EnergyIncome} in and {grid.EnergyUpkeep} out)." );
    }

    // Computing as hard science: compute speeds research under Amdahl's law, so parallelism research is what lets a large
    // datacenter estate pay off; a site's temperature decides what a datacenter gets from cold-logic research, so the
    // outer system is where computing goes; and efficiency research cuts what each datacenter draws.
    private static void VerifyComputingModel( ) {
        var catalog = ResearchCatalog.Current;
        var tuning = FleetSimulation.Computing;
        var table = FleetSimulation.Economy;
        Require( FleetSimulation.AmdahlCompute( 0, 30 ) == 0 && FleetSimulation.AmdahlCompute( 1, 30 ) == 1 &&
            FleetSimulation.AmdahlCompute( 12, 0 ) == 12 && FleetSimulation.AmdahlCompute( 12, 30 ) == 2 &&
            FleetSimulation.AmdahlCompute( 12, 2 ) == 9 && FleetSimulation.AmdahlCompute( 400, 30 ) < 100 / 30 + 1,
            "N compute adds N / (1 + s(N - 1)) to research: nothing for none, all of one, and never past 1 / s" );
        Require( FleetSimulation.Tech( catalog.Resolve( "ParallelComputing" ) ).SerialCut > 0 &&
            FleetSimulation.Tech( catalog.Resolve( "sol.cryogenic-cmos" ) ).Surveys.Contains( "ceres" ) &&
            FleetSimulation.Tech( catalog.Resolve( "sol.superconducting-logic" ) ).Era == ResearchEra.Outer &&
            FleetSimulation.Tech( catalog.Resolve( "deep.reversible-computing" ) ).Era == ResearchEra.Interstellar,
            "parallelism research cuts the serial share, cold logic needs Ceres's field data, and the deepest gains are late eras" );

        // Datacenters at Mercury (hot), Europa (cold) and Miranda (deep cold), with the same crews.
        var scenario = ScenarioCatalog.Load( "lunar-larder" );
        int mercury = SolarCatalog.Find( "mercury" ), europa = SolarCatalog.Find( "europa" ), miranda = SolarCatalog.Find( "miranda" );
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( scenario with { Colonies = [.. scenario.Colonies,
            new( mercury, 3, 30, [PlanetFacility.Depot, PlanetFacility.Datacenter] ), new( europa, 3, 30, [PlanetFacility.Depot, PlanetFacility.Datacenter] ),
            new( miranda, 3, 30, [PlanetFacility.Depot, PlanetFacility.Datacenter] )] } );
        fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
        Require( fleet.SiteKelvin( FleetSimulation.Homeworld ) is > 250 and < 300 && fleet.Climate( FleetSimulation.Homeworld ) == FleetSimulation.SiteClimate.Temperate &&
            fleet.SiteKelvin( mercury ) == tuning.SiteKelvin["mercury"] && fleet.Climate( mercury ) == FleetSimulation.SiteClimate.Hot &&
            fleet.SiteKelvin( SolarCatalog.Find( "ceres" ) ) <= tuning.ColdKelvin && fleet.SiteKelvin( SolarCatalog.Find( "vesta" ) ) > tuning.ColdKelvin &&
            fleet.Climate( europa ) == FleetSimulation.SiteClimate.Cold && fleet.Climate( miranda ) == FleetSimulation.SiteClimate.DeepCold &&
            fleet.SiteKelvin( SolarCatalog.Find( "titan" ) ) == tuning.SiteKelvin["titan"],
            $"sites run from Mercury's {fleet.SiteKelvin( mercury )} K through Earth's {fleet.SiteKelvin( FleetSimulation.Homeworld )} K, Ceres's " +
            $"{fleet.SiteKelvin( SolarCatalog.Find( "ceres" ) )} K and Europa's {fleet.SiteKelvin( europa )} K to Miranda's {fleet.SiteKelvin( miranda )} K" );
        int cold = fleet.DatacenterCompute( europa );
        Require( cold > 0 && fleet.DatacenterCompute( miranda ) == cold && fleet.DatacenterCompute( mercury ) == cold - tuning.HotPenalty,
            $"before cold-logic research a hot site loses {tuning.HotPenalty} compute to cooling and cold sites gain nothing ({cold})" );

        // Amdahl: the estate's compute is worth far less than its sum until parallelism research cuts the serial share.
        fleet.PlayerFaction.Unlock( catalog.Resolve( "ParallelComputing" ) );
        int raw = fleet.ComputeOutput, serial = fleet.SerialPercent, worth = fleet.ComputeResearch, rate = fleet.ResearchRate;
        Require( !fleet.PowerShortage && raw == 3 * cold - tuning.HotPenalty && serial == tuning.SerialPercent - FleetSimulation.Tech( catalog.Resolve( "ParallelComputing" ) ).SerialCut &&
            worth == FleetSimulation.AmdahlCompute( raw, serial ) && worth < raw,
            $"{raw} compute adds only {worth} to research at {serial}% serial" );
        fleet.PlayerFaction.Unlock( catalog.Resolve( "sol.asynchronous-optimization" ) );
        Require( fleet.SerialPercent == serial - 6 && fleet.ComputeResearch > worth && fleet.ResearchRate == rate + fleet.ComputeResearch - worth,
            $"Asynchronous Optimization cuts the serial share to {fleet.SerialPercent}% and the same compute adds {fleet.ComputeResearch}" );

        // Cold logic pays only at cold sites; superconducting logic only at deep-cold ones, and it cuts their draw.
        int upkeep = fleet.StructureUpkeep( PlanetFacility.Datacenter );
        Require( upkeep == table.StructureUpkeep[(int)PlanetFacility.Datacenter], "a datacenter draws its economy.json upkeep before efficiency research" );
        fleet.PlayerFaction.Unlock( catalog.Resolve( "sol.cryogenic-cmos" ) );
        int coldGain = FleetSimulation.Tech( catalog.Resolve( "sol.cryogenic-cmos" ) ).ColdCompute;
        Require( fleet.DatacenterCompute( europa ) == cold + coldGain && fleet.DatacenterCompute( miranda ) == cold + coldGain &&
            fleet.DatacenterCompute( mercury ) == cold - tuning.HotPenalty, "Cryogenic CMOS adds compute at cold sites and nowhere else" );
        int drawing = fleet.EnergyUpkeep;
        fleet.PlayerFaction.Unlock( catalog.Resolve( "sol.superconducting-logic" ) );
        var superconducting = FleetSimulation.Tech( catalog.Resolve( "sol.superconducting-logic" ) );
        Require( fleet.DatacenterCompute( miranda ) == cold + coldGain + superconducting.DeepColdCompute && fleet.DatacenterCompute( europa ) == cold + coldGain &&
            fleet.StructureUpkeep( PlanetFacility.Datacenter ) == upkeep - superconducting.ComputeUpkeepCut &&
            fleet.EnergyUpkeep == drawing - 3 * superconducting.ComputeUpkeepCut,
            $"Superconducting Logic adds {superconducting.DeepColdCompute} compute below {tuning.DeepColdKelvin} K and cuts every datacenter's draw ({drawing} to {fleet.EnergyUpkeep})" );
        foreach ( string id in new[] { "sol.immersion-cooling", "deep.reversible-computing" } ) fleet.PlayerFaction.Unlock( catalog.Resolve( id ) );
        Require( fleet.StructureUpkeep( PlanetFacility.Datacenter ) == Math.Max( Math.Min( upkeep, tuning.UpkeepFloor ), upkeep - 7 ),
            "efficiency research cuts a datacenter's draw down to computing.json's floor" );
        foreach ( string id in new[] { "DistributedIntelligence", "sol.research-agents" } ) fleet.PlayerFaction.Unlock( catalog.Resolve( id ) );
        Require( fleet.SerialPercent == tuning.SerialFloor, $"the serial share stops at computing.json's floor ({fleet.SerialPercent}%)" );

        // computing.json is checked as it loads.
        using var broken = JsonDocument.Parse( """{ "computing": [ { "id": "serial-percent", "value": 10 }, { "id": "serial-floor", "value": 20 } ] }""" );
        bool rejected = false;
        try { ComputingTuning.Parse( broken.RootElement ); }
        catch ( InvalidDataException ) { rejected = true; }
        Require( rejected, "a computing.json missing rows or out of order is rejected" );
        Console.WriteLine( $"PASS: computing ({raw} compute adds {worth} at {serial}% serial; Mercury {fleet.SiteKelvin( mercury )} K, Europa {fleet.SiteKelvin( europa )} K, " +
            $"Miranda {fleet.SiteKelvin( miranda )} K; Miranda's datacenter {cold} to {fleet.DatacenterCompute( miranda )} compute; draw {upkeep} to {fleet.StructureUpkeep( PlanetFacility.Datacenter )})." );
    }

    // A datacenter climbs four refits, each opened by its own computing research, dearer than the last and drawing more
    // power, while a lab keeps its single upgrade.
    private static void VerifyDatacenterRefits( ) {
        var catalog = ResearchCatalog.Current;
        var table = FleetSimulation.Economy;
        var scenario = ScenarioCatalog.Load( "lunar-larder" );
        int europa = SolarCatalog.Find( "europa" );
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( scenario with { Colonies = [.. scenario.Colonies, new( europa, 3, 30, [PlanetFacility.Depot, PlanetFacility.Datacenter] )] } );
        fleet.PlayerFaction.Unlock( catalog.Resolve( "ParallelComputing" ) );
        var plan = FleetSimulation.Facility( PlanetFacility.Datacenter );
        Require( plan.UpgradeLevels == 4 && FleetSimulation.Facility( PlanetFacility.Lab ).UpgradeLevels == 1 &&
            plan.LevelName( 1 ) == "PHOTONIC FABRIC", $"structures.json gives the datacenter four upgrade levels and the lab one ({plan.UpgradeLevels})" );
        int compute = fleet.DatacenterCompute( europa ), price = fleet.NextUpgradeCost( europa, PlanetFacility.Datacenter ).Ore;
        string[] research = ["", "sol.optical-interconnects", "sol.neuromorphic-cores", "sol.cryogenic-cmos"];
        var levels = new List<string>( );
        for ( int level = 0; level < plan.UpgradeLevels; ++level ) {
            if ( research[level].Length > 0 ) {
                var topic = catalog.Resolve( research[level] );
                Require( fleet.UpgradeBlock( europa, PlanetFacility.Datacenter ) == $"REQUIRES {FleetSimulation.Tech( topic ).Name}",
                    $"refit {level + 1} waits for {FleetSimulation.Tech( topic ).Name} ({fleet.UpgradeBlock( europa, PlanetFacility.Datacenter )})" );
                fleet.PlayerFaction.Unlock( topic );
            }
            fleet.PlayerFaction.Ore = fleet.ResourceCapacity.Ore;
            fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
            var cost = fleet.NextUpgradeCost( europa, PlanetFacility.Datacenter );
            int before = fleet.DatacenterCompute( europa ), drawing = fleet.EnergyUpkeep - fleet.ResearchDraw - fleet.ColonyPowerDraw, ore = fleet.Ore;
            string name = fleet.NextUpgradeName( europa, PlanetFacility.Datacenter ), block = fleet.UpgradeBlock( europa, PlanetFacility.Datacenter ) ?? "";
            Require( cost.Ore == price * (level + 1) && block.Length == 0 && fleet.UpgradeSite( europa, PlanetFacility.Datacenter ) &&
                fleet.Ore == ore - cost.Ore && fleet.UpgradeBlock( europa, PlanetFacility.Datacenter ) == "UPGRADE ALREADY ORDERED",
                $"refit {level + 1} ({name}) costs {level + 1} times the first's ore ({cost.Ore}; {block})" );
            AdvanceUntil( fleet, () => fleet.SiteUpgradeRemaining( europa, PlanetFacility.Datacenter ) == 0, $"refit {level + 1} finishes",
                plan.UpgradeTicks + Pacing.Ticks( 30 ) );
            fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
            int gained = fleet.DatacenterCompute( europa ) - before;
            Require( fleet.SiteUpgradeLevel( europa, PlanetFacility.Datacenter ) == level + 1 && gained == plan.UpgradeBonus &&
                fleet.EnergyUpkeep - fleet.ResearchDraw - fleet.ColonyPowerDraw == drawing + table.UpgradeUpkeep,
                $"refit {level + 1} adds {plan.UpgradeBonus} compute and {table.UpgradeUpkeep} weekly draw (gained {gained}, draw {drawing} to {fleet.EnergyUpkeep - fleet.ResearchDraw - fleet.ColonyPowerDraw})" );
            levels.Add( name );
        }
        Require( fleet.UpgradeBlock( europa, PlanetFacility.Datacenter ) == "FULLY REFITTED", "a datacenter stops after its last refit" );
        Console.WriteLine( $"PASS: datacenter refits ({string.Join( ", ", levels )}; compute {compute} to {fleet.DatacenterCompute( europa )}, first refit {price} ore)." );
    }

    // Freight lanes: every lane is busy from the first day; each hauler flies a real arc from one end of its lane to the
    // other; raiders waiting at the busiest port take what comes in; and Sol's warships standing guard collect the fee.
    internal static void VerifyCommercialTraffic( ) => AtDayWarp( VerifyFreightLanes );

    private static void VerifyFreightLanes( ) {
        var table = FleetSimulation.Freight;
        bool refused = false;
        try {
            using var tuning = JsonDocument.Parse( """{"freight":[]}""" );
            using var lanes = JsonDocument.Parse( """{"lanes":[{"id":"x","name":"X","operator":"Raiders","from":"earth","to":"mars","out":"ore","outUnits":1,"back":"ore","backUnits":1,"everyDays":5,"maxDeltaV":5}]}""" );
            FreightTable.Parse( tuning.RootElement, lanes.RootElement );
        } catch ( InvalidDataException error ) when ( error.Message.Contains( "operator" ) ) { refused = true; }
        Require( refused && table.Lanes.Length >= 5, "freight.json lanes load, and a lane run by raiders is refused" );

        var sim = new FleetSimulation( 3, 37, frontier: true );
        var frontier = ScenarioCatalog.Load( "frontier" );
        sim.StartScenario( frontier );
        for ( int i = 0; i < Pacing.Ticks( 8 ); ++i ) sim.Step( );
        Require( sim.FreightActive && sim.Hauls.IsEmpty && sim.HaulsLaunched == 0 && sim.HaulsHeld == 0,
            "an unlinked Earth has no scheduled or backfilled freight" );

        int moon = SolarCatalog.Find( "moon" ), mars = SolarCatalog.Find( "mars" ), ceres = SolarCatalog.Ceres;
        var lunarDepot = new ScenarioColony( moon, 3, 200, [PlanetFacility.Depot] );
        var ceresDepot = new ScenarioColony( ceres, 3, 200, [PlanetFacility.Depot] );
        var vestaDepot = new ScenarioColony( SolarCatalog.Vesta, 3, 200, [PlanetFacility.Depot] );
        double opening = sim.SolNow;
        int lunarOpeningTick = sim.Tick;
        var lunarLink = frontier with { Colonies = [lunarDepot, ceresDepot, vestaDepot] };
        sim.Settle( lunarLink );
        AdvanceUntil( sim, () => !sim.Hauls.IsEmpty, "the Earth–Luna freight link starts service", Pacing.Ticks( 8 ) );
        Require( sim.Hauls.ToArray().All( haul => table.Lanes[haul.Lane].Id == "cislunar-run" && haul.Launch >= opening ),
            "only Earth–Luna dispatches, with no older launches or service between disconnected Ceres and Vesta" );
        var firstHaul = sim.Hauls[0];
        sim.Step( );
        var anchor = sim.HaulPosition( firstHaul, sim.SolNow ) ?? throw new InvalidOperationException( "the lunar haul is still in flight" );
        var contact = new CivilianContact( firstHaul.Lane, firstHaul.Launch, firstHaul.Back );
        MapHaul[] markers = new MapHaul[8];
        Matrix4x4 map = Matrix4x4.CreateScale( 1e-5f );
        Vector2 size = new( 900, 600 );
        MapContacts.GatherHauls( sim, map, anchor, size, .25f, contact, markers, out var early );
        int shown = MapContacts.GatherHauls( sim, map, anchor, size, .75f, contact, markers, out var late );
        Require( early is { } && late is { OnScreen: true } && early.Value.Pixel != late.Value.Pixel &&
            late.Value.Heading.LengthSquared( ) > .95f && late.Value.Speed > 0 && late.Value.Contact == contact,
            "a stable voyage ID, heading and interpolated position survive between frames" );
        Span<WorldPoint> flightPlan = stackalloc WorldPoint[48];
        Require( late is { } filed && MapContacts.FilesFlightPlan( sim, filed ) &&
                 MapContacts.Forecast( sim, contact, null, .75f, flightPlan, out _ ) == flightPlan.Length &&
                 flightPlan[^1] == sim.HaulPosition( firstHaul, firstHaul.Arrive ),
            "a public flight plan reaches the actual scheduled destination" );
        bool[] hits = new bool[shown];
        var hud = new FleetHud( );
        var panels = new HudPanels { Layers = HudLayers.Traffic, InspectedTraffic = contact };
        var frame = new FlightHudFrame {
            Fleet = sim, Width = (int)size.X, Height = (int)size.Y, Planet = -1, SelectionCount = 0, WorldPerPixel = 1e4f,
            Bodies = new Vector4[sim.Bodies.Length], Hauls = markers.AsSpan( 0, shown ), HaulHits = hits, InspectedHaul = late
        };
        hud.Compose( frame, panels );
        Require( MapContacts.PickTraffic( markers.AsSpan( 0, shown ), hits, late!.Value.Pixel, 1 ) == contact &&
            MapContacts.PickTraffic( markers.AsSpan( 0, shown ), new bool[shown], late.Value.Pixel, 1 ) is null,
            "only a civilian marker actually drawn on screen can be picked" );
        hits.AsSpan().Clear( );
        panels.Layers = HudLayers.Contacts;
        hud.Compose( frame, panels );
        Require( !hits.Contains( true ), "the hostile overlay can stay visible while commercial markers are hidden" );
        var layers = HudLayers.All ^ HudLayers.Traffic;
        Require( (layers & HudLayers.Contacts) != 0 && (layers & HudLayers.Traffic) == 0 &&
            ((HudLayers.All ^ HudLayers.Contacts) & HudLayers.Traffic) != 0, "hostile and civilian filters are independent" );

        // Each arc starts at its origin and ends at its destination: the planet standing in for a moon on a lane between
        // planets, the moon itself on a lane to it, or a low parking orbit about the planet.
        var eph = Ephemeris.Sol;
        double worst = 0;
        foreach ( var haul in sim.Hauls ) {
            foreach ( var (end, t) in new[] { (haul.Origin, haul.Launch), (haul.Destination, haul.Arrive) } ) {
                var at = sim.HaulPosition( haul, t ) ?? throw new InvalidOperationException( "a hauler is in flight at its own launch and arrival" );
                var point = new Vector3d( at.X, at.Y, at.Z );
                int stand = end;
                if ( haul.Center == 0 ) while ( eph.Parent[stand] != 0 ) stand = eph.Parent[stand];
                double miss = (point - eph.PositionOf( stand, t )).Length;
                double allowed = stand == haul.Center ? eph.Radius[stand] * 3 : 1e-3 * eph.PositionOf( stand, t ).Length + 2000;
                if ( haul.Center != 0 && stand != haul.Center ) allowed = 5000;
                worst = Math.Max( worst, miss / allowed );
            }
        }
        Require( worst <= 1, $"every hauler's arc joins its lane's two ends (worst miss {worst:P0} of what is allowed)" );
        int launched = sim.HaulsLaunched;
        for ( int day = 0; day < 60; ++day ) for ( int i = 0; i < Pacing.TicksPerDay; ++i ) sim.Step( );
        Require( sim.HaulsLaunched > launched && sim.HaulsDelivered > 0 && sim.HaulsSeized == 0 && sim.Hauls.Length > 0,
            $"haulers keep leaving and arriving ({sim.HaulsLaunched} launched, {sim.HaulsDelivered} in, {sim.HaulsHeld} held for a season)" );

        // Raiders set down at the port they would choose themselves stay there and take the next laden hauler in.
        var linked = frontier with { Raids = false, Colonies = [lunarDepot, new( mars, 3, 200, [PlanetFacility.Depot] ), ceresDepot, vestaDepot] };
        int outerOpeningTick = sim.Tick;
        sim.Settle( linked );
        int port = -1;
        for ( int day = 0; day < 1100 && port < 0; ++day ) {
            for ( int i = 0; i < Pacing.TicksPerDay; ++i ) sim.Step( );
            port = sim.FreightAmbush( sim.Bodies[ceres].Center, 1000 );
        }
        Require( port > 0, "raiders with nothing else to take find a port worth watching" );
        int watchTick = sim.Tick;
        sim.StationSquad( FactionId.Raiders, 3, HullRole.Corvette, port );
        VerifyHostileContacts( sim );
        int seizedDay = -1;
        for ( int day = 0; day < 240 && seizedDay < 0; ++day ) {
            for ( int i = 0; i < Pacing.TicksPerDay; ++i ) sim.Step( );
            Require( sim.PortWatch( port ).Raiders == 3, $"the raiders hold {sim.BodyName( port )} (day {day})" );
            if ( sim.HaulsSeized > 0 ) seizedDay = day;
        }
        int plundered = sim.Plundered( Commodity.Food ) + sim.Plundered( Commodity.Ore );
        Require( seizedDay >= 0 && sim.LastSeizedBody == port && plundered > 0,
            $"raiders at {sim.BodyName( port )} seize a laden hauler (day {seizedDay}, {plundered} units taken)" );

        // Sol's corvettes standing guard at a busy port out in the belt see haulers in and are paid for it.
        var guarded = new FleetSimulation( 3, 37, frontier: true );
        guarded.StartScenario( frontier );
        while ( guarded.Tick < lunarOpeningTick ) guarded.Step( );
        guarded.Settle( lunarLink );
        while ( guarded.Tick < outerOpeningTick ) guarded.Step( );
        guarded.Settle( linked );
        while ( guarded.Tick < watchTick ) guarded.Step( );
        guarded.StationSquad( FactionId.Sol, 3, HullRole.Corvette, port );
        int escortedDay = -1;
        for ( int day = 0; day < table.WatchDays + 1 && escortedDay < 0; ++day ) {
            guarded.PlayerFaction.Energy = 0;
            for ( int i = 0; i < Pacing.TicksPerDay; ++i ) guarded.Step( );
            if ( guarded.HaulsEscorted > 0 ) escortedDay = day;
        }
        var lane = table.Lanes[Math.Max( 0, guarded.LastEscortedLane )];
        Require( escortedDay >= 0 && guarded.LastEscortedBody == port && guarded.EscortFees > 0 && guarded.HaulsSeized == 0,
            $"a hauler in under Sol's guard pays the escort fee (day {escortedDay}, {lane.Name}, {guarded.EscortFees} energy)" );
        Console.WriteLine( $"PASS: freight lanes ({sim.Hauls.Length} haulers in flight; raiders at {sim.BodyName( port )} took one on day {seizedDay}; " +
            $"the {lane.Name} paid {guarded.EscortFees} energy at {guarded.BodyName( port )} on day {escortedDay})." );
    }

    // The belt organizations race Sol for the solar system: from the expansion row's start week each sends claim ships
    // down its prospects list on real transfer arcs; an outpost keeps Sol from settling or building, Sol warships waiting
    // at a world turn a claim ship back, holding an outpost long enough takes it, and good standing buys one out.
    private static void VerifyRivalExpansion( ) {
        var belt = FleetSimulation.Belt;
        var table = belt.Expansion;
        bool refused = false;
        try {
            using var document = FleetContent.Read( "organizations", "organizations" );
            var root = System.Text.Json.Nodes.JsonNode.Parse( document.RootElement.GetRawText( ) )!;
            foreach ( var row in root["organizations"]!.AsArray( ) )
                if ( (string?)row!["id"] == "Compact" ) row["prospects"] = new System.Text.Json.Nodes.JsonArray( "titan" );
            using var edited = JsonDocument.Parse( root.ToJsonString( ) );
            OrganizationTable.Parse( edited.RootElement );
        } catch ( InvalidDataException error ) when ( error.Message.Contains( "prospect" ) ) { refused = true; }
        Require( refused && table.MaxOutposts > 0 && table.StartWeek > 0 && belt.Charters.All( charter => charter.Prospects.Length > 0 ),
            "organizations.json gives both organizations worlds to claim, and a prospect that is another's home is refused" );

        int week = Pacing.Table.ProductionCycleTicks;
        FleetSimulation Start( ) {
            var sim = new FleetSimulation( 3, 37, frontier: true );
            sim.StartScenario( ScenarioCatalog.Load( "frontier" ) );
            return sim;
        }
        var sim = Start( );
        var raced = Start( );
        Require( sim.ExpansionActive && sim.NextProspect( 0 ) == belt.Charters[0].Prospects[0], "true-scale Sol runs the race, the Combine's first prospect free" );
        // No claim ship leaves before the start week; then the first one is out within a season.
        int sentWeek = -1;
        for ( int w = 1; w <= table.StartWeek + 26 && sentWeek < 0; ++w ) {
            for ( int i = 0; i < week; ++i ) { sim.Step( ); raced.Step( ); }
            Require( sim.StateHash( ) == raced.StateHash( ), $"the same seed sends the same claim ships (week {w})" );
            if ( sim.ClaimsSent > 0 ) sentWeek = w;
        }
        Require( sentWeek >= table.StartWeek && sim.ClaimVoyages.Length >= 1, $"the first claim ship leaves in week {sentWeek}, not before week {table.StartWeek}" );
        var voyage = sim.ClaimVoyages[0];
        int org = voyage.Org, target = voyage.Body;
        var charter = belt.Charters[org];
        var eph = Ephemeris.Sol;
        double Miss( int body, double t ) {
            var at = sim.ClaimPosition( voyage, t ) ?? throw new InvalidOperationException( "a claim ship is in flight at its launch and arrival" );
            int stand = body;
            if ( voyage.Center == 0 ) while ( eph.Parent[stand] != 0 ) stand = eph.Parent[stand];
            var place = eph.PositionOf( stand, t );
            double allowed = voyage.Center == 0 ? 1e-3 * place.Length + 2000 : stand == voyage.Center ? eph.Radius[stand] * 3 : 5000;
            return (new Vector3d( at.X, at.Y, at.Z ) - place).Length / allowed;
        }
        Require( charter.Prospects.Contains( target ) && sim.ClaimShipBound( org ) == target && Miss( charter.Home, voyage.Launch ) <= 1 &&
            Miss( target, voyage.Arrive ) <= 1 && sim.OutpostOwner( target ) == -1,
            $"the {sim.OrganizationName( org )} sends its claim ship from {sim.BodyName( charter.Home )} to {sim.BodyName( target )} on an arc that joins the two" );

        // Sol's corvettes waiting at the world turn the ship back; left alone, the world becomes an outpost.
        raced.StationSquad( FactionId.Sol, 3, HullRole.Corvette, target );
        int days = (int)Math.Ceiling( (voyage.Arrive - sim.SolNow) / Ephemeris.Day ) + 1;
        for ( int i = 0; i < days * Pacing.TicksPerDay; ++i ) { sim.Step( ); raced.Step( ); }
        Require( raced.ClaimsRebuffed == 1 && raced.OutpostOwner( target ) == -1 && raced.ClaimShipBound( org ) != target,
            $"Sol's warships at {raced.BodyName( target )} turn the claim ship back" );
        string held = $"HELD BY THE {sim.OrganizationName( org ).ToUpperInvariant( )}";
        Require( sim.OutpostsFounded >= 1 && sim.OutpostOwner( target ) == org && sim.OrganizationOwning( target ) == org &&
            sim.ConstructionBlock( target, PlanetFacility.Mine, null ) is { } block && (block == held || block == "SURVEY THIS BODY FIRST") &&
            sim.NextProspect( org ) != target,
            $"left alone, {sim.BodyName( target )} becomes the {sim.OrganizationName( org )}'s outpost, and Sol cannot build there" );

        // Good standing buys an outpost out (set as a scene in a fresh game, where both sides have room to trade); holding
        // one with warships takes it.
        var bought = Start( );
        bought.FoundOutpost( org, target );
        Require( bought.OutpostOwner( target ) == org && bought.BuyoutBlock( target ) == $"NEEDS {table.BuyoutStanding} STANDING",
            $"the {bought.OrganizationName( org )} will not sell its outpost below {table.BuyoutStanding} standing" );
        // Room to buy and to sell: half full of ore and of energy.
        bought.PlayerFaction.Ore = bought.ResourceCapacity.Ore / 2;
        bought.PlayerFaction.Energy = bought.ResourceCapacity.Energy / 2;
        int lots = 0;
        while ( bought.Standing( org ) < table.BuyoutStanding && lots < 200 ) {
            int moved = bought.SellLot( Commodity.Ore, org ) + bought.BuyLot( Commodity.Ore, org );
            if ( moved == 0 ) break;
            ++lots;
            bought.PlayerFaction.Ore = bought.ResourceCapacity.Ore / 2;
            bought.PlayerFaction.Energy = bought.ResourceCapacity.Energy / 2;
        }
        bought.PlayerFaction.Energy = bought.ResourceCapacity.Energy;
        int energy = bought.Energy;
        Require( bought.CharterOutpost( target ) && bought.SharedOutpost( target ) && bought.OutpostOwner( target ) == org,
            "a shared charter opens development while the organization keeps its outpost" );
        Require( bought.BuyoutBlock( target ) is null && bought.BuyOutpost( target ) && bought.Energy == energy - table.BuyoutCost &&
            bought.OutpostOwner( target ) == -1 && bought.OutpostsBoughtOut == 1 && !bought.SharedOutpost( target ),
            $"after {lots} rounds of trade the {bought.OrganizationName( org )} sells its {bought.BodyName( target )} outpost for {table.BuyoutCost} energy" );

        int standing = sim.Standing( org );
        sim.StationSquad( FactionId.Sol, 3, HullRole.Corvette, target );
        int takenWeek = -1;
        for ( int w = 1; w <= table.SeizeWeeks + 2 && takenWeek < 0; ++w ) {
            for ( int i = 0; i < week; ++i ) sim.Step( );
            if ( sim.OutpostsTaken > 0 ) takenWeek = w;
        }
        Require( takenWeek >= table.SeizeWeeks - 1 && takenWeek <= table.SeizeWeeks + 1 && sim.OutpostOwner( target ) == -1 &&
            sim.Standing( org ) <= Math.Max( 0, standing - table.SeizeLoss ) + 8 && !sim.HasPact( org ) &&
            sim.ConstructionBlock( target, PlanetFacility.Mine, null ) != held,
            $"Sol's corvettes holding {sim.BodyName( target )} take the outpost in week {takenWeek} (standing {standing} -> {sim.Standing( org )})" );
        Console.WriteLine( $"PASS: rival expansion (seed 37: the {sim.OrganizationName( org )} sent a claim ship to {sim.BodyName( target )} in week {sentWeek}; " +
            $"corvettes there turned it back in one game, bought out after {lots} trades in another, and taken in {takenWeek} weeks in a third)." );
    }

    // An orbital compute station needs no crew and no ground, so it can circle an ice giant, where the coldest sites are;
    // it adds compute but not the datacenters' manufacturing cut, and it takes its own refits.
    private static void VerifyComputeStation( ) {
        var catalog = ResearchCatalog.Current;
        var tuning = FleetSimulation.Computing;
        var plan = FleetSimulation.Facility( PlanetFacility.ComputeStation );
        var scenario = ScenarioCatalog.Load( "lunar-larder" );
        int uranus = SolarCatalog.Find( "uranus" ), miranda = SolarCatalog.Find( "miranda" ), venus = SolarCatalog.Find( "venus" );
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( scenario );
        fleet.PlayerFaction.Ore = fleet.ResourceCapacity.Ore;
        fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
        var station = catalog.Resolve( "sol.orbital-compute" );
        Require( plan.Layer == SiteLayer.Orbit && plan.UpgradeLevels == 4 && FleetSimulation.Food.Staff[(int)PlanetFacility.ComputeStation] == 0 &&
            fleet.ConstructionBlock( FleetSimulation.Homeworld, PlanetFacility.ComputeStation, null ) == $"REQUIRES {FleetSimulation.Tech( station ).Name}" &&
            FleetSimulation.Tech( station ).Era == ResearchEra.Belt,
            $"an orbital compute station is an uncrewed orbital structure with four levels, opened by belt-era research ({fleet.ConstructionBlock( FleetSimulation.Homeworld, PlanetFacility.ComputeStation, null )})" );
        Require( fleet.SiteKelvin( venus ) == tuning.SiteKelvin["venus"] && fleet.SiteKelvin( venus, SiteLayer.Orbit ) < 400 &&
            fleet.Climate( venus, SiteLayer.Orbit ) == FleetSimulation.SiteClimate.Hot && fleet.Climate( uranus, SiteLayer.Orbit ) == FleetSimulation.SiteClimate.DeepCold && fleet.FitsBody( uranus, PlanetFacility.ComputeStation ) &&
            !fleet.FitsBody( uranus, PlanetFacility.Datacenter ),
            $"a station fits an ice giant a datacenter can't, and goes by a body's bare temperature, not its surface's (Venus {fleet.SiteKelvin( venus )} K below, {fleet.SiteKelvin( venus, SiteLayer.Orbit )} K in orbit)" );

        var grid = new FleetSimulation( 3, 37, frontier: true );
        grid.StartScenario( scenario with { Colonies = [.. scenario.Colonies, new( miranda, 1, 30, [PlanetFacility.ComputeStation] )] } );
        grid.PlayerFaction.Energy = grid.ResourceCapacity.Energy;
        int compute = grid.SiteCompute( miranda, PlanetFacility.ComputeStation );
        Require( compute == plan.Output && grid.ComputeOutput == compute && grid.ManufacturingPercent == 0 && grid.DatacentersOnline == 0 &&
            grid.CrewShortfall( miranda, PlanetFacility.ComputeStation ) is null,
            $"a station at Miranda runs its full compute with no crew and adds no manufacturing cut ({compute})" );
        foreach ( string id in new[] { "ParallelComputing", "sol.cryogenic-cmos", "sol.superconducting-logic" } ) grid.PlayerFaction.Unlock( catalog.Resolve( id ) );
        int deep = FleetSimulation.Tech( catalog.Resolve( "sol.cryogenic-cmos" ) ).ColdCompute + FleetSimulation.Tech( catalog.Resolve( "sol.superconducting-logic" ) ).DeepColdCompute;
        Require( grid.SiteCompute( miranda, PlanetFacility.ComputeStation ) == compute + deep &&
            grid.StructureUpkeep( PlanetFacility.ComputeStation ) == FleetSimulation.Economy.StructureUpkeep[(int)PlanetFacility.ComputeStation] -
                FleetSimulation.Tech( catalog.Resolve( "sol.superconducting-logic" ) ).ComputeUpkeepCut,
            $"cold-logic research pays at a deep-cold station and cuts its draw ({compute} to {grid.SiteCompute( miranda, PlanetFacility.ComputeStation )})" );
        grid.PlayerFaction.Ore = grid.ResourceCapacity.Ore;
        grid.PlayerFaction.Energy = grid.ResourceCapacity.Energy;
        grid.PlayerFaction.Unlock( station );
        Require( grid.UpgradeSite( miranda, PlanetFacility.ComputeStation ) && grid.NextUpgradeName( miranda, PlanetFacility.ComputeStation ) == "RADIATOR WINGS",
            "a station's first refit is its radiator wings" );
        Console.WriteLine( $"PASS: compute station (Miranda {grid.SiteKelvin( miranda, SiteLayer.Orbit )} K, compute {compute} to {compute + deep}; Venus {fleet.SiteKelvin( venus, SiteLayer.Orbit )} K in orbit)." );
    }

    // Food as a strategic resource: Earth's ports open with provisions, a colony ship loads its founders' food from the
    // yard's store, staffed colony observatories and datacenters earn a crew bonus, a well-fed colony grows sooner, and the
    // top bar totals the system's food and settlers.
    private static void VerifyColonySupplies( ) {
        var table = FleetSimulation.Food;
        var scenario = ScenarioCatalog.Load( "lunar-larder" );
        const int home = FleetSimulation.Homeworld;
        int moon = SolarCatalog.Find( "moon" ), mars = SolarCatalog.Find( "mars" ), europa = SolarCatalog.Find( "europa" );
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( scenario with { Colonies = [.. scenario.Colonies,
            new( mars, 3, 200, [PlanetFacility.Depot, PlanetFacility.Observatory] ), new( europa, 3, 30, [PlanetFacility.Depot, PlanetFacility.Datacenter] )] } );
        Require( fleet.FoodStock( home ) == table.HomeworldOpeningStock && table.HomeworldOpeningStock >= 2 * table.FoundingProvisions,
            $"Earth's ports open the campaign with provisions for two colony ships ({fleet.FoodStock( home )})" );
        Require( fleet.FoodHeld == fleet.FoodStock( home ) + fleet.FoodStock( moon ) + fleet.FoodStock( mars ) + fleet.FoodStock( europa ) &&
            fleet.Colonists == 9 && fleet.FoodNet == table.HomeworldSurplus - 9 * table.Consumption && fleet.HungryColonies == 0,
            $"the top bar totals the system's food, its weekly net and its settlers ({fleet.FoodHeld} food, {fleet.FoodNet:+0;-0} a week, {fleet.Colonists} settlers)" );

        // Staffed colony sites earn their crew bonus: science at Mars's observatory, compute at Europa's datacenter.
        int observatory = FleetSimulation.Facility( PlanetFacility.Observatory ).Output;
        int datacenter = FleetSimulation.Facility( PlanetFacility.Datacenter ).Output;
        Require( fleet.Staffed( mars, PlanetFacility.Observatory ) && fleet.SiteOutput( mars, PlanetFacility.Observatory ) == observatory + table.CrewBonus &&
            fleet.Staffed( europa, PlanetFacility.Datacenter ) && fleet.DatacenterCompute( europa ) == datacenter + table.CrewBonus,
            "a staffed colony observatory and datacenter earn their crew bonus" );

        // Mars holds far more than abundance-weeks of food and grows sooner; Luna's four weeks do not.
        Require( fleet.WellFed( mars ) && !fleet.WellFed( moon ) &&
            fleet.GrowthInterval( mars ) == Math.Max( 1, fleet.GrowthInterval( moon ) * table.AbundanceGrowthPercent / 100 ),
            $"a well-fed colony waits {table.AbundanceGrowthPercent}% as long for its next settler" );

        // A colony ship loads its founders' provisions from Earth's export store and hands them back if cancelled.
        fleet.PlayerFaction.Ore = fleet.ResourceCapacity.Ore;
        fleet.PlayerFaction.Energy = fleet.ResourceCapacity.Energy;
        int stock = fleet.FoodStock( home );
        string? block = fleet.ShipOrderBlock( home, HullBlueprint.Colony );
        Require( block is null && fleet.QueueShip( home, HullBlueprint.Colony ) && fleet.FoodStock( home ) == stock - table.FoundingProvisions,
            $"a colony ship loads {table.FoundingProvisions} food of provisions at Earth's yard ({block})" );
        int queued = fleet.YardQueue( home ).Length - 1;
        Require( fleet.CancelShip( home, queued ) && fleet.FoodStock( home ) == stock, "a cancelled colony ship returns its provisions" );
        var empty = new FleetSimulation( 3, 37, frontier: true );
        empty.StartScenario( scenario );
        empty.PlayerFaction.Ore = empty.ResourceCapacity.Ore;
        empty.PlayerFaction.Energy = empty.ResourceCapacity.Energy;
        Require( empty.QueueShip( home, HullBlueprint.Colony ) && empty.QueueShip( home, HullBlueprint.Colony ) &&
            empty.FoodStock( home ) == table.HomeworldOpeningStock - 2 * table.FoundingProvisions &&
            empty.ProvisionsShortfall( home ) == Math.Max( 0, table.FoundingProvisions - empty.FoodStock( home ) ),
            "two colony ships draw down Earth's store, and the shortfall says how much more a third would need" );
        empty.CancelShip( home, empty.YardQueue( home ).Length - 1 );
        Require( empty.FoodStock( home ) == table.HomeworldOpeningStock - table.FoundingProvisions, "cancelling one refunds its provisions" );
        Console.WriteLine( $"PASS: colony supplies (Earth opens with {table.HomeworldOpeningStock} food, {fleet.FoodHeld} held in the system, " +
            $"Mars grows every {Pacing.DaysOf( fleet.GrowthInterval( mars ) ):0} days, Luna every {Pacing.DaysOf( fleet.GrowthInterval( moon ) ):0})." );
    }

    // Receiver Colony starts on Proxima's Receiver World, which is a colony like any other: it eats from its own store, has
    // no Earth surplus behind it, and grows its food under a red dwarf's two thirds of Earth's light, so its one greenhouse
    // feeds half the settlers. Left alone it starves; on rations with a second greenhouse ordered at once it holds.
    private static void VerifyProximaColony( ) {
        var table = FleetSimulation.Food;
        var scenario = ScenarioCatalog.Load( "receiver-colony" );
        const int receiver = FleetSimulation.Homeworld;
        Require( scenario.SystemIndex == FleetSimulation.Proxima && scenario.Colonies is [{ Body: receiver, Population: 6, Food: 27 }],
            "Receiver Colony names Proxima and seeds the Receiver World" );
        var sol = new FleetSimulation( 3, 37, frontier: true );
        sol.StartScenario( scenario );
        var campaign = new FleetCampaign( sol, 37 );
        var proxima = campaign.Open( scenario );
        Require( ReferenceEquals( campaign.Open( scenario ), proxima ) && campaign.OccupiedSystem( FleetSimulation.Proxima ) == proxima &&
            proxima.ExpeditionArrived && proxima.CanSeeContacts && sol.Colony( 3 ).Population == 0 && sol.Ore == proxima.Ore,
            "the scenario opens Proxima as reached, settles it once, and leaves Sol's bodies alone while the stores are shared" );

        int light = proxima.Sunlight( receiver ), full = FleetSimulation.Facility( PlanetFacility.Greenhouse ).Output;
        int greenhouse = proxima.FarmOutput( receiver, PlanetFacility.Greenhouse );
        Require( light is >= 64 and <= 70 && proxima.SiteRemaining( receiver, PlanetFacility.Greenhouse ) == 0 &&
            greenhouse == full * light / 100 && greenhouse < full, $"the landed greenhouse grows {greenhouse} of its full {full} in {light}% of Earth's light" );
        Require( proxima.FoodActive && proxima.FoodAccount( receiver ) && !proxima.HomeworldExports( receiver ) &&
            proxima.Colony( receiver ).Population == 6 && proxima.FoodStock( receiver ) == 27 && proxima.FoodDemand( receiver ) == 6 * table.Consumption &&
            proxima.FoodProduction( receiver ) == greenhouse && proxima.FoodCapacity( receiver ) == table.BaseStorage + table.Storage[(int)PlanetFacility.Depot] &&
            proxima.GrowthLimit( receiver ) == "NEEDS RELIABLE FOOD",
            "the Receiver World eats from its own store, with no export surplus behind it" );

        // The control colony does nothing; the played one rations and orders a second greenhouse on its first day.
        var controlSol = new FleetSimulation( 3, 37, frontier: true );
        controlSol.StartScenario( scenario );
        var control = new FleetCampaign( controlSol, 37 ).Open( scenario );
        Require( proxima.SetRationing( receiver, true ) && proxima.FoodDemand( receiver ) < 6 &&
            proxima.BuildFacility( receiver, PlanetFacility.Greenhouse ) is false && proxima.ConstructionBlock( receiver, PlanetFacility.Greenhouse, null ) == "SITE ALREADY ASSIGNED" &&
            proxima.ConstructionBlock( receiver, PlanetFacility.Bioreactor, null ) is null && proxima.BuildFacility( receiver, PlanetFacility.Bioreactor ),
            "the colony goes on rations and orders a bioreactor beside its greenhouse" );
        int week = Pacing.Table.ProductionCycleTicks, weeks = 0, lowest = proxima.FoodStock( receiver );
        while ( proxima.SiteRemaining( receiver, PlanetFacility.Bioreactor ) != 0 && weeks < 30 ) {
            for ( int i = 0; i < week; ++i ) {
                proxima.Step( );
                control.Step( );
            }
            ++weeks;
            lowest = Math.Min( lowest, proxima.FoodStock( receiver ) );
        }
        int bioreactor = proxima.FarmOutput( receiver, PlanetFacility.Bioreactor );
        Require( proxima.SiteRemaining( receiver, PlanetFacility.Bioreactor ) == 0 && proxima.FoodProduction( receiver ) == greenhouse + bioreactor &&
            proxima.FoodShortageWeeks( receiver ) == 0 && proxima.ColonistsDeparted == 0,
            $"the rationed store lasts until the bioreactor comes online in week {weeks} ({lowest} food at its lowest)" );
        Require( proxima.SetRationing( receiver, false ) && proxima.FoodProduction( receiver ) >= proxima.FoodDemand( receiver ), "the two farms feed the full colony" );
        for ( int i = 0; i < 8 * week; ++i ) {
            proxima.Step( );
            control.Step( );
        }
        Require( control.ColonistsDeparted > 0 && control.Colony( receiver ).Population < 6,
            $"left alone the Receiver World runs out and settlers leave ({control.Colony( receiver ).Population} remain)" );
        Require( proxima.FoodShortageWeeks( receiver ) == 0 && proxima.ColonistsDeparted == 0 && proxima.Colony( receiver ).Population >= 6,
            $"the farmed colony stays fed ({proxima.FoodStock( receiver )} food, {proxima.Colony( receiver ).Population} settlers)" );
        Console.WriteLine( $"PASS: Proxima colony (seed 37, light {light}%, greenhouse {greenhouse} of {full}, bioreactor online in week {weeks} with {lowest} food at the lowest, then {proxima.Colony( receiver ).Population} settlers fed; the control colony fell to {control.Colony( receiver ).Population})." );
    }

    // The belt organizations keep their own books, decide on a seeded schedule, trade with the player without creating
    // or losing anything, and fall into a dispute over Vesta that the player can mediate or settle.
    private static void VerifyOrganizations( ) {
        var table = FleetSimulation.Belt;
        var scenario = ScenarioCatalog.Load( "belt-exchange" );
        const int combine = 0, helix = 1, earth = FleetSimulation.Homeworld;
        Require( table.Charters is [{ Faction: FactionId.Compact, Home: SolarCatalog.Ceres, Claim: SolarCatalog.Vesta },
                { Faction: FactionId.Consortium, Home: SolarCatalog.Titan, Claim: SolarCatalog.Vesta }] && table.MaxActions <= 4,
            "the Combine works Ceres, Helix works Titan, and both claim Vesta" );
        FleetSimulation Start( uint seed ) {
            var sim = new FleetSimulation( 3, seed, frontier: true );
            sim.StartScenario( scenario );
            return sim;
        }
        Require( !new FleetSimulation( 3, 37 ).OrganizationsActive && !new FleetSimulation( 3, 37, frontier: true ).OrganizationsActive,
            "skirmish and sandbox games have no organizations" );
        var sim = Start( 37 );
        var twin = Start( 37 );
        var other = Start( 38 );
        Require( sim.OrganizationsActive && sim.OrganizationName( combine ) == Factions.Name( FactionId.Compact ) &&
            sim.OrganizationOwning( SolarCatalog.Ceres ) == combine && sim.OrganizationOwning( SolarCatalog.Titan ) == helix &&
            sim.OrganizationOwning( SolarCatalog.Vesta ) == -1 && sim.OrganizationOwning( earth ) == -1 &&
            sim.OrganizationStock( combine, Commodity.Ore ) == table.Charters[combine].Opening[(int)Commodity.Ore] &&
            sim.OrganizationEnergy( helix ) == table.Charters[helix].Energy && sim.Standing( helix ) == table.StartStanding,
            "Belt Exchange opens both organizations on their charters, with Vesta unsettled" );

        int Held( FleetSimulation s, Commodity c ) => s.OrganizationStock( combine, c ) + s.OrganizationStock( helix, c ) +
            (c == Commodity.Food ? s.FoodStock( earth ) : s.Ore);
        int Energy( FleetSimulation s ) => s.Energy + s.OrganizationEnergy( combine ) + s.OrganizationEnergy( helix );
        // The same trades on both copies keep them identical.
        void Trade( Action<FleetSimulation> orders ) {
            orders( sim );
            orders( twin );
            orders( other );
        }
        int food = Held( sim, Commodity.Food ), ore = Held( sim, Commodity.Ore ), energy = Energy( sim ), playerEnergy = sim.Energy;
        int ask = sim.LotAsk( Commodity.Food, helix ), bid = sim.LotBid( Commodity.Food, helix ), price = sim.PricePercent( Commodity.Food );
        int bought = 0, sold = 0;
        Trade( s => bought = s.BuyLot( Commodity.Food, helix ) );
        Require( ask > bid && bought == table.Lot && sim.Energy == playerEnergy - ask && Held( sim, Commodity.Food ) == food &&
            Energy( sim ) == energy && sim.PricePercent( Commodity.Food ) == price + table.Lot * table.ImpactPercent &&
            sim.Standing( helix ) == table.StartStanding + table.TradeGain && sim.Ore == twin.Ore,
            $"a lot of Titan food costs {ask} energy, lands in Earth's export store and moves the price, with nothing created or lost" );
        int oreBid = sim.LotBid( Commodity.Ore, helix );
        Trade( s => sold = s.SellLot( Commodity.Ore, helix ) );
        Require( sold == table.Lot && Held( sim, Commodity.Ore ) == ore && Energy( sim ) == energy &&
            sim.Energy == playerEnergy - ask + oreBid,
            $"a lot of ore sold to Helix earns {oreBid} energy, again with every unit and every point accounted for" );
        Require( sim.TradeBlock( Commodity.Food, combine, buy: true ) is null || sim.OrganizationSurplus( combine, Commodity.Food ) == 0,
            "the Combine only sells food it can spare" );

        int week = Pacing.Table.ProductionCycleTicks, opened = 0, decisions = sim.OrganizationDecisions;
        bool diverged = false, haltedTrade = true;
        for ( int w = 1; w <= 104 && opened == 0; ++w ) {
            for ( int i = 0; i < week; ++i ) {
                sim.Step( );
                twin.Step( );
                other.Step( );
            }
            Require( sim.StateHash( ) == twin.StateHash( ) && sim.OrganizationWeek == w, $"the same seed reproduces week {w} of the organizations" );
            diverged |= sim.StateHash( ) != other.StateHash( );
            Require( sim.OrganizationDecisions - decisions == 2 * table.MaxActions, $"each organization takes {table.MaxActions} decisions in week {w}" );
            decisions = sim.OrganizationDecisions;
            for ( int org = 0; org < FleetSimulation.OrganizationCount; ++org ) {
                var charter = table.Charters[org];
                for ( int c = 0; c < OrganizationTable.CommodityCount; ++c )
                    Require( sim.OrganizationStock( org, (Commodity)c ) is var held && held >= 0 && held <= charter.Storage[c], $"{charter.Faction} keeps its {(Commodity)c} within its storage" );
                Require( sim.OrganizationEnergy( org ) >= 0 && sim.OrganizationEnergy( org ) <= charter.EnergyStorage && sim.OrganizationLevel( org ) <= table.MaxLevel &&
                    sim.Standing( org ) is >= 0 and <= 100, $"{charter.Faction}'s energy, research and standing stay in bounds" );
                for ( int slot = table.MaxActions; slot < 4; ++slot )
                    Require( sim.OrganizationDecision( org, slot ) == OrganizationAction.None, "no organization acts beyond its weekly limit" );
            }
            for ( int c = 0; c < OrganizationTable.CommodityCount; ++c )
                Require( sim.PricePercent( (Commodity)c ) >= table.MinPercent && sim.PricePercent( (Commodity)c ) <= table.MaxPercent, "exchange prices stay in their band" );
            if ( sim.DisputeOpen ) opened = w;
        }
        Require( diverged, "a different campaign seed takes different decisions" );
        int exchanges = sim.OrganizationExchanges;
        Require( opened > 0 && sim.DisputesOpened == 1 && sim.ClaimTension == table.TensionLimit && exchanges > 0,
            $"the two organizations trade with each other ({exchanges} times) until the pressed Vesta claim becomes a dispute" );
        int standingAtDispute = sim.Standing( helix );
        for ( int i = 0; i < week; ++i ) {
            sim.Step( );
            twin.Step( );
        }
        for ( int org = 0; org < FleetSimulation.OrganizationCount; ++org )
            for ( int slot = 0; slot < table.MaxActions; ++slot )
                haltedTrade &= sim.OrganizationDecision( org, slot ) is not (OrganizationAction.Trade or OrganizationAction.Press);
        Require( haltedTrade && sim.OrganizationExchanges == exchanges && sim.DisputeWeeks == 2 && sim.Standing( helix ) == Math.Max( 0, standingAtDispute - table.DisputeLoss ),
            "while the dispute is open neither side trades with the other or presses further, and the player loses standing" );

        int beforeMediation = sim.Energy, combineStanding = sim.Standing( combine );
        Require( sim.MediationBlock( ) is null && sim.Mediate( ) && sim.Energy == beforeMediation - table.MediateCost && !sim.DisputeOpen &&
            sim.ClaimOwner == -1 && sim.ClaimTension == 0 && sim.Standing( combine ) == Math.Min( 100, combineStanding + table.MediateGain ) &&
            sim.MediationBlock( ) == "NO DISPUTE",
            $"mediation costs {table.MediateCost} energy, leaves Vesta shared and lifts both standings" );
        // Left alone, the next dispute runs its course and the side with the deeper accounts takes Vesta.
        int reopened = 0, seizedIn = 0;
        for ( int w = 1; w <= 80 && sim.ClaimsSeized == 0; ++w ) {
            for ( int i = 0; i < week; ++i ) sim.Step( );
            if ( reopened == 0 && sim.DisputeOpen ) reopened = w;
            seizedIn = w;
        }
        Require( reopened > 0 && sim.ClaimsSeized == 1 && sim.DisputesOpened == 2 && !sim.DisputeOpen && seizedIn - reopened == table.SettleWeeks &&
            sim.ClaimOwner >= 0 && sim.OrganizationOwning( SolarCatalog.Vesta ) == sim.ClaimOwner,
            $"a dispute nobody settles ends {table.SettleWeeks} weeks later with one side taking Vesta (opened week {reopened}, taken week {seizedIn})" );
        int helixStanding = twin.Standing( helix ), combineAgainst = twin.Standing( combine );
        Require( twin.BackClaim( helix ) && twin.ClaimOwner == helix && twin.OrganizationOwning( SolarCatalog.Vesta ) == helix && !twin.DisputeOpen &&
            twin.Standing( helix ) == Math.Min( 100, helixStanding + table.BackGain ) && twin.Standing( combine ) == Math.Max( 0, combineAgainst - table.BackGain ),
            "backing Helix awards it Vesta, and the Combine holds it against the player" );

        // Helix sells food and buys ore: trading both ways with it earns the standing for a pact, which narrows its spread.
        int lots = 0;
        while ( twin.PactBlock( helix ) == "STANDING TOO LOW" && lots < 60 ) {
            int moved = twin.SellLot( Commodity.Ore, helix ) + twin.BuyLot( Commodity.Food, helix );
            if ( moved == 0 ) break;
            lots += moved / table.Lot;
        }
        int wideAsk = twin.LotAsk( Commodity.Food, helix ), wideBid = twin.LotBid( Commodity.Food, helix );
        Require( twin.PactBlock( helix ) is null && twin.ProposePact( helix ) && twin.HasPact( helix ) && twin.PactBlock( helix ) == "PACT SIGNED" &&
            twin.LotAsk( Commodity.Food, helix ) < wideAsk && twin.LotBid( Commodity.Food, helix ) > wideBid && !twin.HasPact( combine ),
            $"after {lots} more lots Helix signs a trade pact and quotes a narrower spread" );
        Console.WriteLine( $"PASS: organizations (Belt Exchange, seed 37: {exchanges} trades between them, then the Vesta dispute in week {opened}; mediated for {table.MediateCost} energy in one game, settled for Helix in the other, and left alone to {sim.OrganizationName( sim.ClaimOwner )} in a third; pact after {lots} lots, food {wideAsk}/{wideBid} -> {twin.LotAsk( Commodity.Food, helix )}/{twin.LotBid( Commodity.Food, helix )} a lot)." );
    }

    // The belt organizations put their swings to Sol as contracts: a store near full becomes a cheap lot, a short store a
    // well-paid request, and full accounts a survey bounty. Each moves goods and energy between books without creating
    // any, a declined or lapsed contract hands back what it held, and the same seed posts the same contracts.
    private static void VerifyOrganizationContracts( ) {
        var table = FleetSimulation.Contracts;
        var belt = FleetSimulation.Belt;
        Require( table.StartWeek > 0 && table.SurplusPrice < 100 && table.ShortfallPrice > 100 && table.BountyEnergy > 0 && table.BountyWeeks > table.OfferWeeks,
            "organizations.json offers lots under the exchange price, requests over it and survey bounties that stand longer" );
        var scenario = ScenarioCatalog.Load( "belt-exchange" );
        FleetSimulation Start( ) {
            var sim = new FleetSimulation( 3, 37, frontier: true );
            sim.StartScenario( scenario );
            return sim;
        }
        var sim = Start( );
        var twin = Start( );
        int week = Pacing.Table.ProductionCycleTicks, firstWeek = -1, lapsed = 0;
        var tested = new HashSet<ContractKind>( );
        var notes = new List<string>( );
        void Both( Action<FleetSimulation> act ) {
            act( sim );
            act( twin );
        }
        for ( int w = 1; w <= 208 && tested.Count < 3; ++w ) {
            for ( int i = 0; i < week; ++i ) Both( s => s.Step( ) );
            Require( sim.StateHash( ) == twin.StateHash( ), $"the same seed posts the same contracts (week {w})" );
            lapsed = Math.Max( lapsed, sim.ContractsLapsed );
            for ( int org = 0; org < FleetSimulation.OrganizationCount; ++org ) {
                var charter = belt.Charters[org];
                for ( var kind = ContractKind.Surplus; kind <= ContractKind.Bounty; ++kind ) {
                    var deal = sim.Contract( org, kind );
                    if ( deal.Kind == ContractKind.None ) continue;
                    if ( firstWeek < 0 ) firstWeek = w;
                    Require( sim.OrganizationWeek >= table.StartWeek && sim.MetOrganization( org ), $"contracts wait for week {table.StartWeek} and for Sol to meet the organization" );
                    if ( !tested.Add( kind ) ) continue;
                    string name = sim.OrganizationName( org );
                    switch ( kind ) {
                        case ContractKind.Surplus: {
                            int c = (int)deal.Commodity;
                            Require( deal.Units > 0 && sim.OrganizationStock( org, deal.Commodity ) + deal.Units <= charter.Storage[c] &&
                                deal.Energy * 100L < (long)sim.LotAsk( deal.Commodity, org ) * deal.Units / belt.Lot * 100,
                                $"the {name}'s full {deal.Commodity} store offers {deal.Units} units for {deal.Energy} energy, under the exchange's ask" );
                            Both( s => { s.PlayerFaction.Energy = Math.Max( s.PlayerFaction.Energy, deal.Energy + 10 ); if ( deal.Commodity == Commodity.Ore ) s.PlayerFaction.Ore = 0; } );
                            if ( sim.SurplusUnits( deal ) == 0 ) {
                                // Earth's ports or the ore stores are full: the lot says so, and selling at the exchange makes room.
                                Require( sim.ContractBlock( org, kind ) is "NO ROOM IN EARTH'S PORTS" or "NO ROOM IN THE ORE STORES",
                                    $"a lot Sol has no room for says so ({sim.ContractBlock( org, kind )})" );
                                for ( int lots = 0; lots < 4; ++lots ) Both( s => { if ( s.SellLot( deal.Commodity, 1 - org ) == 0 ) s.SellLot( deal.Commodity, org ); } );
                            }
                            int energy = sim.Energy, theirs = sim.OrganizationEnergy( org ), stock = sim.OrganizationStock( org, deal.Commodity );
                            int mine = deal.Commodity == Commodity.Food ? sim.FoodStock( FleetSimulation.Homeworld ) : sim.Ore;
                            int units = sim.SurplusUnits( deal ), cost = sim.SurplusCost( deal );
                            bool took = false;
                            Both( s => took = s.TakeContract( org, kind ) );
                            int after = deal.Commodity == Commodity.Food ? sim.FoodStock( FleetSimulation.Homeworld ) : sim.Ore;
                            Require( took && units > 0 && cost <= deal.Energy && (long)cost * deal.Units >= (long)deal.Energy * units &&
                                sim.Energy == energy - cost && after == mine + units &&
                                sim.OrganizationStock( org, deal.Commodity ) == Math.Min( charter.Storage[c], stock + deal.Units - units ) &&
                                sim.OrganizationEnergy( org ) == Math.Min( charter.EnergyStorage, theirs + cost ) &&
                                sim.Contract( org, kind ).Kind == ContractKind.None && sim.ContractBlock( org, kind ) == "THE OFFER IS GONE",
                                $"buying the lot moves the {units} of {deal.Units} {deal.Commodity} Sol has room for to Sol, {cost} energy to the {name} and the rest back to its store" );
                            notes.Add( $"{units} of {deal.Units} {deal.Commodity} for {cost}" );
                            break;
                        }
                        case ContractKind.Shortfall: {
                            int theirs = sim.OrganizationEnergy( org ), held = sim.OrganizationStock( org, deal.Commodity );
                            Require( deal.Units > 0 && deal.Energy > 0 && held + deal.Units <= charter.Storage[(int)deal.Commodity],
                                $"the {name} asks for {deal.Units} {deal.Commodity} and sets aside {deal.Energy} energy to pay for it" );
                            int energy = sim.Energy, standing = sim.Standing( org );
                            if ( sim.ContractBlock( org, kind ) is { } block ) {
                                Require( block.StartsWith( "NEED ", StringComparison.Ordinal ), $"a request Sol can't fill says what it lacks ({block})" );
                                Both( s => s.DeclineContract( org, kind ) );
                                Require( sim.OrganizationEnergy( org ) == Math.Min( charter.EnergyStorage, theirs + deal.Energy ) && sim.Contract( org, kind ).Kind == ContractKind.None,
                                    $"declining the {name}'s request hands its {deal.Energy} energy back" );
                                notes.Add( $"request for {deal.Units} {deal.Commodity} declined" );
                                break;
                            }
                            bool took = false;
                            Both( s => { s.PlayerFaction.Energy = Math.Min( s.PlayerFaction.Energy, s.ResourceCapacity.Energy - deal.Energy ); took = s.TakeContract( org, kind ); } );
                            Require( took && sim.OrganizationStock( org, deal.Commodity ) == held + deal.Units && sim.Standing( org ) == Math.Min( 100, standing + deal.Standing ) &&
                                sim.Energy == Math.Min( energy, sim.ResourceCapacity.Energy - deal.Energy ) + deal.Energy,
                                $"filling the {name}'s request delivers {deal.Units} {deal.Commodity} for {deal.Energy} energy and {deal.Standing} standing" );
                            notes.Add( $"{deal.Units} {deal.Commodity} sent for {deal.Energy}" );
                            break;
                        }
                        case ContractKind.Bounty: {
                            Require( charter.Prospects.Contains( deal.Body ) && !sim.Planet( deal.Body ).Surveyed && deal.Energy == table.BountyEnergy,
                                $"the {name} posts a {deal.Energy}-energy bounty for a survey of {sim.BodyName( deal.Body )}, a world it wants" );
                            int paid = sim.ContractsPaid, standing = sim.Standing( org );
                            Both( s => s.TakeContract( org, kind ) );
                            Require( sim.Contract( org, kind ).Accepted && sim.ContractBlock( org, kind ) == "ALREADY TAKEN", "a taken bounty waits for the survey" );
                            Both( s => { s.PlayerFaction.Energy = 0; s.CompleteSurveyForTest( deal.Body ); } );
                            for ( int i = 0; i < week; ++i ) Both( s => s.Step( ) );
                            Require( sim.ContractsPaid == paid + 1 && sim.Contract( org, kind ).Kind == ContractKind.None &&
                                sim.Standing( org ) >= Math.Min( 100, Math.Max( 0, standing - belt.DisputeLoss ) + deal.Standing ),
                                $"the survey of {sim.BodyName( deal.Body )} pays the bounty at the next week" );
                            notes.Add( $"{sim.BodyName( deal.Body )} bounty paid" );
                            break;
                        }
                    }
                }
            }
        }
        Require( tested.SetEquals( [ContractKind.Surplus, ContractKind.Shortfall, ContractKind.Bounty] ),
            $"four years of Belt Exchange bring every kind of contract (saw {string.Join( ", ", tested )})" );
        Console.WriteLine( $"PASS: organization contracts (Belt Exchange, seed 37: first in week {firstWeek}; {string.Join( "; ", notes )}; {lapsed} lapsed)." );
    }

    // economy.json raises campaign prices, makes research wait on lab output and caps science by the labs that hold it.
    private static void VerifyCampaignEconomy( ) {
        var table = FleetSimulation.Economy;
        const int home = FleetSimulation.Homeworld;
        var scenario = ScenarioCatalog.Load( "quiet-sun" );
        FleetSimulation Start( ) {
            var sim = new FleetSimulation( 3, 41, frontier: true );
            sim.StartScenario( scenario );
            return sim;
        }
        var plain = Start( );
        var sandbox = new FleetSimulation( 3, 41, frontier: true );
        sandbox.StartScenario( ScenarioCatalog.Load( "assembly" ) );
        Require( plain.FrontierProgression && !sandbox.FrontierProgression && plain.SiteRemaining( home, PlanetFacility.Lab ) == 0 && plain.ScienceIncome == 6,
            "the Quiet Sun campaign opens with one laboratory online" );

        var lab = FleetSimulation.Facility( PlanetFacility.Lab );
        var scout = GameCatalog.Hull( HullRole.Scout );
        var industry = FleetSimulation.Tech( ResearchTopic.Industry );
        Require( plain.SitePlan( PlanetFacility.Lab ).Cost == EconomyTable.Percent( lab.Cost, table.PricePercent ) &&
            plain.SitePlan( PlanetFacility.Lab ).UpgradeCost == EconomyTable.Percent( lab.UpgradeCost, table.PricePercent ) &&
            plain.SitePlan( PlanetFacility.Lab ).Cost.Ore > lab.Cost.Ore && sandbox.SitePlan( PlanetFacility.Lab ) == lab,
            "campaign structures and upgrades cost economy.json's share more; the sandbox pays catalogue prices" );
        Require( plain.Hull( HullBlueprint.Scout ).Cost == EconomyTable.Percent( scout.Cost, table.PricePercent ) &&
            sandbox.Hull( HullBlueprint.Scout ).Cost == scout.Cost, "campaign hulls cost more than the catalogue" );
        Require( plain.ResearchScience( industry ) == EconomyTable.Percent( industry.Cost.Science, table.ResearchPricePercent ) &&
            plain.ResearchScience( industry ) > industry.Cost.Science && sandbox.ResearchScience( industry ) == industry.Cost.Science,
            "campaign research needs more lab science" );
        var cache = new ResourceCost( 10, 4, 30 );
        Require( plain.Granted( cache ) == cache with { Science = 30 * table.GrantPercent / 100 } && sandbox.Granted( cache ) == cache,
            "campaign events and survey finds pay a share of their science" );
        Require( plain.ResourceCapacity.Science == table.ScienceBase + table.LabStore && sandbox.ResourceCapacity.Science > plain.ResourceCapacity.Science,
            "a campaign holds the base allowance plus what its laboratory stores" );
        int baseRate = plain.ResearchRate;
        Require( baseRate == Math.Clamp( 6 / table.RateDivisor, 1, table.RateMax ), "one laboratory sets the research rate" );

        // Upgrade the laboratory in one game and not the other, then race the same project.
        var upgraded = Start( );
        upgraded.PlayerFaction.Unlock( ResearchTopic.OrbitalEngineering );
        var stores = (upgraded.Ore, upgraded.Energy);
        var upgradeCost = upgraded.SitePlan( PlanetFacility.Lab ).UpgradeCost;
        Require( upgraded.UpgradeSite( home, PlanetFacility.Lab ) && (upgraded.Ore, upgraded.Energy) == (stores.Ore - upgradeCost.Ore, stores.Energy - upgradeCost.Energy),
            "the laboratory upgrade charges the campaign price" );
        AdvanceUntil( upgraded, ( ) => upgraded.SiteUpgradeRemaining( home, PlanetFacility.Lab ) == 0, "the laboratory upgrade completes",
            FleetSimulation.Facility( PlanetFacility.Lab ).UpgradeTicks + 2 );
        while ( plain.Tick < upgraded.Tick ) plain.Step( );
        Require( upgraded.ScienceIncome == 6 + lab.UpgradeBonus && upgraded.ResearchRate > baseRate &&
            upgraded.ResourceCapacity.Science == table.ScienceBase + table.LabStore + table.UpgradeStore,
            "an upgraded laboratory researches faster and stores more science" );

        int week = Pacing.Table.ProductionCycleTicks;
        int Weeks( FleetSimulation sim, ref int peak ) {
            Require( sim.StartResearch( ResearchTopic.Industry ), "the campaign starts Orbital Fabrication" );
            int weeks = 0;
            while ( sim.ActiveResearch is not null && weeks < 260 ) {
                for ( int i = 0; i < week; ++i ) sim.Step( );
                ++weeks;
                peak = Math.Max( peak, sim.Science );
            }
            Require( sim.Researched( ResearchTopic.Industry ), "Orbital Fabrication completes from laboratory output" );
            return weeks;
        }
        int plainPeak = 0, upgradedPeak = 0;
        int slow = Weeks( plain, ref plainPeak ), fast = Weeks( upgraded, ref upgradedPeak );
        Require( fast < slow, $"the upgraded laboratory finishes Orbital Fabrication sooner ({fast} weeks against {slow})" );
        Require( plainPeak < plain.ResourceCapacity.Science && upgradedPeak < upgraded.ResourceCapacity.Science,
            "science goes into research instead of piling up at the cap" );
        Console.WriteLine( $"PASS: campaign economy (Quiet Sun, seed 41: prices {table.PricePercent}%, research science {table.ResearchPricePercent}%; one lab researches at {baseRate} " +
            $"and finishes Orbital Fabrication in {slow} weeks, upgraded at {upgraded.ResearchRate} in {fast}; science peaked at {plainPeak}/{plain.ResourceCapacity.Science} and {upgradedPeak}/{upgraded.ResourceCapacity.Science})." );
    }

    // The TANKER RESCUE order: a ship short of propellant away from any port calls the nearest loaded tanker, which
    // flies out to it and fills its tanks from the hold.
    private static void VerifyTankerRescue( ) {
        const int home = FleetSimulation.Homeworld;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        int mars = SolarCatalog.Find( "mars" );
        int scout = -1;
        for ( int ship = 0; ship < fleet.Count && scout < 0; ++ship )
            if ( fleet.Alive( ship ) && fleet.Role( fleet.SquadronOf( ship ) ) == HullRole.Scout ) scout = ship;
        FleetSelection scoutSquad = new( fleet.SquadronOf( scout ) );
        Require( fleet.TrueScale && fleet.QueueShip( home, HullBlueprint.Tanker ) && fleet.Orbit( scoutSquad, mars ),
            "the home yard takes a tanker order and the scout leaves for Mars" );
        AdvanceUntil( fleet, ( ) => fleet.LastLaunch.Hull == HullBlueprint.Tanker && fleet.RoutePhase( scoutSquad ) == NavigationPhase.Parked,
            "the tanker launches and the scout parks at Mars", Pacing.Ticks( 1000 ) );
        int tanker = fleet.LastLaunch.Ship;
        var flight = fleet.SolFlight!;
        // This check is about the button; VerifyCivilianAutomation covers a tanker that goes by itself.
        Require( fleet.Automated( fleet.SquadronOf( tanker ) ) && fleet.SetAutomation( fleet.SquadronOf( tanker ), false ),
            "a yard-launched tanker starts on AUTO and can be taken off it" );
        Require( !fleet.RefuelsAt( mars ) && fleet.AvailableTanker( tanker ) && flight.CargoTons[tanker] > 0 && !fleet.NeedsPropellant( scout ),
            "a loaded tanker at Earth and a scout at portless Mars start the check" );
        Span<bool> selected = stackalloc bool[fleet.Count];
        selected[scout] = true;
        Require( fleet.RescueBlock( selected ) == "SELECT A STRANDED SHIP OR A TANKER" && fleet.AwaitingRescue == 0, "a fuelled ship offers no rescue" );
        var scoutDrive = FleetBattler.Orbits.Drive.Hulls["Scout"];
        flight.Tons[scout] = flight.InertTons( scout ) + scoutDrive.PropellantTons * .05;
        Require( fleet.NeedsPropellant( scout ) && fleet.NearestTanker( scout ) == tanker && fleet.RescueBlock( selected ) is null,
            "a scout down to 5% propellant can call the nearest tanker" );
        float hudScale = HudCanvas.ScaleFor( 1280, 800 );
        Require( Enumerable.Range( 0, 800 ).Any( py => FleetHud.Hit( new( 90 * hudScale, py ), 1280, 800, fleet, -1, hasSelection: true ).Action == HudAction.Rescue ),
            "the orders panel shows a TANKER RESCUE button for a selection" );
        Require( fleet.Rescue( selected ) == 1 && fleet.FuelRecipient( new( fleet.SquadronOf( tanker ), tanker ) ) == scout &&
            fleet.RescueUnderWay( scout ) && fleet.RescueBlock( selected ) == "TANKER ALREADY ON THE WAY" && !fleet.AvailableTanker( tanker ),
            "TANKER RESCUE sends that tanker to the scout once" );
        double shortfall = scoutDrive.FullTons - flight.Tons[scout];
        var tankerDrive = FleetBattler.Orbits.Drive.Hulls["Tanker"];
        double expected = Math.Min( tankerDrive.CargoCapacity, tankerDrive.PropellantTons * FleetSimulation.DeliveryReturnShare +
            shortfall * FleetSimulation.DeliveryMargin );
        Require( Math.Abs( flight.CargoTons[tanker] - expected ) < 1e-6 && flight.DeltaVLeft( tanker ) > tankerDrive.FullDeltaV,
            "the tanker leaves port with the delivery and a separate return reserve" );
        int deliveries = fleet.CompletedFuelDeliveries, sent = fleet.Tick;
        double cargoDelivered = fleet.DeliveredPropellantTons;
        int limit = fleet.Tick + Pacing.Ticks( 1000 );
        while ( fleet.Tick < limit && fleet.CompletedFuelDeliveries == deliveries ) fleet.Step( );
        Require( fleet.CompletedFuelDeliveries > deliveries, $"the tanker reaches Mars and transfers propellant ({fleet.SolPhase( tanker )}, body {fleet.SolBody( tanker )}, drive {fleet.SolDeltaV( tanker ):F2} km/s, cargo {fleet.FuelCargo( tanker ):F0} t, scout {fleet.SolPhase( scout )}, abandoned {fleet.AbandonedFuelDeliveries}, route {fleet.Plan( new( fleet.SquadronOf( tanker ), tanker ) )})" );
        double delivered = fleet.DeliveredPropellantTons - cargoDelivered;
        Require( !fleet.NeedsPropellant( scout ) && delivered > 0 && !fleet.RescueUnderWay( scout ),
            "the scout is refuelled from the tanker's hold and the delivery ends" );
        int deliveryDays = (fleet.Tick - sent) / Pacing.TicksPerDay;
        var tankerUnit = new FleetSelection( fleet.SquadronOf( tanker ), tanker );
        Require( fleet.SolDeltaV( tanker ) > 0 && fleet.Orbit( tankerUnit, home ), "the tanker can plot its return after delivering" );
        AdvanceUntil( fleet, () => fleet.SolBody( tanker ) == home && fleet.SolPhase( tanker ) == PilotPhase.Arrived,
            "the tanker reaches its supply port after the Mars rescue", Pacing.Ticks( 1500 ) );
        Console.WriteLine( $"PASS: Earth–Mars tanker rescue delivered {delivered:F0} t after {deliveryDays} days, then returned to Earth." );
    }

    // AUTO work: yard-launched prospectors and tankers start on it, a player's order takes a squad off it, and turning
    // it back on sends prospectors to a belt, freighters on a food run and tankers to ships short of propellant.
    private static void VerifyCivilianAutomation( ) {
        const int home = FleetSimulation.Homeworld;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        int mars = SolarCatalog.Find( "mars" ), scout = -1;
        for ( int ship = 0; ship < fleet.Count && scout < 0; ++ship )
            if ( fleet.Alive( ship ) && fleet.Role( fleet.SquadronOf( ship ) ) == HullRole.Scout ) scout = ship;
        FleetSelection scoutSquad = new( fleet.SquadronOf( scout ) );
        // The opening stores cover one hull; the check tops them up for the second.
        var tankerCost = fleet.Hull( HullBlueprint.Tanker ).Cost;
        Require( fleet.QueueShip( home, HullBlueprint.MiningShip ) && fleet.Orbit( scoutSquad, mars ),
            "the home yard takes a prospector and the scout leaves for Mars" );
        fleet.PlayerFaction.Ore = Math.Max( fleet.Ore, tankerCost.Ore );
        fleet.PlayerFaction.Energy = Math.Max( fleet.Energy, tankerCost.Energy );
        Require( fleet.QueueShip( home, HullBlueprint.Tanker ), "the yard queues a tanker behind it" );
        int prospector = -1, prospectorShip = -1, tanker = -1;
        AdvanceUntil( fleet, ( ) => {
            if ( fleet.LastLaunch.Hull == HullBlueprint.MiningShip ) prospector = fleet.SquadronOf( prospectorShip = fleet.LastLaunch.Ship );
            if ( fleet.LastLaunch.Hull == HullBlueprint.Tanker ) tanker = fleet.LastLaunch.Ship;
            return prospector >= 0 && tanker >= 0 && fleet.RoutePhase( scoutSquad ) == NavigationPhase.Parked;
        }, "both work hulls launch and the scout parks at Mars", Pacing.Ticks( 1000 ) );
        int tankerSquad = fleet.SquadronOf( tanker );
        Span<bool> selected = stackalloc bool[fleet.Count];
        selected[prospectorShip] = true;
        Require( fleet.Automated( prospector ) && fleet.Automated( tankerSquad ) && !fleet.Automated( scoutSquad.Squad ) &&
            fleet.SelectionAutomation( selected ) == AutomationState.On && fleet.DutyText( prospector )!.StartsWith( "AUTO / " ),
            "yard-launched work hulls start on AUTO and say what they are doing" );
        string belt = fleet.DutyText( prospector )!;

        // A player's order takes the prospector off AUTO; turning AUTO back on sends it straight back to its belt.
        Require( fleet.Orbit( new( prospector ), home ) && !fleet.Automated( prospector ) && fleet.SelectionAutomation( selected ) == AutomationState.Off &&
            fleet.DutyText( prospector ) is null, "an order from the player takes the prospector off AUTO" );
        Require( fleet.SetAutomation( selected, true ) == 1 && fleet.Automated( prospector ) && fleet.DutyText( prospector ) == belt,
            "AUTO sends the prospector back to its belt" );
        float hudScale = HudCanvas.ScaleFor( 1280, 800 );
        Require( Enumerable.Range( 0, 800 ).Any( py => FleetHud.Hit( new( 130 * hudScale, py ), 1280, 800, fleet, -1, hasSelection: true ).Action == HudAction.Automate ),
            "the orders panel shows the AUTO button beside RESCUE" );

        // An automated tanker goes to a ship that runs low away from port without being asked.
        var flight = fleet.SolFlight!;
        Require( fleet.DutyText( tankerSquad ) == "AUTO / STANDING BY FOR RESCUES", "the automated tanker waits at Earth" );
        flight.Tons[scout] = flight.InertTons( scout ) + FleetBattler.Orbits.Drive.Hulls["Scout"].PropellantTons * .05;
        AdvanceUntil( fleet, ( ) => fleet.RescueUnderWay( scout ), "the automated tanker takes the fuel run to Mars", FleetSimulation.AutomationInterval + 1 );
        Require( fleet.FuelRecipient( new( tankerSquad, tanker ) ) == scout && fleet.Automated( tankerSquad ) &&
            fleet.DutyText( tankerSquad )!.StartsWith( "AUTO / FUEL RUN TO " ), "the tanker flies to the scout and stays on AUTO" );

        // An automated freighter takes a food run to the colony that runs out first.
        var larder = new FleetSimulation( 3, 37, frontier: true );
        larder.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
        int moon = SolarCatalog.Find( "moon" ), freighter = larder.IdleFreighter( );
        Require( freighter >= 0 && !larder.Automated( freighter ) && larder.SetAutomation( freighter, true ) &&
            larder.FoodRouteOf( freighter ) is >= 0 and var route && larder.FoodRoutes[route] is { Origin: home } food && food.Destination == moon &&
            larder.DutyText( freighter ) == $"AUTO / FOOD {larder.BodyName( home )} TO {larder.BodyName( moon )}",
            "AUTO gives the Lunar Larder freighter the Earth to Luna food run" );
        Console.WriteLine( $"PASS: civilian automation (Frontier, seed 37: prospector {belt}; tanker sent to a scout at Mars within " +
            $"{FleetSimulation.AutomationInterval} ticks; Lunar Larder freighter on Earth to Luna)." );
    }

    // Every hull takes fittings: the designer's civilian tab fits a tanker with a lean hold, research gates better
    // tanks, the yard builds the saved fit into the true-scale flight row, and a refit at the yard changes it again.
    private static void VerifyHullFittings( ) {
        const int home = FleetSimulation.Homeworld;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var stock = FleetBattler.Orbits.Drive.Hulls["Tanker"];
        Require( default( HullFit ).Apply( stock ) == stock && fleet.DesignDrive( HullRole.Tanker, default ) == stock &&
            new HullFit( Hold: 2 ).FitsHull( HullRole.Tanker ) && !new HullFit( Hold: 2 ).FitsHull( HullRole.Scout ) &&
            !new HullFit( Gear: 1 ).FitsHull( HullRole.Prospector ) && new HullFit( Gear: 3 ).FitsHull( HullRole.Prospector ) &&
            new HullFit( Gear: 1 ).WorkPercent == 150 && new HullFit( Hold: 1 ).CargoPercent == 150,
            "fittings suit only hulls with the slot and leave a standard hull as built" );
        int stockOre = fleet.Hull( HullBlueprint.Tanker ).Cost.Ore;

        // The civilian tab lists the tanker with tanks, an engine and a hold, and the slot rows are interactive.
        var designer = new ShipDesigner( );
        designer.Open( fleet, HullBlueprint.Corvette );
        designer.Click( fleet, new( DesignerControl.Tab, 0 ) );
        Require( !designer.Military && !FleetSimulation.IsMilitary( designer.Hull ), "the CIVIL tab opens a civilian hull" );
        designer.Click( fleet, new( DesignerControl.Hull, (int)HullBlueprint.Tanker ) );
        Span<int> rows = stackalloc int[ShipDesigner.MaxRows];
        int tanks = ShipDesigner.FitRow + (int)FitSlot.Tanks, hold = ShipDesigner.FitRow + (int)FitSlot.Hold;
        Require( ShipDesigner.Rows( HullBlueprint.Tanker, fleet.TrueScale, rows ) == 3 && rows[0] == tanks && rows[2] == hold &&
            ShipDesigner.Rows( HullBlueprint.Destroyer, fleet.TrueScale, rows ) == ShipDesigner.ColumnRows + GameCatalog.Hull( HullRole.Destroyer ).Hardpoints.Length,
            "a tanker's design lists tanks, engine and hold, and a warship adds its six combat slots and its hardpoints" );
        Require( Enumerable.Range( 0, 800 ).Any( py => FleetHud.HitDesigner( new( 640, py ), 1280, 800, designer ) == new DesignerHit( DesignerControl.Slot, hold ) ),
            "the drawn hold row is interactive" );
        designer.Click( fleet, new( DesignerControl.Slot, hold ) );
        designer.Click( fleet, new( DesignerControl.Module, 2 ) );
        designer.Release( new( DesignerControl.Slot, hold ) );
        designer.Click( fleet, new( DesignerControl.Save ) );
        var lean = fleet.DesignDrive( HullRole.Tanker, fleet.Blueprint( HullBlueprint.Tanker ).Fit );
        Require( fleet.Blueprint( HullBlueprint.Tanker ).Fit == new HullFit( Hold: 2 ) && designer.Message == "DESIGN SAVED / NEW BUILDS AND REFITS" &&
            lean.CargoCapacity < stock.CargoCapacity && lean.FullDeltaV > stock.FullDeltaV + 1, $"a lean hold lifts a laden tanker from {stock.FullDeltaV:F2} to {lean.FullDeltaV:F2} km/s" );

        // Extended tanks wait for Lunar Propellant Plants.
        var logistics = ResearchCatalog.Current.Resolve( "sol.isru-propellant" );
        designer.Click( fleet, new( DesignerControl.Slot, tanks ) );
        designer.Click( fleet, new( DesignerControl.Module, 1 ) );
        Require( designer.Option < 0 && designer.Message == $"REQUIRES {FleetSimulation.Tech( logistics ).Name}" &&
            fleet.DesignBlock( HullBlueprint.Tanker, designer.Draft with { Fit = new( Tanks: 1, Hold: 2 ) } ) == "A FITTING REQUIRES RESEARCH",
            "a fitting the faction hasn't researched can't be placed or saved" );
        fleet.PlayerFaction.Unlock( logistics );
        designer.Click( fleet, new( DesignerControl.Module, 1 ) );
        designer.Release( new( DesignerControl.Module, 1 ) );
        designer.Click( fleet, new( DesignerControl.Save ) );
        var fit = fleet.Blueprint( HullBlueprint.Tanker ).Fit;
        Require( fit == new HullFit( Tanks: 1, Hold: 2 ) && fleet.Hull( HullBlueprint.Tanker ).Cost.Ore > stockOre,
            "researched tanks save and add to the hull's price" );

        // The yard builds the saved fit, and the tanker flies with that drive.
        var cost = fleet.Hull( HullBlueprint.Tanker ).Cost;
        fleet.PlayerFaction.Ore = Math.Max( fleet.Ore, cost.Ore + 40 );
        fleet.PlayerFaction.Energy = Math.Max( fleet.Energy, cost.Energy + 10 );
        Require( fleet.QueueShip( home, HullBlueprint.Tanker ), "the home yard queues the fitted tanker" );
        int tanker = -1;
        AdvanceUntil( fleet, ( ) => {
            if ( fleet.LastLaunch.Hull == HullBlueprint.Tanker ) tanker = fleet.LastLaunch.Ship;
            return tanker >= 0;
        }, "the fitted tanker launches", Pacing.Ticks( 1000 ) );
        var flight = fleet.SolFlight!;
        var built = fleet.DesignDrive( HullRole.Tanker, fit );
        int squad = fleet.SquadronOf( tanker );
        Require( fleet.Fit( squad ) == fit && Math.Abs( flight.CargoCapacity[tanker] - built.CargoCapacity ) < 1e-6 &&
            Math.Abs( flight.DryTons[tanker] - built.DryTons ) < 1e-6 && Math.Abs( flight.DeltaVLeft( tanker ) - built.FullDeltaV ) < 0.01,
            $"the yard builds the tanker to its saved fittings ({built.FullDeltaV:F2} km/s laden)" );

        // Saving a standard hold and ordering a refit puts the full hold back on the same ship. Refits need an orbital
        // yard, so a starting constructor builds one at Earth first.
        int constructor = -1;
        for ( int candidate = 0; candidate < fleet.SquadCount && constructor < 0; ++candidate )
            if ( fleet.IsPlayerSquad( candidate ) && fleet.Role( candidate ) == HullRole.Miner ) constructor = candidate;
        fleet.PlayerFaction.Ore = Math.Max( fleet.Ore, 400 );
        fleet.PlayerFaction.Energy = Math.Max( fleet.Energy, 100 );
        Require( constructor >= 0 && fleet.BuildYard( home, new( constructor ) ), "a starting constructor lays down the Earth orbital yard" );
        AdvanceUntil( fleet, ( ) => fleet.YardCount == 1, "the Earth orbital yard comes online", Pacing.Ticks( 4000 ) );
        fleet.PlayerFaction.Ore = Math.Max( fleet.Ore, 100 );
        Require( fleet.SaveDesign( HullBlueprint.Tanker, fleet.Blueprint( HullBlueprint.Tanker ) with { Fit = new( Tanks: 1 ) } ) &&
            fleet.OrderService( tanker, ServiceOrder.Refit ), "the tanker takes a refit order to the standard hold" );
        AdvanceUntil( fleet, ( ) => fleet.Fit( squad ) == new HullFit( Tanks: 1 ), "the refit finishes at the yard", Pacing.Ticks( 2000 ) );
        var refitted = fleet.DesignDrive( HullRole.Tanker, new( Tanks: 1 ) );
        Require( Math.Abs( flight.CargoCapacity[tanker] - stock.CargoCapacity ) < 1e-6 && Math.Abs( flight.DryTons[tanker] - refitted.DryTons ) < 1e-6,
            "the refit changes the flight row to the new hold" );

        // Gear speeds a hull's work: a scout built with the wide search array scans half again as fast.
        fleet.PlayerFaction.Unlock( ResearchTopic.WideSearch );
        Require( fleet.SaveDesign( HullBlueprint.Scout, fleet.Blueprint( HullBlueprint.Scout ) with { Fit = new( Gear: 1 ) } ) &&
            !fleet.SaveDesign( HullBlueprint.Scout, fleet.Blueprint( HullBlueprint.Scout ) with { Fit = new( Gear: 3 ) } ),
            "a scout takes the search array but not a prospector's rig" );
        cost = fleet.Hull( HullBlueprint.Scout ).Cost;
        fleet.PlayerFaction.Ore = Math.Max( fleet.Ore, cost.Ore + 10 );
        fleet.PlayerFaction.Energy = Math.Max( fleet.Energy, cost.Energy + 10 );
        Require( fleet.QueueShip( home, HullBlueprint.Scout ), "the home yard queues the fitted scout" );
        int scout = -1;
        AdvanceUntil( fleet, ( ) => {
            if ( fleet.LastLaunch.Hull == HullBlueprint.Scout ) scout = fleet.SquadronOf( fleet.LastLaunch.Ship );
            return scout >= 0;
        }, "the fitted scout launches", Pacing.Ticks( 1000 ) );
        Require( fleet.WorkPercent( scout ) == 150, "the scout launches with its search array" );
        Console.WriteLine( $"PASS: hull fittings (Frontier, seed 37: lean hold and extended tanks take a laden tanker from {stock.FullDeltaV:F2} to " +
            $"{built.FullDeltaV:F2} km/s; refit restores the {stock.CargoCapacity:F0} t hold; scout search array at 150%)." );
    }

    // The research tree runs from Earth orbit to the first crossing. Every era has projects, none comes before its
    // prerequisites, the first crossing needs the projects research.json marks "crossing", and the research desk's path
    // and next step walk a locked project back to something the stores can start.
    private static void VerifyResearchTree( ) {
        var catalog = ResearchCatalog.Current;
        int total = 0;
        for ( var era = (ResearchEra)0; era < ResearchEra.Count; ++era ) {
            var topics = catalog.Era( era );
            Require( topics.Length >= 6, $"the {era} era lists projects" );
            foreach ( var topic in topics )
                foreach ( var required in catalog[topic].Requires )
                    Require( catalog[required].Era <= era, $"{catalog[topic].Name} does not come before its prerequisite {catalog[required].Name}" );
            total += topics.Length;
        }
        var hibernation = catalog.Resolve( "deep.hibernation" );
        var shield = catalog.Resolve( "deep.radiation-shield" );
        Require( total == catalog.Count && catalog.Count >= 75 && catalog.Crossing.Length == 4 && catalog.Crossing[0] == hibernation &&
            catalog.Crossing[1] == shield && catalog.Crossing.ToArray( ).All( topic => catalog[topic].Era == ResearchEra.Interstellar ),
            "every project sits in one era and four interstellar projects gate the first crossing" );

        // A mod's row without an era takes its latest prerequisite's; one placed before a prerequisite is rejected.
        string json = File.ReadAllText( Path.Combine( AppContext.BaseDirectory, "Content", "research.json" ) );
        string Edited( string id, string? era ) {
            var root = System.Text.Json.Nodes.JsonNode.Parse( json )!;
            foreach ( var row in root["projects"]!.AsArray( ) ) {
                if ( (string?)row!["id"] != id ) continue;
                var fields = row.AsObject( );
                fields.Remove( "era" );
                if ( era is not null ) fields["era"] = era;
            }
            return root.ToJsonString( );
        }
        using ( var derived = JsonDocument.Parse( Edited( "deep.ship-minds", null ) ) )
            Require( ResearchCatalog.Parse( derived.RootElement )[catalog.Resolve( "deep.ship-minds" )].Era == ResearchEra.Interstellar,
                "a project without an era takes its latest prerequisite's" );
        bool rejected = false;
        try { using var early = JsonDocument.Parse( Edited( "deep.fusion-torch", "Orbit" ) ); ResearchCatalog.Parse( early.RootElement ); }
        catch ( InvalidDataException ) { rejected = true; }
        Require( rejected, "a project placed in an era before its prerequisites is rejected" );

        // What a project unlocks names later projects and the fittings that require it.
        Require( ResearchUnlocks.Of( catalog.Resolve( "sol.isru-propellant" ) ).Contains( "EXTENDED TANKS" ) &&
            ResearchUnlocks.Of( catalog.Resolve( "sol.nuclear-electric" ) ).Contains( "ION CLUSTER" ) &&
            ResearchUnlocks.Of( ResearchTopic.Fusion ).Contains( catalog[catalog.Resolve( "deep.fusion-torch" )].Name ),
            "the research desk lists the projects and fittings a project unlocks" );

        // The path to Crew Hibernation lists every unfinished prerequisite first; taking the next step each time
        // finishes it in exactly that many projects.
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        Span<ResearchTopic> path = stackalloc ResearchTopic[catalog.Count];
        int steps = fleet.ResearchPath( hibernation, path );
        bool ordered = true;
        for ( int i = 0; i < steps; ++i )
            foreach ( var required in catalog[path[i]].Requires )
                ordered &= fleet.Researched( required ) || path[..i].ToArray( ).Contains( required );
        Require( steps >= 3 && path[steps - 1] == hibernation && ordered && fleet.NextResearchStep( hibernation ) is { } first &&
            fleet.ResearchUnlocked( first ) && path[..steps].ToArray( ).Contains( first ),
            "the path to a locked project lists its unfinished prerequisites first and offers one to start now" );
        int taken = 0;
        while ( fleet.NextResearchStep( hibernation ) is { } next && taken < catalog.Count ) {
            fleet.PlayerFaction.Unlock( next );
            ++taken;
        }
        // In the campaign the walk stops where a later era still waits for fieldwork; past that gate the rest of the
        // path is the same projects in the same order.
        int left = fleet.ResearchPath( hibernation, path );
        Require( left > 0 && fleet.EraLock( catalog[path[0]].Era ) is { } gate && gate.StartsWith( "OPENS WITH", StringComparison.Ordinal ) &&
            !fleet.ResearchUnlocked( path[0] ), $"the next step stops at an era gate after {taken} projects ({fleet.EraLock( catalog[path[0]].Era )})" );
        foreach ( var step in path[..left].ToArray( ) ) {
            fleet.PlayerFaction.Unlock( step );
            ++taken;
        }
        Require( taken == steps && fleet.Researched( hibernation ) && fleet.ResearchPath( hibernation, path ) == 0,
            $"taking the next step {taken} times finishes a {steps}-project path" );

        // The campaign's first crossing waits for every crossing project, then for the usual yard and crew.
        Span<bool> nobody = stackalloc bool[fleet.Count];
        fleet.PlayerFaction.Unlock( ResearchTopic.Fusion );
        Require( fleet.FrontierProgression && fleet.CrossingResearched == 1 && fleet.MissingCrossing == shield &&
            fleet.LaunchBlock( nobody ) == $"RESEARCH {catalog[shield].Name}",
            "the first crossing names the next crossing project it needs" );
        foreach ( var topic in catalog.Crossing ) fleet.PlayerFaction.Unlock( topic );
        Require( fleet.MissingCrossing is null && fleet.LaunchBlock( nobody ) is { } block && !block.StartsWith( "RESEARCH", StringComparison.Ordinal ),
            "with the crossing research done, the launch waits only for the yard and crew" );

        // Deep-space propulsion shortens the crossing, and the ion cluster trades thrust for delta-v.
        int crossing = fleet.CrossingTicks;
        fleet.PlayerFaction.Unlock( catalog.Resolve( "deep.fusion-torch" ) );
        fleet.PlayerFaction.Unlock( catalog.Resolve( "deep.laser-sail" ) );
        int faster = fleet.CrossingTicks;
        var magnetoplasma = fleet.DesignDrive( HullRole.Tanker, new HullFit( Engine: 3 ) );
        var ion = fleet.DesignDrive( HullRole.Tanker, new HullFit( Engine: 4 ) );
        Require( faster < crossing && ion.FullDeltaV > magnetoplasma.FullDeltaV && ion.ThrustKn < magnetoplasma.ThrustKn,
            "a fusion torch and laser sail shorten the crossing, and the ion cluster outlasts magnetoplasma tuning" );
        Console.WriteLine( $"PASS: research tree ({catalog.Count} projects in {(int)ResearchEra.Count} eras; Frontier, seed 37: Crew Hibernation " +
            $"in {steps} projects by next step; crossing gated on {catalog.Crossing.Length} projects; torch and sail cut the crossing " +
            $"from {crossing / Pacing.TicksPerDay} to {faster / Pacing.TicksPerDay} days; laden tanker {magnetoplasma.FullDeltaV:F1} km/s " +
            $"with magnetoplasma tuning, {ion.FullDeltaV:F1} km/s with the ion cluster)." );
    }

    // A scenario colony with no food figure lands with its colony ship's founding provisions.
    private static void VerifyFoundingProvisions( ) {
        var scenario = ScenarioCatalog.Load( "lunar-larder" );
        var colony = scenario.Colonies[0] with { Food = null };
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( scenario with { Colonies = [colony] } );
        Require( fleet.FoodStock( colony.Body ) == FleetSimulation.FoundingProvisions && fleet.Dependants( colony.Body ) == 0,
            "settlers come ashore with their colony ship's provisions" );
        var skirmish = new FleetSimulation( 3, 37, frontier: true );
        skirmish.StartScenario( scenario with { Colonies = [colony], FrontierProgression = false } );
        Require( !skirmish.FoodActive && skirmish.FoodStock( colony.Body ) == 0 && skirmish.GrowthLimit( colony.Body ) is not "NEEDS RELIABLE FOOD",
            "outside the campaign colonies keep no food account" );
    }

    private static void VerifyPiracy( ) {
        const int body = 2;
        var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true );
        // Jupiter is past what the first drive can reach and stop at.
        fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
        Require( fleet.BeginSurvey( new( 0 ), body ), "piracy fixture surveys a prospect" );
        AdvanceSurvey( fleet, body, "survey completes" );
        Require( fleet.BuildFacility( body, PlanetFacility.Skimmer, new( 1 ) ), "piracy fixture opens a trade route" );
        AdvanceUntil( fleet, () => fleet.RaidWarningTicks > 0, "mining triggers advance warning",
            ConstructionLimit( fleet, new( 1 ), PlanetFacility.Skimmer ) );
        // The map shows what each world yields per cycle and which worlds supply the homeworld: the working skimmer's
        // ore at Jupiter, and a link from Jupiter but never from the homeworld to itself.
        Require( fleet.OutputAt( body ).Ore == fleet.ExtractionIncome( body, fleet.Tick ) && fleet.OutputAt( body ).Ore > 0 &&
            fleet.SuppliesHome( body ) && !fleet.SuppliesHome( FleetSimulation.Homeworld ) && !fleet.OutputAt( 0 ).Any,
            $"the map reads Jupiter's output ({fleet.OutputAt( body )}) and its supply link home" );
        int warning = fleet.RaidWarningTicks, energy = fleet.Energy;
        Require( fleet.FundPatrol( ) && !fleet.FundPatrol( ) && fleet.RaidWarningTicks == warning + 900 &&
            fleet.Energy == energy - 15, "paid patrol spends energy once and buys time" );
        AdvanceUntil( fleet, () => fleet.PiracyCycles > 0, "raiders intercept ore and energy from an unescorted operation", 6000 );
        Require( fleet.PirateControlledBody == body && fleet.PirateOreLost > 0 && fleet.PirateEnergyLost > 0 &&
            fleet.CyanCount == 3 && fleet.Colony( 1 ).Population >= 8 && fleet.FactionCount( FactionId.Raiders ) == 1, "pirates leave civilians and settlements intact" );
        VerifyHostileContacts( fleet );
        VerifyDefensePlatform( fleet, body );
        for ( int ship = 0; ship < fleet.Count; ++ship )
            if ( fleet.FactionOf( ship ) == FactionId.Raiders ) fleet.ApplyHullDamage( ship, FleetSimulation.HullCapacity );
        int cycles = fleet.PiracyCycles;
        for ( int i = 0; i < 2 * FleetSimulation.IncomeInterval; ++i ) fleet.Step( );
        Require( fleet.PiracyCycles == cycles && fleet.PirateControlledBody == -1, "theft stops after raiders are cleared" );
    }

    // An armed platform guards the world it orbits. It waits on Fire Control, comes first among the sites raiders must
    // silence, counts as a guard of its rating, and fires on the weakest raider in reach each cycle, so a platform built
    // over a blockaded world breaks the blockade.
    private static void VerifyDefensePlatform( FleetSimulation fleet, int body ) {
        var plan = FleetSimulation.Facility( PlanetFacility.Platform );
        Require( plan.Layer == SiteLayer.Orbit && plan.Output > 0 && plan.BuildRequirement == ResearchTopic.Weapons &&
            plan.Requirement == ResearchTopic.GunneryDoctrine && !fleet.Researched( ResearchTopic.Weapons ) &&
            fleet.ConstructionBlock( body, PlanetFacility.Platform, new( 1 ) ) == $"REQUIRES {FleetSimulation.Tech( ResearchTopic.Weapons ).Name}",
            $"a defense platform waits on fire control ({fleet.ConstructionBlock( body, PlanetFacility.Platform, new( 1 ) )})" );
        fleet.PlayerFaction.Unlock( ResearchTopic.Weapons );
        fleet.PlayerFaction.Ore = Math.Max( fleet.Ore, plan.Cost.Ore );
        fleet.PlayerFaction.Energy = Math.Max( fleet.Energy, plan.Cost.Energy );
        Require( fleet.BuildFacility( body, PlanetFacility.Platform, new( 1 ) ),
            $"the constructor starts a platform over the blockaded world ({fleet.ConstructionBlock( body, PlanetFacility.Platform, new( 1 ) )})" );
        int shots = fleet.PlatformShots;
        AdvanceUntil( fleet, () => fleet.PlatformGuard( body ) > 0, "the platform comes online",
            ConstructionLimit( fleet, new( 1 ), PlanetFacility.Platform ) );
        Require( fleet.PlatformGuard( body ) == fleet.SiteOutput( body, PlanetFacility.Platform ) && fleet.PlatformGuard( body ) > 0,
            $"the platform's guard is its output ({fleet.PlatformGuard( body )})" );
        AdvanceUntil( fleet, () => fleet.PirateControlledBody != body, "the platform breaks the blockade", 8 * FleetSimulation.IncomeInterval );
        int raiders = Enumerable.Range( 0, fleet.Count ).Count( ship => fleet.Alive( ship ) && fleet.FactionOf( ship ) == FactionId.Raiders );
        Require( fleet.PlatformShots > shots && fleet.SiteIntegrity( body, PlanetFacility.Platform ) > 0,
            $"the platform fires on the raiders ({fleet.PlatformShots - shots} shots, {raiders} raiders left, integrity {fleet.SiteIntegrity( body, PlanetFacility.Platform )})" );
    }

    // A mass driver beside a working extraction rig throws the rig's ore up to orbit, adding its output to the world's
    // extraction. It waits on Heavy Industry and on the rig, and shares the rig's site, so it fits on the Moon's one slot.
    private static void VerifyMassDriver( FleetSimulation fleet, int body ) {
        var plan = FleetSimulation.Facility( PlanetFacility.MassDriver );
        int occupied = fleet.OccupiedSlots( body, SiteLayer.Surface );
        Require( plan.Layer == SiteLayer.Surface && plan.Output > 0 && plan.BuildRequirement == ResearchTopic.HeavyIndustry &&
            !fleet.Researched( ResearchTopic.HeavyIndustry ) && fleet.SiteRemaining( body, PlanetFacility.Mine ) == 0 &&
            occupied == fleet.Slots( body ).Surface &&
            fleet.ConstructionBlock( body, PlanetFacility.MassDriver, null ) == $"REQUIRES {FleetSimulation.Tech( ResearchTopic.HeavyIndustry ).Name}",
            $"a mass driver waits on heavy industry ({fleet.ConstructionBlock( body, PlanetFacility.MassDriver, null )})" );
        // This campaign specialized in fleet logistics, which locks Heavy Industry out of the research list, so it is granted here.
        fleet.PlayerFaction.Unlock( ResearchTopic.HeavyIndustry );
        fleet.PlayerFaction.Ore = Math.Max( fleet.Ore, plan.Cost.Ore );
        fleet.PlayerFaction.Energy = Math.Max( fleet.Energy, plan.Cost.Energy );
        int income = fleet.ExtractionIncome( body, fleet.Tick );
        Require( fleet.BuildFacility( body, PlanetFacility.MassDriver ),
            $"the colony builds a mass driver beside its rig ({fleet.ConstructionBlock( body, PlanetFacility.MassDriver, null )})" );
        AdvanceUntil( fleet, () => fleet.SiteRemaining( body, PlanetFacility.MassDriver ) == 0, "the mass driver comes online",
            fleet.ConstructionDuration( PlanetFacility.MassDriver ) + 10 );
        Require( fleet.ExtractionIncome( body, fleet.Tick ) == income + fleet.SiteOutput( body, PlanetFacility.MassDriver ) &&
            fleet.OutputAt( body ).Ore == fleet.ExtractionIncome( body, fleet.Tick ) &&
            fleet.OccupiedSlots( body, SiteLayer.Surface ) == occupied,
            $"the mass driver shares the rig's site and adds its output to the world's ore ({income} to {fleet.ExtractionIncome( body, fleet.Tick )})" );
    }

    // At true scale a raider is far smaller than a pixel and the ship markers hide healthy ships, so the map marks every
    // hostile squad: a reticle where it is on screen, and a pointer at the screen's edge toward one out of view or behind
    // the camera. The strip under the clock switches the map's overlays, named in overlays.json, one toggle each.
    private static void VerifyHostileContacts( FleetSimulation fleet ) {
        var contacts = new MapContact[16];
        int raiders = Enumerable.Range( 0, fleet.SquadCount ).First( squad => fleet.ShipCount( squad ) > 0 && !fleet.IsPlayerSquad( squad ) &&
            fleet.FactionOf( fleet.FirstShip( squad ) ) == FactionId.Raiders );
        var at = fleet.VisualCenter( new FleetSelection( raiders ), 1 );
        var screen = new Vector2( 660, 500 );
        var lens = Matrix4x4.CreatePerspectiveFieldOfView( 1, screen.X / screen.Y, 1e3f, 1e9f );
        var above = Matrix4x4.CreateLookAt( new Vector3( 0, 1e6f, 0 ), Vector3.Zero, Vector3.UnitZ ) * lens;
        var away = Matrix4x4.CreateLookAt( new Vector3( 0, 1e6f, 0 ), new Vector3( 0, 2e6f, 0 ), Vector3.UnitZ ) * lens;
        int seen = MapContacts.Gather( fleet, above, at, screen, 1, contacts );
        var marked = contacts.AsSpan( 0, seen ).ToArray( );
        var centred = marked.FirstOrDefault( c => c.Squad == raiders );
        Require( seen > 0 && marked.All( c => !fleet.IsPlayerSquad( c.Squad ) && fleet.IsHostile( (int)FactionId.Sol, (int)c.Faction ) ) &&
            centred.Ships == fleet.ShipCount( raiders ) && centred.OnScreen && Vector2.Distance( centred.Pixel, screen / 2 ) < 1,
            $"the map marks the raiders where they are ({centred.Pixel}) and only squads hostile to Sol" );
        seen = MapContacts.Gather( fleet, away, at, screen, 1, contacts );
        var behind = contacts.AsSpan( 0, seen ).ToArray( ).First( c => c.Squad == raiders );
        Require( !behind.OnScreen && (behind.Pixel.X < 0 || behind.Pixel.Y < 0 || behind.Pixel.X > screen.X || behind.Pixel.Y > screen.Y),
            $"raiders behind the camera are placed past the screen's edge for the pointer ({behind.Pixel})" );
        var toggles = new List<int>( );
        for ( int x = 0; x < 660; ++x )
            if ( FleetHud.Hit( new( x, 69 ), 660, 500, fleet, -1 ) is { Action: HudAction.ToggleLayer } hit && !toggles.Contains( hit.Index ) )
                toggles.Add( hit.Index );
        Require( toggles.SequenceEqual( MapOverlays.All.Select( o => (int)o.Layer ) ) && toggles.Aggregate( 0, ( all, layer ) => all | layer ) == (int)HudLayers.All,
            $"the strip under the clock offers one toggle for each map overlay, in order ({string.Join( ",", toggles )})" );
        using var overlays = FleetContent.Read( "overlays", "overlays" );
        string text = overlays.RootElement.GetRawText( );
        bool Rejects( string json ) {
            try { using var doc = JsonDocument.Parse( json ); MapOverlays.Parse( doc.RootElement ); return false; }
            catch ( InvalidDataException ) { return true; }
        }
        Require( MapOverlays.Parse( overlays.RootElement ).Length == 6 && Rejects( text.Replace( "\"Routes\"", "\"Names\"" ) ) &&
            Rejects( text.Replace( "\"Routes\"", "\"All\"" ) ) && Rejects( "{\"overlays\":[]}" ),
            "overlays.json lists every overlay once" );
    }

    // Ore, energy and science belong to the faction, not to a star system: Proxima's chart draws on the same account as
    // Sol, a build in Sol leaves less for Proxima, and stores built in either system raise the one shared limit.
    private static void VerifyFactionAccount( ) {
        var sol = new FleetSimulation( FleetSimulation.DefaultShips, 37, rivalPatrol: true, battle: true, frontier: true );
        sol.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var campaign = new FleetCampaign( sol, 37 );
        var proxima = campaign.System( FleetSimulation.Proxima );
        Require( ReferenceEquals( proxima.PlayerFaction, sol.PlayerFaction ) && proxima.Ore == sol.Ore && proxima.Energy == sol.Energy &&
            proxima.Science == sol.Science && proxima.ResourceCapacity == sol.ResourceCapacity && sol.Ore > 0,
            "Proxima opens on the faction's own stores and limits" );
        int miner = Enumerable.Range( 0, sol.Count ).First( s => sol.Alive( s ) && sol.IsPlayerSquad( sol.SquadronOf( s ) ) &&
            sol.Role( sol.SquadronOf( s ) ) == HullRole.Miner );
        var worker = new FleetSelection( sol.SquadronOf( miner ) );
        var facility = FleetSimulation.Facilities.ToArray( ).First( f => FleetSimulation.Facility( f ).Cost.Ore > 0 &&
            sol.ConstructionBlock( FleetSimulation.Homeworld, f, worker ) is null );
        int ore = sol.Ore;
        Require( sol.BuildFacility( FleetSimulation.Homeworld, facility, worker ) && sol.Ore < ore && proxima.Ore == sol.Ore,
            $"a build in Sol is paid from the shared account ({ore} to {sol.Ore}, Proxima {proxima.Ore})" );
    }

    // The drawn route to Jupiter is smooth and holds still. It used to be 48 points spread over whatever was left of the
    // leg, re-spread every frame: corners of up to 7 degrees, points sliding along the curve as the ship advanced, and
    // dashes counted from the ship so they crawled with it. At true scale the route is the conic the ship will coast on,
    // so the claims hold while it coasts: a burn, a newly planned burn or a crossing into another sphere changes the
    // conic and the route with it. Corners are measured outside the planets' spheres, taking Jupiter's where Jupiter will
    // be when the ship arrives, since the route closes on Jupiter itself there; the climb out of Earth's sphere is a
    // speck at the chart's scale. The route is read on two frames in a row every so
    // often across the whole voyage, since a voyage to Jupiter lasts years of ticks.
    private static void VerifyRouteSampling( ) {
        const int jupiter = 2;
        var fleet = new FleetSimulation( FleetSimulation.DefaultShips, 37, rivalPatrol: true, battle: true, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        // Jupiter is past what the first drive can reach and stop at.
        fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
        int ship = Enumerable.Range( 0, fleet.Count ).First( s => fleet.Alive( s ) && fleet.IsPlayerSquad( fleet.SquadronOf( s ) ) &&
            fleet.Role( fleet.SquadronOf( s ) ) == HullRole.Miner && fleet.ShipCount( fleet.SquadronOf( s ) ) == 1 );
        var unit = new FleetSelection( fleet.SquadronOf( ship ) );
        Require( fleet.Orbit( unit, jupiter ), "the constructor is sent to Jupiter" );
        double sphere = Ephemeris.Sol.SphereOfInfluence[jupiter];
        var points = new WorldPoint[FleetSimulation.RouteResolution + 1];
        var previous = new List<(WorldPoint At, float Along, RouteAnchor Anchor)>( );
        var anchors = new RouteAnchor[points.Length];
        double previousNow = 0;
        float sharpest = 0, slip = 0, longest = 0, wander = 0;
        int frames = 0, pairs = 0, ends = 0;
        // Pairs of frames every three and a half days, for up to nine years.
        int every = Pacing.Ticks( 3.5 );
        for ( int tick = 0; fleet.RouteTicks( unit ) > 1 && tick < Pacing.Ticks( 9 * 365 ); ++tick ) {
            bool coasting = fleet.RoutePhase( unit ) == NavigationPhase.Coast && fleet.SolPhase( ship ) == PilotPhase.Cruising;
            double fuel = fleet.SolDeltaV( ship );
            int body = fleet.SolBody( ship );
            double planned = fleet.SolPlannedBurn( ship );
            if ( tick % every < 2 ) {
                int count = fleet.SampleRoute( unit, points, out var destination, out float along, 1, default, anchors );
                if ( count >= 3 ) {
                    ++frames;
                    // Inside a planet's sphere the route is drawn about the planet as it stands now (see FleetSimulation's
                    // ChartPosition), so there the last frame's points are first moved on with the planet.
                    if ( tick % every == 1 && previous.Count > 0 )
                        previous = previous.ConvertAll( p => (fleet.FollowRoute( p.At, p.Anchor, fleet.SolNow - previousNow ), p.Along, p.Anchor) );
                    if ( points[count - 1] == destination ) ++ends;
                    float length = 0;
                    for ( int i = 2; i < count; ++i ) length += WorldPoint.Distance( points[i - 1], points[i] );
                    longest = MathF.Max( longest, length );
                    var current = new List<(WorldPoint At, float Along, RouteAnchor Anchor)>( count );
                    along += WorldPoint.Distance( points[0], points[1] );
                    for ( int i = 1; i < count; ++i ) {
                        if ( i > 1 ) along += WorldPoint.Distance( points[i - 1], points[i] );
                        current.Add( (points[i], along, anchors[i]) );
                        if ( tick % every == 1 && previous.Count > 0 ) {
                            var match = previous.MinBy( p => WorldPoint.Distance( p.At, points[i] ) );
                            wander = MathF.Max( wander, WorldPoint.Distance( match.At, points[i] ) );
                            slip = MathF.Max( slip, MathF.Abs( match.Along - along ) / length );
                        }
                        // Corners are read in interplanetary space: outside every planet's sphere now, and outside
                        // Jupiter's where Jupiter will be when the ship arrives.
                        if ( i > 1 && i + 1 < count && Interplanetary( points[i - 1] ) && Interplanetary( points[i] ) && Interplanetary( points[i + 1] ) ) {
                            var incoming = Vector2.Normalize( points[i] - points[i - 1] );
                            var outgoing = Vector2.Normalize( points[i + 1] - points[i] );
                            float turnHere = MathF.Acos( Math.Clamp( Vector2.Dot( incoming, outgoing ), -1, 1 ) );
                            sharpest = MathF.Max( sharpest, turnHere );
                        }
                        bool Interplanetary( WorldPoint at ) => fleet.SolPlanetSpace( at ) == 0 && WorldPoint.Distance( at, destination ) > sphere;
                    }
                    if ( tick % every == 1 && previous.Count > 0 ) ++pairs;
                    previous = coasting ? current : [];
                    previousNow = fleet.SolNow;
                }
            }
            fleet.Step( );
            // A burn between the two frames moves the conic, and the route with it, as does a burn newly planned (the
            // route rides the planned burn), and crossing into another body's sphere: the route ahead is then reckoned
            // on the new conic.
            double plan = fleet.SolPlannedBurn( ship );
            if ( fleet.SolDeltaV( ship ) != fuel || fleet.SolBody( ship ) != body || !(plan == planned || double.IsNaN( plan ) && double.IsNaN( planned )) )
                previous.Clear( );
        }
        Require( fleet.RouteTicks( unit ) <= 1 && frames > 400 && ends == frames, "the drawn route ends at the plotted rendezvous" );
        // The route is worked out afresh each frame from where the ship is, so a point lands where it was to within
        // rounding: a hundred metres on a route over a billion kilometres long. Lengths add up in single precision, so a
        // dash keeps its place to within a hundred-thousandth of the route.
        Require( pairs > 150 && sharpest < 2 * MathF.PI / 180 && wander < .1f && slip < 1e-5f,
            $"the drawn route bends under 2 degrees per point ({sharpest * 180 / MathF.PI:F2}), its points stay put ({wander:E2} km " +
            $"over {pairs} coasting frames) and its dashes stay fixed in space ({slip:E2} of {longest:E3} km drift)" );
    }

    // A ship about to leave Earth draws its parking orbit as an orbit about Earth as it stands now, then climbs away on a
    // smooth curve. Drawn where the ship would really be at each moment, the parking orbit was a wave smeared a hundred
    // thousand km along Earth's path round the Sun, and the climb out bent sharply where it joined the transfer.
    private static void VerifyDepartureRoute( ) {
        const int mars = 7;
        var fleet = new FleetSimulation( FleetSimulation.DefaultShips, 37, rivalPatrol: true, battle: true, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        int ship = Enumerable.Range( 0, fleet.Count ).First( s => fleet.Alive( s ) && fleet.IsPlayerSquad( fleet.SquadronOf( s ) ) &&
            fleet.Role( fleet.SquadronOf( s ) ) == HullRole.Miner && fleet.ShipCount( fleet.SquadronOf( s ) ) == 1 );
        var unit = new FleetSelection( fleet.SquadronOf( ship ) );
        Require( fleet.Orbit( unit, mars ), "the constructor is sent to Mars" );
        var points = new WorldPoint[FleetSimulation.SolRoutePoints];
        var times = new double[points.Length];
        var anchors = new RouteAnchor[points.Length];
        int count = 0;
        double burn = double.NaN;
        for ( int tick = 0; tick < Pacing.Ticks( 3 * 365 ); ++tick ) {
            burn = fleet.SolPlannedBurn( ship );
            if ( fleet.SolBody( ship ) == FleetSimulation.Homeworld && burn > fleet.SolNow &&
                 (count = fleet.SampleRoute( unit, points, out _, out _, 1, times, anchors )) >= 3 && times[1] < burn ) break;
            count = 0;
            fleet.Step( );
        }
        Require( count >= 3, "the constructor plans its departure burn from Earth's parking orbit" );
        var earth = fleet.VisualBody( FleetSimulation.Homeworld, 1 ).Center;
        float parking = fleet.OrbitRadius( FleetSimulation.Homeworld, 1 ), farthest = 0, sharpest = 0;
        int parked = 0, sharpAt = -1;
        for ( int i = 1; i < count && times[i] <= burn; ++i, ++parked )
            farthest = MathF.Max( farthest, WorldPoint.Distance( points[i], earth ) );
        for ( int i = 1; i + 1 < count && double.IsFinite( times[i + 1] ); ++i ) {
            var incoming = WorldPoint.Delta( points[i], points[i - 1] );
            var outgoing = WorldPoint.Delta( points[i + 1], points[i] );
            if ( incoming.LengthSquared( ) < 1e-6f || outgoing.LengthSquared( ) < 1e-6f ) continue;
            float turn = MathF.Acos( Math.Clamp( Vector3.Dot( Vector3.Normalize( incoming ), Vector3.Normalize( outgoing ) ), -1, 1 ) );
            if ( turn > sharpest ) (sharpest, sharpAt) = (turn, i);
        }
        Require( parked > 3 && farthest < parking * 1.3f && sharpest < 9 * MathF.PI / 180,
            $"the parking orbit is drawn about Earth ({parked} points, farthest {farthest:F0} km of {parking:F0}) and the climb bends smoothly (sharpest {sharpest * 180 / MathF.PI:F1} degrees)" );
        Console.WriteLine( $"PASS: the departure route rides a {parking:F0} km parking orbit about Earth on {parked} points (none past {farthest:F0} km), bending at most {sharpest * 180 / MathF.PI:F1} degrees a point." );
    }

    // A constructor given an order of its own, then sent on as its one-ship squad, flies the squad's transfer. It used to
    // try to rejoin its squad's formation at cruise speed measured against the Sun, fell behind a course that leaves Earth
    // far faster than that, and was left in space while its flight plan read parked at Mars.
    private static void VerifySoloRejoin( ) {
        const int mars = 7;
        var fleet = new FleetSimulation( FleetSimulation.DefaultShips, 37, rivalPatrol: true, battle: true, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        int ship = Enumerable.Range( 0, fleet.Count ).First( s => fleet.Alive( s ) && fleet.IsPlayerSquad( fleet.SquadronOf( s ) ) &&
            fleet.Role( fleet.SquadronOf( s ) ) == HullRole.Miner && fleet.ShipCount( fleet.SquadronOf( s ) ) == 1 );
        int squad = fleet.SquadronOf( ship );
        Require( fleet.Orbit( new( squad, ship ), FleetSimulation.Homeworld ), "the constructor takes an order of its own" );
        for ( int i = 0; i < 200; ++i ) fleet.Step( );
        Require( fleet.Orbit( new( squad ), mars ), "the constructor's squad is sent to Mars" );
        int trip = fleet.RouteTicks( new( squad ) );
        AdvanceUntil( fleet, () => fleet.RouteTicks( new( squad ) ) == 0, "the transfer to Mars ends", trip + 10 );
        for ( int i = 0; i < 600; ++i ) fleet.Step( );
        float distance = WorldPoint.Distance( fleet.VisualPosition( ship, 1 ), fleet.Bodies[mars].Center );
        Require( MathF.Abs( distance - fleet.OrbitRadius( mars, 1 ) ) < 0.5f && fleet.RoutePhase( new( squad, ship ) ) == NavigationPhase.Parked,
            $"the constructor arrives in Mars orbit with its squad ({distance:F1} from Mars)" );
    }

    // Settling, surveying or building from a parking orbit gives the colony ship an order of its own around the same
    // planet. It keeps flying the circle it is on instead of braking out of orbit and flying back to it.
    private static void VerifyHeldOrbit( ) {
        const int mars = 7;
        var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true );
        fleet.ReceiveTravelHulls( [new ExpeditionHull( HullRole.Colony, fleet.Design, FleetSimulation.HullCapacity, 0, 0, FleetStance.Passive, null )],
            default, survey: false );
        int ship = Enumerable.Range( 0, fleet.Count ).Last( s => fleet.Alive( s ) && fleet.Role( fleet.SquadronOf( s ) ) == HullRole.Colony );
        int squad = fleet.SquadronOf( ship );
        Require( fleet.Orbit( new( squad ), mars ), "the colony ship accepts a transfer to Mars" );
        AdvanceUntil( fleet, () => fleet.RouteTicks( new( squad ) ) == 0 && fleet.LocalHost( fleet.Center( squad ) ) == mars,
            "the colony ship reaches Mars orbit", Pacing.Ticks( 1000 ) );
        for ( int i = 0; i < 300; ++i ) fleet.Step( );
        float parked = WorldPoint.Distance( fleet.VisualPosition( ship, 1 ), fleet.Bodies[mars].Center );
        Require( fleet.Orbit( new( squad, ship ), mars ) && fleet.RouteTicks( new( squad, ship ) ) == 0,
            "a ship ordered around the planet it already orbits plots no transfer" );
        float low = parked, high = parked;
        for ( int i = 0; i < 1200; ++i ) {
            fleet.Step( );
            float distance = WorldPoint.Distance( fleet.VisualPosition( ship, 1 ), fleet.Bodies[mars].Center );
            low = MathF.Min( low, distance ); high = MathF.Max( high, distance );
        }
        // At true scale the parking circle is a few thousand kilometres across: the ship keeps its distance from Mars to
        // within a thousandth of it, and above the ground.
        Require( high - low < parked * 1e-3f && low > fleet.Bodies[mars].Radius,
            $"the ship stays on its parking circle ({low:F2} to {high:F2} from a {parked:F2} orbit)" );
    }

    // Play-test round 6: a warship sent to orbit a blockaded Mars fills its tanks at the skimmer there, takes
    // on the raiders it finds without a separate attack order, and fights them from its orbit with guns that reach across
    // the planet, instead of sitting out of reach or burning its tanks dry chasing them.
    private static void VerifyBlockadeRelief( ) {
        int mars = SolarCatalog.Find( "mars" );
        var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true );
        fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
        Require( fleet.BeginSurvey( new( 0 ), mars ), "the relief fixture surveys Mars" );
        AdvanceSurvey( fleet, mars, "the Mars survey completes" );
        Require( fleet.BuildFacility( mars, PlanetFacility.Skimmer, new( 1 ) ), "the relief fixture builds a skimmer over Mars" );
        AdvanceUntil( fleet, () => fleet.IsPirateControlled( mars ), "raiders blockade Mars", Voyage( fleet, new( 1 ) ) + 40000 );
        Require( fleet.RefuelsAt( mars ), "a skimmer under blockade still fills tanks from the propellant it holds" );
        var hulls = Enumerable.Repeat( new ExpeditionHull( HullRole.Corvette, fleet.Design, FleetSimulation.HullCapacity, 0, 0,
            FleetStance.Aggressive, null ), 3 ).ToArray( );
        fleet.ReceiveTravelHulls( hulls, default, survey: false );
        var corvettes = Enumerable.Range( 0, fleet.SquadCount ).Where( squad => fleet.IsPlayerSquad( squad ) &&
            fleet.Role( squad ) == HullRole.Corvette && fleet.ShipCount( squad ) > 0 ).ToArray( );
        int raiders = fleet.FactionCount( FactionId.Raiders );
        Require( corvettes.Length == 3 && raiders > 0 && corvettes.All( squad => fleet.Orbit( new( squad ), mars ) ),
            $"three aggressive corvettes take orbit orders for Mars against {raiders} raiders" );
        int lead = fleet.FirstShip( corvettes[0] );
        double full = fleet.SolDeltaV( lead ), range = fleet.WeaponRangeScale * (fleet.Design.Range + fleet.FireControlRange);
        Require( range >= 4000, $"a corvette's guns reach {range:F0} km at true scale" );
        int trip = corvettes.Max( squad => Voyage( fleet, new( squad ) ) );
        bool topped = false, engaged = false;
        AdvanceUntil( fleet, ( ) => {
            if ( fleet.Alive( lead ) && fleet.SolBody( lead ) == mars ) {
                topped |= fleet.SolDeltaV( lead ) >= full * .99;
                engaged |= fleet.Plan( new( corvettes[0] ) ).Order == FlightOrder.Attack;
            }
            return fleet.FactionCount( FactionId.Raiders ) == 0;
        }, "the corvettes clear the blockade at Mars", trip + 12000 );
        double left = corvettes.Where( squad => fleet.ShipCount( squad ) > 0 ).Select( squad => fleet.SolDeltaV( fleet.FirstShip( squad ) ) ).DefaultIfEmpty( 0 ).Max( );
        Require( topped && engaged && left > 1, $"the strike refuels at Mars, engages on arrival and keeps {left:F2} km/s" );
        Console.WriteLine( $"PASS: blockade relief (seed 37: {raiders} raiders at Mars cleared by three corvettes with {range:F0} km guns; {left:F2} km/s left)." );
    }

    // Corvettes sent from Earth against raiders blockading Jupiter fly a planned transfer there, starting with the
    // velocity they already carry around the Sun, and close in once they arrive. A straight chase capped at cruise speed
    // around the Sun would trail raiders that Jupiter carries along faster than that, and never reach them.
    private static void VerifyLongChase( ) {
        const int body = 2;
        var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true );
        fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
        Require( fleet.BeginSurvey( new( 0 ), body ), "long chase fixture surveys a prospect" );
        AdvanceSurvey( fleet, body, "survey completes" );
        Require( fleet.BuildFacility( body, PlanetFacility.Skimmer, new( 1 ) ), "long chase fixture opens a trade route" );
        AdvanceUntil( fleet, () => fleet.IsPirateControlled( body ), "raiders blockade the gas giant", Voyage( fleet, new( 1 ) ) + 12000 );
        var hulls = Enumerable.Repeat( new ExpeditionHull( HullRole.Corvette, fleet.Design, FleetSimulation.HullCapacity, 0, 0,
            FleetStance.Aggressive, null ), 4 ).ToArray( );
        fleet.ReceiveTravelHulls( hulls, default, survey: false );
        int raider = Enumerable.Range( 0, fleet.Count ).First( ship => fleet.Alive( ship ) && fleet.FactionOf( ship ) == FactionId.Raiders );
        var corvettes = Enumerable.Range( 0, fleet.SquadCount ).Where( squad => fleet.IsPlayerSquad( squad ) &&
            fleet.Role( squad ) == HullRole.Corvette && fleet.ShipCount( squad ) > 0 ).ToArray( );
        Require( corvettes.Length == 4 && corvettes.All( squad => fleet.LocalHost( fleet.Center( squad ) ) == FleetSimulation.Homeworld ),
            "four corvettes wait in Earth orbit" );
        foreach ( int squad in corvettes ) Require( fleet.Attack( new( squad ), raider ), "corvettes accept the distant attack" );
        int trip = corvettes.Max( squad => Voyage( fleet, new( squad ) ) );
        Require( corvettes.All( squad => fleet.Plan( new( squad ) ).Order == FlightOrder.Attack &&
                fleet.RoutePhase( new( squad ) ) != NavigationPhase.Intercept && fleet.RouteTicks( new( squad ) ) > 0 ),
            "an attack at another planet flies a planned transfer there instead of a straight chase" );
        AdvanceUntil( fleet, () => fleet.FactionCount( FactionId.Raiders ) == 0, "corvettes from Earth reach and destroy the blockade", trip + 6000 );
        Require( corvettes.Any( squad => fleet.ShipCount( squad ) > 0 ), "the strike survives the fight" );
    }

    private static void VerifyExplorationCampaign( ) {
        // Research added in data alone takes effect like the built-in projects: a magnetoplasma drive refits ships in
        // port with exhaust two-thirds again as fast as the long-burn drive's, and spectrometry adds to every survey.
        var refit = new FleetSimulation( 3, 37, battle: true, frontier: true );
        int hull = refit.FirstShip( 0 );
        double DeltaVAfter( ResearchTopic? topic ) {
            if ( topic is { } unlocked ) refit.PlayerFaction.Unlock( unlocked );
            for ( int i = 0; i < 10; ++i ) refit.Step( );
            return refit.SolDeltaV( hull );
        }
        double stock = DeltaVAfter( null ), longBurn = DeltaVAfter( ResearchTopic.Drive ),
            plasma = DeltaVAfter( ResearchCatalog.Current.Resolve( "frontier.magnetoplasma" ) );
        int survey = refit.PlayerFaction.Survey;
        refit.PlayerFaction.Unlock( ResearchCatalog.Current.Resolve( "frontier.neutron-spectrometry" ) );
        Require( stock > 0 && Math.Abs( plasma / longBurn - 200.0 / 150 ) < .02 && refit.PlayerFaction.Survey == survey + 5,
            $"data-only research refits the drive ({stock:F2}, {longBurn:F2}, {plasma:F2} km/s) and adds to surveys" );
        var scenario = ScenarioCatalog.Load( "frontier" );
        var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true );
        fleet.StartScenario( scenario with { StartingSites = [PlanetFacility.Skimmer], Stores = new( 120, 90 ) } );
        var concession = scenario.Events.Single( story => story.Id == "combine-concession" );
        var baseline = scenario.Events.Single( story => story.Id == "charon-baseline" );
        var marsIce = scenario.Events.Single( story => story.Id == "mars-buried-ice" );
        var vesta = scenario.Events.Single( story => story.Id == "vesta-mantle" );
        Require( !fleet.MeetsTrigger( marsIce ) && !fleet.MeetsTrigger( vesta ) && marsIce.Body == 7 && vesta.Body == SolarCatalog.Vesta &&
            marsIce.Briefing.Accept.Length > 0 && marsIce.Decline.Stores.Ore > 0,
            "survey discoveries wait for their own world's survey and offer a choice" );
        Require( !fleet.MeetsTrigger( concession ) && !fleet.MeetsTrigger( baseline ) &&
            baseline.Body == SolarCatalog.Charon && SolarCatalog.Get( baseline.Body ).Parent == SolarCatalog.Pluto &&
            fleet.RequiresDrive( SolarCatalog.Charon ) && !fleet.RequiresDrive( SolarCatalog.Europa ),
            "anomalies stay locked until their survey, and satellites inherit the parent's operating range" );

        // Campaign transfers and surveys run on the paced calendar. At true scale a voyage waits for its window and
        // then cruises for months, so each survey is given the voyage its scout plots and the survey's own length. On
        // the first drive a scout has the delta-v for the Moon and then Mars, and is left stranded at Mars with too
        // little to go on to Ceres; this one tours all three without refuelling, so it carries the improved drive.
        var pacing = Pacing.Table;
        int cruise = Pacing.Ticks( 240 );
        fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
        FleetSelection scout = new( 0 );
        foreach ( int body in new[] { 3, 7, SolarCatalog.Ceres } ) {
            Require( fleet.BeginSurvey( scout, body ), "the exploration route accepts a survey order" );
            AdvanceUntil( fleet, () => fleet.Planet( body ).Surveyed, $"body {body} surveyed", SurveyLimit( fleet, body ) );
        }
        Require( fleet.MeetsTrigger( concession ) && !fleet.MeetsTrigger( baseline ) && fleet.RaidWarningTicks == 0 && fleet.ActiveRaids == 0,
            "only the matching survey triggers its concession, and home-system development alone is safe" );
        Require( fleet.MeetsTrigger( marsIce ) && !fleet.MeetsTrigger( vesta ), "the Mars survey turns up its buried ice and not Vesta's discovery" );
        Require( fleet.BuildFacility( SolarCatalog.Ceres, PlanetFacility.Skimmer, new( 1 ) ), "open an outer extraction site" );
        AdvanceUntil( fleet, () => fleet.SiteRemaining( SolarCatalog.Ceres, PlanetFacility.Skimmer ) == 0, "outer site commissions",
            ConstructionLimit( fleet, new( 1 ), PlanetFacility.Skimmer ) );
        int gross = fleet.OreIncome;
        fleet.ClaimDispatch( concession.Accept );
        Require( fleet.OreRoyalty == 20 && fleet.OreIncome < gross, "signing with Ceres levies a real extraction royalty" );
        AdvanceUntil( fleet, () => fleet.RaidWarningTicks > 0, "established outer trade attracts a warning", fleet.FirstRaidTick );
        Require( fleet.Tick >= fleet.FirstRaidTick && fleet.RaidWarningTicks >= pacing.RaidDelayMinTicks - 1 && fleet.RaidWarningTicks <= pacing.RaidDelayMaxTicks,
            "the raid preparation window starts late and varies by seed" );
        AdvanceUntil( fleet, () => fleet.IsPirateControlled( SolarCatalog.Ceres ), "pirates blockade the exposed outer site",
            pacing.RaidDelayMaxTicks + cruise + 3 * pacing.EconomyCycleTicks );
        Require( fleet.BlockadeOrePerCycle > 0 && fleet.BlockadeEnergyPerCycle > 0 && fleet.BlockadedSites == 1 &&
            fleet.SiteIntegrity( SolarCatalog.Ceres, PlanetFacility.Skimmer ) < 100 && !fleet.IsPirateControlled( 3 ) && !fleet.IsPirateControlled( 1 ),
            "pirate blockade exposes its economic penalties and damages the outer site without blockading Earth or Luna" );
    }

    private static void VerifyCampaignPacing( ) {
        var table = Pacing.Table;
        Require( table.CrossingTicks == Pacing.Ticks( 730 ) && Pacing.TicksPerDay * Pacing.CalendarMinutesPerTick == SolarCatalog.TicksPerDay &&
            Pacing.CalendarMinutes( Pacing.TicksPerDay, campaign: true ) == SolarCatalog.TicksPerDay &&
            Pacing.CalendarMinutes( Pacing.TicksPerDay, campaign: false ) == Pacing.TicksPerDay,
            "the campaign calendar counts minutes and the first crossing defaults to two years" );

        var sandbox = new FleetSimulation( 3, 37, frontier: true );
        var sol = new FleetSimulation( 3, 37, frontier: true );
        sol.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var yearLater = DateOnly.FromDateTime( FleetBattler.Orbits.CampaignCalendar.Current.Start ).AddDays( (int)SolarCatalog.EarthYearDays );
        Require( sol.FrontierProgression && !sandbox.FrontierProgression && sol.Planet( FleetSimulation.Homeworld ).Surveyed &&
            sol.Planet( 7 ).SurveyRequired == table.SurveyTicks && sandbox.Planet( 7 ).SurveyRequired == FleetSimulation.FrontierSurveyDuration &&
            FleetHud.StarDate( sol.CalendarTick( Pacing.Ticks( SolarCatalog.EarthYearDays ) ) ) == yearLater &&
            // Sol's planets move on the real calendar, so a sandbox in Sol keeps the campaign's date as well.
            FleetHud.StarDate( sandbox.CalendarTick( Pacing.Ticks( SolarCatalog.EarthYearDays ) ) ) == yearLater,
            "the campaign keeps Earth surveyed when it switches calendars and Sol dates a sidereal year in 365 campaign days" );
        Require( sol.Hull( HullBlueprint.Corvette ).Duration == Pacing.Scale( sandbox.Hull( HullBlueprint.Corvette ).Duration, table.HullScale ) &&
            sol.ConstructionDuration( PlanetFacility.Mine ) == Pacing.Scale( FleetSimulation.Facility( PlanetFacility.Mine ).Duration, table.StructureScale ) &&
            sandbox.ConstructionDuration( PlanetFacility.Mine ) == FleetSimulation.Facility( PlanetFacility.Mine ).Duration &&
            sol.ConstructionDuration( PlanetFacility.Habitat ) > sol.ConstructionDuration( PlanetFacility.Yard ) &&
            sol.ColonyLandingTicks == table.ColonyLandingTicks && sandbox.ColonyLandingTicks == FleetSimulation.ColonyDuration,
            "campaign hulls, structures and colonies take paced durations while the sandbox keeps tactical timings" );

        var campaign = new FleetCampaign( sol, 37 );
        int preFusion = sol.CrossingTicks;
        sol.PlayerFaction.Unlock( ResearchTopic.Fusion );
        int crossing = sol.CrossingTicks;
        sol.PlayerFaction.Unlock( ResearchTopic.Radiators );
        Require( campaign.Calendar && preFusion > crossing && crossing == table.CrossingTicks &&
            sol.CrossingTicks < crossing && campaign.FlightTicks( 0, FleetSimulation.Proxima ) == sol.CrossingTicks &&
            sandbox.CrossingTicks == FleetSimulation.ExpeditionDuration,
            "Sol to Proxima takes the paced crossing with fusion, and propulsion research shortens it" );
        Require( Pacing.InterstellarTicks( Pacing.ProximaDistance * 3, true, _ => false ) > table.CrossingTicks * 2 &&
            Pacing.InterstellarTicks( Pacing.ProximaDistance / 2, true, _ => false ) is var shortHop &&
            shortHop > table.CrossingOverheadTicks && shortHop < table.CrossingTicks,
            "interstellar trips scale with chart distance above a fixed overhead" );

        Span<BodyPose> tactical = stackalloc BodyPose[CelestialSystem.BodyCount];
        Span<BodyPose> paced = stackalloc BodyPose[CelestialSystem.BodyCount];
        int day = sol.CalendarTick( Pacing.Ticks( 3 ) );
        SolarCatalog.Evaluate( day, 100, tactical );
        SolarCatalog.Evaluate( day, 100, paced, new MoonPacing( table.MoonPeriodOffsetDays, 0 ) );
        bool planetsAgree = true, moonsSlower = true;
        for ( int i = 1; i < CelestialSystem.BodyCount; ++i ) {
            if ( SolarCatalog.Get( i ).Parent == 0 ) planetsAgree &= tactical[i].Center == paced[i].Center;
            else if ( i == SolarCatalog.Europa ) moonsSlower &= tactical[i].Center != paced[i].Center;
        }
        Require( table.MoonPeriodOffsetDays > 0 && planetsAgree && moonsSlower, "the moon period offset slows satellites without moving planets" );

        // At true scale the moons are not slowed for the drives: they orbit their planets at their real speeds, and a
        // pilot matches them the way a real one would. The Moon goes round Earth at about 1.02 km/s, Europa round
        // Jupiter at about 13.7 km/s (each a little faster or slower along its eccentric orbit).
        var paced2 = new FleetSimulation( 3, 37, frontier: true );
        paced2.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var before = paced2.Bodies.ToArray( );
        paced2.Step( );
        double seconds = Pacing.CalendarMinutesPerTick * 60.0;
        double Speed( int moon ) {
            int parent = SolarCatalog.Get( moon ).Parent;
            var relative = (paced2.Bodies[moon].Center - paced2.Bodies[parent].Center) - (before[moon].Center - before[parent].Center);
            return relative.Length( ) / seconds;
        }
        double moonSpeed = Speed( 3 ), europaSpeed = Speed( SolarCatalog.Europa );
        Require( Math.Abs( moonSpeed / 1.022 - 1 ) < .07 && Math.Abs( europaSpeed / 13.74 - 1 ) < .03,
            $"moons orbit their planets at their true speeds (the Moon {moonSpeed:F3} km/s, Europa {europaSpeed:F2} km/s)" );

        Require( new GameSpan( Pacing.Ticks( 730 ), 4, true ).ToString( ) == "2.0 YEARS" &&
            new GameSpan( Pacing.Ticks( 45 ), 4, true ).ToString( ) == "45 DAYS" &&
            new GameSpan( Pacing.Ticks( 1 ), 1, true ).ToString( ) == "1 DAY" &&
            $"{new GameSpan( Pacing.Ticks( 120 ), 1, true ):c}" == "3.9MO" &&
            new GameSpan( 90, 1, false ).ToString( ) == "2 SEC",
            "campaign durations read as game days, months and years; the sandbox keeps real seconds" );
    }

    private static void VerifySystemNavigator( ) {
        var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true );
        const int earth = FleetSimulation.Homeworld, moon = 3, mercury = 5, venus = 6, mars = 7, jupiter = 2, neptune = 10;
        var atEarth = SystemNavigator.Resolve( fleet, -1, fleet.VisualBody( earth, 1 ).Center.ToVector2( ), 1 );
        Require( atEarth is { Current: earth, Previous: venus, Next: mars, Focused: false } && MathF.Abs( atEarth.DistanceAu - 1 ) < .05f,
            "the navigator names the major body nearest the camera's distance from the Sun, with its inner and outer neighbours" );
        var star = SystemNavigator.Resolve( fleet, -1, fleet.VisualBody( 0, 1 ).Center.ToVector2( ), 1 );
        var edge = SystemNavigator.Resolve( fleet, neptune, default, 1 );
        Require( star is { Current: 0, Previous: -1, Next: mercury } && edge is { Current: neptune, Next: -1, Focused: true },
            "the Sun has no inner neighbour and Neptune no outer one" );
        Require( SystemNavigator.Resolve( fleet, moon, default, 1 ) is { Current: moon, Previous: earth, Next: mars, Focused: true } &&
            !SystemNavigator.IsMajor( fleet, moon ) && !SystemNavigator.IsMajor( fleet, SolarCatalog.Ceres ) && SystemNavigator.IsMajor( fleet, jupiter ),
            "a focused moon steps back to its planet and only the Sun and planets are stops" );
        // The small arrows step through what is around here: a planet's moons innermost first, or the small bodies
        // circling the Sun inner to outer, each followed by its moons; from a moonless planet, the nearest of those.
        int io = SolarCatalog.Find( "io" ), callisto = SolarCatalog.Find( "callisto" ), phobos = SolarCatalog.Find( "phobos" ),
            deimos = SolarCatalog.Find( "deimos" ), pluto = SolarCatalog.Find( "pluto" ), charon = SolarCatalog.Find( "charon" ),
            arrokoth = SolarCatalog.Find( "arrokoth" ), vesta = SolarCatalog.Find( "vesta" ), ceres = SolarCatalog.Ceres;
        var atJupiter = SystemNavigator.Resolve( fleet, jupiter, default, 1 );
        var atMars = SystemNavigator.Resolve( fleet, mars, default, 1 );
        var atDeimos = SystemNavigator.Resolve( fleet, deimos, default, 1 );
        Require( atJupiter is { MinorNext: var first, MinorPrevious: var last, MinorIndex: 0, Moons: true } && first == io && last == callisto &&
                 atMars is { MinorNext: var near, MinorCount: 3 } && near == phobos && atDeimos is { MinorNext: mars, MinorIndex: 2, Moons: true } &&
                 SystemNavigator.Resolve( fleet, earth, default, 1 ) is { MinorNext: moon, MinorPrevious: moon },
            $"at a planet the small arrows cycle its moons, innermost first (Jupiter {atJupiter}, Mars {atMars}, Deimos {atDeimos})" );
        var atCeres = SystemNavigator.Resolve( fleet, ceres, default, 1 );
        var atPluto = SystemNavigator.Resolve( fleet, pluto, default, 1 );
        var atVenus = SystemNavigator.Resolve( fleet, venus, default, 1 );
        Require( atCeres is { Moons: false, MinorIndex: >= 0 } && fleet.CatalogBody( atCeres.MinorNext ).Axis > fleet.CatalogBody( ceres ).Axis &&
                 atPluto.MinorNext == charon && SystemNavigator.Resolve( fleet, arrokoth, default, 1 ).MinorNext == vesta &&
                 atVenus is { MinorPrevious: -1 } && atVenus.MinorNext == vesta && star.MinorNext == vesta,
            $"out among the small bodies the arrows step outward through them and their moons (Ceres {atCeres}, Pluto {atPluto}, Venus {atVenus})" );
        // The small arrows sit inside the big ones and each part of the bar answers its own click.
        float scale = HudCanvas.ScaleFor( 1280, 800 ), barX = (1280 / scale - 268) / 2, barY = 800 / scale - 64 + 8 + 17;
        HudHit At( float x ) => FleetHud.Hit( new Vector2( barX + x, barY ) * scale, 1280, 800, fleet, -1, navigator: true );
        Require( At( 10 ) == new HudHit( HudAction.Navigate, -1 ) && At( 33 ) == new HudHit( HudAction.Navigate, -2 ) &&
                 At( 134 ) == new HudHit( HudAction.Navigate, 0 ) && At( 268 - 33 ) == new HudHit( HudAction.Navigate, 2 ) &&
                 At( 268 - 10 ) == new HudHit( HudAction.Navigate, 1 ),
            "the navigator's big arrows, small arrows and centre each take their own click" );
        float frame = SystemNavigator.FrameZoom( fleet, jupiter );
        Require( frame * fleet.BoardRadius > fleet.Bodies[jupiter].Radius * 5 && frame >= SolarCatalog.Get( 23 ).Axis &&
            SystemNavigator.FrameZoom( fleet, 0 ) > SolarCatalog.Axis( 1.524f ),
            "focusing frames Jupiter with Callisto and the Sun with the inner planets" );
    }

    private static void VerifySolarScale( ) {
        var scale = SolarCatalog.Scale;
        float earth = SolarCatalog.Get( FleetSimulation.Homeworld ).Axis, jupiter = SolarCatalog.Get( 2 ).Axis, neptune = SolarCatalog.Get( 10 ).Axis;
        Require( scale.DistanceExponent == 1 && MathF.Abs( neptune / earth - 30.07f ) < .1f && MathF.Abs( jupiter / earth - 5.2f ) < .05f &&
            MathF.Abs( SolarCatalog.AuOf( SolarCatalog.Axis( 17.5f ) ) - 17.5f ) < 1e-3f,
            "the default solar scale keeps true orbital proportions and maps AU both ways" );
        var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true );
        bool charted = true;
        for ( int body = 1; body < CelestialSystem.BodyCount; ++body ) {
            ref readonly var data = ref SolarCatalog.Get( body );
            float reach = data.Parent == 0 ? data.Axis * (1 + data.Eccentricity) : SolarCatalog.HeliocentricAxis( body ) * 1.1f;
            if ( data.PhysicalAxis > 0 ) reach = SolarCatalog.Axis( data.PhysicalAxis * (1 + data.Eccentricity) );
            charted &= reach * fleet.BoardRadius < fleet.NavigationRadius;
        }
        Require( charted, "the navigable chart reaches past every aphelion, the comet's included" );
        Require( !fleet.RequiresDrive( 2 ) && !fleet.RequiresDrive( 7 ) && fleet.RequiresDrive( 8 ) && fleet.RequiresDrive( 10 ),
            "Jupiter is in reach of first hulls while Saturn and beyond need the drive" );
        float pace = fleet.PaceRatio;
        float near = (SolarCatalog.Get( 7 ).Axis - earth) * fleet.BoardRadius * .5f * pace, far = (neptune - earth) * fleet.BoardRadius * pace;
        float mid = (jupiter - earth) * fleet.BoardRadius * pace;
        Require( fleet.TravelDistance( near ) == near && fleet.TravelDistance( far ) / fleet.TravelDistance( mid ) < far / mid * .6f &&
            fleet.TravelDistance( far ) > fleet.TravelDistance( mid ),
            "short hops keep real distance while long trips grow with its square root" );
        WorldPoint home = fleet.Bodies[FleetSimulation.Homeworld].Center, moon = fleet.Bodies[3].Center, mars = fleet.Bodies[7].Center;
        Require( MathF.Abs( pace - MathF.Min( 1, SolarCatalog.PacingEarthOrbit / scale.EarthOrbit ) ) < 1e-6f &&
            fleet.PacedDistance( home, moon, 100 ) == 100 && MathF.Abs( fleet.PacedDistance( home, mars, 100 ) - 100 * pace ) < 1e-3f,
            "a wider earth-orbit spreads the planets without slowing interplanetary trips, and moon hops keep their drawn distance" );
        using var valid = FleetContent.Read( "scale", "scale" );
        bool Rejects( string json ) {
            try { using var doc = JsonDocument.Parse( json ); SolarScale.Parse( doc.RootElement ); return false; }
            catch ( InvalidDataException ) { return true; }
        }
        string With( string id, string key, float value ) {
            var root = System.Text.Json.Nodes.JsonNode.Parse( valid.RootElement.GetRawText( ) )!;
            foreach ( var row in root["scale"]!.AsArray( ) )
                if ( (string?)row!["id"] == id ) row[key] = value;
            return root.ToJsonString( );
        }
        Require( SolarScale.Parse( valid.RootElement ) == scale && !Rejects( With( "body-size", "factor", 2 ) ) &&
            Rejects( "{\"scale\":[]}" ) && Rejects( With( "unpowered-reach", "au", 60 ) ) && Rejects( With( "distance-exponent", "factor", 3 ) ),
            "scale.json rejects missing rows, out-of-range values, and a drive-free reach beyond the chart" );
        // An order across the Sun never flies through it. On the board a route there was drawn bending round the Sun; at
        // true scale a ship only ever coasts on conics about it, and an order to a point in open space is an orbit about
        // the Sun at that distance. The ship climbs out of Earth's sphere and settles there, and neither its drawn route
        // nor its flight comes near the Sun on the way.
        var crossing = new FleetSimulation( 3, 37, battle: true, frontier: true );
        var sunward = crossing.Bodies[FleetSimulation.Homeworld].Center.ToVector2( );
        int mover = -1;
        for ( int squad = 0; squad < crossing.SquadCount && mover < 0; ++squad )
            if ( crossing.ShipCount( squad ) > 0 && crossing.Move( new FleetSelection( squad ), -sunward * .9f ) ) mover = squad;
        Require( mover >= 0, "a ship takes an order across the Sun" );
        int flier = Enumerable.Range( 0, crossing.Count ).First( ship => crossing.Alive( ship ) && crossing.SquadronOf( ship ) == mover );
        var drawn = new WorldPoint[FleetSimulation.RouteResolution + 1];
        float closest = float.PositiveInfinity;
        for ( int tick = 0; tick < Pacing.Ticks( 1000 ) && crossing.SolPhase( flier ) != PilotPhase.Arrived; ++tick ) {
            closest = MathF.Min( closest, WorldPoint.Distance( crossing.Center( mover ), default ) );
            if ( tick % 100 == 0 ) {
                int count = crossing.SampleRoute( new FleetSelection( mover ), drawn, out _, out _ );
                for ( int i = 0; i < count; ++i ) closest = MathF.Min( closest, WorldPoint.Distance( drawn[i], default ) );
            }
            crossing.Step( );
        }
        float settled = WorldPoint.Distance( crossing.Center( mover ), default );
        Require( crossing.SolPhase( flier ) == PilotPhase.Arrived && crossing.SolBody( flier ) == 0 &&
            MathF.Abs( settled / (sunward.Length( ) * .9f) - 1 ) < .02f && closest > crossing.Bodies[0].Radius * 1.15f,
            $"an order across the Sun settles about it at the distance asked ({settled:E3} km) without coming near it (closest {closest:E3} km)" );
        var camera = CameraLimits.Current;
        bool RejectsCamera( string json ) {
            try { using var doc = JsonDocument.Parse( json ); CameraLimits.Parse( doc.RootElement ); return false; }
            catch ( InvalidDataException ) { return true; }
        }
        const string Inverted = "{\"camera\":[{\"id\":\"tilt-min\",\"degrees\":60},{\"id\":\"tilt-max\",\"degrees\":30}," +
            "{\"id\":\"tilt-default\",\"degrees\":45},{\"id\":\"tilt-speed\",\"degreesPerPixel\":0.3}]}";
        Require( camera.TiltMin < -85 * MathF.PI / 180 && camera.TiltMin > -MathF.PI / 2 && camera.TiltMax > 85 * MathF.PI / 180 && camera.TiltMax < MathF.PI / 2 &&
            camera.TiltDefault > 0 && camera.TiltDefault < camera.TiltMax && RejectsCamera( Inverted ) && RejectsCamera( "{\"camera\":[]}" ),
            "camera.json tilts from nearly straight up below the plane to nearly straight down and rejects inverted or missing limits" );
    }

    private static void VerifySolarPresentation( ) {
        var (inner, outer) = ComputeTraffic.Belt( SystemCatalog.Sol );
        Require( inner > SolarCatalog.Get( 7 ).Axis && outer < SolarCatalog.Get( 2 ).Axis &&
            SolarCatalog.Get( SolarCatalog.Ceres ).Axis is var ceres && ceres > inner && ceres < outer,
            "the main belt lies between Mars and Jupiter and contains Ceres" );
        Require( ComputeTraffic.RenderTime( 100, 0 ) < ComputeTraffic.RenderTime( 100, 0.5f ) &&
            ComputeTraffic.RenderTime( 100, 1 ) == ComputeTraffic.RenderTime( 101, 0 ),
            "GPU debris time is continuous across a fixed-tick boundary" );
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        Require( fleet.BodyName( CelestialSystem.OuterBelt ) == "ARROKOTH" &&
            SolarCatalog.Get( CelestialSystem.OuterBelt ).Axis > SolarCatalog.Axis( SolarCatalog.KuiperInnerAu ) &&
            SolarCatalog.Get( CelestialSystem.OuterBelt ).Axis < SolarCatalog.Axis( SolarCatalog.KuiperOuterAu ) &&
            fleet.BodyName( SolarCatalog.Vesta ) == "VESTA" && fleet.BodyName( SolarCatalog.Pluto ) == "PLUTO" &&
            fleet.BodyName( SolarCatalog.Halley ) == "HALLEY" && Length( SolarCatalog.TrackOffset( SolarCatalog.Halley, 0 ) ) > SolarCatalog.Get( 0 ).Radius,
            "the extended catalog names small bodies and the comet clears the Sun" );
        Require( FleetHud.Hit( new( 180, 366 ), 660, 500, fleet, -1,
            briefing: new( "TITLE", "SOURCE", "TEXT", ContentArt.Scout, "ACCEPT", "DISMISS" ) ) == new HudHit( HudAction.Briefing, 1 ),
            "briefing hit tests use the same layout as the drawn accept button" );
        var menu = new BodyMenu( new( 650, 490 ), 3 );
        Require( FleetHud.Hit( new( 525, 450 ), 660, 500, fleet, -1, new HudPanels { Menu = menu } ) == new HudHit( HudAction.Context, (int)PlanetAction.Construction ) &&
            FleetHud.Hit( new( 525, 474 ), 660, 500, fleet, -1, new HudPanels { Menu = menu } ) == new HudHit( HudAction.Context, (int)PlanetAction.Flyby ),
            "the lower-right clamped menu keeps the Build Catalog and Flyby rows actionable" );
    }

    private static void VerifyCampaignHud( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        var selection = new CommandSelection( fleet.Capacity );
        Require( fleet.SelectExpedition( selection ) == 2 && selection.Ships[0] && selection.Ships[1] &&
            FleetHud.StarDate( 0 ) == new DateOnly( 2050, 4, 1 ) && FleetHud.StarDate( 1440 ) == new DateOnly( 2050, 4, 2 ),
            "the suggested crew selects an idle scout and constructor and the star date derives from ticks" );
        var route = new GalaxyRoute( 0, FleetSimulation.Proxima, "", "LOCKED", 2 );
        var solNode = FleetHud.GalaxyNodePixel( 0, 660, 500, true );
        var proximaNode = FleetHud.GalaxyNodePixel( 1, 660, 500, true );
        Require( FleetHud.HitGalaxy( solNode + new Vector2( 21, 0 ), 660, 500, true, [3, 0, 0, 0, 0, 0], route ) == new GalaxyHit( GalaxyAction.Fleet, 0 ) &&
            FleetHud.HitGalaxy( proximaNode, 660, 500, true, [3, 0, 0, 0, 0, 0], route ) == new GalaxyHit( GalaxyAction.Star, 1 ) &&
            FleetHud.HitGalaxy( new( 460, 462 ), 660, 500, true, [3, 0, 0, 0, 0, 0], route ).Action == GalaxyAction.None &&
            FleetHud.HitGalaxy( new( 460, 462 ), 660, 500, true, [3, 0, 0, 0, 0, 0], route with { Block = null } ).Action == GalaxyAction.Move,
            "the galaxy map shares badge and route action bounds and only exposes movement when legal" );
        Require( FleetHud.HitBriefing( new( 210, 360 ), 660, 500 ) == new HudHit( HudAction.Briefing, 1 ) &&
            FleetHud.HitBriefing( new( 210, 394 ), 660, 500 ) == new HudHit( HudAction.Briefing, 0 ) &&
            FleetHud.HitBriefing( new( 20, 20 ), 660, 500 ).Action == HudAction.Panel,
            "the modal owns the same action slots over both maps and consumes outside clicks" );
        Require( FleetHud.HitGalaxy( new( 468, 104 ), 660, 500, true, [3, 0, 0, 0, 0, 0],
            route, fleet ) == new GalaxyHit( GalaxyAction.RosterRow, 0 ), "fleet badge exposes interactive roster rows" );
        var remote = new FleetSimulation( 3, 37, frontier: true, system: 2 );
        Require( FleetHud.Hit( new( 35, 150 ), 660, 500, remote, -1 ).Action == HudAction.Galaxy &&
            FleetHud.Hit( new( 45, 220 ), 660, 500, remote, -1 ).Action == HudAction.None,
            "remote charts offer a return action without presenting an empty fleet control" );

        var path = Path.Combine( AppContext.BaseDirectory, "Content", "research.json" );
        string json = File.ReadAllText( path );
        using var revised = JsonDocument.Parse( json.Replace( "Fire Control", "Cooperative Targeting", StringComparison.Ordinal )
            .Replace( "\"damageBonus\": 4", "\"damageBonus\": 6", StringComparison.Ordinal ) );
        var catalog = ResearchCatalog.Parse( revised.RootElement );
        Require( catalog[ResearchTopic.Weapons].Name == "COOPERATIVE TARGETING" && catalog[ResearchTopic.Weapons].Damage == 6 &&
            catalog[ResearchTopic.Fusion].Requires.Contains( ResearchTopic.Habitation ), "research names, stats and prerequisite links come from the catalog" );
        var cyclicNode = System.Text.Json.Nodes.JsonNode.Parse( json )!;
        foreach ( var project in cyclicNode["projects"]!.AsArray( ) ) {
            if ( project!["id"]!.GetValue<string>( ) != "Escorts" ) continue;
            project["requires"] = System.Text.Json.Nodes.JsonNode.Parse( """["Escorts"]""" );
        }
        using var cyclic = JsonDocument.Parse( cyclicNode.ToJsonString( ) );
        bool rejected = false;
        try { ResearchCatalog.Parse( cyclic.RootElement ); }
        catch ( InvalidDataException ) { rejected = true; }
        Require( rejected, "research catalog rejects a prerequisite cycle" );
    }

    private static void VerifyGalaxyTravelAndDesign( ) {
        const int home = FleetSimulation.Homeworld, proxima = FleetSimulation.Proxima;
        var sol = new FleetSimulation( 3, 37, frontier: true );
        var campaign = new FleetCampaign( sol, 37 );
        var chart = campaign.System( proxima );
        WorldPoint unvisited = chart.Bodies[home].Center;
        Require( sol.QueueShip( home, HullBlueprint.Scout ), "Earth can commission a fresh scout for the first crossing" );
        AdvanceUntil( sol, () => sol.ShipsLaunched == 1, "fresh scout launches" );
        int scout = sol.LastLaunch.Ship;
        string? name = sol.ShipName( scout );
        var selection = new CommandSelection( sol.Capacity );
        selection.Click( sol, scout, false, SelectionMode.Replace );
        Require( name is not null && sol.TravelReady( scout ) &&
            campaign.TravelBlock( sol, 2, selection.Ships, survey: true )?.Contains( "PROXIMA" ) == true &&
            campaign.Travel( sol, proxima, selection.Ships, survey: true ) && !sol.Alive( scout ) && !campaign.Arrived,
            "a newly launched scout can survey Proxima by itself, while other systems explain the first-crossing gate" );
        int due = campaign.Transfers[0].Arrival;
        while ( sol.Tick < due - 1 ) { sol.Step( ); campaign.Advance( ); }
        Require( !chart.CanSeeContacts && chart.Tick == 0 && chart.Bodies[home].Center == unvisited, "telescope views do not advance a system in transit" );
        sol.Step( ); campaign.Advance( );
        Require( campaign.Arrived && campaign.Transfers.IsEmpty && chart.Planet( home ).SurveyUnit is { } scanner &&
            chart.ShipName( scanner.Ship ) == name && campaign.HullsAt( proxima ) == 1,
            "arrival keeps the ship name, restores contacts and begins a celestial survey immediately" );
        for ( int i = 0; i < 900 && !chart.Planet( home ).Surveyed; ++i ) { sol.Step( ); campaign.Advance( ); }
        Require( chart.Planet( home ).Surveyed, "the automatic survey completes" );
        var remote = new CommandSelection( chart.Capacity );
        remote.Squadron( chart, chart.FirstPlayerSquad( ), SelectionMode.Replace );
        Require( campaign.Travel( chart, 2, remote.Ships, survey: false ), "the first arrival unlocks onward fleet orders" );
        while ( !campaign.Transfers.IsEmpty ) { sol.Step( ); campaign.Advance( ); }
        var onward = campaign.System( 2 );
        remote.Squadron( onward, onward.FirstPlayerSquad( ), SelectionMode.Replace );
        Require( campaign.Travel( onward, 0, remote.Ships, survey: false ), "a fleet can return to Sol" );
        while ( !campaign.Transfers.IsEmpty ) { sol.Step( ); campaign.Advance( ); }
        Require( campaign.HullsAt( 0 ) == 4 && campaign.HullsAt( 2 ) == 0, "one hull returns with no duplication" );

        Span<BodyPose> atEpoch = stackalloc BodyPose[CelestialSystem.BodyCount];
        Span<BodyPose> oneYear = stackalloc BodyPose[CelestialSystem.BodyCount];
        SolarCatalog.Evaluate( 0, 100, atEpoch );
        SolarCatalog.Evaluate( SolarCatalog.EarthYearTicks, 100, oneYear );
        // The same relative tolerance at any earth-orbit: about three millionths of the orbit's radius.
        Require( WorldPoint.Distance( atEpoch[home].Center, oneYear[home].Center ) < 0.001f * SolarCatalog.Scale.EarthOrbit / SolarCatalog.PacingEarthOrbit &&
            FleetHud.StarDate( SolarCatalog.EarthYearTicks ) == new DateOnly( 2051, 4, 1 ),
            "Earth completes one orbit in one displayed sidereal year" );
        // On the start date each planet stands at its real ecliptic longitude, from the same J2000 elements the true-scale
        // orbit core uses.
        double worst = 0;
        foreach ( var id in (string[])["mercury", "venus", "earth", "mars", "jupiter", "saturn", "neptune"] ) {
            var real = FleetBattler.Orbits.Ephemeris.Sol.PositionOf( FleetBattler.Orbits.Ephemeris.Sol.Find( id ), FleetBattler.Orbits.CampaignCalendar.Current.StartSeconds );
            var board = atEpoch[SolarCatalog.Find( id )].Center - atEpoch[0].Center;
            double gap = Math.Abs( Math.IEEERemainder( Math.Atan2( board.Y, board.X ) - Math.Atan2( real.Y, real.X ), Math.Tau ) );
            worst = Math.Max( worst, gap );
        }
        Require( worst < Math.PI / 180 / 100, $"every planet starts where it really is on the campaign's start date ({worst * 180 / Math.PI:F3} degrees off at most)" );

        var designer = new ShipDesigner( );
        designer.Open( sol, HullBlueprint.Destroyer );
        var option = FleetHud.HitDesigner( new( 250, 408 ), 660, 500, designer );
        var weapon = FleetHud.HitDesigner( new( 212, 268 ), 660, 500, designer );
        Require( option == new DesignerHit( DesignerControl.Module, 1 ) && weapon == new DesignerHit( DesignerControl.Slot, 0 ),
            "the drawn module and slot positions are interactive" );
        designer.Click( sol, new( DesignerControl.Module, 0 ) );
        designer.Release( new( DesignerControl.Slot, (int)ModuleSlot.Armor ) );
        Require( designer.Draft.Weapon == WeaponKind.Rail, "an incompatible drop cannot alter the fit" );
        designer.Click( sol, new( DesignerControl.Module, 0 ) );
        designer.Release( weapon );
        designer.Click( sol, new( DesignerControl.Save ) );
        Require( sol.Blueprint( HullBlueprint.Destroyer ).Weapon == WeaponKind.Pulse &&
            sol.Blueprint( HullBlueprint.Cruiser ).Weapon == WeaponKind.Rail &&
            sol.Hull( HullBlueprint.Titan ).Cost.Ore > sol.Hull( HullBlueprint.Corvette ).Cost.Ore,
            "fitting updates only the selected hull class and capital tiers have distinct costs" );
    }

    private static void VerifyExpedition( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        var remote = new FleetSimulation( 3, 37, frontier: true, system: FleetSimulation.Proxima );
        Require( fleet.ResearchBlock( ResearchTopic.Escorts ) == "FIRE CONTROL" &&
            fleet.ResearchBlock( ResearchTopic.Fusion ) == "DEEP SKY ASTROMETRY" &&
            fleet.Depart( [true, true, false], 0 ) is null, "prerequisites gate advanced hulls and interstellar travel" );
        var hull = new ExpeditionHull( HullRole.Frigate, fleet.FrigateDesign, 102, 28, 23, FleetStance.Passive, "MARINER" );
        var flight = new Expedition( FleetSimulation.Proxima, 120, [hull], new( 45, 20 ) );
        Require( !remote.CanSeeContacts && !remote.Receive( flight, 119 ) && remote.Receive( flight, 120 ) &&
            !remote.Receive( flight, 121 ) && remote.CanSeeContacts && remote.CyanCount == 1 &&
            remote.Ore == 45 && remote.Energy == 20 && remote.NavalUsed == 2 &&
            remote.ShipName( 1 ) == "MARINER" && remote.Hull( 1 ) == 102 && remote.Shield( 1 ) == 28 &&
            remote.Armor( 1 ) == 23 && remote.Loadout( 1 ) == hull.Design,
            "expedition arrival consumes its manifest once and preserves the frigate's fit and condition" );
    }

    // On the campaign calendar the first crossing is flown: the crew climbs out of Sol, accelerating all the way to the
    // system's edge, leaves the chart for the cruise, and crosses Proxima's edge at speed to brake into orbit of the
    // Receiver World. The whole trip still takes the paced crossing time.
    private static void VerifyInterstellarVoyage( ) {
        using var coarse = Pacing.Coarse( 240 );
        const int proxima = FleetSimulation.Proxima, home = FleetSimulation.Homeworld;
        var sol = new FleetSimulation( FleetSimulation.DefaultShips, 37, frontier: true, battle: false );
        sol.StartScenario( ScenarioCatalog.Load( "frontier" ) with { StartingSites = [PlanetFacility.Yard], Stores = new( 400, 400 ) } );
        sol.PlayerFaction.Unlock( ResearchTopic.Fusion );
        foreach ( var topic in ResearchCatalog.Current.Crossing ) sol.PlayerFaction.Unlock( topic );
        var campaign = new FleetCampaign( sol, 37 );
        var crew = new CommandSelection( sol.Capacity );
        int ships = sol.CyanCount, total = sol.CrossingTicks, ordered = sol.Tick;
        var plan = VoyagePlan.Split( total );
        Require( sol.FrontierProgression && sol.SelectExpedition( crew ) == 2 &&
            campaign.Travel( sol, proxima, crew.Ships, survey: false ) && sol.CyanCount == ships && sol.VoyagingShips == 2 &&
            campaign.Transfers is [{ Leaving: true, Ships: 2 }] && plan.Total == total && plan.Exit < total / 3,
            "the first crossing's crew stays on Sol's chart, flying out, once launched" );
        int climber = -1;
        for ( int ship = 0; ship < sol.Count && climber < 0; ++ship ) if ( sol.Voyaging( ship ) ) climber = ship;
        crew.Click( sol, climber, false, SelectionMode.Replace );
        Require( crew.Count == 0 && !sol.TravelReady( climber ) && sol.ArrivalForShip( climber ).Status == ArrivalStatus.Leaving,
            "a ship leaving the system takes no orders and shows how long its climb has left" );
        double edge = sol.NavigationRadius, closest = double.MaxValue, last = 0;
        var speeds = new List<double>( );
        bool outward = true;
        while ( campaign.Transfers is [{ Leaving: true }] && sol.Tick - ordered <= plan.Exit + 2 ) {
            sol.Step( ); campaign.Advance( );
            if ( !sol.Voyaging( climber ) ) break;
            var (_, distance, speed) = sol.VoyageStatus( climber );
            closest = Math.Min( closest, distance );
            if ( sol.Tick - ordered > plan.Exit / 4 ) outward &= distance >= last;
            last = distance;
            speeds.Add( speed );
        }
        Require( campaign.Transfers is [{ Leaving: false, Hulls.Length: 2 } flight] && sol.VoyagingShips == 0 && sol.CyanCount == ships - 2 &&
            sol.Tick - ordered == plan.Exit && last > edge * 0.97 && outward && closest > 0.3 * FleetSimulation.AuKm &&
            speeds.Count > 8 && speeds[speeds.Count / 4] < speeds[speeds.Count / 2] && speeds[speeds.Count / 2] < speeds[^2] &&
            flight.Arrival - ordered == plan.Exit + plan.Cruise,
            $"the crew accelerates out to Sol's edge and leaves for the cruise (last {last / FleetSimulation.AuKm:F1} AU of {edge / FleetSimulation.AuKm:F1}, closest {closest / FleetSimulation.AuKm:F2} AU)" );
        Require( campaign.TryTakeEvent( out var left ) && left.Kind == CampaignEventKind.LeftSystem && !campaign.TryTakeEvent( out _ ),
            "leaving Sol posts one notice" );
        int arrival = campaign.Transfers[0].Arrival;
        while ( sol.Tick < arrival ) { sol.Step( ); campaign.Advance( ); }
        var chart = campaign.System( proxima );
        Require( campaign.Arrived && campaign.Transfers.IsEmpty && chart.VoyagingShips == 2 && chart.CanSeeContacts &&
            campaign.TryTakeEvent( out var landing ) && landing.Kind == CampaignEventKind.Arrival,
            "the crew crosses Proxima's edge when the cruise ends and the system opens" );
        int braking = -1;
        for ( int ship = 0; ship < chart.Count && braking < 0; ++ship ) if ( chart.Voyaging( ship ) ) braking = ship;
        speeds.Clear( );
        double entered = 0;
        int entryStart = sol.Tick;
        while ( chart.Voyaging( braking ) && sol.Tick - entryStart <= plan.Entry + 2 ) {
            sol.Step( ); campaign.Advance( );
            if ( !chart.Voyaging( braking ) ) break;
            var (_, distance, speed) = chart.VoyageStatus( braking );
            if ( entered == 0 ) entered = distance;
            speeds.Add( speed );
        }
        var homeworld = chart.Bodies[home].Center;
        double parked = WorldPoint.Distance( chart.Positions[braking], homeworld );
        Require( chart.VoyagingShips == 0 && sol.Tick - ordered == total && entered > chart.NavigationRadius * 0.9 &&
            speeds.Count > 8 && speeds[1] > speeds[speeds.Count / 2] && speeds[speeds.Count / 2] > speeds[^1] &&
            chart.ArrivalForShip( braking ).Status is not (ArrivalStatus.Leaving or ArrivalStatus.Braking) && parked < chart.Bodies[home].Radius * 40,
            $"the crew brakes from the edge into orbit of the Receiver World when the paced trip ends ({parked:F0} km from it)" );
        var select = new CommandSelection( chart.Capacity );
        select.Click( chart, braking, false, SelectionMode.Replace );
        Require( select.Count == 1 && chart.TravelReady( braking ), "a crew in orbit takes orders again" );
    }

    // Proxima flies at true scale from its fixture: the measured worlds, the red dwarf's light, a belt the scout reaches on
    // its own engines, and an expedition that parks in orbit of the Receiver World rather than on a board.
    private static void VerifyProximaTrueScale( ) {
        var proxima = new FleetSimulation( 3, 37, frontier: true, system: FleetSimulation.Proxima );
        Require( proxima.TrueScale && !proxima.IsSol && proxima.Bodies.Length == SystemCatalog.Proxima.Count &&
            proxima.BoardRadius == FleetSimulation.AuKm && proxima.BodyName( FleetSimulation.Homeworld ) == "RECEIVER WORLD" &&
            new FleetSimulation( 3, 37, frontier: true, system: 2 ).TrueScale && !new FleetSimulation( 3, 37, frontier: true, system: 2, classicBoard: true ).TrueScale,
            "Proxima reads its fixture at true scale; the other systems are generated at true scale unless the classic board is asked for" );
        var camera = new SystemCamera( proxima );
        float worldOrbit = proxima.CatalogBody( FleetSimulation.Homeworld ).Axis;
        Require( camera.TrackedBody == 0 && camera.Focus == proxima.Bodies[0].Center && float.IsFinite( camera.Zoom ) &&
            camera.Zoom > worldOrbit && camera.Zoom <= SystemCamera.OverviewZoom( proxima ),
            $"another star's system opens on the star, far enough out to show its planets' orbits ({camera.Zoom} against the Receiver World's {worldOrbit})" );
        var home = new SystemCamera( new FleetSimulation( 3, 37, frontier: true ) );
        Require( home.TrackedBody == FleetSimulation.Homeworld, "Sol still opens on the homeworld" );
        double axisKm = WorldPoint.Distance( proxima.Bodies[FleetSimulation.Homeworld].Center, proxima.Bodies[0].Center );
        Require( Math.Abs( axisKm / FleetSimulation.AuKm - 0.04856 ) < 0.04856 * 0.03,
            $"the Receiver World orbits 0.0486 AU from the star ({axisKm / FleetSimulation.AuKm:F4} AU)" );
        Require( proxima.Sunlight( FleetSimulation.Homeworld ) is >= 64 and <= 70 && proxima.Sunlight( 2 ) < 2 &&
            new FleetSimulation( 3, 37, frontier: true ).Sunlight( FleetSimulation.Homeworld ) == 100,
            $"a red dwarf lights its close world at about two thirds of Earth's sunlight ({proxima.Sunlight( FleetSimulation.Homeworld )}%)" );
        Require( !proxima.RequiresDrive( CelestialSystem.OuterBelt ) &&
            proxima.RequiresDrive( 2 ) == (SystemCatalog.Proxima.HeliocentricAxis( 2 ) > SolarCatalog.Axis( SolarCatalog.Scale.UnpoweredReachAu )),
            "the Cinder Belt is in reach without the deep-space drive, the candidate planet only past the unpowered reach" );
        var (inner, outer) = ComputeTraffic.Belt( proxima );
        Require( inner < SystemCatalog.Proxima.Get( CelestialSystem.OuterBelt ).Axis && outer > SystemCatalog.Proxima.Get( CelestialSystem.OuterBelt ).Axis &&
            ComputeTraffic.Belt( SystemCatalog.Sol ) != (inner, outer),
            "Proxima's belt particles fill the Cinder Belt, not Sol's main belt" );
        Require( SurfaceCatalog.BodySlot( proxima, CelestialSystem.OuterBelt ) == SurfaceCatalog.ArchetypeSlot( SurfaceArchetype.Asteroid ) &&
            SurfaceCatalog.BodySlot( new FleetSimulation( 3, 37, frontier: true ), CelestialSystem.OuterBelt ) == CelestialSystem.OuterBelt,
            "a Proxima body past the backdrop wears its class's style, a Sol body its own" );

        var remote = new FleetSimulation( 3, 37, frontier: true, system: FleetSimulation.Proxima );
        var hull = new ExpeditionHull( HullRole.Frigate, remote.FrigateDesign, 102, 28, 23, FleetStance.Passive, "MARINER" );
        Require( remote.Receive( new Expedition( FleetSimulation.Proxima, 120, [hull], new( 45, 20 ) ), 120 ), "the expedition arrives" );
        int ship = Enumerable.Range( 0, 8 ).First( i => remote.ShipName( i ) == "MARINER" );
        var mariner = new FleetSelection( remote.SquadronOf( ship ), ship );
        Require( remote.CanReach( mariner, CelestialSystem.OuterBelt ) && !remote.FlyPast( mariner, 3 ),
            "the expedition can fly to the belt on its own engines, and true-scale pilots refuse a scripted flyby in Proxima too" );
        var world = remote.Bodies[FleetSimulation.Homeworld];
        double sphere = SystemCatalog.Proxima.Ephemeris.SphereOfInfluence[FleetSimulation.Homeworld];
        double parked = WorldPoint.Distance( remote.Center( mariner ), world.Center );
        for ( int i = 0; i < 600; ++i ) remote.Step( );
        world = remote.Bodies[FleetSimulation.Homeworld];
        double later = WorldPoint.Distance( remote.Center( mariner ), world.Center );
        Require( parked > world.Radius && parked < sphere && later > world.Radius && later < sphere,
            $"the expedition parks in orbit of the Receiver World and stays there ({parked:F0} km, then {later:F0} km; sphere {sphere:F0} km)" );
    }

    // Every star beyond Sol and Proxima is generated at true scale from its galaxy-map profile: a real star whose radius
    // follows from its light and temperature, planets at the profile's distances in AU with periods from Kepler's third law
    // about the star's own mass, a moon inside its planet's Hill sphere and a belt past the giant. Nereid and a generated
    // DX system are flown like Proxima, at kilometre scale, with sunlight from their own stars.
    private static void VerifyGeneratedSystems( ) {
        const double Au = Ephemeris.AstronomicalUnit;
        var classes = new int[4];
        for ( int system = 2; system < CelestialSystem.SystemCount; ++system ) {
            var catalog = SystemCatalog.For( system )!;
            var orbits = catalog.Ephemeris;
            ref readonly var profile = ref Exoplanets.Get( system );
            bool authored = system < CelestialSystem.AuthoredCount;
            double mass = orbits.Mu[0] / Ephemeris.SunMu, solarRadii = orbits.Radius[0] / 695_700;
            double inner = orbits.Orbits[1].SemiMajorAxis / Au, outer = orbits.Orbits[2].SemiMajorAxis / Au, belt = orbits.Orbits[4].SemiMajorAxis / Au;
            double year = orbits.Period( 1 ) / Ephemeris.Day, kepler = SolarCatalog.EarthYearDays * Math.Pow( inner, 1.5 ) / Math.Sqrt( mass );
            double hill = orbits.Orbits[1].SemiMajorAxis * Math.Cbrt( orbits.Mu[1] / (3 * orbits.Mu[0]) );
            ++classes[catalog.TemperatureK switch { < 3900 => 0, < 5200 => 1, < 6000 => 2, _ => 3 }];
            Require( catalog.Count == CelestialSystem.FrontierBodyCount && catalog.Retrieved == "generated" && catalog.Fixture == 1 &&
                ReferenceEquals( catalog, SystemCatalog.For( system ) ) && catalog.Get( 0 ).Name == CelestialSystem.Name( system, 0 ) &&
                catalog.Get( FleetSimulation.Homeworld ).Name == CelestialSystem.Name( system, 1 ) &&
                (authored || Math.Abs( mass - profile.MassSolar ) < 1e-6 && Math.Abs( inner - profile.InnerAu ) < 1e-5 &&
                    Math.Abs( outer - profile.OuterAu ) < 1e-5 && catalog.LuminositySolar == profile.LuminositySolar &&
                    catalog.Get( 1 ).Class == profile.InnerClass && catalog.Get( 2 ).Class == profile.OuterClass &&
                    catalog.Get( 1 ).Habitability == profile.Habitability),
                $"{CelestialSystem.Systems[system]} is generated from its galaxy-map profile" );
            Require( Math.Abs( year / kepler - 1 ) < .002 && inner < outer && outer < belt && belt * 1.15 < catalog.EdgeAu &&
                catalog.BeltAu.Inner < belt && catalog.BeltAu.Outer > belt && orbits.Parent[3] == 1 &&
                orbits.Orbits[3].SemiMajorAxis < hill * .5 && orbits.Orbits[3].SemiMajorAxis > orbits.Radius[1] * 2.5 &&
                orbits.SphereOfInfluence[1] > orbits.Orbits[3].SemiMajorAxis && solarRadii is > .2 and < 2 &&
                orbits.Radius[2] > orbits.Radius[1] * 1.8 && orbits.Mu[2] > orbits.Mu[1] * 1.5 && orbits.Radius[1] is > 4_000 and < 11_500,
                $"{CelestialSystem.Systems[system]} has Kepler periods ({year:F1} d for {inner:F3} AU), a {orbits.Radius[1]:F0} km inner world, a giant, a moon inside the Hill sphere and a belt outside" );
        }
        Require( classes[0] > classes[1] && classes[1] > 0 && classes[2] > 0, $"red dwarfs outnumber the other generated stars ({string.Join( "/", classes )} M/K/G/F)" );
        var dwarf = SystemCatalog.For( Enumerable.Range( CelestialSystem.AuthoredCount, CelestialSystem.SystemCount - CelestialSystem.AuthoredCount )
            .First( i => Exoplanets.Get( i ).Temperature < 3900 ) )!;
        Require( dwarf.Ephemeris.Radius[0] / 695_700 is > .3 and < .6, $"an M dwarf is under two thirds of the Sun's size ({dwarf.Ephemeris.Radius[0] / 695_700:F2})" );

        foreach ( int system in new[] { 2, CelestialSystem.AuthoredCount + 1 } ) {
            var catalog = SystemCatalog.For( system )!;
            var remote = new FleetSimulation( 3, 37, frontier: true, system: system );
            double axisKm = WorldPoint.Distance( remote.Bodies[FleetSimulation.Homeworld].Center, remote.Bodies[0].Center );
            double au = catalog.Ephemeris.Orbits[1].SemiMajorAxis / Au;
            float sunlight = MathF.Min( 100, MathF.Round( 100 * catalog.LuminositySolar / (float)(au * au) ) );
            Require( remote.TrueScale && !remote.IsSol && remote.BoardRadius == FleetSimulation.AuKm &&
                remote.BodyName( FleetSimulation.Homeworld ) == CelestialSystem.Name( system, 1 ) &&
                Math.Abs( axisKm / FleetSimulation.AuKm / au - 1 ) < catalog.Ephemeris.Orbits[1].Eccentricity + .02 &&
                Math.Abs( remote.Sunlight( FleetSimulation.Homeworld ) - sunlight ) <= 1 &&
                remote.NaturalHabitability( FleetSimulation.Homeworld ) == catalog.Get( 1 ).Habitability &&
                !remote.FlyPast( new FleetSelection( 0, 0 ), FleetSimulation.Homeworld ),
                $"{CelestialSystem.Systems[system]} flies at true scale ({axisKm / FleetSimulation.AuKm:F3} AU, {remote.Sunlight( FleetSimulation.Homeworld )}% sunlight)" );
            var start = remote.Bodies[FleetSimulation.Homeworld].Center - remote.Bodies[0].Center;
            int ticks = SolarCatalog.TicksPerDay * 3;
            for ( int i = 0; i < ticks; ++i ) remote.Step( );
            var later = remote.Bodies[FleetSimulation.Homeworld].Center - remote.Bodies[0].Center;
            double turned = Math.Abs( Math.IEEERemainder( Math.Atan2( later.Y, later.X ) - Math.Atan2( start.Y, start.X ), Math.Tau ) );
            double expected = Math.Tau * 3 / (catalog.Ephemeris.Period( 1 ) / Ephemeris.Day);
            Require( turned > expected * .6 && turned < expected * 1.6 && remote.MerchantCount > 0,
                $"{CelestialSystem.Systems[system]}'s homeworld moves on its Kepler orbit ({turned:F4} rad in three days, {expected:F4} expected)" );
        }
        // A campaign hands its board choice (the title menu's STAR SYSTEMS row) to every system it opens: true scale by
        // default, from scale.json, and the compact board everywhere but Sol and Proxima when the player picks it.
        foreach ( bool compact in new[] { false, true } ) {
            var home = new FleetSimulation( 3, 41, frontier: true, classicBoard: compact );
            var opened = new FleetCampaign( home, 41 );
            int far = CelestialSystem.AuthoredCount + 9;
            Require( home.ClassicBoard == compact && home.TrueScale && opened.System( FleetSimulation.Proxima ).TrueScale &&
                opened.System( 2 ).TrueScale != compact && opened.System( far ).TrueScale != compact && opened.System( far ).ClassicBoard == compact,
                $"a {(compact ? "compact" : "true-scale")} campaign opens every generated system on the board it chose" );
        }
        Require( !new FleetSimulation( 3, 41, frontier: true ).ClassicBoard, "scale.json starts campaigns at true scale" );
        Console.WriteLine( $"PASS: generated systems ({CelestialSystem.SystemCount - 2} true-scale systems, {string.Join( "/", classes )} M/K/G/F; " +
            $"Nereid's {SystemCatalog.For( 2 )!.Get( 1 ).Name} at {SystemCatalog.For( 2 )!.Ephemeris.Orbits[1].SemiMajorAxis / Au:F2} AU)." );
    }

    private static void VerifyAudio( ) {
        using var custom = JsonDocument.Parse( """
            {"playlists":{"system":["@system-theme.ogg"],"galaxy":["chart.wav"],"contested":["@signal"],"victory":["@arrival"]}}
            """ );
        var jukebox = Jukebox.Parse( custom.RootElement );
        Require( ReferenceEquals( jukebox.Tracks( 0 ), jukebox.Tracks( 2 ) ) &&
            ReferenceEquals( jukebox.Tracks( 0 ), jukebox.Tracks( 3 ) ) &&
            jukebox.Tracks( 0 ).SequenceEqual( new[] { "system-theme.ogg" } ) &&
            jukebox.Tracks( 1 ).SequenceEqual( new[] { "chart.wav" } ) &&
            jukebox.Fallback( 3 ) == "@survey", "custom music continues through default battle and victory playlists" );
        using var optIn = JsonDocument.Parse( """
            {"useProceduralTransitions":true,"playlists":{"system":["my-track.wav"],"contested":["@signal"]}}
            """ );
        Require( Jukebox.Parse( optIn.RootElement ).Tracks( 2 ).SequenceEqual( new[] { "@signal" } ),
            "explicit procedural transitions still work" );
        Require( new Jukebox( ).Tracks( 1 ).SequenceEqual( new[] { "@cartography" } ), "default soundtrack still has context" );

        using var shuffled = JsonDocument.Parse( """
            {"shuffle":true,"playlists":{"system":["one.ogg","two.ogg","three.ogg"],"galaxy":["chart.wav"]}}
            """ );
        var rotations = Jukebox.Parse( shuffled.RootElement ).CreateRotations( new Random( 37 ) );
        Require( rotations[0] == rotations[2] && rotations[0] == rotations[3] && rotations[0] != rotations[1],
            "inherited playlists share rotation and a separate galaxy list has its own cursor" );
        string? previous = null;
        for ( int cycle = 0; cycle < 4; ++cycle ) {
            var heard = new HashSet<string>( );
            for ( int track = 0; track < 3; ++track ) {
                string choice = rotations[0].Next( previous );
                Require( choice != previous && heard.Add( choice ), "shuffle plays each track before repeating and avoids a cycle-boundary repeat" );
                Require( rotations[1].Next( choice ) == "chart.wav", "playing a galaxy track does not reset the system rotation" );
                previous = choice;
            }
        }
        var sequential = new PlaylistRotation( ["first", "second"], shuffle: false, new Random( 37 ) );
        Require( sequential.Next( null ) == "first" && sequential.Next( "first" ) == "second" &&
            sequential.Next( "second" ) == "first", "legacy configuration keeps authored playlist order" );

        var director = new MusicDirector( hasVictoryCue: true );
        Require( !director.Update( 0, galaxy: false, contested: true, won: true ) &&
            director.Situation == MusicSituation.Contested, "combat takes priority over an existing victory flag" );
        Require( director.Update( 0, galaxy: false, contested: false, won: true ) &&
            !director.Update( 0, galaxy: false, contested: false, won: true ) &&
            director.Situation == MusicSituation.Victory, "the victory track starts once and survives per-frame context updates" );
        director.FinishVictory( );
        Require( !director.Update( 0, galaxy: false, contested: false, won: true ) &&
            director.Situation == MusicSituation.System, "persistent victory does not loop the victory playlist" );
        Require( !director.Update( 0, galaxy: true, contested: false, won: true ) && director.Situation == MusicSituation.Galaxy &&
            !director.Update( 0, galaxy: false, contested: false, won: true ) && director.Situation == MusicSituation.System,
            "galaxy round trip does not rearm victory" );
        Require( director.Update( 2, galaxy: false, contested: false, won: true ) &&
            director.Update( 3, galaxy: false, contested: false, won: true ) &&
            !director.Update( 2, galaxy: false, contested: false, won: true ) && director.Situation == MusicSituation.System,
            "a second system can celebrate, and an interrupted celebration does not restart" );
        var inherited = new MusicDirector( hasVictoryCue: false );
        Require( !inherited.Update( 0, galaxy: false, contested: false, won: true ) &&
            inherited.Situation == MusicSituation.System, "an inherited victory list leaves the system track alone" );

        using var vorbis = File.OpenRead( Path.Combine( AppContext.BaseDirectory, "Audio", "TestTone.ogg" ) );
        using var pcm = new MemoryStream( );
        VorbisTrack.Decode( vorbis, pcm );
        var wave = pcm.GetBuffer( ).AsSpan( 0, (int)pcm.Length );
        Require( vorbis.CanRead && wave[..4].SequenceEqual( "RIFF"u8 ) && wave.Slice( 36, 4 ).SequenceEqual( "data"u8 ) &&
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian( wave[24..] ) == 16000 &&
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian( wave[40..] ) == 1920 * 2 &&
            wave[44..].IndexOfAnyExcept( (byte)0 ) >= 0, "mono Vorbis decodes to a complete, non-silent 16 kHz PCM track" );

        foreach ( string name in new[] { "survey", "cartography", "signal", "arrival", "order", "launch", "capture", "laser", "burst", "hostile" } ) {
            using var stream = new MemoryStream( );
            SynthAudio.WriteWave( stream, name );
            var data = stream.GetBuffer( ).AsSpan( 0, (int)stream.Length );
            Require( data[..4].SequenceEqual( "RIFF"u8 ) && data.Slice( 8, 8 ).SequenceEqual( "WAVEfmt "u8 ) &&
                System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian( data[24..] ) == SynthAudio.SampleRate &&
                System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian( data[40..] ) == data.Length - 44 &&
                data[44..].IndexOfAnyExcept( (byte)0 ) >= 0, "procedural cue or track is a non-silent PCM WAV" );
        }
        foreach ( var cue in Enum.GetValues<SoundCue>( ) ) {
            using var stream = new MemoryStream( );
            SynthAudio.WriteWave( stream, SynthAudio.Name( cue ) );
            Require( stream.Length > 44 && stream.GetBuffer( ).AsSpan( 44, (int)stream.Length - 44 ).IndexOfAnyExcept( (byte)0 ) >= 0,
                "every sound cue has a procedural sound" );
        }

        var contact = new CombatContact( );
        const long start = 10_000;
        bool skirmish = contact.Update( 2, true, false, start ) | contact.Update( 2, true, false, start + 1_000 );
        bool fighting = contact.Update( 2, true, false, start + CombatContact.OnsetMs );
        bool lull = contact.Update( 2, false, false, start + 5_000 ) &&
            contact.Update( 2, false, false, start + 5_000 + CombatContact.QuietMs - 1 );
        bool calm = !contact.Update( 2, false, false, start + 5_000 + CombatContact.QuietMs );
        contact.Update( 2, true, false, start + 40_000 );
        bool again = contact.Update( 2, true, false, start + 40_000 + CombatContact.OnsetMs );
        bool moved = !contact.Update( 3, true, false, start + 42_000 );
        Require( !skirmish && fighting && lull && calm && again && moved,
            "battle music starts after a sustained fight, outlasts a lull, ends after a long quiet and resets in a new system" );
    }

    private static void VerifyEconomy( ) {
        var fleet = new FleetSimulation( 12, 37 );
        Require( !fleet.QueueWing( ) && fleet.Count == 12 && fleet.Owner == -1, "shipyard gate at neutral start" );
        fleet.Move( 0, fleet.Site );
        AdvanceUntil( fleet, () => fleet.Capturing == 0, "cyan enters the beacon" );
        Require( fleet.CaptureTicks == 1 && fleet.Owner == -1, "capture requires sustained presence" );
        AdvanceUntil( fleet, () => fleet.Owner == 0, "cyan captures the beacon" );
        AdvanceUntil( fleet, () => fleet.Ore >= FleetSimulation.WingCost, "owned beacon generates ore" );
        Require( !fleet.QueueWing( ) && !fleet.BuildYard( 1 ), "ore alone cannot build wings or bypass the survey" );
        Require( fleet.BeginSurvey( new( 2 ), 1 ), "survey crew dispatched" );
        AdvanceUntil( fleet, () => fleet.Planet( 1 ).Surveyed, "site survey completes" );
        int bank = fleet.Ore;
        Require( fleet.BuildYard( 1 ) && fleet.Ore == bank - FleetSimulation.YardCost &&
            fleet.YardRemaining == FleetSimulation.YardDuration && !fleet.QueueWing( ) && !fleet.BuildYard( 1 ),
            "a single shipyard costs ore and must finish construction" );
        Require( fleet.BuildFacility( 1, PlanetFacility.Lab ), "lab starts before production research" );
        AdvanceUntil( fleet, () => fleet.YardRemaining == 0 && fleet.Ore >= FleetSimulation.WingCost, "yard online and funds available" );

        bank = fleet.Ore;
        Require( fleet.QueueWing( ) && fleet.Ore == bank - FleetSimulation.WingCost && fleet.QueuedWings == 1 &&
            fleet.WingRemaining == FleetSimulation.StandardWingDuration && fleet.Count == 12 && !fleet.Won,
            "queue debits ore immediately and reserves capacity without spawning" );
        AdvanceUntil( fleet, () => fleet.Science >= FleetSimulation.IndustryCost && fleet.Ore >= FleetSimulation.ImprovedWingCost,
            "lab and relay fund the production upgrade" );
        Require( fleet.WingsBuilt == 0 && fleet.ResearchIndustry( ) &&
            fleet.ActiveWingDuration == FleetSimulation.StandardWingDuration, "industry upgrades future jobs while preserving active contract" );
        bank = fleet.Ore;
        Require( fleet.QueueWing( ) && fleet.Ore == bank - FleetSimulation.ImprovedWingCost && fleet.QueuedWings == 2 &&
            !fleet.QueueWing( ), "improved wing costs less and waits behind active production" );
        AdvanceUntil( fleet, () => fleet.WingsBuilt == 1, "first wing launches" );
        int firstWing = 12;
        Require( fleet.Count == 18 && fleet.ShipCount( firstWing ) == FleetSimulation.WingSize &&
            WorldPoint.Distance( fleet.Center( firstWing ), fleet.Shipyard ) < 4.01f && fleet.QueuedWings == 1 &&
            fleet.WingRemaining == FleetSimulation.ImprovedWingDuration && !fleet.Won, "wing launches from orbit before next job begins" );

        fleet.Move( 6, fleet.Site );
        AdvanceUntil( fleet, () => fleet.Contested, "amber contests the beacon" );
        bank = fleet.Ore;
        for ( int i = 0; i < 60; ++i ) fleet.Step( );
        Require( fleet.Contested && fleet.Ore == bank && fleet.Owner == 0 && fleet.Capturing == -1, "equal presence stalls relay income" );
        AdvanceUntil( fleet, () => fleet.WingsBuilt == FleetSimulation.WingGoal, "upgraded wing finishes" );
        Require( fleet.Count == fleet.Capacity && fleet.QueuedWings == 0 && fleet.Won && !fleet.QueueWing( ),
            "victory counts completed wings and respects spawn capacity" );
    }

    private static void AdvanceSurvey( FleetSimulation fleet, int body, string name ) =>
        AdvanceUntil( fleet, () => fleet.Planet( body ).Surveyed, name, SurveyLimit( fleet, body ) );

    // Ticks to allow for a unit's trip. In Sol the forecast is the pilot's planned leg, or before that is planned (while
    // the ship climbs out of a moon's sphere) a Hohmann transfer after the wait for its window; the real leg can take a
    // little longer, so a voyage is allowed a quarter more than its forecast.
    private static int Voyage( FleetSimulation fleet, FleetSelection unit ) =>
        fleet.TrueScale ? fleet.RouteTicks( unit ) + fleet.RouteTicks( unit ) / 4 : fleet.RouteTicks( unit );

    // The first forecast can end at planetary arrival. The constructor still needs to rendezvous with the moving berth.
    private static int ConstructionLimit( FleetSimulation fleet, FleetSelection worker, PlanetFacility facility ) =>
        Voyage( fleet, worker ) + fleet.ConstructionDuration( facility ) + Pacing.Ticks( 220 );

    // Ticks for the assigned unit to reach body and finish surveying it. A frontier survey lasts as long as its orbits
    // take; a timed survey lasts SurveyRequired ticks.
    private static int SurveyLimit( FleetSimulation fleet, int body ) {
        var planet = fleet.Planet( body );
        int travel = planet.SurveyUnit is { } scout ? Voyage( fleet, scout ) : 0;
        return travel + Math.Max( planet.SurveyRequired, fleet.SurveyTicksLeft( body ) ) + 2;
    }

    // The AI's tactical picture: integer power counts that the CPU and GPU must agree on exactly, a fixed sensor delay, and
    // a replay that never depends on which solver answered or when.
    private static void VerifyTacticalPicture( ) {
        // The CPU solver against a plain double-precision count, with contacts on, just inside and just outside each reach.
        var random = new Random( 23 );
        var request = new TacticalRequest( 600, 40 );
        for ( int i = 0; i < 520; ++i )
            request.Contacts[request.ContactCount++] = new( ) {
                X = random.Next( -9_000, 9_000 ), Y = random.Next( -9_000, 9_000 ), Faction = random.Next( (int)FactionId.Count ), Power = random.Next( 1, 800 )
            };
        for ( int i = 0; i < 40; ++i )
            request.Probes[request.ProbeCount++] = new( ) { X = random.Next( -8_000, 8_000 ), Y = random.Next( -8_000, 8_000 ), Reach = random.Next( 0, TacticalFrame.MaxReach + 1 ) };
        for ( int i = 0; i < 40; ++i ) {
            ref readonly var probe = ref request.Probes[i];
            request.Contacts[request.ContactCount++] = new( ) { X = probe.X + probe.Reach, Y = probe.Y, Faction = i % 8, Power = 1_000 };
            request.Contacts[request.ContactCount++] = new( ) { X = probe.X + 3, Y = probe.Y + probe.Reach + 1, Faction = i % 8, Power = 7 };
        }
        CpuTacticalSolver.Solve( request, InlineWorkScheduler.Instance );
        bool exact = request.Solved, edges = true;
        for ( int i = 0; i < request.ProbeCount; ++i ) {
            var expected = new long[(int)FactionId.Count];
            var probe = request.Probes[i];
            for ( int c = 0; c < request.ContactCount; ++c ) {
                var contact = request.Contacts[c];
                double dx = contact.X - probe.X, dy = contact.Y - probe.Y;
                if ( Math.Sqrt( dx * dx + dy * dy ) <= probe.Reach ) expected[contact.Faction] += contact.Power;
            }
            for ( int f = 0; f < expected.Length; ++f ) exact &= request.Readings[i][f] == expected[f];
            edges &= request.Readings[i][i % 8] >= 1_000;
        }
        Require( exact && edges, "the CPU tactical solver counts every contact within reach, edges included, and only those" );
        var threaded = new ThreadPoolWorkScheduler( );
        var copy = new ForceReading[request.ProbeCount];
        request.Readings.AsSpan( 0, request.ProbeCount ).CopyTo( copy );
        CpuTacticalSolver.Solve( request, threaded );
        // Compared as ints: an inline array has no Equals of its own, and NativeAOT refuses the default one.
        Require( MemoryMarshal.Cast<ForceReading, int>( request.Readings.AsSpan( 0, request.ProbeCount ) ).SequenceEqual( MemoryMarshal.Cast<ForceReading, int>( copy ) ),
            "the tactical solver gives the same counts on worker threads" );
        Require( TacticalFrame.Fix( 1.5 / TacticalFrame.Scale ) == 2 && TacticalFrame.Fix( 2.5 / TacticalFrame.Scale ) == 2 &&
            TacticalFrame.Fix( 1e12 ) == TacticalFrame.CoordinateLimit && TacticalFrame.Reach( 1_000 ) == TacticalFrame.MaxReach,
            "fixed-point coordinates round half to even and clamp" );

        // A sample taken on tick 18 is read on tick 30, from the solver when it has answered and from the CPU when not.
        var picture = new TacticalPicture( 8, 4 ) { Solver = new LateSolver( answer: false ) };
        Require( TacticalPicture.SampleDue( 18 ) && !TacticalPicture.SampleDue( 30 ) && picture.Latest( 18, InlineWorkScheduler.Instance ) is null,
            "the picture samples twelve ticks before each read and has nothing before its first sample" );
        var sample = picture.Begin( 18 );
        sample.Contacts[sample.ContactCount++] = new( ) { Faction = 3, Power = 9 };
        sample.Probes[sample.ProbeCount++] = new( ) { Reach = 16 };
        picture.Submit( );
        Require( picture.Latest( 29, InlineWorkScheduler.Instance ) is null, "a sample isn't read before its delay is up" );
        var read = picture.Latest( 30, InlineWorkScheduler.Instance );
        Require( read is { Tick: 18, Solved: true } && read.Readings[0][3] == 9, "a sample the solver didn't answer in time is solved on the CPU" );
        var answering = new LateSolver( answer: true );
        picture.Solver = answering;
        var next = picture.Begin( 48 );
        Require( !ReferenceEquals( next, read ) && picture.Latest( 50, InlineWorkScheduler.Instance ) == read,
            "the readings the AI last read stay put while the next sample is solved" );
        next.Contacts[next.ContactCount++] = new( ) { Faction = 1, Power = 4 };
        next.Probes[next.ProbeCount++] = new( ) { Reach = 16 };
        picture.Submit( );
        Require( picture.Latest( 60, InlineWorkScheduler.Instance ) is { Tick: 48 } answered && answered.Readings[0][1] == 4 && answering.Answered == 1,
            "a sample the solver answered is read as it gave it" );

        // The same battles land on the same state whichever solver answers, whether it answers in time and on any scheduler.
        Require( TacticalSkirmish( null, null ) == TacticalSkirmish( new LateSolver( answer: true ), threaded ) &&
            TacticalSkirmish( null, null ) == TacticalSkirmish( new FlakySolver( 5 ), null ),
            "a rival skirmish replays the same with the CPU, an early solver, a flaky solver and worker threads" );
        Require( TacticalRaid( null ) == TacticalRaid( new FlakySolver( 11 ) ), "a frontier raid replays the same with a flaky tactical solver" );
        var sandbox = new FleetSimulation( 72, 37 ) { TacticalSolver = new LateSolver( answer: true ) };
        for ( int i = 0; i < 120; ++i ) sandbox.Step( );
        Require( ((LateSolver)sandbox.TacticalSolver).Submitted == 0, "a sandbox without combat AI takes no tactical samples" );

        static ulong TacticalSkirmish( ITacticalSolver? solver, IWorkScheduler? scheduler ) {
            var fleet = new FleetSimulation( 72, 37, rivalPatrol: true, battle: true ) { Scheduler = scheduler ?? InlineWorkScheduler.Instance };
            if ( solver is not null ) fleet.TacticalSolver = solver;
            fleet.Move( 0, fleet.Site );
            fleet.Move( 2, fleet.Site );
            for ( int i = 0; i < 1_500; ++i ) {
                fleet.Step( );
                if ( i == 700 ) fleet.Move( 1, fleet.Site );
            }
            Require( fleet.ShotsFired > 0, "the tactical skirmish fixture fights" );
            return fleet.StateHash( );
        }

        static ulong TacticalRaid( ITacticalSolver? solver ) {
            const int body = 2;
            var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true );
            if ( solver is not null ) fleet.TacticalSolver = solver;
            fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
            Require( fleet.BeginSurvey( new( 0 ), body ), "tactical raid fixture surveys a prospect" );
            AdvanceSurvey( fleet, body, "tactical raid fixture survey completes" );
            Require( fleet.BuildFacility( body, PlanetFacility.Skimmer, new( 1 ) ), "tactical raid fixture opens a trade route" );
            AdvanceUntil( fleet, () => fleet.PiracyCycles > 0, "tactical raid fixture draws raiders", Voyage( fleet, new( 1 ) ) + 9000 );
            for ( int i = 0; i < 600; ++i ) fleet.Step( );
            return fleet.StateHash( );
        }
    }

    // A solver that answers every sample itself the moment it is submitted, or never.
    private sealed class LateSolver( bool answer ) : ITacticalSolver {
        internal int Submitted, Answered;
        public void Submit( TacticalRequest request ) {
            ++Submitted;
            if ( !answer ) return;
            CpuTacticalSolver.Solve( request, InlineWorkScheduler.Instance );
            ++Answered;
        }
        public bool Claim( TacticalRequest request ) => request.Solved;
    }

    // A solver that answers some samples and loses others, like a GPU that sometimes falls behind.
    private sealed class FlakySolver( int seed ) : ITacticalSolver {
        private readonly Random _random = new( seed );
        public void Submit( TacticalRequest request ) {
            if ( _random.Next( 3 ) != 0 ) CpuTacticalSolver.Solve( request, InlineWorkScheduler.Instance );
        }
        public bool Claim( TacticalRequest request ) => request.Solved;
    }

    // What the computer-run factions decide from the picture: focus fire, mustering short of a defended site, contesting the
    // capture zone, and pulling back squads that are beaten.
    private static void VerifyTacticalDoctrine( ) {
        // Gunners finish the most worn ship in range, and hold off one already doomed by fire this tick.
        var ships = new ShipStore( 4, refits: false );
        var crews = new SquadStore( 2 );
        crews.Place( 0, new FleetSimulation.Squad { Faction = (int)FactionId.Sol, First = 0, Count = 1, Alive = 1 } );
        crews.Place( 1, new FleetSimulation.Squad { Faction = (int)FactionId.Rival, First = 1, Count = 3, Alive = 3 } );
        ships.SquadOf[1] = ships.SquadOf[2] = ships.SquadOf[3] = 1;
        ships.Positions[1] = new Vector2( 3, 0 );
        ships.Positions[2] = new Vector2( 9, 0 );
        ships.Positions[3] = new Vector2( 12, 0 );
        ships.Hull[0] = ships.Hull[1] = FleetSimulation.HullCapacity;
        ships.Hull[2] = 30;
        ships.Hull[3] = 30;
        var cells = new SpatialGrid( 4, navigationRadius: 20, cellSize: 2.55f );
        for ( int i = 3; i >= 0; --i ) cells.Insert( i, ships.Positions[i] );
        var weapons = new WeaponSystem( ships, crews, cells, new EffectLog( 8 ), new FixedCombatRules( ), frontier: false );
        Require( weapons.ClosestHostile( 0, 0, 16 ) == 1 && weapons.FocusTarget( 0, 0, 16 ) == 2 && weapons.FocusTarget( 0, 0, 10 ) == 2 &&
            weapons.FocusTarget( 0, 0, 5 ) == 1, "focus fire picks the most worn hostile in range, nearest first among equals" );
        ships.Incoming[2] = 30;
        Require( weapons.FocusTarget( 0, 0, 16 ) == 3, "focus fire skips a ship that this tick's incoming fire already destroys" );
        ships.Incoming[3] = 40;
        ships.Incoming[1] = 80;
        Require( weapons.FocusTarget( 0, 0, 16 ) == -1, "gunners hold fire when every ship in range is already doomed" );

        // The rival won't feed one squad into a defence it can't outweigh: it musters short of the site instead.
        var muster = new FleetSimulation( 72, 37, rivalPatrol: true, battle: true );
        var edge = Edge( muster, muster.SiteRadius + 9 );
        for ( int squad = 0; squad < 6; ++squad ) muster.Move( squad, edge );
        while ( muster.Tick <= 240 ) muster.Step( );
        Require( muster.Musters == 1 && Rivals( muster ).All( i => muster.EnemyOf( i ) < 0 ) &&
            Rivals( muster ).Count( i => Math.Abs( WorldPoint.Distance( muster.OrderTarget( i ), muster.Site ) - (muster.SiteRadius + 16) ) < 0.01f ) == 1,
            "an outweighed rival musters one squad short of the site rather than attacking" );

        // A player squad in the capture zone is contested however strong it is.
        var contest = new FleetSimulation( 72, 37, rivalPatrol: true, battle: true );
        for ( int squad = 0; squad < 6; ++squad ) contest.Move( squad, squad == 0 ? contest.Site : Edge( contest, contest.SiteRadius + 9 ) );
        while ( contest.Tick <= 240 ) contest.Step( );
        Require( contest.Musters == 0 && Rivals( contest ).Count( i => contest.EnemyOf( i ) >= 0 && contest.SquadronOf( contest.EnemyOf( i ) ) == 0 ) == 1,
            "the rival contests a squad in the capture zone" );

        // Against a lone squad near the site, the rival sends enough squads to outweigh it and keeps the rest back, even once
        // it may send three.
        var strike = new FleetSimulation( 72, 37, rivalPatrol: true, battle: true );
        for ( int squad = 0; squad < 5; ++squad ) strike.Move( squad, Edge( strike, strike.SiteRadius + 90 ) );
        for ( int tick = 0; tick <= 1_140; ++tick ) {
            if ( tick == 960 ) strike.Move( 5, Edge( strike, strike.SiteRadius + 9 ) );
            strike.Step( );
        }
        var sent = Rivals( strike ).Where( i => strike.EnemyOf( i ) >= 0 ).ToArray( );
        Require( sent.Length == 2 && sent.All( i => strike.SquadronOf( strike.EnemyOf( i ) ) == 5 ),
            "the rival strikes a lone squad with just enough squads to outweigh it" );

        static WorldPoint Edge( FleetSimulation fleet, float distance ) {
            var away = fleet.Center( 0 ) - fleet.Site;
            return fleet.Site + Vector2.Normalize( away ) * distance;
        }

        static IEnumerable<int> Rivals( FleetSimulation fleet ) =>
            Enumerable.Range( 0, fleet.SquadCount ).Where( i => !fleet.IsPlayerSquad( i ) && fleet.ShipCount( i ) > 0 );
    }

    // limit is in ticks. By default it is fifteen days of campaign time in Sol (the 900 ticks it was when a tick was 24
    // calendar minutes) and 900 ticks on a board, whose tactical timings are not calendar time.
    private static void AdvanceUntil( FleetSimulation fleet, Func<bool> condition, string name, int limit = 0 ) {
        if ( limit <= 0 ) limit = fleet.TrueScale ? Pacing.Ticks( 15 ) : 900;
        for ( int i = 0; i < limit && !condition( ); ++i ) fleet.Step( );
        Require( condition( ), name );
    }

    private static void VerifyOrbits( ) {
        const float axis = 40, e = CelestialSystem.RockyEccentricity;
        var near = CelestialSystem.OrbitPoint( axis, e, 0 );
        var far = CelestialSystem.OrbitPoint( axis, e, 0.5 );
        Require( Vector2.Distance( near, new( axis * (1 - e), 0 ) ) < 0.00001f &&
            Vector2.Distance( far, new( -axis * (1 + e), 0 ) ) < 0.00001f, "ellipse apsides" );
        var point = CelestialSystem.OrbitPoint( axis, e, 0.25 );
        Require( Vector2.Distance( point, CelestialSystem.OrbitPoint( axis, e, -1.75 ) ) < 0.00001f && point.Y > 0,
            "normalized orbital phase wraps across negative and positive cycles" );
    }

    private static (ulong BeforeOrder, ulong AfterOrder) Replay( uint seed, float orderDelta, IWorkScheduler? scheduler = null ) {
        var fleet = new FleetSimulation( 1025, seed ) { Scheduler = scheduler ?? InlineWorkScheduler.Instance };
        fleet.Move( 1, new( 11, 20 ) );
        for ( int i = 0; i < 180; ++i ) fleet.Step( );
        ulong checkpoint = fleet.StateHash( );
        fleet.Move( 0, new( 15 + orderDelta, -35 ) );
        for ( int i = 0; i < 480; ++i ) fleet.Step( );
        Require( fleet.Tick == 660, "fixed tick count" );
        return (checkpoint, fleet.StateHash( ));
    }

    private static double Length( (double X, double Y) offset ) => Math.Sqrt( offset.X * offset.X + offset.Y * offset.Y );

    private sealed class ConstantField( Vector2 gravity ) : IMotionField {
        public Vector2 GravityAt( WorldPoint position ) => gravity;
        public float InterceptPace( float distance ) => 1;
    }

    private static void VerifyAttitude( ) {
        var attitude = AttitudeTuning.Current;
        float rate = attitude.SpinRate * .65f, acceleration = attitude.SpinAcceleration * .65f, dt = (float)FleetSimulation.StepSeconds;
        // A half turn from rest: the hull spins up, holds its rate, spins down, and stops exactly on the new heading,
        // never turning or changing its spin faster than it can, in about the time HalfTurnSeconds gives.
        var facing = Vector2.UnitX;
        float spin = 0, worstTurn = 0, worstChange = 0, last = 0;
        int ticks = 0;
        for ( ; ticks < 2000 && facing != -Vector2.UnitX; ++ticks ) {
            var next = Steering.Rotate( facing, ref spin, -Vector2.UnitX, rate, acceleration, dt );
            float turn = MathF.Abs( Steering.SignedAngle( facing, next ) );
            worstTurn = MathF.Max( worstTurn, turn );
            worstChange = MathF.Max( worstChange, MathF.Abs( turn - last ) );
            last = turn;
            facing = next;
        }
        float expected = Steering.HalfTurnSeconds( rate, acceleration );
        Require( facing == -Vector2.UnitX && spin == 0 && worstTurn <= rate * dt * 1.001f && worstChange <= acceleration * dt * dt * 1.5f &&
            MathF.Abs( ticks * dt - expected ) < .1f * expected && expected > MathF.PI / (FleetSimulation.OrbitalTurnStep * .65f) * dt,
            "a corvette eases through a half turn, a little slower than the old fixed-rate snap, and stops on the new heading" );

        // A goal that wobbles five degrees either way every tick, as a burn near the facing threshold used to: the hull
        // stays steady instead of shaking with it, where a turn at a fixed rate follows every wobble.
        var settled = Vector2.UnitX;
        float steadySpin = 0, wobble = 0, oldWobble = 0;
        var old = Vector2.UnitX;
        for ( int tick = 0; tick < 600; ++tick ) {
            var (sin, cos) = MathF.SinCos( (tick % 2 == 0 ? 5 : -5) * MathF.PI / 180 );
            var goal = new Vector2( cos, sin );
            var before = settled;
            settled = Steering.Rotate( settled, ref steadySpin, goal, rate, acceleration, dt );
            var oldBefore = old;
            old = Steering.TurnToward( old, goal, FleetSimulation.OrbitalTurnStep * .65f );
            if ( tick < 300 ) continue;
            wobble = MathF.Max( wobble, MathF.Abs( Steering.SignedAngle( before, settled ) ) );
            oldWobble = MathF.Max( oldWobble, MathF.Abs( Steering.SignedAngle( oldBefore, old ) ) );
        }
        Require( wobble < .2f * MathF.PI / 180 && oldWobble > 1.5f * MathF.PI / 180,
            "a hull with spin inertia holds steady under a wobbling goal, where a fixed-rate turn shakes with it" );

        // The aim swings smoothly from the resting heading to the burn as the burn grows through the window.
        var rest = Vector2.UnitY;
        Require( attitude.Aim( rest, Vector2.UnitX, attitude.FaceBurnStart ) == rest &&
            attitude.Aim( rest, Vector2.UnitX, attitude.FaceBurnFull ) == Vector2.UnitX &&
            MathF.Abs( Steering.SignedAngle( rest, attitude.Aim( rest, Vector2.UnitX, (attitude.FaceBurnStart + attitude.FaceBurnFull) / 2 ) ) + MathF.PI / 4 ) < 1e-3f,
            "a ship's aim moves part way to a moderate burn instead of flipping at a threshold" );
    }

    private static void VerifyDrawnAttitude( ) {
        // A squad ordered about at 64x warp: 64 ticks pass between frames, so the simulated headings swing a long way each
        // frame. The drawn hulls follow at their spin rate in real seconds, sped up by at most drawn-warp-boost, so no frame
        // turns a hull further than that, and once the simulation stops they settle on the simulated headings.
        var fleet = new FleetSimulation( 129, 37 );
        var tuning = AttitudeTuning.Current;
        const float Frame = 1f / 60;
        fleet.AdvanceDrawnAttitude( Frame, 64 );
        int ships = fleet.ShipCount( 0 );
        var instances = new ShipInstance[fleet.Count];
        fleet.FillInstances( instances, new( 0 ) );
        var drawn = new Vector2[ships];
        for ( int ship = 0; ship < ships; ++ship ) drawn[ship] = instances[ship].Heading;
        float limit = tuning.SpinRate * MathF.Min( 8, tuning.DrawnWarpBoost ) * Frame * 1.01f, worst = 0, simulatedWorst = 0;
        fleet.Move( 0, new( -60, 40 ) );
        for ( int frame = 0; frame < 40; ++frame ) {
            var before = new Vector2[ships];
            for ( int ship = 0; ship < ships; ++ship ) before[ship] = fleet.DrawnHeading( ship, 1 );
            var simulatedBefore = new Vector2[ships];
            for ( int ship = 0; ship < ships; ++ship ) simulatedBefore[ship] = SimulatedHeadingOf( fleet, ship );
            for ( int tick = 0; tick < 64; ++tick ) fleet.Step( );
            fleet.AdvanceDrawnAttitude( Frame, 64 );
            fleet.FillInstances( instances, new( 0 ) );
            for ( int ship = 0; ship < ships; ++ship ) {
                worst = MathF.Max( worst, MathF.Abs( Steering.SignedAngle( before[ship], instances[ship].Heading ) ) );
                simulatedWorst = MathF.Max( simulatedWorst, MathF.Abs( Steering.SignedAngle( simulatedBefore[ship], SimulatedHeadingOf( fleet, ship ) ) ) );
            }
        }
        Require( worst <= limit && simulatedWorst > 2 * limit,
            $"at 64x a drawn hull turns at most {limit * 180 / MathF.PI:0.#} degrees a frame ({worst * 180 / MathF.PI:0.#}), where the simulated heading jumps {simulatedWorst * 180 / MathF.PI:0.#}" );
        for ( int frame = 0; frame < 600; ++frame ) fleet.AdvanceDrawnAttitude( Frame, 1 );
        float apart = 0;
        for ( int ship = 0; ship < ships; ++ship ) apart = MathF.Max( apart, MathF.Abs( Steering.SignedAngle( fleet.DrawnHeading( ship, 1 ), SimulatedHeadingOf( fleet, ship ) ) ) );
        Require( apart < 1e-3f, "drawn hulls settle on their simulated headings once the turns finish" );
        Require( tuning.ExhaustShare( 1 ) == 1 && tuning.ExhaustShare( 0 ) == 0 && tuning.ExhaustShare( (tuning.ExhaustAlignStart + tuning.ExhaustAlignFull) / 2 ) is > 0 and < 1,
            "a burn's exhaust shows only as the drawn nose comes onto the burn line" );
        Console.WriteLine( $"PASS: drawn hulls swing round at their spin rate at 64x (worst {worst * 180 / MathF.PI:0.#} degrees a frame against {simulatedWorst * 180 / MathF.PI:0.#} simulated)." );

        static Vector2 SimulatedHeadingOf( FleetSimulation fleet, int ship ) => fleet.SimulatedHeadingForTest( ship );
    }

    private static void VerifyTrafficSense( ) {
        // One pass, seen from each ship: head-on, both turn to their own left, which is opposite ways; a pass that already
        // clears, one that has gone by and one too far ahead ask for nothing.
        var mine = TrafficSense.Pass( new( 10, 0 ), new( -10, 0 ) );
        var theirs = TrafficSense.Pass( new( -10, 0 ), new( 10, 0 ) );
        Require( mine.Y < 0 && MathF.Abs( mine.X ) < 1e-5f && (mine + theirs).Length( ) < 1e-5f &&
            MathF.Abs( mine.Length( ) - TrafficSense.Clearance ) < 1e-3f &&
            TrafficSense.Pass( new( 10, TrafficSense.Clearance + .1f ), new( -10, 0 ) ) == Vector2.Zero &&
            TrafficSense.Pass( new( -10, 0 ), new( -10, 0 ) ) == Vector2.Zero &&
            TrafficSense.Pass( new( 10 * (TrafficSense.Horizon + 1), 0 ), new( -10, 0 ) ) == Vector2.Zero,
            "a close pass asks each ship to fly sideways, opposite ways, and a clear, past or distant one asks for none" );

        const float Limit = 40;
        var attitude = AttitudeTuning.Current;
        var flight = new SquadFlight( .05f, 26, .09f, .088f, new FlightStats( 20, Limit, 1, 100 ), attitude.SpinRate, attitude.SpinAcceleration );
        // Two campaign ships of different squads flying straight at each other's starting points.
        (float Closest, float WorstBurn) Meet( bool aware ) {
            var store = new ShipStore( 2, refits: false );
            var grid = new SpatialGrid( 2, 120, ShipMotionSystem.AvoidRadius );
            var clearance = new BodyClearance( 1, _ => BodyClass.Star, _ => 0 );
            var bodies = new BodyStore( 1 );
            bodies.Poses[0] = bodies.PreviousPoses[0] = new( new WorldPoint( 5000, 0 ), 1 );
            clearance.Rebuild( bodies, (float)FleetSimulation.StepSeconds );
            var sense = aware ? new TrafficSense( 2, 120 ) : null;
            var motion = new ShipMotionSystem( store, grid, new ConstantField( Vector2.Zero ), clearance, 2, 2, sense );
            for ( int ship = 0; ship < 2; ++ship ) {
                store.Positions[ship] = new( ship == 0 ? -40 : 40, 0 );
                store.Velocities[ship] = new( ship == 0 ? 18 : -18, 0 );
                store.Headings[ship] = new( ship == 0 ? 1 : -1, 0 );
                store.Hull[ship] = 1;
                store.SquadOf[ship] = ship;
            }
            float closest = float.MaxValue, worst = 0;
            for ( int tick = 0; tick < 400; ++tick ) {
                grid.Clear( );
                for ( int ship = 1; ship >= 0; --ship ) grid.Insert( ship, store.Positions[ship] );
                sense?.Capture( store, 2 );
                motion.BeginPlanning( 2 );
                Span<Vector2> before = [store.Velocities[0], store.Velocities[1]];
                for ( int ship = 0; ship < 2; ++ship ) {
                    store.PreviousPositions[ship] = store.Positions[ship];
                    motion.SetFlight( ship, flight );
                    ref var plan = ref motion.Plan( ship );
                    plan.Squad = ship;
                    plan.Mode = MotionMode.Steer;
                    plan.Goal = new( ship == 0 ? 40 : -40, 0 );
                    plan.Aim = Vector2.UnitX;
                }
                motion.Run( InlineWorkScheduler.Instance );
                for ( int ship = 0; ship < 2; ++ship )
                    worst = MathF.Max( worst, (store.Velocities[ship] - before[ship]).Length( ) / (float)FleetSimulation.StepSeconds );
                closest = MathF.Min( closest, WorldPoint.Distance( store.Positions[0], store.Positions[1] ) );
            }
            return (closest, worst);
        }
        var blind = Meet( aware: false );
        var aware = Meet( aware: true );
        Require( blind.Closest < 1 && aware.Closest > ShipMotionSystem.AvoidRadius && aware.WorstBurn <= Limit * 1.0001f && blind.WorstBurn <= Limit * 1.0001f,
            "two ships flying head-on see each other coming and burn aside to pass clear, within their engines, where blind ones collide" );

        // One ship holding a point under gravity, and one told to turn back. Hovering takes a steady burn, gravity stronger
        // than the drive pulls a ship away however it burns, and turning back is a burn the ship has to turn to face.
        (WorldPoint End, float Thrust, float WorstBurn, float WorstTurn, float WorstSpinChange) Hold( Vector2 gravity, Vector2 velocity, WorldPoint goal, int ticks = 600 ) {
            var store = new ShipStore( 1, refits: false );
            var grid = new SpatialGrid( 1, 120, ShipMotionSystem.AvoidRadius );
            var clearance = new BodyClearance( 1, _ => BodyClass.Star, _ => 0 );
            var bodies = new BodyStore( 1 );
            bodies.Poses[0] = bodies.PreviousPoses[0] = new( new WorldPoint( 5000, 0 ), 1 );
            clearance.Rebuild( bodies, (float)FleetSimulation.StepSeconds );
            var motion = new ShipMotionSystem( store, grid, new ConstantField( gravity ), clearance, 1, 1, new TrafficSense( 1, 120 ) );
            store.Velocities[0] = velocity;
            store.Headings[0] = Vector2.UnitX;
            store.Hull[0] = 1;
            float worstBurn = 0, worstTurn = 0, worstSpinChange = 0, lastTurn = 0;
            for ( int tick = 0; tick < ticks; ++tick ) {
                motion.BeginPlanning( 1 );
                motion.SetFlight( 0, flight );
                ref var plan = ref motion.Plan( 0 );
                plan.Mode = MotionMode.Steer;
                plan.Goal = goal;
                plan.Aim = Vector2.UnitX;
                store.PreviousPositions[0] = store.Positions[0];
                var before = store.Velocities[0];
                var heading = store.Headings[0];
                motion.Run( InlineWorkScheduler.Instance );
                float dt = (float)FleetSimulation.StepSeconds;
                worstBurn = MathF.Max( worstBurn, (store.Velocities[0] - before - gravity * dt).Length( ) / dt );
                float turn = Steering.SignedAngle( heading, store.Headings[0] );
                worstTurn = MathF.Max( worstTurn, MathF.Abs( turn ) );
                worstSpinChange = MathF.Max( worstSpinChange, MathF.Abs( turn - lastTurn ) );
                lastTurn = turn;
            }
            return (store.Positions[0], store.Thrust[0], worstBurn, worstTurn, worstSpinChange);
        }
        float dt = (float)FleetSimulation.StepSeconds;
        var hover = Hold( new( 0, -15 ), Vector2.Zero, default );
        var falling = Hold( new( 0, -60 ), Vector2.Zero, default );
        // Turning back takes a while: the hull swings round at its spin rate before its main drive bears.
        var reverse = Hold( Vector2.Zero, new( 20, 0 ), new( -30, 0 ), ticks: 900 );
        Require( WorldPoint.Distance( hover.End, default ) < .5f && hover.Thrust > .2f && hover.WorstBurn <= Limit * 1.0001f &&
            falling.End.Y < -50 && falling.WorstBurn <= Limit * 1.0001f &&
            WorldPoint.Distance( reverse.End, new WorldPoint( -30, 0 ) ) < .5f && reverse.WorstBurn <= Limit * 1.0001f &&
            reverse.WorstTurn <= attitude.SpinRate * dt * 1.001f && reverse.WorstSpinChange <= attitude.SpinAcceleration * dt * dt * 1.001f,
            "a campaign ship holds a point by burning against gravity, cannot hover in a pull stronger than its drive, and turns back within its thrust, spin rate and spin acceleration" );
    }

    private sealed class FixedMotionField : IMotionField {
        public Vector2 GravityAt( WorldPoint position ) => -position.ToVector2( ) * .001f;
        public float InterceptPace( float distance ) => Math.Clamp( distance / 50, 1, 4 );
    }

    private readonly record struct SquareJob( int[] Output ) : IBatchJob {
        public void Execute( WorkRange range ) {
            for ( int i = range.Start; i < range.End; ++i ) Output[i] = unchecked(i * i + 7);
        }
    }

    private readonly record struct DoubleJob( int[] Input, int[] Output ) : IBatchJob {
        public void Execute( WorkRange range ) {
            for ( int i = range.Start; i < range.End; ++i ) Output[i] = Input[i] * 2;
        }
    }

    private readonly record struct ThrowingJob( int At ) : IBatchJob {
        public void Execute( WorkRange range ) {
            if ( range.Start <= At && At < range.End ) throw new InvalidOperationException( "job failure" );
        }
    }

    private static void VerifyWorkScheduler( ) {
        const int Count = 20_000;
        var threaded = new ThreadPoolWorkScheduler( 4 );
        int[] inline = new int[Count], parallel = new int[Count];
        InlineWorkScheduler.Instance.Run( new SquareJob( inline ), Count, 257 );
        threaded.Run( new SquareJob( parallel ), Count, 257 );
        Require( inline.AsSpan( ).SequenceEqual( parallel ) && inline[Count - 1] == unchecked((Count - 1) * (Count - 1) + 7),
            "threaded batch jobs write the same elements as the inline scheduler" );
        int batches = WorkSchedulerExtensions.BatchCount( Count, 257 );
        var last = WorkSchedulerExtensions.Batch( batches - 1, Count, 257 );
        Require( batches == 78 && last.End == Count && last.Count == Count - 77 * 257 && WorkSchedulerExtensions.BatchCount( 0, 64 ) == 0,
            "batches are fixed by count and size alone, so every machine splits work the same way" );
        var extreme = WorkSchedulerExtensions.Batch( 1, int.MaxValue, int.MaxValue - 1 );
        Require( WorkSchedulerExtensions.BatchCount( int.MaxValue, 2 ) == 1_073_741_824 &&
            extreme.Start == int.MaxValue - 1 && extreme.End == int.MaxValue && extreme.Count == 1,
            "batch partition arithmetic does not overflow" );
        bool badSize = false, badCount = false, badIndex = false;
        try { WorkSchedulerExtensions.BatchCount( 1, 0 ); } catch ( ArgumentOutOfRangeException ) { badSize = true; }
        try { WorkSchedulerExtensions.BatchCount( -1, 1 ); } catch ( ArgumentOutOfRangeException ) { badCount = true; }
        try { WorkSchedulerExtensions.Batch( 2, 2, 1 ); } catch ( ArgumentOutOfRangeException ) { badIndex = true; }
        Require( badSize && badCount && badIndex, "invalid workload partitions are rejected" );
        int[] untouched = new int[4];
        var failed = new WorkHandle( Task.FromException( new InvalidOperationException( "dependency failed" ) ) );
        bool dependencyFailed = false;
        try { threaded.Complete( threaded.Schedule( new SquareJob( untouched ), 4, 1, failed ) ); }
        catch ( InvalidOperationException error ) when ( error.Message == "dependency failed" ) { dependencyFailed = true; }
        Require( dependencyFailed && untouched.All( value => value == 0 ), "failed dependencies prevent dependent work" );
        int[] source = new int[Count], doubled = new int[Count];
        var first = threaded.Schedule( new SquareJob( source ), Count, 64 );
        threaded.Complete( threaded.Schedule( new DoubleJob( source, doubled ), Count, 64, first ) );
        bool ordered = true;
        for ( int i = 0; i < Count; ++i ) ordered &= doubled[i] == inline[i] * 2;
        Require( ordered, "a job scheduled after another sees everything the first one wrote" );
        bool surfaced = false;
        try { threaded.Complete( threaded.Schedule( new ThrowingJob( 12_345 ), Count, 100 ) ); }
        catch ( InvalidOperationException error ) when ( error.Message == "job failure" ) { surfaced = true; }
        bool inlineSurfaced = false;
        try { InlineWorkScheduler.Instance.Run( new ThrowingJob( 3 ), 10, 4 ); }
        catch ( InvalidOperationException error ) when ( error.Message == "job failure" ) { inlineSurfaced = true; }
        Require( surfaced && inlineSurfaced, "a failing job rethrows its own exception where its work is completed" );

        // Route planning reads body poses through the scheduler; a threaded system plots the same route bit for bit.
        static WorldPoint[] Route( IWorkScheduler scheduler ) {
            var crossing = new FleetSimulation( 3, 37, battle: true, frontier: true ) { Scheduler = scheduler };
            var sunward = crossing.Bodies[FleetSimulation.Homeworld].Center;
            var route = new WorldPoint[129];
            for ( int squad = 0; squad < crossing.SquadCount; ++squad )
                if ( crossing.ShipCount( squad ) > 0 && crossing.Move( new FleetSelection( squad ), -sunward.ToVector2( ) * .9f ) ) {
                    crossing.CopyRoute( new FleetSelection( squad ), route, out _ );
                    break;
                }
            return route;
        }
        var reference = Route( InlineWorkScheduler.Instance );
        Require( reference[^1] != default && reference.AsSpan( ).SequenceEqual( Route( threaded ) ),
            "a system on the threaded scheduler plots the same route around the Sun as one run inline" );

        // Ship motion runs in batches on the scheduler. Formation steering, coasts and combat intercepts must land on the
        // same state bit for bit whether the batches run inline or across worker threads.
        Require( Replay( 37, 0, threaded ) == Replay( 37, 0 ), "the fleet replay matches on the threaded scheduler" );
        static ulong Skirmish( IWorkScheduler scheduler ) {
            var fleet = new FleetSimulation( 1025, 37, battle: true ) { Scheduler = scheduler };
            var selection = new CommandSelection( fleet.Capacity );
            selection.All( fleet );
            selection.Issue( fleet, fleet.Site, hostile: 600 );
            for ( int i = 0; i < 900; ++i ) fleet.Step( );
            Require( fleet.ShotsFired > 0, "the skirmish fixture fights" );
            return fleet.StateHash( );
        }
        Require( Skirmish( threaded ) == Skirmish( InlineWorkScheduler.Instance ), "a skirmish matches on the threaded scheduler" );
        static ulong Raid( IWorkScheduler scheduler ) {
            const int body = 2;
            var fleet = new FleetSimulation( 3, 37, battle: true, frontier: true ) { Scheduler = scheduler };
            fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
            Require( fleet.BeginSurvey( new( 0 ), body ), "raid fixture surveys a prospect" );
            AdvanceSurvey( fleet, body, "raid fixture survey completes" );
            Require( fleet.BuildFacility( body, PlanetFacility.Skimmer, new( 1 ) ), "raid fixture opens a trade route" );
            AdvanceUntil( fleet, () => fleet.PiracyCycles > 0, "raid fixture draws raiders", Voyage( fleet, new( 1 ) ) + 9000 );
            return fleet.StateHash( );
        }
        Require( Raid( threaded ) == Raid( InlineWorkScheduler.Instance ), "a frontier raid matches on the threaded scheduler" );

        // The integrator alone, with every motion mode mixed through the same batches: steering with crowded separation,
        // coasts and gravity intercepts, all dodging each other's traffic. A fixed field stands in for the solar system, and a drifting planet in the middle
        // of the crowd makes every mode steer around it or be held outside it.
        static double[] Integrate( IWorkScheduler scheduler ) {
            const int ships = 3000, squads = 3;
            var store = new ShipStore( ships, refits: false );
            var grid = new SpatialGrid( ships, 120, ShipMotionSystem.AvoidRadius );
            var bodies = new BodyStore( 2 );
            var clearance = new BodyClearance( 2, body => body == 0 ? BodyClass.Star : BodyClass.Terrestrial, _ => 0 );
            var sense = new TrafficSense( ships, 120 );
            var motion = new ShipMotionSystem( store, grid, new FixedMotionField( ), clearance, ships, squads, sense );
            for ( int ship = 0; ship < ships; ++ship ) {
                store.Positions[ship] = new( (ship * 37 % 160 - 80) * .5f, (ship * 91 % 160 - 80) * .5f );
                store.Velocities[ship] = new( ship % 7 - 3, ship % 5 - 2 );
                store.Headings[ship] = Vector2.UnitX;
                store.Hull[ship] = (byte)(ship % 11 == 0 ? 0 : 1);
                store.SquadOf[ship] = ship % squads;
            }
            for ( int tick = 0; tick < 40; ++tick ) {
                bodies.Poses.CopyTo( bodies.PreviousPoses, 0 );
                bodies.Poses[0] = new( new WorldPoint( 400, 0 ), 20 );
                bodies.Poses[1] = new( new WorldPoint( tick * .05, -4 ), 9 );
                if ( tick == 0 ) bodies.Poses.CopyTo( bodies.PreviousPoses, 0 );
                clearance.Rebuild( bodies, (float)FleetSimulation.StepSeconds );
                grid.Clear( );
                for ( int ship = ships - 1; ship >= 0; --ship )
                    if ( store.Hull[ship] > 0 ) grid.Insert( ship, store.Positions[ship] );
                sense.Capture( store, ships );
                motion.BeginPlanning( ships );
                for ( int squad = 0; squad < squads; ++squad )
                    motion.SetFlight( squad, new SquadFlight( .05f, 30 + squad, .09f, .088f, new FlightStats( 20 + squad, 40, 1, 100 ) ) );
                for ( int ship = 0; ship < ships; ++ship ) {
                    if ( store.Hull[ship] == 0 ) continue;
                    store.PreviousPositions[ship] = store.Positions[ship];
                    ref var plan = ref motion.Plan( ship );
                    plan.Squad = ship % squads;
                    plan.Mode = (MotionMode)(1 + ship % 3);
                    plan.Goal = new( MathF.Cos( ship + tick * .1f ) * 30, MathF.Sin( ship ) * 30 );
                    plan.Aim = Vector2.UnitY;
                    plan.ContactVelocity = new( 1, -1 );
                }
                motion.Run( scheduler );
                float hull = BodyClearance.HullRadius( bodies.Poses[1].Radius ) - .001f;
                for ( int ship = 0; ship < ships; ++ship )
                    Require( store.Hull[ship] == 0 || WorldPoint.Distance( store.Positions[ship], bodies.Poses[1].Center ) >= hull,
                        "no ship ends a tick inside a planet, whatever its motion mode" );
            }
            var state = new double[ships * 7];
            for ( int ship = 0; ship < ships; ++ship ) {
                int at = ship * 7;
                (state[at], state[at + 1]) = (store.Positions[ship].X, store.Positions[ship].Y);
                (state[at + 2], state[at + 3]) = (store.Velocities[ship].X, store.Velocities[ship].Y);
                (state[at + 4], state[at + 5]) = (store.Headings[ship].X, store.Headings[ship].Y);
                state[at + 6] = store.Thrust[ship];
            }
            return state;
        }
        var integrated = Integrate( InlineWorkScheduler.Instance );
        Require( integrated.AsSpan( ).SequenceEqual( Integrate( threaded ) ) && integrated[0] == -40 && integrated[2] == -3 && integrated[7] != -21.5f,
            "steering, coasts and intercepts integrate to the same bits on the threaded scheduler, and dead ships stay put" );
    }

    // The live camera aims at what a ship attends to: parked at Earth it rides behind the ship with Earth beyond it, it
    // eases to a new subject, it holds a steady view of a fast orbit, and worlds hide the ships behind them.

    // Bloom, the Sun and drive plumes take their strengths from glow.json, turned up from the old look, and the plume
    // strengths reach the thruster shader whatever the machine's number format.
    // The galaxy map in three dimensions: stars off the plane, a camera that turns and tilts, flights between the stars
    // always on the chart, and stars still pickable at the starting tilt.
    private static void VerifyGalaxyChart( ) {
        var chart = GalaxyChart.Current;
        int off = 0;
        bool within = true;
        foreach ( var star in chart.Stars ) {
            if ( MathF.Abs( star.Y ) > chart.HeightSpread / 4 ) ++off;
            within &= MathF.Abs( star.Y ) <= chart.HeightSpread + 1e-5f;
        }
        Require( chart.Stars.Length == CelestialSystem.SystemCount && chart.Stars[0].Y == 0 && within && off >= CelestialSystem.SystemCount / 4 &&
            chart.TiltDegrees is > 20 and < 90 && chart.Stars[5].X == CelestialSystem.MapPositions[5].X && chart.Stars[5].Z == CelestialSystem.MapPositions[5].Y,
            $"galaxy.json lifts {off} of {chart.Stars.Length} stars off the plane at their chart places, Sol on it, seen from {chart.TiltDegrees} degrees" );

        // Proxima is the nearest star to Sol, in three dimensions, on the chart as in the sky.
        float proxima = Vector3.Distance( chart.Stars[0], chart.Stars[FleetSimulation.Proxima] );
        int nearer = Enumerable.Range( 2, chart.Stars.Length - 2 ).Count( star => Vector3.Distance( chart.Stars[0], chart.Stars[star] ) <= proxima );
        Require( nearer == 0, $"no star sits nearer to Sol than Proxima ({nearer} do)" );

        // A star above the plane draws above its foot; seen straight down it sits on it, as the flat map drew it.
        int high = Array.FindIndex( chart.Stars, star => star.Y > chart.HeightSpread / 2 );
        var view = GalaxyView.Overview;
        var top = chart.Project( chart.Stars[high], view ).Offset;
        var foot = chart.Project( chart.Foot( high ), view ).Offset;
        var down = view with { Tilt = 90 - chart.TiltDegrees };
        var flat = chart.Project( chart.Foot( high ), down ).Offset;
        var plain = CelestialSystem.MapPositions[high] - new Vector2( .5f );
        Require( top.Y < foot.Y - .005f && MathF.Abs( top.X - foot.X ) < .01f && Vector2.Distance( flat, plain ) < .02f * plain.Length( ) + 1e-4f,
            $"a star above the plane draws above its foot, and straight down the chart is the flat map ({top}, {foot}, {flat} vs {plain})" );

        // Turning moves the stars; zooming back out keeps the turn; the tilt stops at its limits; Home resets it all.
        var turned = view.Turn( new( .5f, 0 ) );
        var spun = chart.Project( high, turned ).Offset;
        var tilted = view.Turn( new( 0, -10 ) );
        var zoomed = turned.ZoomAt( new( .4f, .6f ), 2 ).ZoomAt( new( .4f, .6f ), .3f );
        Require( MathF.Abs( turned.Yaw - MathF.PI / 2 ) < 1e-4f && Vector2.Distance( spun, top ) > .02f &&
            MathF.Abs( chart.Pitch( tilted ) - MathF.PI / 2 ) < 1e-5f && MathF.Abs( chart.Pitch( view.Turn( new( 0, 10 ) ) ) - chart.MinTiltDegrees * MathF.PI / 180 ) < 1e-5f &&
            zoomed.Zoom == 1 && zoomed.Yaw == turned.Yaw && turned.Pan( new( .1f, .1f ) ).Yaw == turned.Yaw && GalaxyView.Overview.Yaw == 0,
            $"the chart turns and tilts within galaxy.json's limits and keeps its turn through zoom and pan ({turned.Yaw}, {chart.Pitch( tilted )})" );

        // Flights between the stars are on the chart wherever they are, on or off the picked route.
        const int width = 1280, height = 800;
        var area = FleetHud.GalaxyAreaPixel( width, height, true );
        FleetTransit Flight( int source, int destination ) => new( source, destination, 1000, 3000, [], false );
        bool shown = true;
        foreach ( var flight in new[] { Flight( 7, 40 ), Flight( 3, 90 ), Flight( 0, 1 ) } ) {
            var start = FleetHud.GalaxyTransitPixel( flight, 1000, width, height );
            var middle = FleetHud.GalaxyTransitPixel( flight, 2000, width, height );
            var source = FleetHud.GalaxyNodePixel( flight.Source, width, height, true );
            var destination = FleetHud.GalaxyNodePixel( flight.Destination, width, height, true );
            shown &= Vector2.Distance( start, source ) < 1 && Vector2.Distance( FleetHud.GalaxyTransitPixel( flight, 9000, width, height ), destination ) < 1 &&
                Vector2.Distance( middle, (source + destination) / 2 ) < .08f * Vector2.Distance( source, destination ) + 2 &&
                middle.X > area.X && middle.X < area.X + area.Z && middle.Y > area.Y && middle.Y < area.Y + area.W;
        }
        Require( shown && FleetHud.TransitProgress( Flight( 7, 40 ), 1500 ) == .25f,
            "every flight between the stars has its place on the chart, from its source to its destination" );

        // Zoomed in, a far star's worlds are worked out at the campaign's date from their orbits alone, with no system
        // loaded or stepped: a quarter of the inner world's year moves it round its star.
        const int far = 40;
        var zoom = GalaxyView.Overview.ZoomAt( new( .5f ), 2 );
        Span<Vector2> now = stackalloc Vector2[3], later = stackalloc Vector2[3];
        int quarter = (int)(Exoplanets.Get( far ).InnerPeriod / 4 * SolarCatalog.TicksPerDay);
        FleetHud.GalaxyOrreryPixels( far, 0, width, height, zoom, now );
        FleetHud.GalaxyOrreryPixels( far, quarter, width, height, zoom, later );
        var sun = FleetHud.GalaxyNodePixel( far, width, height, true, zoom );
        Require( Vector2.Distance( now[0], later[0] ) > 4 && Vector2.Distance( now[0], sun ) is > 2 and < 80 && Vector2.Distance( now[1], sun ) < 120,
            $"a far star's worlds sit round it at the campaign's date and move with it ({now[0]} to {later[0]} about {sun})" );

        int pickable = 0;
        var route = new GalaxyRoute( 0, 0, "", null, 0 );
        var hulls = new int[CelestialSystem.SystemCount];
        for ( int i = 0; i < CelestialSystem.SystemCount; ++i )
            if ( FleetHud.HitGalaxy( FleetHud.GalaxyNodePixel( i, width, height, true ), width, height, true, hulls, route ) == new GalaxyHit( GalaxyAction.Star, i ) ) ++pickable;
        Require( pickable >= CelestialSystem.SystemCount * 9 / 10, $"stars stay pickable at the starting tilt ({pickable} of {CelestialSystem.SystemCount})" );

        // A pack can place a system by its slug; an unknown slug is refused.
        var rows = JsonDocument.Parse( """{"chart":[{"id":"tilt","value":40},{"id":"tilt-min","value":20},{"id":"tilt-max","value":90},{"id":"camera-distance","value":3},{"id":"height-spread","value":0.05},{"id":"ring-spacing","value":0.1}]}""" ).RootElement;
        var placed = GalaxyChart.Parse( rows, JsonDocument.Parse( """{"stars":[{"id":"proxima","x":0.3,"y":0.7,"height":-0.02}]}""" ).RootElement );
        bool refused = false;
        try { GalaxyChart.Parse( rows, JsonDocument.Parse( """{"stars":[{"id":"nowhere","x":0.3,"y":0.7,"height":0}]}""" ).RootElement ); }
        catch ( InvalidDataException ) { refused = true; }
        Require( placed.Stars[FleetSimulation.Proxima] == new Vector3( .3f, -.02f, .7f ) && placed.TiltDegrees == 40 && refused,
            "galaxy.json can place a system by its slug and refuses one it doesn't know" );
        Console.WriteLine( $"PASS: 3D galaxy chart ({off} stars off the plane, {pickable} of {CelestialSystem.SystemCount} pickable at {chart.TiltDegrees} degrees)." );
    }

    private static void VerifyGlowTuning( ) {
        var glow = GlowTuning.Current;
        Require( glow.BloomNear > .34f && glow.BloomWide > .77f && glow.BloomStar > 1 && glow.SunGain > 1 &&
                 glow.PlumeLength > 1 && glow.PlumeCore > 1 && glow.PlumeHalo > 1 && glow.PlumeSparks > 1,
            $"glow.json turns bloom, the Sun and plumes up from the old look ({glow})" );
        bool rejected = false;
        try { GlowTuning.Parse( JsonDocument.Parse( """{"glow":[{"id":"bloom-near","value":0.5}]}""" ).RootElement ); }
        catch ( InvalidDataException ) { rejected = true; }
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        string source;
        try {
            System.Globalization.CultureInfo.CurrentCulture = new( "de-DE" );
            source = FleetDraw.ThrusterShader;
        } finally { System.Globalization.CultureInfo.CurrentCulture = culture; }
        string plume = FormattableString.Invariant( $"float3({glow.PlumeLength:0.0###},{glow.PlumeCore:0.0###},{glow.PlumeHalo:0.0###})" );
        Require( rejected && source.Contains( plume ) && source.Contains( "Plume.x" ),
            $"glow.json needs every row, and the plume strengths compile into the thruster shader as {plume}" );
    }

    private static void VerifyShipCamera( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "lunar-larder" ) );
        fleet.Step( );
        int squad = fleet.FirstPlayerSquad( ), ship = -1;
        for ( int i = 0; i < fleet.Count && ship < 0; ++i ) if ( fleet.Alive( i ) && fleet.SquadronOf( i ) == squad ) ship = i;
        Require( ship >= 0, "the scenario starts with a player ship" );
        var (body, contact) = fleet.CameraSubject( ship );
        Require( body == FleetSimulation.Homeworld && contact < 0, $"a ship parked at Earth points its camera at Earth ({body}, {contact})" );
        var unit = new FleetSelection( squad, ship );
        const int width = 320, height = 180;
        const float frame = 1 / 60f, aspect = (float)width / height;
        var camera = new ShipCamera( );
        var shot = ShipFeed.Shot( fleet, unit, 1, 1 );
        var view = camera.Update( shot, frame, aspect );
        var pixel = view.ProjectBody( shot.Ship, 0, width, height );
        var disc = view.ProjectBody( shot.Subject!.Value, shot.SubjectRadius, width, height );
        float reach = MathF.Max( 0, MathF.Max( MathF.Abs( disc.X - width / 2f ) - width / 2f, MathF.Abs( disc.Y - height / 2f ) - height / 2f ) );
        Require( view.Mode == ShipCameraMode.Chase && pixel.X is > 0 and < width && pixel.Y is > height / 2f and < height &&
                 disc.Y < pixel.Y && reach < disc.Z && view.PixelsPerKm( 4.3f * shot.Radius, height ) * shot.Radius > 20,
            $"the camera rides behind the ship, the hull low and large in frame with Earth beyond it (ship {pixel}, Earth {disc})" );

        // Turning to Mars eases round over a second or so instead of cutting, and ends on Mars ahead.
        int mars = SolarCatalog.Find( "mars" );
        var marsPose = fleet.VisualBody( mars, 1 );
        var toMars = shot with { Subject = marsPose.Center, SubjectRadius = marsPose.Radius, Key = mars };
        float steepest = 0;
        var forward = view.Forward;
        int frames = 0;
        do {
            view = camera.Update( toMars, frame, aspect );
            steepest = MathF.Max( steepest, MathF.Acos( Math.Clamp( Vector3.Dot( forward, view.Forward ), -1, 1 ) ) );
            forward = view.Forward;
        } while ( camera.Blending && ++frames < 600 );
        disc = view.ProjectBody( marsPose.Center, marsPose.Radius, width, height );
        Require( frames > 45 && steepest < 6 * MathF.PI / 180 && MathF.Abs( disc.X - width / 2f ) < 2 && MathF.Abs( disc.Y - height / 2f ) < 2,
            $"a new subject eases in over {frames} frames, at most {steepest * 180 / MathF.PI:0.0} degrees a frame, and ends centred ({disc})" );

        var live = new ShipCamera( );
        var lookAhead = shot with { Subject = shot.Ship + new Vector3( 1e6f, 0, 0 ), Key = 200 };
        var lookBack = lookAhead with { Subject = shot.Ship + new Vector3( -1e6f, 0, 0 ), Key = 201 };
        var liveView = live.Update( lookAhead, frame, aspect, keepShipInFrame: true );
        for ( int i = 0; i < 160; ++i ) {
            var moving = lookBack with { Ship = lookBack.Ship + new Vector3( i * shot.Radius * 25, 0, 0 ) };
            var nextView = live.Update( moving, frame, aspect, keepShipInFrame: true );
            var hull = nextView.ProjectBody( moving.Ship, moving.Radius, width, height );
            Require( hull.W is >= 0 and <= 1 && hull.X > 0 && hull.X < width && hull.Y > 0 && hull.Y < height &&
                     Vector3.Dot( liveView.Forward, nextView.Forward ) > .99f,
                "the live camera keeps the moving ship in frame through a gradual 180-degree target change" );
            liveView = nextView;
        }
        Require( Vector3.Dot( liveView.Forward, -Vector3.UnitX ) > .99f, "the live camera settles onto the new target" );

        // Within one shot a sudden swing (a ship in open space turning hard for a burn) springs across instead of
        // cutting: no frame moves the eye more than a fraction of the whole swing, and it comes to rest dead behind.
        var open = shot with { Subject = null, SubjectRadius = 0, Key = -1, Heading = Vector2.UnitX };
        frames = 0;
        do view = camera.Update( open, frame, aspect ); while ( camera.Blending && ++frames < 600 );
        var flipped = open with { Heading = Vector2.UnitY };
        var start = view.Eye;
        float widest = 0, swing = 0;
        steepest = 0;
        forward = view.Forward;
        for ( int i = 0; i < 180; ++i ) {
            var before = view.Eye;
            view = camera.Update( flipped, frame, aspect );
            widest = MathF.Max( widest, WorldPoint.Delta( view.Eye, before ).Length( ) );
            swing = MathF.Max( swing, WorldPoint.Delta( view.Eye, start ).Length( ) );
            steepest = MathF.Max( steepest, MathF.Acos( Math.Clamp( Vector3.Dot( forward, view.Forward ), -1, 1 ) ) );
            forward = view.Forward;
        }
        var rested = view.Eye;
        view = camera.Update( flipped, frame, aspect );
        float ahead = Vector3.Dot( view.Forward, new Vector3( 0, 0, 1 ) );
        Require( swing > shot.Radius && widest < swing * .12f && steepest < 6 * MathF.PI / 180 && ahead > .9f &&
                 WorldPoint.Delta( view.Eye, rested ).Length( ) < swing * 1e-3f,
            $"a hard turn springs the eye across {swing:0.###} km in steps of at most {widest:0.###} km and {steepest * 180 / MathF.PI:0.0} degrees, then rests behind the ship (ahead {ahead:0.00})" );

        // A ship whipping round Earth at warp no longer spins the view like a turntable: the camera stands off above the
        // sunlit side and holds still while the ship circles.
        var earth = fleet.VisualBody( FleetSimulation.Homeworld, 1 );
        camera = new ShipCamera( );
        float calmest = 0;
        bool inFrame = true;
        for ( int i = 0; i < 240; ++i ) {
            float angle = i * .7f;
            var place = earth.Center + new Vector3( MathF.Cos( angle ), MathF.Sin( angle ), .1f ) * (earth.Radius * 1.1f);
            var orbiting = shot with { Ship = place, Subject = earth.Center, SubjectRadius = earth.Radius, Key = FleetSimulation.Homeworld };
            var before = view.Forward;
            view = camera.Update( orbiting, frame, aspect );
            if ( i < 150 ) continue;
            calmest = MathF.Max( calmest, MathF.Acos( Math.Clamp( Vector3.Dot( before, view.Forward ), -1, 1 ) ) );
            var at = view.ProjectBody( place, 0, width, height );
            inFrame &= at.X is > 0 and < width && at.Y is > 0 and < height;
        }
        disc = view.ProjectBody( earth.Center, earth.Radius, width, height );
        Require( view.Mode == ShipCameraMode.Orbit && calmest < .002f && inFrame && MathF.Abs( disc.X - width / 2f ) < 2 &&
                 disc.Z > height / 6f && disc.Z < height / 2f,
            $"a fast orbit holds a steady whole-world view with the ship in frame (turn {calmest}, Earth {disc}, mode {view.Mode})" );

        // Earth hides a ship on its far side and not one in front of it, so ships never show through a world.
        var away = Vector3.Normalize( WorldPoint.Delta( earth.Center, view.Eye ) );
        Require( ShipFeed.Hidden( fleet, view, earth.Center + away * (earth.Radius * 1.5f), 1 ) &&
                 !ShipFeed.Hidden( fleet, view, earth.Center + away * (earth.Radius * -1.5f), 1 ),
            "a world hides the ships behind it from the camera and not the ones before it" );

        // The camera and the scope stack in the bottom-right corner and fold to their title bars from the button there.
        var panels = new HudPanels { FeedsShown = true };
        foreach ( var (w, h) in new[] { (1920, 1080), (3840, 2160) } ) {
            float at = HudCanvas.ScaleFor( w, h );
            panels.CameraCollapsed = panels.ScopeCollapsed = false;
            var (cameraPanel, scopePanel) = FleetHud.FeedPanelsForTest( w, h, panels );
            Require( cameraPanel.Y + cameraPanel.W <= h / at - 64 && scopePanel.Y + scopePanel.W <= cameraPanel.Y && cameraPanel.W > 100,
                $"the camera sits at the bottom right with the scope above it at {w}x{h}" );
            var fold = new Vector2( cameraPanel.X + cameraPanel.Z - 10, cameraPanel.Y + 10 ) * at;
            Require( FleetHud.Hit( fold, w, h, fleet, -1, panels, hasSelection: true ) == new HudHit( HudAction.ToggleFeed, 0 ),
                $"the camera's title bar button folds it at {w}x{h}" );
            panels.CameraCollapsed = true;
            var folded = FleetHud.FeedPanelsForTest( w, h, panels );
            Require( folded.Camera.W == 21 && FleetHud.ObservationBox( w, h, panels ).Z == 0 && folded.Scope.W >= 142,
                $"a folded camera keeps its bar only and gives the scope room at {w}x{h}" );
            var scopeFold = new Vector2( folded.Scope.X + folded.Scope.Z - 10, folded.Scope.Y + 10 ) * at;
            Require( FleetHud.Hit( scopeFold, w, h, fleet, -1, panels, hasSelection: true ) == new HudHit( HudAction.ToggleFeed, 1 ),
                $"the scope's title bar button folds it at {w}x{h}" );
        }
    }

    private static void VerifySystemCamera( ) {
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        var camera = new SystemCamera( fleet );
        var limits = CameraLimits.Current;
        var home = fleet.Bodies[FleetSimulation.Homeworld].Center;
        Require( camera.TrackedBody == FleetSimulation.Homeworld && camera.Focus == home && camera.ViewFocus == home &&
            camera.Zoom == SystemCamera.DefaultZoom( fleet ) && camera.Tilt == limits.TiltDefault,
            "the solar camera starts on the homeworld at the default zoom and tilt" );
        camera.Orbit( 0, 1e6f );
        float steepest = camera.Tilt;
        camera.Orbit( 0, -1e6f );
        Require( steepest == limits.TiltMax && camera.Tilt == limits.TiltMin, "a tilt drag stops at the limits in camera.json" );
        camera.LookAt( fleet, new( float.NaN, 0 ) );
        bool recovered = camera.Focus == home && !camera.Tracking;
        // At true scale the chart itself runs past a billion kilometres, so the far point is a few charts out.
        camera.LookAt( fleet, new( fleet.NavigationRadius * 4, -fleet.NavigationRadius * 4 ) );
        Require( recovered && camera.Focus == new WorldPoint( fleet.NavigationRadius, -fleet.NavigationRadius ),
            "looking at an invalid point returns home and a far point stays inside the chart" );
        camera.LookAt( fleet, home );
        camera.ZoomBy( fleet, 1000, null );
        float closest = camera.Zoom;
        camera.ZoomBy( fleet, -1000, null );
        Require( closest == SystemCamera.ClosestZoom( fleet ) && camera.Zoom == SystemCamera.OverviewZoom( fleet ),
            "wheel zoom stays between the closest view and the whole chart" );
        camera.Update( fleet, 1, 10 );
        float before = MathF.Max( camera.ViewZoom, camera.ViewLift );
        var cursor = home + new Vector2( 50, 0 );
        camera.ZoomBy( fleet, 1, cursor );
        float kept = 1 - camera.Zoom / before;
        Require( WorldPoint.Distance( camera.Focus, home + (cursor - home) * kept ) < 1e-3f,
            "zooming without a target keeps the point under the cursor in place" );
        camera.LookAt( fleet, home + new Vector2( 400, 0 ) );
        for ( int i = 0; i < 120; ++i ) camera.Update( fleet, 1, .05f );
        var frame = camera.Frame( fleet.BoardRadius, 16f / 9 );
        var local = frame.Local( camera.ViewFocus );
        var center = Vector4.Transform( new Vector4( local.X, 0, local.Y, 1 ), frame.ViewProjection );
        var identity = frame.ViewProjection * frame.InverseViewProjection;
        Require( WorldPoint.Distance( camera.ViewFocus, camera.Focus ) < .01f && MathF.Abs( center.X / center.W ) < 1e-4f &&
            MathF.Abs( center.Y / center.W ) < 1e-4f && MathF.Abs( identity.M11 - 1 ) < 1e-3f && MathF.Abs( identity.M44 - 1 ) < 1e-3f &&
            frame.HalfHeight > 0 && frame.EyeDistance >= 1.83f * fleet.BoardRadius,
            "the view glides onto its focus and the frame centers it on screen" );
        // The drag above left the camera at its lowest tilt, below the plane, looking up at it from the system's north.
        var below = ViewAxes.Of( frame.View );
        var lookDown = Vector3.TransformNormal( Vector3.UnitZ, frame.InverseViewProjection );
        var screenCentre = Vector4.Transform( new Vector4( 0, 0, 0, 1 ), frame.InverseViewProjection );
        var landing = new Vector3( screenCentre.X, screenCentre.Y, screenCentre.Z ) / screenCentre.W;
        landing -= lookDown * (landing.Y / lookDown.Y);
        Require( camera.Tilt < 0 && below.Toward.Y < -.99f && landing.Length( ) < 1e-2f * fleet.BoardRadius,
            "below the plane the eye looks up at it from the north and the screen's centre still lands on the focus" );
        camera.Orbit( 0, -limits.TiltMin / limits.TiltPerPixel );
        for ( int i = 0; i < 120; ++i ) camera.Update( fleet, 1, .05f );
        var edge = camera.Frame( fleet.BoardRadius, 16f / 9 );
        var along = Vector3.TransformNormal( Vector3.UnitZ, edge.InverseViewProjection );
        bool finite = true;
        for ( int row = 0; row < 4; ++row )
            for ( int column = 0; column < 4; ++column ) finite &= float.IsFinite( edge.InverseViewProjection[row, column] ) && float.IsFinite( edge.View[row, column] );
        Require( MathF.Abs( camera.ViewTilt ) < 1e-3f && finite && MathF.Abs( along.Y ) >= MathF.Sin( SystemCamera.EdgeOn ) * along.Length( ) * .99f &&
            edge.EyeDistance <= MathF.Max( 1.83f * fleet.BoardRadius, 1.2f * edge.HalfHeight * 16f / 9 / .04f ) * 1.001f,
            "a tilt through edge-on keeps a sliver of tilt, so the view still meets the plane and the eye stays in range" );

        // Frame the orbit on follow, then verify what happens when the camera zooms in past the orbit.
        var scout = new FleetSelection( 0 );
        if ( SystemCamera.ParkedBody( fleet, scout ) < 0 ) AdvanceUntil( fleet, () => SystemCamera.ParkedBody( fleet, scout ) >= 0, "the scout parks in orbit", 3000 );
        int parked = SystemCamera.ParkedBody( fleet, scout );
        var body = fleet.VisualBody( parked, 1 ).Center;
        float orbit = WorldPoint.Distance( SystemCamera.UnitPosition( fleet, scout, 1 ), body );
        camera.TrackUnit( fleet, scout, 1 );
        float framed = camera.Zoom;
        camera.Update( fleet, 1, .016f );
        bool heldBody = camera.FollowAnchor == parked && camera.Focus == body;
        float margin = orbit / (fleet.BoardRadius * .8f);
        camera.Zoom = margin;
        camera.Update( fleet, 1, .016f );
        bool keptBody = camera.FollowAnchor == parked;
        var fresh = new SystemCamera( fleet );
        fresh.TrackUnit( fleet, scout, 1 );
        fresh.Zoom = margin;
        fresh.Update( fleet, 1, .016f );
        bool closeFollow = fresh.FollowAnchor == parked && fresh.Focus == body;
        Require( MathF.Abs( framed - Math.Clamp( orbit * 1.7f / fleet.BoardRadius, SystemCamera.ClosestZoom( fleet ), SystemCamera.OverviewZoom( fleet ) ) ) < 1e-5f &&
            heldBody && keptBody && closeFollow, "follow frames the parking orbit and keeps the body at close zoom" );

        // Near Neptune a float steps about 0.016 units, several pixels at the closest zoom. The frame draws around its own
        // origin, so a ship there moves smoothly on screen however small its step, and a click lands where it should.
        int neptune = -1;
        for ( int i = 0; i < fleet.Bodies.Length && neptune < 0; ++i ) if ( SolarCatalog.Get( i ).Name == "NEPTUNE" ) neptune = i;
        var far = fleet.VisualBody( neptune, 1 ).Center;
        var steady = new SystemCamera( fleet );
        steady.LookAt( fleet, far );
        steady.ZoomBy( fleet, 1000, null );
        for ( int i = 0; i < 200; ++i ) steady.Update( fleet, 1, .05f );
        var near = steady.Frame( fleet.BoardRadius, 16f / 9, fleet.TrueScale );
        var screen = new Vector2( 1_600, 900 );
        var ship = far + new Vector2( .37f, -.21f );
        var shown = CommandSelection.Project( ship, near.Origin, near.ViewProjection, screen );
        var moved = CommandSelection.Project( ship + new Vector2( .004f, 0 ), near.Origin, near.ViewProjection, screen );
        float pixelsPerUnit = screen.Y / (2 * near.HalfHeight);
        // Project the ship's point on the plane, unproject that pixel as a click does, and add the frame's origin back.
        var onPlane = near.Local( ship );
        var clip = Vector4.Transform( new Vector4( onPlane.X, 0, onPlane.Y, 1 ), near.ViewProjection );
        var ndc = new Vector2( clip.X, clip.Y ) / clip.W;
        var nearPoint = Vector4.Transform( new Vector4( ndc, 0, 1 ), near.InverseViewProjection );
        var farPoint = Vector4.Transform( new Vector4( ndc, 1, 1 ), near.InverseViewProjection );
        var from = new Vector3( nearPoint.X, nearPoint.Y, nearPoint.Z ) / nearPoint.W;
        var ray = new Vector3( farPoint.X, farPoint.Y, farPoint.Z ) / farPoint.W - from;
        var plane = from - ray * (from.Y / ray.Y);
        var hit = near.Origin + new Vector2( plane.X, plane.Z );
        Require( neptune > 0 && (float)far.X != far.X + .004 && MathF.Abs( (moved - shown).Length( ) / (.004f * pixelsPerUnit) - 1 ) < .02f &&
            WorldPoint.Distance( hit, ship ) < .05f / pixelsPerUnit,
            "near Neptune a 0.004-unit step moves a ship on screen by the right amount, and a click there lands on it" );
        steady.TrackUnit( fleet, scout, 1, inspect: true );
        steady.Update( fleet, 1, 4 );
        var detail = steady.Frame( fleet.BoardRadius, 16f / 9, trueScale: true );
        Require( steady.FollowAnchor == -1 && detail.HalfHeight < 30 &&
            WorldPoint.Distance( detail.Origin, SystemCamera.UnitPosition( fleet, scout, 1 ) ) < .01f,
            "ship inspection centers on the actual hull at a close scale" );
    }

    private sealed class RecordedCues : IAudioCues {
        internal readonly List<SoundCue> Names = [];
        public void Cue( SoundCue cue ) => Names.Add( cue );
    }

    private static void VerifyWorldPoints( ) {
        // Neptune's distance on the true-scale chart, where a float steps about four thousandths of a unit.
        var far = new WorldPoint( 45_000, -30_000 );
        var floatFar = new Vector2( 45_000, -30_000 );
        var nudge = new Vector2( 0.0005f, -0.0003f );
        var moved = far + nudge;
        var step = moved - far;
        Require( floatFar + nudge == floatFar && MathF.Abs( step.X - nudge.X ) < 1e-7f && MathF.Abs( step.Y - nudge.Y ) < 1e-7f &&
            moved != far && moved - nudge == far,
            "a world point keeps a sub-millimetre step far from the Sun where a float would drop it" );
        var sum = new WorldSum( );
        for ( int i = 0; i < 4; ++i ) sum.Add( far + new Vector2( i * 0.001f, 0 ) );
        var mean = sum.Mean( 4 );
        Require( MathF.Abs( (mean - far).X - 0.0015f ) < 1e-6f && WorldPoint.Distance( mean, far ) < 0.0016f &&
            new WorldPoint( 50, -70 ).Clamp( 60 ) == new WorldPoint( 50, -60 ) && far.ToVector2( ) == floatFar,
            "squad centres, clamps and narrowing keep the far coordinates" );
    }

    private static void VerifySimulationStores( ) {
        var grid = new SpatialGrid( 8, navigationRadius: 10, cellSize: 2 );
        Require( grid.Side == 17 && grid.Cell( Vector2.Zero ) == (7, 7), "the grid centres the origin and keeps a spare ring" );
        Require( grid.Cell( new Vector2( -500, 500 ) ) == (1, grid.Side - 2), "far positions clamp to the inner cells" );
        grid.Insert( 5, new Vector2( 0.5f, 0.5f ) );
        grid.Insert( 3, new Vector2( 0.2f, 0.9f ) );
        grid.Insert( 1, new Vector2( 9, 9 ) );
        int first = grid.First( 7, 7 );
        Require( first == 3 && grid.Next( 3 ) == 5 && grid.Next( 5 ) == -1, "a cell lists the ships inserted into it, newest first" );
        Require( grid.First( 6, 7 ) == -1 && grid.First( 11, 11 ) == 1, "other cells stay separate" );
        grid.Clear( );
        Require( grid.First( 7, 7 ) == -1, "clearing empties every cell" );

        var log = new EffectLog( 2 );
        log.Add( Vector2.Zero, Vector2.One, 10, 0, burst: false, EffectStyle.Pulse );
        log.Add( Vector2.One, Vector2.One, 12, 1, burst: true, EffectStyle.Pulse );
        log.Add( Vector2.UnitX, Vector2.UnitY, 14, 2, burst: false, EffectStyle.Pulse );
        Span<BattleEffect> effects = stackalloc BattleEffect[4];
        int shown = log.Fill( effects, 15 );
        Require( shown == 2 && effects[0].Segment == new Vector4( 1, 0, 0, 1 ) && effects[1].Style.Z == 1,
            "the effect log keeps the newest entries in ring order" );
        Require( log.Fill( effects, 12 + EffectLog.BurstDuration ) == 0, "effects fade after their lifetime" );

        var squads = new SquadStore( 3 );
        squads.Place( 0, new FleetSimulation.Squad { Faction = (int)FactionId.Sol, Count = 4, Alive = 4 } );
        squads.Place( 1, new FleetSimulation.Squad { Faction = (int)FactionId.Raiders, Count = 2, Alive = 2 } );
        squads.LoseShip( 1 );
        squads.LoseShip( 1 );
        Require( squads.Count == 2 && squads[1].Alive == 0 && squads.ShipsOf( (int)FactionId.Raiders ) == 0 &&
            squads.ShipsOf( (int)FactionId.Sol ) == 4, "losing ships updates the squad and its faction total" );
        squads.Place( 1, new FleetSimulation.Squad { Faction = (int)FactionId.Sol, Count = 2, Alive = 2 } );
        Require( squads.Count == 2 && squads.ShipsOf( (int)FactionId.Sol ) == 6, "a retired squad's slot is reused without growing the store" );

        var sites = new SiteStore( 4 );
        sites[PlanetFacility.Mine][1] = 10;
        sites[PlanetFacility.Mine][2] = 30;
        sites[PlanetFacility.Lab][2] = 5;
        Require( sites.Online( PlanetFacility.Mine, 1, 10 ) && !sites.Online( PlanetFacility.Mine, 2, 10 ) && !sites.Online( PlanetFacility.Mine, 3, 10 ) &&
            sites.OnlineCount( PlanetFacility.Mine, 30 ) == 2 && sites.OnlineCount( PlanetFacility.Lab, 30 ) == 1 &&
            SiteStore.Slot( 2, PlanetFacility.Lab ) == 2 * SiteStore.FacilityCount + (int)PlanetFacility.Lab,
            "site deadlines come online at their tick, one row per facility" );

        var yards = new YardQueues( 3 );
        var corvette = new ShipyardOrder( HullBlueprint.Corvette, default, new( 10, 2 ), 40 );
        var scout = new ShipyardOrder( HullBlueprint.Scout, default, new( 4, 0 ), 25 );
        int front = yards.Add( 1, corvette ), back = yards.Add( 1, scout );
        yards.ReadyTick[1] = 40;
        var removed = yards.Remove( 1, 0, start: 100 );
        Require( front == 0 && back == 1 && removed == corvette && yards.Size( 1 ) == 1 && yards[1][0] == scout &&
            yards.ReadyTick[1] == 125 && yards.Total == 1 && !yards.Full( 1 ), "removing the front order shifts the queue and restarts its launch" );
        yards.Remove( 1, 0, start: 200 );
        for ( int i = 0; i < YardQueues.Limit; ++i ) yards.Add( 2, scout );
        Require( yards.ReadyTick[1] == 0 && yards.Full( 2 ) && yards.Total == YardQueues.Limit, "an empty queue clears its launch and a full one says so" );

        // The weapon system runs on its stores and a rules object alone, without a FleetSimulation.
        var ships = new ShipStore( 2, refits: false );
        var crews = new SquadStore( 2 );
        crews.Place( 0, new FleetSimulation.Squad { Faction = (int)FactionId.Sol, First = 0, Count = 1, Alive = 1 } );
        crews.Place( 1, new FleetSimulation.Squad { Faction = (int)FactionId.Rival, First = 1, Count = 1, Alive = 1 } );
        ships.SquadOf[1] = 1;
        ships.Positions[1] = new Vector2( 6, 0 );
        ships.Hull[0] = ships.Hull[1] = FleetSimulation.HullCapacity;
        var cells = new SpatialGrid( 2, navigationRadius: 20, cellSize: 2.55f );
        cells.Insert( 1, ships.Positions[1] );
        cells.Insert( 0, ships.Positions[0] );
        var shots = new EffectLog( 8 );
        var weapons = new WeaponSystem( ships, crews, cells, shots, new FixedCombatRules( ), frontier: false );
        Require( weapons.ClosestHostile( 0, (int)FactionId.Sol, 16 ) == 1 && weapons.ClosestHostile( 0, (int)FactionId.Sol, 5 ) == -1,
            "target search finds the hostile ship only within range" );
        weapons.Resolve( fire: true );
        Require( weapons.ShotsFired == 1 && weapons.ShipsLost == 1 && !weapons.Alive( 1 ) && weapons.Alive( 0 ) &&
            crews.ShipsOf( (int)FactionId.Rival ) == 0 && crews.ShipsOf( (int)FactionId.Sol ) == 1, "a lethal volley destroys only its target" );
        Require( shots.Fill( effects, 0 ) == 2 && ships.NextShot[0] == 38 && ships.Incoming[1] == 0,
            "the volley logs a shot and a burst, reloads the gun and clears incoming damage" );
    }

    private sealed class FixedCombatRules : ICombatRules {
        public int Tick => 0;
        public int SlotsInUse => 2;
        public bool IsHostile( int faction, int toward ) => faction != toward;
        public bool CanAutoFire( int ship ) => true;
        public WeaponProfile Weapon( int ship ) => new( WeaponKind.Pulse, 16, 80, 38, EffectStyle.Pulse );
        public void SquadDestroyed( int squad ) => throw new InvalidOperationException( "only frontier squads report destruction" );
    }

    private static void VerifyPlayerState( ) {
        var home = new FleetSimulation( 3, 37, frontier: true );
        var cues = new RecordedCues( );
        var player = new PlayerState( home, new FleetCampaign( home, 37 ), null, cues, galaxy: false );
        Require( player.Fleet == home && player.Planet == FleetSimulation.Homeworld && player.Speed == FleetClock.DefaultSpeed &&
            player.Selection.Count > 0 && player.Alerts.DispatchesSeen == home.DispatchCount,
            "a frontier player starts at the homeworld with its first fleet selected" );
        player.Alerts.Update( );
        cues.Names.Clear( );

        player.Notify( "ALPHA" );
        player.Notify( "ALPHA" );
        player.Notify( "BRAVO" );
        Require( player.Notices[0].Text == "BRAVO" && player.Notices[1].Text == "ALPHA" && player.Notices[2].Text is null,
            "notices drop an immediate repeat and push older ones down" );

        player.SelectTab( CommandTab.Economy );
        bool opened = player.Panels.CommandTab == CommandTab.Economy;
        player.SelectTab( CommandTab.Economy );
        Require( opened && player.Panels.CommandTab == CommandTab.Hidden, "choosing the open tab again closes it" );

        int toggled = 0, entered = 0;
        player.GalaxyToggled += ( ) => ++toggled;
        player.SystemEntered += ( ) => ++entered;
        player.Panels.Menu = new( Vector2.Zero, 3 );
        player.ToggleGalaxy( );
        Require( player.Galaxy && player.Panels.Menu is null && toggled == 1, "opening the galaxy chart closes the body menu and tells listeners" );
        player.Panels.CommandTab = CommandTab.Research;
        player.Panels.YardInspector = 3;
        player.Enter( 0 );
        Require( !player.Galaxy && player.Panels.CommandTab == CommandTab.Hidden && player.Panels.YardInspector == -1 && entered == 1 &&
            player.Fleet == player.Campaign.System( 0 ), "entering a system closes the chart and panels and tells listeners" );

        player.PlanetOrder( PlanetAction.Inspect, 3 );
        bool inspected = player.Planet == 3 && !player.Panels.BuildCatalog;
        player.PlanetOrder( PlanetAction.Close, 3 );
        Require( inspected && player.Planet == -1, "inspecting and closing a body opens and clears its panel" );

        const int target = 3;
        player.PlanetOrder( PlanetAction.Survey, target );
        var scout = home.Planet( target ).SurveyUnit;
        Require( scout is not null && cues.Names.SequenceEqual( [SoundCue.SurveyAssign] ) && player.Notices[0].Text!.Contains( "SURVEYING" ),
            "a survey order goes to the selected unit with a notice and a cue" );
        int window = home.RouteTicks( scout!.Value ) + home.Planet( target ).SurveyRequired + 2;
        for ( int i = 0; i < window && !home.Planet( target ).Surveyed; ++i ) home.Step( );
        player.Alerts.Update( );
        string surveyed = $"SURVEYED {home.BodyName( target )}";
        Require( home.Planet( target ).Surveyed && player.Notices.Count( n => n.Text?.EndsWith( surveyed ) == true ) == 1 &&
            cues.Names.Count( name => name == SoundCue.SurveyComplete ) == 1, "a finished survey is reported as one notice and one cue" );
        int heard = cues.Names.Count;
        player.Alerts.Update( );
        Require( cues.Names.Count == heard, "a report is not repeated on the next frame" );

        var scenario = ScenarioCatalog.Load( "frontier" );
        var next = new FleetSimulation( 3, 37, frontier: true );
        next.StartScenario( scenario );
        player.Restart( next, new FleetCampaign( next, 37 ), scenario );
        Require( player.Scenario == scenario && player.Home == next && player.Fleet == player.Campaign.System( 0 ) &&
            player.PendingStories.Count == scenario.Events.Length && player.Notices[0].Text is null && !player.Paused,
            "starting a new campaign records its scenario and clears the old campaign's notices" );
    }

    // Small bodies have spheres too small to stop in and wells too shallow to help: a scout reaching Pallas at eleven
    // kilometres a second used to cross its sphere before the capture lit and hit the ground, and one sent to Ceres on
    // the tanks it had before its drive refit ran dry halfway through the capture and flew on past. Each scout here
    // brakes before the sphere where it must, settles into orbit and finishes the survey.
    // Later eras open with fieldwork in Sol: a share of the era before, surveyed worlds and settled ones.
    // The campaign's story comes in chapters, one as each era of research opens, so the precursor signal is heard
    // on Luna, traced through the inner system and the belt and found at Proxima as Sol's reach grows.
    private static void VerifyStoryChapters( ) {
        var catalog = ResearchCatalog.Current;
        foreach ( string id in new[] { "frontier", "quiet-sun" } ) {
            var scenario = ScenarioCatalog.Load( id );
            var chapters = scenario.Events.Where( story => story.Era is not null ).ToArray( );
            Require( chapters.Select( story => story.Era!.Value ).SequenceEqual( Enumerable.Range( 1, (int)ResearchEra.Count - 1 ).Select( era => (ResearchEra)era ) ),
                $"the {scenario.Name} campaign tells one chapter as each era past Earth orbit opens, in order" );
            var fleet = new FleetSimulation( 3, 37, frontier: true );
            fleet.StartScenario( scenario );
            Require( fleet.FrontierProgression && !chapters.Any( fleet.MeetsTrigger ),
                $"the {scenario.Name} campaign opens with no chapter waiting" );
        }
        var frontier = ScenarioCatalog.Load( "frontier" );
        var story = frontier.Events.Where( entry => entry.Era is not null ).ToDictionary( entry => entry.Era!.Value );
        var sim = new FleetSimulation( 3, 37, frontier: true );
        sim.StartScenario( frontier );
        var hud = new FleetHud( );
        Require( hud.NextEraGoal( sim ) is { } shut && shut.StartsWith( "NEXT / CISLUNAR RESEARCH OPENS WITH", StringComparison.Ordinal ),
            $"the Overview names the next era and what opens it ({hud.NextEraGoal( sim )})" );
        foreach ( var topic in catalog.Era( ResearchEra.Orbit ) ) sim.PlayerFaction.Unlock( topic );
        sim.Step( );
        Require( hud.NextEraGoal( sim ) is { } next && next.StartsWith( "NEXT / INNER RESEARCH", StringComparison.Ordinal ),
            $"the Overview moves on to the inner system once Earth and Moon research opens ({hud.NextEraGoal( sim )})" );
        Require( sim.EraLock( ResearchEra.Cislunar ) is null && sim.MeetsTrigger( story[ResearchEra.Cislunar] ) &&
            !sim.MeetsTrigger( story[ResearchEra.Inner] ) && !sim.MeetsTrigger( story[ResearchEra.Interstellar] ),
            "the first chapter comes when Earth and Moon research opens, and the later ones wait for their eras" );
        Require( story.Values.Count( entry => entry.Briefing.Dismiss != "DECLINE" ) >= 2 && story.Values.All( entry => entry.Briefing.Body.Length > 120 ),
            "at least two chapters put a choice to the player, and every chapter carries its part of the story" );

        // A campaign that does not gate research by era never tells the chapters, though every era is open to it.
        var sandbox = new FleetSimulation( 3, 37 );
        sandbox.StartScenario( ScenarioCatalog.Load( "assembly" ) );
        Require( !sandbox.FrontierProgression && !story.Values.Any( sandbox.MeetsTrigger ) && hud.NextEraGoal( sandbox ) is null,
            "the sandbox skips the campaign's story chapters and names no next era" );
        Console.WriteLine( $"PASS: story chapters ({string.Join( ", ", story.Values.Select( entry => entry.Briefing.Title ) )})." );
    }

    private static void VerifyEraGates( ) {
        var catalog = ResearchCatalog.Current;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var orbit = catalog.Era( ResearchEra.Orbit ).ToArray( );
        int needed = (orbit.Length * catalog.Gate( ResearchEra.Cislunar ).PreviousPercent + 99) / 100;
        int done = orbit.Count( fleet.Researched );
        Require( fleet.FrontierProgression && needed > done && fleet.EraLock( ResearchEra.Cislunar ) is { } cislunar &&
            cislunar.Contains( "ORBIT PROJECT", StringComparison.Ordinal ),
            $"Earth and Moon research waits for {needed} Earth-orbit projects ({fleet.EraLock( ResearchEra.Cislunar )})" );
        foreach ( var topic in orbit ) fleet.PlayerFaction.Unlock( topic );
        foreach ( var topic in catalog.Era( ResearchEra.Cislunar ) ) fleet.PlayerFaction.Unlock( topic );
        Require( fleet.EraLock( ResearchEra.Cislunar ) is null && fleet.EraLock( ResearchEra.Inner ) is { } inner &&
            inner.Contains( "SURVEY", StringComparison.Ordinal ) && fleet.ResearchBlock( ResearchTopic.Drive ) == inner &&
            !fleet.ResearchUnlocked( ResearchTopic.Drive ),
            $"the inner system opens only after surveys beyond Earth ({fleet.EraLock( ResearchEra.Inner )})" );
        Require( fleet.EraLock( ResearchEra.Interstellar ) is { } stars && stars.Contains( "SETTLED WORLD", StringComparison.Ordinal ),
            "the crossing to other stars waits for settled worlds across Sol" );

        // Seeded colonies count as surveyed and settled; the sandbox skips the gates entirely.
        var scenario = ScenarioCatalog.Load( "lunar-larder" );
        var mars = scenario.Colonies[0] with { Body = SolarCatalog.Find( "mars" ) };
        var settled = new FleetSimulation( 3, 37, frontier: true );
        settled.StartScenario( scenario with { Colonies = [scenario.Colonies[0], mars] } );
        foreach ( var topic in catalog.Era( ResearchEra.Cislunar ) ) settled.PlayerFaction.Unlock( topic );
        Require( settled.PlayerFaction.Milestones is { Surveyed: >= 2, Settled: >= 2 } && settled.EraLock( ResearchEra.Inner ) is null,
            $"two settled worlds open the inner system ({settled.PlayerFaction.Milestones})" );

        // The giant planets and beyond wait on an empire, not only on footholds: compute running and colonists off Earth.
        // Their projects take their era's share more research work than they list.
        var jovian = catalog.Gate( ResearchEra.Jovian );
        var interstellar = catalog.Gate( ResearchEra.Interstellar );
        foreach ( var topic in catalog.Era( ResearchEra.Inner ) ) settled.PlayerFaction.Unlock( topic );
        foreach ( var topic in catalog.Era( ResearchEra.Belt ) ) settled.PlayerFaction.Unlock( topic );
        Require( jovian.Compute > 0 && jovian.Colonists > 0 && interstellar.Compute > jovian.Compute && interstellar.Colonists > jovian.Colonists &&
            interstellar.WorkPercent > jovian.WorkPercent && jovian.WorkPercent > 100 &&
            settled.EraLock( ResearchEra.Jovian ) is { } giants && giants.Contains( "COMPUTE", StringComparison.Ordinal ) && giants.Contains( "COLONIST", StringComparison.Ordinal ),
            $"the giant planets wait for {jovian.Compute} compute and {jovian.Colonists} colonists ({settled.EraLock( ResearchEra.Jovian )})" );
        using var listed = FleetContent.Read( "research", "projects" );
        int stretched = 0;
        foreach ( var row in listed.RootElement.GetProperty( "projects" ).EnumerateArray( ) ) {
            var topic = catalog.Resolve( row.GetProperty( "id" ).GetString( )! );
            int work = row.GetProperty( "work" ).GetInt32( ), percent = catalog.Gate( catalog[topic].Era ).WorkPercent;
            Require( catalog[topic].Duration == Math.Max( 1, work * (percent == 0 ? 100 : percent) / 100 ),
                $"{catalog[topic].Name} takes its era's share of the {work} work it lists ({catalog[topic].Duration})" );
            if ( percent > 100 ) ++stretched;
        }
        Require( stretched > 0, $"{stretched} far-era projects take more work than they list" );
        var sandbox = new FleetSimulation( 3, 37, frontier: true );
        sandbox.StartScenario( scenario with { FrontierProgression = false } );
        bool open = true;
        for ( var era = ResearchEra.Orbit; era < ResearchEra.Count; ++era ) open &= sandbox.EraLock( era ) is null;
        Require( open, "outside the campaign every era is open" );
    }

    // Later projects need field data from the far corners of Sol: research.json names the bodies, every name is a real
    // body, and a campaign project waits for its survey once nothing else stands in the way. The graph tags projects with
    // what they let the player build.
    private static void VerifySurveyFieldwork( ) {
        var catalog = ResearchCatalog.Current;
        int gated = 0;
        bool known = true;
        for ( var topic = (ResearchTopic)0; (int)topic < catalog.Count; ++topic )
            foreach ( string id in catalog[topic].Surveys ) { ++gated; known &= SolarCatalog.Find( id ) > 0; }
        var climate = catalog.Resolve( "ClimateEngineering" );
        Require( gated >= 10 && known && catalog[climate].Surveys.SequenceEqual( ["venus"] ) &&
            catalog.Crossing.ToArray( ).Count( t => catalog[t].Surveys.Length > 0 ) == catalog.Crossing.Length,
            $"research.json sends {gated} projects, every crossing project among them, to survey named Sol bodies" );

        // Settled worlds and two compute stations open the giant planets' era; Climate Engineering then waits only for a
        // survey of Venus.
        var scenario = ScenarioCatalog.Load( "lunar-larder" );
        ScenarioColony Colony( string id ) => scenario.Colonies[0] with { Body = SolarCatalog.Find( id ) };
        ScenarioColony Station( string id ) => new( SolarCatalog.Find( id ), 1, 30, [PlanetFacility.ComputeStation] );
        ScenarioColony[] worlds = [scenario.Colonies[0], Colony( "mars" ), Colony( "ceres" ), Colony( "vesta" ), Colony( "pallas" ),
            Colony( "psyche" ), Colony( "io" ), Colony( "europa" ), Colony( "callisto" ), Station( "miranda" ), Station( "ariel" )];
        FleetSimulation Campaign( ScenarioColony[] colonies ) {
            var sim = new FleetSimulation( 3, 37, frontier: true );
            sim.StartScenario( scenario with { Colonies = colonies } );
            for ( var era = ResearchEra.Orbit; era <= ResearchEra.Belt; ++era )
                foreach ( var topic in catalog.Era( era ) ) sim.PlayerFaction.Unlock( topic );
            foreach ( var required in catalog[climate].Requires ) sim.PlayerFaction.Unlock( required );
            return sim;
        }
        var fleet = Campaign( worlds );
        Require( fleet.EraLock( ResearchEra.Jovian ) is null && fleet.MissingSurvey( climate ) == "VENUS" &&
            fleet.ResearchBlock( climate ) == "SURVEY VENUS" && !fleet.ResearchUnlocked( climate ),
            $"Climate Engineering waits for a survey of Venus ({fleet.EraLock( ResearchEra.Jovian ) ?? fleet.ResearchBlock( climate )})" );
        var venus = Campaign( [.. worlds, Colony( "venus" )] );
        Require( venus.PlayerFaction.Surveyed( "venus" ) && venus.MissingSurvey( climate ) is null && venus.ResearchUnlocked( climate ),
            $"a surveyed Venus opens Climate Engineering ({venus.ResearchBlock( climate )})" );
        var sandbox = new FleetSimulation( 3, 37, frontier: true );
        sandbox.StartScenario( scenario with { FrontierProgression = false } );
        Require( sandbox.MissingSurvey( climate ) is null, "outside the campaign projects need no fieldwork" );

        Require( ResearchUnlocks.Tag( ResearchTopic.Escorts ) is { } hull && hull.Contains( "HULL", StringComparison.Ordinal ) &&
            ResearchUnlocks.Tag( catalog.Resolve( "sol.nuclear-electric" ) ) is { } ship && ship.Contains( "SHIP", StringComparison.Ordinal ) &&
            ResearchUnlocks.Tag( catalog.Resolve( "frontier.soletta" ) ) is { } build && build.Contains( "BUILD", StringComparison.Ordinal ) &&
            ResearchUnlocks.Tag( ResearchTopic.Industry ) is null,
            "graph nodes tag the projects that open hulls, ship parts and structures" );
        Console.WriteLine( $"PASS: survey fieldwork ({gated} projects need surveys; Climate Engineering waits for Venus)." );
    }

    // The tech tree places every project once, in its era's columns and its field's lane, strictly right of every
    // prerequisite, with no two projects sharing a cell; a chain inside a field continues its parent's row; and the
    // cards a window shows fit the desk without overlapping, whichever project the desk follows.
    private static void VerifyTechTree( ) {
        var catalog = ResearchCatalog.Current;
        var cards = TechTreeLayout.Cards;
        bool placed = cards.Length == catalog.Count, ordered = true, lanes = true, chains = true;
        var cells = new HashSet<(int, int)>( );
        int straight = 0;
        for ( int t = 0; t < cards.Length; ++t ) {
            var card = cards[t];
            var tech = catalog[card.Topic];
            placed &= (int)card.Topic == t && cells.Add( (card.Row, card.Slot) );
            int era = TechTreeLayout.EraSlot( tech.Era );
            ordered &= card.Slot >= era && card.Slot < era + TechTreeLayout.EraWidth( tech.Era );
            foreach ( var required in tech.Requires ) ordered &= TechTreeLayout.Card( required ).Slot < card.Slot;
            lanes &= card.Lane == (int)tech.Branch && card.Row >= TechTreeLayout.LaneTop( card.Lane ) && card.Row < TechTreeLayout.LaneTop( card.Lane + 1 );
            if ( card.Parent >= 0 ) {
                chains &= tech.Requires.Contains( (ResearchTopic)card.Parent ) && catalog[(ResearchTopic)card.Parent].Branch == tech.Branch;
                if ( cards[card.Parent].Row == card.Row ) ++straight;
            }
        }
        Require( placed && lanes, $"the tech tree places all {catalog.Count} projects once, each in its field's lane" );
        Require( ordered, "every project sits in its era's columns, right of all its prerequisites" );
        Require( chains && straight * 2 >= cards.Length / 3, $"chains inside a field run along one row ({straight} straight links)" );
        // A straight link runs along cells the layout kept for it, so no card sits on one.
        bool clear = true;
        foreach ( var card in cards )
            if ( card.Parent >= 0 && cards[card.Parent].Row == card.Row )
                foreach ( var other in cards ) clear &= other.Row != card.Row || other.Slot <= cards[card.Parent].Slot || other.Slot >= card.Slot;
        Require( clear, "no project sits on a straight link" );

        foreach ( var (w, h) in new[] { (660f, 500f), (800f, 500f), (1200f, 675f) } ) {
            bool inside = true, apart = true, shown = true;
            float pane = w - 16 - Math.Clamp( w * .27f, 170, 250 ) - 12;
            var desk = new ResearchDesk( );
            for ( int t = 0; t < catalog.Count; t += 3 ) {
                desk.Select( (ResearchTopic)t );
                FleetHud.TreeShow( desk, (ResearchTopic)t, w, h );
                shown &= FleetHud.TreeCardRect( desk, (ResearchTopic)t, w, h ) is not null;
                var rects = new List<(float X, float Y, float W, float H)>( );
                for ( int u = 0; u < catalog.Count; ++u )
                    if ( FleetHud.TreeCardRect( desk, (ResearchTopic)u, w, h ) is { } r ) {
                        inside &= r.X >= 16 && r.Width > 70 && r.Y >= FleetHud.TreeTop && r.Y + r.Height <= h - 66 && r.X + r.Width <= pane;
                        rects.Add( r );
                    }
                foreach ( var a in rects )
                    foreach ( var b in rects )
                        if ( a != b ) apart &= a.X + a.W <= b.X || b.X + b.W <= a.X || a.Y + a.H <= b.Y || b.Y + b.H <= a.Y;
            }
            Require( shown && inside && apart, $"the tech tree brings each project into view and fits the {w}x{h} desk without overlapping" );
        }
        // The wheel scrolls rows and stops at the ends.
        var scrolled = new ResearchDesk( );
        FleetHud.ScrollTree( scrolled, 800, 500, -5 );
        int top = scrolled.Tree.Scroll;
        FleetHud.ScrollTree( scrolled, 800, 500, 1000 );
        Require( top == 0 && scrolled.Tree.Scroll > 0, $"the wheel scrolls the tech tree and stops at its ends ({scrolled.Tree.Scroll})" );
    }

    // Every finished orbital structure but the shipyard, which has its own label, carries a function badge on the map,
    // and each producer names what it makes: an orbital extraction rig shows ore, a solar array energy, a farm food.
    private static void VerifySiteBadges( ) {
        bool all = true;
        foreach ( var facility in FleetSimulation.Facilities )
            all &= FleetHud.SiteBadgeShown( facility ) == (facility != PlanetFacility.Yard && FleetSimulation.Facility( facility ).Layer == SiteLayer.Orbit);
        Require( all && FleetHud.SiteBadgeShown( PlanetFacility.Skimmer ) && !FleetHud.SiteBadgeShown( PlanetFacility.Yard ),
            "finished orbital structures carry a badge, the shipyard keeps its label" );
        Require( FleetHud.SiteProduct( PlanetFacility.Skimmer ) == HudSprite.Ore && FleetHud.SiteProduct( PlanetFacility.Solar ) == HudSprite.Energy &&
            FleetHud.SiteProduct( PlanetFacility.Lab ) == HudSprite.Science && FleetHud.SiteProduct( PlanetFacility.Hydroponics ) == HudSprite.Food &&
            FleetHud.SiteProduct( PlanetFacility.Depot ) is null, "a producer's badge shows what it makes" );
        // A tile drawn beside its body is where a click finds the structure, though the station flies elsewhere.
        ReadOnlySpan<Vector4> tiles = [default, new( 400, 300, 26, 16 )];
        Require( FleetHud.TileAt( tiles, new( 410, 306 ) ) == 1 && FleetHud.TileAt( tiles, new( 600, 600 ) ) < 0 && FleetHud.TileAt( tiles, default ) < 0,
            "a click on a structure's tile beside its body picks it" );
        // Zoomed out, the Moon folds into Earth: its two arrays become one tile at Earth that counts two, beside Earth's
        // own lab; zoomed in, each world keeps its own.
        ReadOnlySpan<MapSite> map = [new( default, 1, PlanetFacility.Lab, 0, 1 ), new( default, 2, PlanetFacility.Solar, 0, 1 ),
            new( default, 2, PlanetFacility.Solar, 0, 1 ), new( default, 2, PlanetFacility.Skimmer, 30, 60 )];
        int kinds = FleetSimulation.FacilityCount;
        Span<int> first = stackalloc int[3 * kinds], count = stackalloc int[3 * kinds];
        FleetHud.GroupSiteTiles( map, [0, 1, 1], first, count );
        Require( count[kinds + (int)PlanetFacility.Solar] == 2 && first[kinds + (int)PlanetFacility.Solar] == 1 &&
            count[kinds + (int)PlanetFacility.Lab] == 1 && count[2 * kinds + (int)PlanetFacility.Solar] == 0 &&
            count[kinds + (int)PlanetFacility.Skimmer] == 0,
            "a folded moon's structures join its planet's tiles by kind, and work in progress stays out of them" );
        FleetHud.GroupSiteTiles( map, [0, 1, 2], first, count );
        Require( count[2 * kinds + (int)PlanetFacility.Solar] == 2 && count[kinds + (int)PlanetFacility.Solar] == 0,
            "a moon standing alone keeps its own tiles" );
    }

    // Each weapon family grows through research: later eras open heavier modules that need bigger reactors, and each
    // family lands its damage differently on shields and armor.
    private static void VerifyWeaponResearch( ) {
        var catalog = ResearchCatalog.Current;
        var kinds = new[] { WeaponKind.Coilgun, WeaponKind.Missile, WeaponKind.Laser, WeaponKind.MassDriver, WeaponKind.Lance, WeaponKind.Torpedo };
        var eras = new[] { ResearchEra.Cislunar, ResearchEra.Cislunar, ResearchEra.Inner, ResearchEra.Belt, ResearchEra.Jovian, ResearchEra.Outer };
        var families = new[] { WeaponFamily.Kinetic, WeaponFamily.Missile, WeaponFamily.Energy, WeaponFamily.Kinetic, WeaponFamily.Energy, WeaponFamily.Missile };
        var basic = new ShipDesign( WeaponKind.Pulse, false );
        bool ordered = true;
        for ( int i = 0; i < kinds.Length; ++i ) {
            var design = basic with { Weapon = kinds[i] };
            var module = GameCatalog.Module( ModuleSlot.Weapon, design.Variant( ModuleSlot.Weapon ) );
            ordered &= module.Requirement is { } topic && catalog[topic].Era == eras[i] && design.Family == families[i] &&
                basic.Install( ModuleSlot.Weapon, design.Variant( ModuleSlot.Weapon ) ).Weapon == kinds[i] &&
                ResearchUnlocks.Of( topic ).Contains( module.Name.ToUpperInvariant( ) );
        }
        Require( ordered && GameCatalog.Options( ModuleSlot.Weapon ).Length == 8 && basic.Family == WeaponFamily.Energy &&
            (basic with { Weapon = WeaponKind.Rail }).Family == WeaponFamily.Kinetic,
            "kinetic, missile and energy weapons open era by era, each behind its own research" );

        var lance = basic with { Weapon = WeaponKind.Lance };
        Require( !lance.Valid && (lance with { Reactor = ReactorModule.HighOutput }).Valid &&
            (basic with { Weapon = WeaponKind.Coilgun }).Valid && (basic with { Weapon = WeaponKind.Missile }).Valid,
            "the heaviest weapons need a high-output reactor; the first ones run on the standard reactor" );

        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var coil = basic with { Weapon = WeaponKind.Coilgun };
        string? before = fleet.DesignBlock( HullBlueprint.Corvette, coil );
        fleet.PlayerFaction.Unlock( catalog.Resolve( "weapons.coilguns" ) );
        Require( before == "A FITTED MODULE REQUIRES RESEARCH" && fleet.DesignBlock( HullBlueprint.Corvette, coil ) is null &&
            fleet.SaveDesign( HullBlueprint.Corvette, coil ) && fleet.Blueprint( HullBlueprint.Corvette ).Weapon == WeaponKind.Coilgun,
            "Coilgun Batteries let the corvette design carry coilguns" );

        // Twenty damage against twenty shield and twenty armor: energy drains the shield, kinetic the armor, and a
        // missile half of each.
        foreach ( var (family, shield, armor) in new[] { (WeaponFamily.Energy, 0, 20), (WeaponFamily.Kinetic, 20, 0), (WeaponFamily.Missile, 10, 10) } ) {
            var ships = new ShipStore( 2, refits: false );
            var crews = new SquadStore( 2 );
            crews.Place( 0, new FleetSimulation.Squad { Faction = (int)FactionId.Sol, First = 0, Count = 1, Alive = 1, Role = HullRole.Corvette } );
            crews.Place( 1, new FleetSimulation.Squad { Faction = (int)FactionId.Rival, First = 1, Count = 1, Alive = 1, Role = HullRole.Corvette } );
            ships.SquadOf[1] = 1;
            ships.Positions[1] = new Vector2( 6, 0 );
            ships.Hull[0] = ships.Hull[1] = 100;
            ships.Shield[1] = ships.Armor[1] = 20;
            var cells = new SpatialGrid( 2, navigationRadius: 20, cellSize: 2.55f );
            cells.Insert( 1, ships.Positions[1] );
            cells.Insert( 0, ships.Positions[0] );
            var weapons = new WeaponSystem( ships, crews, cells, new EffectLog( 8 ), new ProfileCombatRules( new( WeaponKind.Pulse, 16, 20, 38, EffectStyle.Pulse, family ) ), frontier: true );
            weapons.Resolve( fire: true );
            Require( weapons.ShotsFired >= 1 && ships.Shield[1] == shield && ships.Armor[1] == armor && ships.Hull[1] == 100,
                $"{family} damage lands on shield and armor as its family says ({ships.Shield[1]}/{ships.Armor[1]}/{ships.Hull[1]})" );
        }
    }

    // Armor, shields, reactors, fire control and drives each grow tier by tier with research across the eras, so a
    // design keeps improving through the campaign and the fleet is told when a refit would bring a ship up to date.
    private static void VerifyDesignTiers( ) {
        var catalog = ResearchCatalog.Current;
        var tiers = new (ModuleSlot Slot, int Id, ResearchEra Era)[] {
            (ModuleSlot.Armor, (int)ArmorModule.Composite, ResearchEra.Cislunar), (ModuleSlot.Armor, (int)ArmorModule.SlagCast, ResearchEra.Belt),
            (ModuleSlot.Armor, (int)ArmorModule.Whipple, ResearchEra.Jovian), (ModuleSlot.Armor, (int)ArmorModule.Nanolattice, ResearchEra.Interstellar),
            (ModuleSlot.Shield, (int)ShieldModule.Capacitor, ResearchEra.Belt), (ModuleSlot.Shield, (int)ShieldModule.Magnetic, ResearchEra.Interstellar),
            (ModuleSlot.Computer, (int)ComputerModule.Autonomous, ResearchEra.Belt), (ModuleSlot.Computer, (int)ComputerModule.Neuromorphic, ResearchEra.Jovian),
            (ModuleSlot.Computer, (int)ComputerModule.ShipMind, ResearchEra.Interstellar),
            (ModuleSlot.Power, (int)ReactorModule.NuclearElectric, ResearchEra.Belt), (ModuleSlot.Power, (int)ReactorModule.Helium3, ResearchEra.Jovian),
            (ModuleSlot.Power, (int)ReactorModule.Torch, ResearchEra.Outer),
            (ModuleSlot.Drive, (int)DriveModule.Magnetoplasma, ResearchEra.Jovian), (ModuleSlot.Drive, (int)DriveModule.FusionTorch, ResearchEra.Outer)
        };
        bool gated = true;
        foreach ( var (slot, id, era) in tiers ) {
            var module = GameCatalog.Module( slot, id );
            gated &= module.Requirement is { } topic && catalog[topic].Era == era &&
                ResearchUnlocks.Of( topic ).Contains( module.Name.ToUpperInvariant( ) );
        }
        Require( gated && GameCatalog.Options( ModuleSlot.Armor ).Length == 6 && GameCatalog.Options( ModuleSlot.Shield ).Length == 5 &&
            GameCatalog.Options( ModuleSlot.Computer ).Length == 7 && GameCatalog.Options( ModuleSlot.Power ).Length == 7 &&
            GameCatalog.Options( ModuleSlot.Drive ).Length == 7, "each slot gains tiers that open era by era, each behind its own research" );

        int Stat( ModuleSlot slot, int id ) => slot switch {
            ModuleSlot.Shield => GameCatalog.Module( slot, id ).Health, ModuleSlot.Power => GameCatalog.Module( slot, id ).Supply,
            ModuleSlot.Computer => GameCatalog.Module( slot, id ).Range - GameCatalog.Module( slot, id ).Reload,
            _ => (int)(GameCatalog.Module( slot, id ).Reach * 100) };
        bool climbs = true;
        foreach ( var ladder in new[] {
            (ModuleSlot.Shield, new[] { 0, (int)ShieldModule.Reinforced, (int)ShieldModule.Capacitor, (int)ShieldModule.Magnetic }),
            (ModuleSlot.Power, new[] { (int)ReactorModule.SwarmReceiver, (int)ReactorModule.NuclearElectric, (int)ReactorModule.Helium3, (int)ReactorModule.Torch }),
            (ModuleSlot.Computer, new[] { (int)ComputerModule.Autonomous, (int)ComputerModule.Neuromorphic, (int)ComputerModule.ShipMind }),
            (ModuleSlot.Drive, new[] { (int)DriveModule.RadiatorTug, (int)DriveModule.Magnetoplasma, (int)DriveModule.FusionTorch }) } )
            for ( int i = 1; i < ladder.Item2.Length; ++i ) climbs &= Stat( ladder.Item1, ladder.Item2[i] ) > Stat( ladder.Item1, ladder.Item2[i - 1] );
        int strongest = GameCatalog.Options( ModuleSlot.Armor ).ToArray( ).Max( module => module.Health );
        Require( climbs && GameCatalog.Module( ModuleSlot.Armor, (int)ArmorModule.Nanolattice ).Health == strongest,
            "every later tier beats the one before it" );

        var basic = new ShipDesign( WeaponKind.Pulse, false );
        bool roundTrip = true;
        for ( var slot = (ModuleSlot)0; slot < ModuleSlot.Count; ++slot )
            for ( int id = 0; id < GameCatalog.Options( slot ).Length; ++id ) roundTrip &= basic.Install( slot, id ).Variant( slot ) == id;
        var nano = basic with { Plates = ArmorModule.Nanolattice };
        Require( roundTrip && new ShipDesign( WeaponKind.Pulse, true ).Plates == ArmorModule.Heavy &&
            (basic with { Plating = true }).Plates == ArmorModule.Heavy && (nano with { Plating = true }).Plates == ArmorModule.Nanolattice &&
            (nano with { Plating = false }).Plates == ArmorModule.Standard && nano.Armor == strongest,
            "every module installs and reads back, and the old plating switch still means heavy plating" );

        var late = basic with { Weapon = WeaponKind.Lance, Plates = ArmorModule.Nanolattice, Shielding = ShieldModule.Magnetic,
            Computer = ComputerModule.ShipMind, Drive = DriveModule.FusionTorch };
        Require( !(late with { Reactor = ReactorModule.Helium3 }).Valid && (late with { Reactor = ReactorModule.Torch }).Valid,
            "a fully upgraded late warship needs the torch reactor" );

        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var composite = fleet.Design with { Plates = ArmorModule.Composite };
        string? blocked = fleet.DesignBlock( HullBlueprint.Corvette, composite );
        fleet.PlayerFaction.Unlock( catalog.Resolve( "HeavyIndustry" ) );
        Require( blocked == "A FITTED MODULE REQUIRES RESEARCH" && fleet.SaveDesign( HullBlueprint.Corvette, composite ) &&
            fleet.Blueprint( HullBlueprint.Corvette ).Plates == ArmorModule.Composite,
            "Heavy Industry lets the corvette design carry composite plating" );
        Require( ResearchUnlocks.Modules( catalog.Resolve( "deep.fusion-torch" ) ) == "TORCH REACTOR, FUSION TORCH DRIVE" &&
            ResearchUnlocks.Modules( catalog.Resolve( "HeavyIndustry" ) ) == "COMPOSITE PLATING",
            "completed research names the ship modules it opens" );
    }

    // Warship hulls carry hardpoints beyond their core slots, Stellaris style: larger hulls more of them, some open from
    // the start and some opened by research. A weapon hardpoint adds its weapon's damage to each volley, a defense slot
    // adds armor or shield, and the hull's frame adds power so the bigger ship can feed them.
    private static void VerifyHardpoints( ) {
        var catalog = ResearchCatalog.Current;
        var hardpoints = catalog.Resolve( "weapons.hardpoints" );
        var bulkheads = catalog.Resolve( "frames.bulkheads" );
        var capital = catalog.Resolve( "frames.capital-batteries" );
        int Mounts( HullRole role ) => GameCatalog.Hull( role ).Hardpoints.Length;
        Require( Mounts( HullRole.Corvette ) == 1 && Mounts( HullRole.Frigate ) == 2 && Mounts( HullRole.Destroyer ) == 4 &&
            Mounts( HullRole.Cruiser ) == 5 && Mounts( HullRole.Battleship ) == 7 && Mounts( HullRole.Titan ) == ShipDesign.MaxMounts &&
            Mounts( HullRole.Scout ) == 0 && Mounts( HullRole.Freighter ) == 0 &&
            GameCatalog.Hull( HullRole.Titan ).Power > GameCatalog.Hull( HullRole.Destroyer ).Power,
            "every warship hull has hardpoints, more on larger hulls, and civilian hulls have none" );
        Require( catalog[bulkheads].Era == ResearchEra.Cislunar && catalog[hardpoints].Era == ResearchEra.Inner && catalog[capital].Era == ResearchEra.Jovian &&
            ResearchUnlocks.Tag( hardpoints ) == "SHIP" && ResearchUnlocks.Of( hardpoints ).Contains( "DESTROYER WEAPON HARDPOINT" ) &&
            ResearchUnlocks.Of( bulkheads ).Contains( "CORVETTE DEFENSE SLOT" ) && ResearchUnlocks.Of( capital ).Contains( "TITAN WEAPON HARDPOINT" ),
            "the research graph names the hardpoints each project opens" );

        var fleet = new FleetSimulation( 3, 37, frontier: true );
        fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) );
        var basic = fleet.Blueprint( HullBlueprint.Destroyer );
        int Weapon( WeaponKind kind ) => (basic with { Weapon = kind }).Variant( ModuleSlot.Weapon );
        byte rail = ShipDesign.MountCode( MountModule.Weapon, Weapon( WeaponKind.Rail ) );
        byte heavy = ShipDesign.MountCode( MountModule.Armor, (int)ArmorModule.Heavy );
        var armed = basic.WithMount( 0, rail );
        Require( basic.Mounts == 0 && armed.Mount( 0 ) == rail && armed.WithMount( 0, 0 ) == basic &&
            armed.Damage == basic.Damage + GameCatalog.Module( ModuleSlot.Weapon, Weapon( WeaponKind.Rail ) ).Damage &&
            armed.Range == basic.Range && fleet.DesignBlock( HullBlueprint.Destroyer, armed ) is null,
            $"a rail battery in the destroyer's open hardpoint adds its damage to each volley ({basic.Damage} to {armed.Damage})" );
        Require( fleet.DesignBlock( HullBlueprint.Destroyer, armed.WithMount( 1, rail ) ) == "A HARDPOINT REQUIRES RESEARCH" &&
            fleet.DesignBlock( HullBlueprint.Destroyer, armed.WithMount( 2, rail ) ) == "WRONG MODULE FOR A HARDPOINT" &&
            fleet.DesignBlock( HullBlueprint.Destroyer, armed.WithMount( 5, rail ) ) == "NO SUCH HARDPOINT ON THIS HULL" &&
            fleet.DesignBlock( HullBlueprint.Scout, basic.WithMount( 0, rail ) ) == "NO SUCH HARDPOINT ON THIS HULL",
            "a hardpoint must exist on the hull, take its kind of module and be researched" );
        var plated = armed.WithMount( 2, heavy );
        Require( plated.Armor == basic.Armor + GameCatalog.Module( ModuleSlot.Armor, (int)ArmorModule.Heavy ).Health &&
            fleet.DesignBlock( HullBlueprint.Destroyer, plated ) is null && plated.ExtraOre >= armed.ExtraOre,
            "heavy plating in a defense slot adds its armor" );
        byte lance = ShipDesign.MountCode( MountModule.Weapon, Weapon( WeaponKind.Lance ) );
        fleet.PlayerFaction.Unlock( hardpoints );
        fleet.PlayerFaction.Unlock( catalog.Resolve( "weapons.particle-lances" ) );
        var lances = basic.WithMount( 0, lance );
        Require( fleet.DesignBlock( HullBlueprint.Destroyer, armed.WithMount( 1, rail ) ) is null &&
            fleet.DesignBlock( HullBlueprint.Destroyer, lances with { Reactor = ReactorModule.Standard } ) == "REACTOR OVERLOAD / CHANGE MODULES" &&
            fleet.DesignBlock( HullBlueprint.Destroyer, lances with { Reactor = ReactorModule.HighOutput } ) is null &&
            !FleetSimulation.PowerFits( HullBlueprint.Corvette, lances with { Reactor = ReactorModule.HighOutput } ),
            "Modular Hardpoints opens the second mount, and a particle lance in a hardpoint needs a bigger reactor than the frame gives" );

        // In the designer, the destroyer lists its hardpoints beside its core slots; a hardpoint is filled by dragging a
        // module card onto it, and the saved design carries it into the yard.
        var designer = new ShipDesigner( );
        designer.Open( fleet, HullBlueprint.Destroyer );
        Span<int> rows = stackalloc int[ShipDesigner.MaxRows];
        int count = ShipDesigner.Rows( HullBlueprint.Destroyer, fleet.TrueScale, rows );
        int first = ShipDesigner.MountRow, last = ShipDesigner.MountRow + 3;
        Require( ShipDesigner.MountRows( rows[..count] ) == 4 && rows[count - 4] == first && rows[count - 1] == last &&
            Enumerable.Range( 0, 800 ).Any( py => Enumerable.Range( 0, 13 ).Any( px =>
                FleetHud.HitDesigner( new( 300 + px * 70, py ), 1280, 800, designer ) == new DesignerHit( DesignerControl.Slot, last ) ) ),
            "the designer lists the destroyer's four hardpoints, and they are interactive" );
        Span<int> ids = stackalloc int[64];
        int choices = ShipDesigner.Choices( HullRole.Destroyer, last, ids );
        Require( ids[0] == 0 && ids[..choices].Contains( heavy ) && !ids[..choices].Contains( rail ) &&
            ShipDesigner.Choices( HullRole.Destroyer, first, ids ) == 1 + GameCatalog.Options( ModuleSlot.Weapon ).Length,
            "a defense slot offers EMPTY, armor and shields, and a weapon hardpoint offers every weapon" );
        designer.Click( fleet, new( DesignerControl.Slot, last ) );
        Require( designer.Slot != last && designer.Message == $"HARDPOINT OPENS WITH {FleetSimulation.Tech( bulkheads ).Name}",
            "a locked defense slot names the research that opens it" );
        designer.Click( fleet, new( DesignerControl.Slot, first ) );
        designer.Click( fleet, new( DesignerControl.Module, rail ) );
        Require( designer.Preview.Damage == armed.Damage && designer.Draft.Mounts == 0, "a picked card previews its damage before it is placed" );
        designer.Release( new( DesignerControl.Slot, first ) );
        designer.Click( fleet, new( DesignerControl.Save ) );
        Require( designer.Message == "DESIGN SAVED / NEW BUILDS AND REFITS" && fleet.Blueprint( HullBlueprint.Destroyer ).Mount( 0 ) == rail,
            "the saved destroyer design carries the rail battery in its hardpoint" );
        Console.WriteLine( $"PASS: hardpoints (Frontier, seed 37: destroyer {basic.Damage} to {armed.Damage} damage with one rail hardpoint; " +
            $"armor {basic.Armor} to {plated.Armor} with heavy plating in a defense slot)." );
    }

    private sealed class ProfileCombatRules( WeaponProfile profile ) : ICombatRules {
        public int Tick => 0;
        public int SlotsInUse => 2;
        public bool IsHostile( int faction, int toward ) => faction != toward;
        public bool CanAutoFire( int ship ) => ship == 0;
        public WeaponProfile Weapon( int ship ) => profile;
        public void SquadDestroyed( int squad ) { }
    }

    private static void VerifySmallBodyArrivals( ) {
        foreach ( string id in new[] { "pallas", "psyche", "ceres" } ) {
            int target = Ephemeris.Sol.Find( id );
            var fleet = new FleetSimulation( 3, 37, frontier: true );
            var scout = new FleetSelection( 0 );
            fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
            Require( fleet.BeginSurvey( scout, target ), $"the scout takes the {fleet.BodyName( target )} survey" );
            int route = fleet.RouteTicks( scout ), limit = fleet.Tick + route + 60 * Pacing.TicksPerDay;
            for ( ; fleet.Tick < limit && !fleet.HasDeposit( target ) && fleet.SolPhase( 0 ) != PilotPhase.Lost; fleet.Step( ) ) { }
            Require( fleet.SolPhase( 0 ) != PilotPhase.Lost, $"the scout reaches {fleet.BodyName( target )} without hitting it" );
            Require( fleet.HasDeposit( target ),
                $"the scout completes the {fleet.BodyName( target )} survey ({fleet.SolPhase( 0 )}, {fleet.SolDeltaV( 0 ):F2} km/s left, day {fleet.Tick / Pacing.TicksPerDay} of {route / Pacing.TicksPerDay})" );
            Console.WriteLine( $"PASS: {fleet.BodyName( target )} surveyed on day {fleet.Tick / Pacing.TicksPerDay} of a {route / Pacing.TicksPerDay}-day route with {fleet.SolDeltaV( 0 ):F2} km/s left" );
        }
    }

    private static void Require( bool condition, string name ) {
        if ( !condition ) throw new InvalidOperationException( $"Fleet qualification failed: {name}." );
    }
}
