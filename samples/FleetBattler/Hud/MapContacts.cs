using System.Numerics;
using FleetBattler.Orbits;

namespace FleetBattler;

// A hostile squad as the map shows it: where it falls on screen, or, off screen or behind the camera, a point far out
// along the direction to it from the middle of the screen, for the pointer at the edge.
internal readonly record struct MapContact( Vector2 Pixel, bool OnScreen, int Squad, FactionId Faction, int Ships, int Ship = -1 );

// Identifies a voyage even after arrivals compact the underlying lists.
internal readonly record struct CivilianContact( int Route, double Launch, bool Back = false, bool Claim = false );
internal readonly record struct MapHaul( CivilianContact Contact, Vector2 Pixel, Vector2 Heading, FactionId Operator,
    FreightLoad Load, int Origin, int Destination, double Speed, double Course, bool OnScreen, int OrbitFrame = 0 );

internal readonly record struct ForeignContact( int Ship, int Generation );
internal readonly record struct ContactIntel( FactionId Faction, int Ships, double Course, double Speed, int Destination );

internal static class MapContacts {
    internal static bool FilesFlightPlan( FleetSimulation fleet, in MapHaul haul ) => !haul.Contact.Claim &&
        (haul.Operator == FactionId.Merchants || fleet.Relationship( FactionId.Sol, haul.Operator ) == Disposition.Allied);

    internal static int Forecast( FleetSimulation fleet, CivilianContact? civilian, ForeignContact? foreign,
        float interpolation, Span<WorldPoint> points, out ContactIntel? intel, Span<double> flightTimes = default, bool local = false ) {
        intel = null;
        if ( !flightTimes.IsEmpty ) flightTimes[0] = double.NaN;
        if ( !fleet.TrueScale || points.Length < 2 ) return 0;
        double now = fleet.SolNow - (1 - (double)interpolation) * Pacing.CalendarMinutesPerTick * 60;
        if ( civilian is { Claim: false } filed ) {
            foreach ( var haul in fleet.Hauls ) {
                if ( haul.Lane != filed.Route || haul.Back != filed.Back || haul.Launch != filed.Launch ) continue;
                var op = FleetSimulation.Freight.Lanes[haul.Lane].Operator;
                if ( op != FactionId.Merchants && fleet.Relationship( FactionId.Sol, op ) != Disposition.Allied ) break;
                double start = Math.Max( haul.Launch, now );
                for ( int i = 0; i < points.Length; ++i ) {
                    double t = i == points.Length - 1 ? haul.Arrive : start + (haul.Arrive - start) * i / (points.Length - 1);
                    if ( fleet.HaulPosition( haul, t ) is not { } position ) return i;
                    if ( local && haul.Center != 0 ) {
                        var center = fleet.Physical.Ephemeris.PositionOf( haul.Center, t );
                        position = position.Offset( -center.X, -center.Y, -center.Z );
                    }
                    points[i] = position;
                    if ( i < flightTimes.Length ) flightTimes[i] = t;
                }
                return points.Length;
            }
        }
        if ( foreign is { } contact && fleet.Alive( contact.Ship ) && fleet.ShipGeneration( contact.Ship ) == contact.Generation ) {
            var flight = fleet.SolFlight!;
            int ship = contact.Ship;
            var system = fleet.Physical.Ephemeris;
            int body = flight.Body[ship];
            var track = new CoastState( body, flight.Position[ship], flight.Velocity[ship], fleet.SolNow );
            var (_, velocity) = PatchedConics.Heliocentric( system, track );
            int length = Estimate( fleet, track, fleet.VisualPosition( ship, interpolation ), points, out int encounter );
            intel = new( fleet.FactionOf( ship ), fleet.ShipCount( fleet.SquadronOf( ship ) ), Course( velocity ), velocity.Length, encounter );
            return length;
        }
        if ( civilian is not { } unfiled ) return 0;
        if ( unfiled.Claim ) {
            foreach ( var voyage in fleet.ClaimVoyages ) {
                if ( voyage.Org != unfiled.Route || voyage.Launch != unfiled.Launch || !fleet.MetOrganization( voyage.Org ) ||
                     fleet.ClaimState( voyage, now ) is not { } state ) continue;
                int length = EstimateObserved( fleet, state.Position, state.Velocity, now, points, out int encounter );
                intel = new( OrganizationTable.Members[voyage.Org], 1, Course( state.Velocity ), state.Velocity.Length, encounter );
                return length;
            }
        } else {
            foreach ( var haul in fleet.Hauls ) {
                if ( haul.Lane != unfiled.Route || haul.Back != unfiled.Back || haul.Launch != unfiled.Launch ||
                     fleet.HaulState( haul, now ) is not { } state ) continue;
                int length = EstimateObserved( fleet, state.Position, state.Velocity, now, points, out int encounter );
                intel = new( FleetSimulation.Freight.Lanes[haul.Lane].Operator, 1, Course( state.Velocity ), state.Velocity.Length, encounter );
                return length;
            }
        }
        return 0;
    }

