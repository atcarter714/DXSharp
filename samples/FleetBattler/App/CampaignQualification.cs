namespace FleetBattler;

// The --view-test preflight: headless checks of repairs, the first crossing, Proxima's stockpile, the procedural galaxy,
// body rotation and galaxy-map picking, run before the window opens.
internal static class CampaignQualification {
internal static void Run( ) {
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
}
