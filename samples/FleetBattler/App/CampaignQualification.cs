using System.Numerics;

namespace FleetBattler;

// The --view-test preflight: headless checks of repairs, the first crossing, Proxima's stockpile, the procedural galaxy,
// body rotation and galaxy-map picking, run before the window opens.
internal static class CampaignQualification {
internal static void Run( ) {
    VerifyWeeklyProductionAndRivals();
    VerifyFundedResearch();
    VerifyCommandFeedback();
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
            if ( !double.IsFinite( position.X ) || !double.IsFinite( position.Y ) )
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
         proxima.WorldTick != frontier.WorldTick || proxima.Ore != solOre + 45 || frontier.Ore != proxima.Ore ||
         proxima.RequiresDrive( CelestialSystem.OuterBelt ) || !frontier.RequiresDrive( CelestialSystem.OuterBelt ) ||
         !proxima.BeginSurvey( new( proxima.FirstPlayerSquad() ), CelestialSystem.OuterBelt ) )
        throw new InvalidOperationException( "The arriving scout must add its supplies to the faction's stores and be able to survey Proxima's outer belt without Sol's drive unlock." );
    frontier.PlayerFaction.Unlock( ResearchTopic.Drive );
    if ( !proxima.DriveUpgrade ) throw new InvalidOperationException( "Completed technology must be available to the faction in Proxima." );
    proxima.ReceiveTravelHulls( [new( HullRole.Colony, default, 50, 0, 0, FleetStance.Passive, "COLONY TEST" )], default, survey: false );
    if ( proxima.FindColonyShip( FleetSimulation.Homeworld, [] ) is null )
        throw new InvalidOperationException( "An orbiting colony ship must be offered without selecting a hull." );

    var stagingFleet = new FleetSimulation( FleetSimulation.DefaultShips, 37, frontier: true, battle: false );
    var staging = ScenarioCatalog.Load( "frontier" ) with { StartingSites = [PlanetFacility.Yard], Stores = new( 200, 200 ) };
    stagingFleet.StartScenario( staging );
    stagingFleet.PlayerFaction.Unlock( ResearchTopic.Fusion );
    if ( stagingFleet.MissingCrossing is not { } gap || stagingFleet.LaunchBlock( [] ) != $"RESEARCH {ResearchCatalog.Current[gap].Name}" )
        throw new InvalidOperationException( "Fusion alone must not launch the first crossing: its crossing research comes first." );
    foreach ( var topic in ResearchCatalog.Current.Crossing ) stagingFleet.PlayerFaction.Unlock( topic );
    var crew = new CommandSelection( stagingFleet.Capacity );
    if ( stagingFleet.SelectExpedition( crew ) != 2 || stagingFleet.Depart( crew.Ships, stagingFleet.Tick ) is not { Hulls.Length: 2 } )
        throw new InvalidOperationException( "A commissioned yard, fusion, the crossing research and a ready expedition pair must unlock the first crossing." );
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
    FleetSelection voyager = new( frontier.FirstPlayerSquad() );
    var selected = new CommandSelection( frontier.Capacity );
    selected.Squadron( frontier, voyager.Squad, SelectionMode.Replace );
    int mars = SolarCatalog.Find( "mars" );
    if ( !selected.Issue( frontier, default, orbit: mars ) ||
         frontier.RoutePhase( voyager ) != NavigationPhase.Window || frontier.ScheduledArrivalTicks( voyager ) <= frontier.DepartureTicks( voyager ) )
        throw new InvalidOperationException( "The scout should be awaiting its Mars departure." );
    var preview = new SolarRoutePreview();
    Span<BattleEffect> effects = stackalloc BattleEffect[BattleDraw.RouteCapacity];
    if ( preview.Fill( frontier, voyager, default, new( 1280, 800 ), 1, effects ) != 0 )
        throw new InvalidOperationException( "A pending departure must not emit route or prediction markers." );
    var view = new FrameView( 0 );
    view.ScreenBodies[mars] = new Vector4( 480, 300, 2, .5f );
    if ( view.WaitingDestination( frontier, voyager ) != view.ScreenBodies[mars] )
        throw new InvalidOperationException( "A pending departure must still mark the current position of its destination." );
    VerifyMapAndOutliner( frontier, selected );
    VerifyCloseCamera( frontier );
    Console.WriteLine( "PASS: Awaiting departure marks the destination without emitting a route." );
    Console.WriteLine( $"PASS: Two corvettes repaired, 128 systems charted, {favorable} favorable generated worlds, first contact spawned." );
}

