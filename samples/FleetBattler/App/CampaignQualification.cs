using System.Numerics;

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
    VerifyCloseCamera( frontier );
    Console.WriteLine( "PASS: Awaiting departure marks the destination without emitting a route." );
    Console.WriteLine( $"PASS: Two corvettes repaired, 128 systems charted, {favorable} favorable generated worlds, first contact spawned." );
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
