using System.Numerics;

namespace FleetBattler;

// A hostile squad as the map shows it: where it falls on screen, or, off screen or behind the camera, a point far out
// along the direction to it from the middle of the screen, for the pointer at the edge.
internal readonly record struct MapContact( Vector2 Pixel, bool OnScreen, int Squad, FactionId Faction, int Ships );

// Identifies a voyage even after arrivals compact the underlying lists.
internal readonly record struct CivilianContact( int Route, double Launch, bool Back = false, bool Claim = false );
internal readonly record struct MapHaul( CivilianContact Contact, Vector2 Pixel, Vector2 Heading, FactionId Operator,
    FreightLoad Load, int Origin, int Destination, double Speed, double Course, bool OnScreen );

internal static class MapContacts {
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

    // At true scale a raider is far smaller than a pixel, so the map marks every hostile squad the player can see,
    // healthy or not. Squads hostile to Sol only: merchants and neutrals stay unmarked.
    internal static int Gather( FleetSimulation fleet, Matrix4x4 viewProjection, WorldPoint origin, Vector2 dimensions,
        float interpolation, Span<MapContact> output ) {
        if ( !fleet.CanSeeContacts ) return 0;
        int count = 0;
        for ( int squad = 0; squad < fleet.SquadCount && count < output.Length; ++squad ) {
            int ships = fleet.ShipCount( squad );
            if ( ships == 0 || fleet.IsPlayerSquad( squad ) ) continue;
            int lead = LeadShip( fleet, squad );
            if ( lead < 0 || !fleet.IsHostile( (int)FactionId.Sol, fleet.SideOf( lead ) ) ) continue;
            var world = fleet.VisualCenter( new FleetSelection( squad ), interpolation );
            output[count++] = new( Place( world, origin, viewProjection, dimensions, out bool onScreen ), onScreen, squad,
                fleet.FactionOf( lead ), ships );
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
            Add( contact, state, lanes[haul.Lane].Operator, haul.Load, haul.Origin, haul.Destination, output, ref count, ref inspected );
        }
        // A claim ship shows once Sol knows its organization: what it is racing for is news only then.
        foreach ( var voyage in fleet.ClaimVoyages ) {
            if ( !fleet.MetOrganization( voyage.Org ) || fleet.ClaimState( voyage, now ) is not { } state ) continue;
            var contact = new CivilianContact( voyage.Org, voyage.Launch, Claim: true );
            Add( contact, state, OrganizationTable.Members[voyage.Org], default, FleetSimulation.Belt.Charters[voyage.Org].Home,
                voyage.Body, output, ref count, ref inspected );
        }
        return count;

        void Add( CivilianContact contact, (WorldPoint Position, Vector3d Velocity) state, FactionId owner,
            FreightLoad load, int from, int to, Span<MapHaul> markers, ref int next, ref MapHaul? inspection ) {
            var pixel = Place( state.Position, origin, viewProjection, dimensions, out bool visible );
            if ( !visible && contact != selected ) return;
            var velocity = state.Velocity;
            var heading = visible ? ProjectHeading( state.Position, velocity, origin, viewProjection, dimensions ) : default;
            double course = (Math.Atan2( velocity.X, velocity.Y ) * (180 / Math.PI) + 360) % 360;
            var marker = new MapHaul( contact, pixel, heading, owner, load, from, to, velocity.Length, course, visible );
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