    private static double Course( Vector3d velocity ) => (Math.Atan2( velocity.X, velocity.Y ) * (180 / Math.PI) + 360) % 360;

    private static int EstimateObserved( FleetSimulation fleet, WorldPoint position, Vector3d velocity, double now,
        Span<WorldPoint> points, out int encounter ) =>
        Estimate( fleet, PatchedConics.Capture( fleet.Physical.Ephemeris, new( position.X, position.Y, position.Z ), velocity, now ),
            position, points, out encounter );

    // Coast the observed position and motion. A sphere-of-influence crossing is a possible encounter only.
    private static int Estimate( FleetSimulation fleet, CoastState state, WorldPoint start, Span<WorldPoint> points, out int encounter ) {
        var system = fleet.Physical.Ephemeris;
        var orbit = Kepler.Elements( state.Position, state.Velocity, system.Mu[state.Body], state.Time );
        bool perception = ResearchCatalog.Current.TryResolve( "MachinePerception", out var topic ) && fleet.Researched( topic );
        double horizon = (state.Body == 0 ? perception ? 270 : 180 : perception ? 4 : 2) * Ephemeris.Day;
        if ( state.Body != 0 && orbit.Bound && orbit.Apoapse < system.SphereOfInfluence[state.Body] )
            horizon = Math.Min( horizon, Math.PI * Math.Sqrt( Math.Pow( orbit.SemiMajorAxis, 3 ) / system.Mu[state.Body] ) );
        double step = horizon / (points.Length - 1);
        encounter = -1;
        points[0] = start;
        Span<SphereChange> changes = stackalloc SphereChange[8];
        for ( int i = 1; i < points.Length; ++i ) {
            var next = PatchedConics.Coast( system, state, step, changes, out int count );
            if ( next.Time <= state.Time || !double.IsFinite( next.Position.Length ) ) return i;
            state = next;
            var (position, _) = PatchedConics.Heliocentric( system, state );
            points[i] = new( position.X, position.Y, position.Z );
            foreach ( var change in changes[..Math.Min( count, changes.Length )] ) {
                if ( change.Event != CoastEvent.Entered ) continue;
                encounter = change.To;
                return i + 1;
            }
            if ( count > 0 && changes[Math.Min( count, changes.Length ) - 1].Event == CoastEvent.Impact ) return i + 1;
        }
        return points.Length;
    }
    internal static CivilianContact? PickTraffic( ReadOnlySpan<MapHaul> markers, ReadOnlySpan<bool> shown, Vector2 pixel, float scale ) {
        CivilianContact? picked = null;
        float nearest = 36 * scale * scale;
        for ( int i = 0; i < markers.Length; ++i ) {
            if ( !shown[i] ) continue;
            float distance = Vector2.DistanceSquared( markers[i].Pixel, pixel );
            if ( distance >= nearest ) continue;
            nearest = distance;
            picked = markers[i].Contact;
        }
        return picked;
    }

    // Foreign squads are smaller than a pixel at system scale, so put an inspectable mark on visible squadrons.
    internal static int Gather( FleetSimulation fleet, Matrix4x4 viewProjection, WorldPoint origin, Vector2 dimensions,
        float interpolation, Span<MapContact> output ) {
        if ( !fleet.CanSeeContacts ) return 0;
        int count = 0;
        for ( int squad = 0; squad < fleet.SquadCount && count < output.Length; ++squad ) {
            int ships = fleet.ShipCount( squad );
            if ( ships == 0 || fleet.IsPlayerSquad( squad ) ) continue;
            int lead = LeadShip( fleet, squad );
            if ( lead < 0 ) continue;
            var world = fleet.VisualCenter( new FleetSelection( squad ), interpolation );
            output[count++] = new( Place( world, origin, viewProjection, dimensions, out bool onScreen ), onScreen, squad,
                fleet.FactionOf( lead ), ships, lead );
        }
        return count;
    }