private static void VerifyCommandFeedback() {
    var fleet = new FleetSimulation( 3, 37, frontier: true, battle: false );
    var scenario = ScenarioCatalog.Load( "frontier" );
    fleet.StartScenario( scenario with { StartingSites = [PlanetFacility.Lab, PlanetFacility.Yard, PlanetFacility.Skimmer], Stores = new( 200, 100, 80 ) } );
    const int earth = FleetSimulation.Homeworld;
    int jupiter = SolarCatalog.Find( "jupiter" );
    var constructor = new FleetSelection( 1, fleet.FirstShip( 1 ) );
    if ( !fleet.Orbit( constructor, jupiter ) ) throw new InvalidOperationException( "Jupiter's constructor order never reached flight planning." );
    for ( int i = 0; i < 12 && !fleet.RouteExceedsRange( constructor ); ++i ) fleet.Step();
    if ( fleet.Propellant( constructor ) is not { Fraction: > .99f } fuel || !fleet.RouteExceedsRange( constructor ) ||
         fleet.RouteFuelRequired( constructor ) <= fuel.DeltaV || fleet.ArrivalForShip( constructor.Ship ).Status != ArrivalStatus.OutOfRange )
        throw new InvalidOperationException( $"A full constructor's infeasible Jupiter route must report the computed fuel shortfall ({fleet.RoutePhase( constructor )}, {fleet.RouteFuelRequired( constructor ):F2})." );
    double required = fleet.RouteFuelRequired( constructor );
    fleet.PlayerFaction.Unlock( ResearchTopic.Drive );
    fleet.Step(); // The orbital port applies the new drive to the same hull.
    if ( !fleet.Orbit( constructor, jupiter ) ) throw new InvalidOperationException( "Long Burn Drive Jupiter order was refused." );
    for ( int i = 0; i < 12 && fleet.DepartureTicks( constructor ) == 0; ++i ) fleet.Step();
    if ( fleet.RouteExceedsRange( constructor ) || fleet.DepartureTicks( constructor ) <= 0 || fleet.ScheduledArrivalTicks( constructor ) <= 0 )
        throw new InvalidOperationException( $"Long Burn Drive should let the first constructor schedule Jupiter ({fleet.RoutePhase( constructor )})." );

    var corvette = new ExpeditionHull( HullRole.Corvette, default, 72, 0, 0, FleetStance.Normal, "ARROW" );
    int first = fleet.Count;
    fleet.ReceiveTravelHulls( [corvette, corvette with { Name = "LANCE" }], default, survey: false );
    int squad = fleet.SquadronOf( first );
    var selection = new CommandSelection( fleet.Capacity );
    selection.Click( fleet, first, false, SelectionMode.Replace );
    selection.Click( fleet, first + 1, false, SelectionMode.Add );
    if ( !fleet.MergeFleets( selection.Ships ) || fleet.FleetDisplayName( squad ) != fleet.DefaultFleetName( squad ) ||
         !fleet.RenameFleet( squad, "MARS PATROL" ) || fleet.ShipName( first ) != "ARROW" || fleet.ShipName( first + 1 ) != "LANCE" ||
         fleet.ArrivalForSelection( selection.Ships ) is not { Status: ArrivalStatus.Parked, Body: earth } )
        throw new InvalidOperationException( "A merged fleet needs its own name and the ships' real parking location." );

    if ( !fleet.QueueShip( earth, HullBlueprint.Corvette ) ) throw new InvalidOperationException( "Brownout qualification could not queue a corvette." );
    fleet.PlayerFaction.Energy = 0;
    int remaining = fleet.ShipRemaining( earth );
    fleet.Step();
    var standard = fleet.SitePlan( PlanetFacility.Solar ).Cost;
    var emergency = fleet.ConstructionCost( PlanetFacility.Solar );
    if ( !fleet.PowerShortage || fleet.WeeklyPowerBalance >= 0 || fleet.YardPauseReason( earth ) is null ||
         fleet.ShipRemaining( earth ) != remaining || emergency.Energy != 0 || emergency.Ore <= standard.Ore )
        throw new InvalidOperationException( "A brownout must pause naval assembly and offer an ore-only solar recovery price." );
    int ore = fleet.Ore;
    if ( !fleet.BuildFacility( earth, PlanetFacility.Solar, new( 2, fleet.FirstShip( 2 ) ) ) || fleet.Ore != ore - emergency.Ore )
        throw new InvalidOperationException( "A constructor must be able to buy emergency solar with ore." );
    fleet.PlayerFaction.Energy = 30;
    if ( !fleet.CancelSite( earth, PlanetFacility.Solar ) || fleet.Ore != ore || fleet.Energy != 30 )
        throw new InvalidOperationException( "Cancelling emergency solar after power recovers must refund its actual price." );
    fleet.Step();
    if ( fleet.YardPauseReason( earth ) is not null || fleet.ShipRemaining( earth ) >= remaining )
        throw new InvalidOperationException( "Naval assembly must resume when the grid has power." );
    Console.WriteLine( $"PASS: Jupiter constructor ({required:F2} needed vs {fuel.DeltaV:F2} km/s, scheduled with Long Burn Drive), separate fleet names and brownout recovery." );
}