    // Haulers and claim ships in flight that fall on screen. Haulers broadcast their transponders, so the map shows them in
    // any campaign.
    internal static int GatherHauls( FleetSimulation fleet, Matrix4x4 viewProjection, WorldPoint origin, Vector2 dimensions,
        float interpolation, CivilianContact? selected, Span<MapHaul> output, out MapHaul? inspected ) {
        inspected = null;
        if ( !fleet.FreightActive ) return 0;
        double now = fleet.SolNow - (1d - Math.Clamp( interpolation, 0, 1 )) * Pacing.CalendarMinutesPerTick * 60;
        var lanes = FleetSimulation.Freight.Lanes;
        int count = 0;
        foreach ( var haul in fleet.Hauls ) {
            if ( fleet.HaulState( haul, now ) is not { } state ) continue;
            var contact = new CivilianContact( haul.Lane, haul.Launch, haul.Back );
            Add( contact, state, lanes[haul.Lane].Operator, haul.Load, haul.Origin, haul.Destination, haul.Center, output, ref count, ref inspected );
        }
        // A claim ship shows once Sol knows its organization: what it is racing for is news only then.
        foreach ( var voyage in fleet.ClaimVoyages ) {
            if ( !fleet.MetOrganization( voyage.Org ) || fleet.ClaimState( voyage, now ) is not { } state ) continue;
            var contact = new CivilianContact( voyage.Org, voyage.Launch, Claim: true );
            Add( contact, state, OrganizationTable.Members[voyage.Org], default, FleetSimulation.Belt.Charters[voyage.Org].Home,
                voyage.Body, voyage.Center, output, ref count, ref inspected );
        }
        return count;

        void Add( CivilianContact contact, (WorldPoint Position, Vector3d Velocity) state, FactionId owner,
            FreightLoad load, int from, int to, int frame, Span<MapHaul> markers, ref int next, ref MapHaul? inspection ) {
            var pixel = Place( state.Position, origin, viewProjection, dimensions, out bool visible );
            if ( !visible && contact != selected ) return;
            var velocity = state.Velocity;
            var heading = visible ? ProjectHeading( state.Position, velocity, origin, viewProjection, dimensions ) : default;
            double course = Course( velocity );
            var marker = new MapHaul( contact, pixel, heading, owner, load, from, to, velocity.Length, course, visible, frame );
            if ( contact == selected ) inspection = marker;
            if ( visible && next < markers.Length ) markers[next++] = marker;
        }
    }

    // Project the tangent at the contact rather than subtracting two quantized screen positions.
    private static Vector2 ProjectHeading( WorldPoint position, Vector3d velocity, WorldPoint origin, Matrix4x4 matrix, Vector2 size ) {
        var local = WorldPoint.Delta( position, origin );
        var point = Vector4.Transform( new Vector4( local.X, local.Z, local.Y, 1 ), matrix );
        var tangent = Vector4.Transform( new Vector4( (float)velocity.X, (float)velocity.Z, (float)velocity.Y, 0 ), matrix );
        var direction = new Vector2( (tangent.X * point.W - point.X * tangent.W) * size.X,
            (point.Y * tangent.W - tangent.Y * point.W) * size.Y );
        float magnitude = direction.LengthSquared( );
        return magnitude > 0 && float.IsFinite( magnitude ) ? direction / MathF.Sqrt( magnitude ) : default;
    }

    // Where a world point falls on screen. One behind the camera projects mirrored through the middle, so it is turned
    // back and pushed out past the edge: the pointer then shows the way to turn.
    internal static Vector2 Place( WorldPoint world, WorldPoint origin, Matrix4x4 viewProjection, Vector2 dimensions, out bool onScreen ) {
        var local = world - origin;
        var clip = Vector4.Transform( new Vector4( local.X, 0.1f + (float)(world.Z - origin.Z), local.Y, 1 ), viewProjection );
        var half = dimensions * 0.5f;
        if ( clip.W <= 1e-6f ) {
            var away = new Vector2( clip.X, -clip.Y );
            away = away.LengthSquared( ) > 1e-12f ? Vector2.Normalize( away ) : Vector2.UnitY;
            onScreen = false;
            return half + away * (dimensions.X + dimensions.Y);
        }
        var pixel = (new Vector2( clip.X, -clip.Y ) / clip.W + Vector2.One) * half;
        onScreen = pixel.X >= 0 && pixel.Y >= 0 && pixel.X <= dimensions.X && pixel.Y <= dimensions.Y;
        return pixel;
    }

    private static int LeadShip( FleetSimulation fleet, int squad ) {
        for ( int ship = fleet.FirstShip( squad ); ship >= 0 && ship < fleet.Count; ++ship )
            if ( fleet.Alive( ship ) && fleet.SquadronOf( ship ) == squad ) return ship;
        return -1;
    }
}