private static void VerifyWeeklyProductionAndRivals() {
    using var coarse = Pacing.Coarse( 60 );
    var fleet = new FleetSimulation( 3, 37, frontier: true );
    var scenario = ScenarioCatalog.Load( "frontier" ) with {
        StartingSites = [PlanetFacility.Lab, PlanetFacility.Solar, PlanetFacility.Skimmer], Stores = new( 50, 50, 50 )
    };
    fleet.StartScenario( scenario );
    if ( Pacing.Table.ProductionCycleTicks != Pacing.Ticks( 7 ) || fleet.RivalStandings[0].Winner != FactionId.Sol ||
         fleet.Science != 62 || Pacing.Table.FirstRaidTicks < Pacing.Ticks( 730 ) )
        throw new InvalidOperationException( "Sol should win the first lab milestone and receive one grant before the first production week." );
    var start = new BodyOutput( fleet.Ore, fleet.Energy, fleet.Science );
    while ( fleet.Tick < Pacing.Ticks( 7 ) - 1 ) fleet.Step();
    if ( start != new BodyOutput( fleet.Ore, fleet.Energy, fleet.Science ) )
        throw new InvalidOperationException( "Campaign production changed before the week ended." );
    fleet.Step();
    var net = new BodyOutput( fleet.OreIncome, fleet.EnergyIncome - fleet.EnergyUpkeep, fleet.ScienceIncome );
    var expected = start + Earned( 1 );
    if ( expected != new BodyOutput( fleet.Ore, fleet.Energy, fleet.Science ) )
        throw new InvalidOperationException( "Ore, energy and science did not settle at the reduced rate on the weekly boundary." );
    while ( fleet.Tick < Pacing.Ticks( 35 ) ) fleet.Step();
    if ( start + Earned( 5 ) != new BodyOutput( fleet.Ore, fleet.Energy, fleet.Science ) )
        throw new InvalidOperationException( "Fractional weekly yields must carry across settlement weeks." );
    var rival = fleet.RivalStandings[2];
    while ( fleet.Tick < rival.Deadline ) fleet.Step();
    if ( fleet.RivalStandings[2] is not { Winner: FactionId.Compact, PlayerCompleted: false } )
        throw new InvalidOperationException( "The Combine must win its shipyard milestone if Sol does not commission a yard first." );
    var open = ResearchCatalog.Current.Resolve( "OpenModelExchange" );
    var closed = ResearchCatalog.Current.Resolve( "FoundryNetwork" );
    int rate = fleet.ResearchRate;
    fleet.PlayerFaction.Unlock( open );
    if ( fleet.ResearchRate != rate + 2 || fleet.ResearchBlock( closed ) != $"SPECIALIZED IN {FleetSimulation.Tech( open ).Name}" ||
         fleet.Relationship( FactionId.Sol, FactionId.Consortium ) != Disposition.Allied ||
         fleet.Relationship( FactionId.Sol, FactionId.Compact ) != Disposition.Neutral )
        throw new InvalidOperationException( "The computing charter must improve throughput, open one alliance, and lock out the competing charter." );
    Console.WriteLine( "PASS: weekly production, first-completion grants, rival deadlines, and competing computing charters." );

    BodyOutput Earned( int weeks ) => new( (int)(fleet.ProductionRate( net.Ore ) * weeks),
        (int)(fleet.ProductionRate( net.Energy ) * weeks), (int)(fleet.ProductionRate( net.Science ) * weeks) );
}

private static void VerifyFundedResearch() {
    using var coarse = Pacing.Coarse( 60 );
    var fleet = new FleetSimulation( 3, 37, frontier: true );
    fleet.StartScenario( ScenarioCatalog.Load( "frontier" ) with {
        StartingSites = [PlanetFacility.Lab], Stores = new( 50, 50, 300 )
    } );
    int reserves = fleet.Science;
    var topic = ResearchTopic.Industry;
    if ( !fleet.StartResearch( topic ) || fleet.Science != reserves || fleet.ResearchScienceFunded != 0 )
        throw new InvalidOperationException( "Starting research should pay setup costs and wait for fresh science." );
    while ( fleet.Tick < Pacing.Ticks( 7 ) - 1 ) fleet.Step();
    if ( fleet.ResearchScienceFunded != 0 || fleet.Researched( topic ) )
        throw new InvalidOperationException( "Stockpiled science must not fund a project before the first lab payout." );
    fleet.Step();
    int firstOutput = (int)fleet.ProductionRate( fleet.ScienceIncome );
    // Spare stored science beyond what the project still needs is also burned into its work each week.
    int burned = fleet.ScienceBurned;
    if ( fleet.ResearchScienceFunded != firstOutput * 2 || fleet.Science != reserves - firstOutput - burned )
        throw new InvalidOperationException( "New lab output must go to active research and draw a matching amount from reserves." );
    if ( !fleet.CancelResearch() || fleet.Science != reserves - firstOutput - burned || !fleet.StartResearch( topic ) )
        throw new InvalidOperationException( "Cancelling research must not refund analysis already performed." );
    while ( !fleet.Researched( topic ) && fleet.Tick < Pacing.Ticks( 300 ) ) fleet.Step();
    if ( !fleet.Researched( topic ) || fleet.ResearchScienceFunded != 0 )
        throw new InvalidOperationException( "Research should complete once work and lab funding are both finished." );
    fleet.PlayerFaction.Unlock( ResearchTopic.Astrometry );
    fleet.PlayerFaction.Unlock( ResearchTopic.HeavyIndustry );
    var catalog = ResearchCatalog.Current;
    fleet.PlayerFaction.Unlock( catalog.Resolve( "ParallelComputing" ) );
    if ( fleet.ResearchBlock( catalog.Resolve( "MachinePerception" ) ) != "SURVEY BEYOND EARTH AND LUNA" ||
         fleet.ResearchBlock( catalog.Resolve( "AutonomousFabrication" ) ) != "OPERATE EXTRACTION AWAY FROM EARTH" )
        throw new InvalidOperationException( "Advanced computing must require field evidence in addition to its predecessor technologies." );
    Console.WriteLine( "PASS: lab-funded projects, reserve matching, cancellation and fieldwork gates." );
}

private static void VerifyMapAndOutliner( FleetSimulation fleet, CommandSelection selected ) {
    int earth = FleetSimulation.Homeworld, moon = SolarCatalog.Find( "moon" ), mars = SolarCatalog.Find( "mars" );
    var bodies = new Vector4[fleet.Bodies.Length];
    bodies[earth] = new( 400, 320, 3, .5f );
    bodies[moon] = new( 580, 320, 1, .5f );
    var frame = new FlightHudFrame { Fleet = fleet, Width = 660, Height = 500, Bodies = bodies, WorldPerPixel = 50_000 };
    var owners = new int[bodies.Length];
    var pinned = new bool[bodies.Length];
    var totals = new BodyOutput[bodies.Length];
    var combined = new bool[bodies.Length];
    var earthOutput = new BodyOutput( 0, 3, 6 );
    var moonOutput = new BodyOutput( 3, 8, 0 );
    totals[earth] = earthOutput;
    totals[moon] = moonOutput;
    FleetHud.ResolveMapBodies( frame, 1, owners, pinned );
    FleetHud.CombineMapProduction( owners, totals, combined );
    if ( owners[moon] != earth || totals[earth] != new BodyOutput( 3, 11, 6 ) || totals[moon].Any || !combined[earth] )
        throw new InvalidOperationException( "Zoomed-out Earth production must include Luna exactly once." );
    frame.WorldPerPixel = 1_000;
    totals[earth] = earthOutput;
    totals[moon] = moonOutput;
    FleetHud.ResolveMapBodies( frame, 1, owners, pinned );
    FleetHud.CombineMapProduction( owners, totals, combined );
    if ( owners[moon] != moon || totals[earth] != earthOutput || totals[moon] != moonOutput || combined[earth] )
        throw new InvalidOperationException( "Separate moon labels must keep their own output." );
    int member = fleet.FirstShip( 1 );
    selected.Click( fleet, member, squad: false, SelectionMode.Add );
    if ( !selected.Issue( fleet, default, orbit: mars ) ) throw new InvalidOperationException( "Mars fleet order failed." );
    fleet.Step();
    var arrival = fleet.ArrivalForSelection( selected.Ships );
    if ( arrival.Body != mars || arrival.Ticks <= 0 || arrival.Status is not (ArrivalStatus.Estimated or ArrivalStatus.Scheduled) )
        throw new InvalidOperationException( "A multi-ship selection must show a common Mars arrival." );
    if ( !fleet.Orbit( new( 1 ), moon ) || fleet.ArrivalForSelection( selected.Ships ).Status != ArrivalStatus.Mixed )
        throw new InvalidOperationException( "Different destinations must not share a fleet ETA." );
    var panels = new HudPanels();
    if ( FleetHud.Hit( new( 149, 75 ), 660, 500, fleet, -1, panels ).Action != HudAction.ToggleOutliner ||
         FleetHud.Hit( new( 137, 94 ), 660, 500, fleet, -1, panels ).Action != HudAction.FilterOutliner ||
         FleetHud.Hit( new( 40, 116 ), 660, 500, fleet, -1, panels ).Action != HudAction.Squad )
        throw new InvalidOperationException( "The outliner's controls and first fleet row must be selectable." );
    panels.OutlinerFilter = FleetFilter.Naval;
    if ( FleetHud.Hit( new( 40, 116 ), 660, 500, fleet, -1, panels ).Action == HudAction.Squad )
        throw new InvalidOperationException( "The naval filter must hide civilian rows." );
    panels.OutlinerCollapsed = true;
    int scroll = 0;
    if ( FleetHud.ScrollOutliner( new( 40, 116 ), 660, 500, fleet, 1, ref scroll, panels ) ||
         FleetHud.Hit( new( 149, 75 ), 660, 500, fleet, -1, panels ).Action != HudAction.ToggleOutliner )
        throw new InvalidOperationException( "The collapsed outliner must release the map and retain its reopen control." );
    Console.WriteLine( "PASS: combined production, separate moon labels, fleet ETAs, and collapsible filtered outliner." );
}

private static void VerifyCloseCamera( FleetSimulation fleet ) {
    int saturn = SolarCatalog.Find( "saturn" );
    var body = fleet.VisualBody( saturn, 1 );
    float frameHeight = SystemNavigator.FrameZoom( fleet, saturn ) * fleet.BoardRadius;
    if ( frameHeight > body.Radius * 39.1f || frameHeight < SolarCatalog.Get( SolarCatalog.Find( "titan" ) ).Axis * fleet.BoardRadius )
        throw new InvalidOperationException( "Saturn's navigator view must show the planet and Titan without framing distant Phoebe." );
    var camera = new SystemCamera( fleet );
    camera.LookAt( fleet, body.Center );
    camera.Orbit( 0, -camera.Tilt / CameraLimits.Current.TiltPerPixel );
    camera.Zoom = SystemCamera.ClosestZoom( fleet );
    camera.Update( fleet, 1, 10 );
    var frame = camera.Frame( fleet, 1.6f, 1 );
    if ( frame.EyeDistance <= body.Radius * 2.2f || frame.HalfHeight >= body.Radius )
        throw new InvalidOperationException( "A close view of Saturn must keep its rings inside the depth range without backing the zoom out." );
    var size = new Size( 1280, 800 );
    var pixel = new Point( 770, 292 );
    if ( !FrameView.TryViewPoint( pixel, size, frame.InverseViewProjection, frame.Origin, out var point ) ||
         WorldPoint.Distance( frame.Origin, point ) > frame.HalfHeight )
        throw new InvalidOperationException( "Picking the pan and zoom plane near edge-on must remain local to the view." );
    camera.ZoomBy( fleet, -3, point );
    for ( int i = 0; i < 10; ++i ) {
        camera.Update( fleet, 1, .02f );
        frame = camera.Frame( fleet, 1.6f, 1 );
        var at = CelestialSystem.Project( new BodyPose( point, 0 ), frame.Origin, fleet.BoardRadius, frame.ViewProjection,
            size.Width, size.Height, frame.HalfHeight );
        if ( Vector2.Distance( new Vector2( at.X, at.Y ), new Vector2( pixel.X + .5f, pixel.Y + .5f ) ) > .5f )
            throw new InvalidOperationException( "Zooming must keep the point under the cursor throughout the animation." );
    }
}
}
