using System.Numerics;

namespace FleetBattler;

// A hostile squad as the map shows it: where it falls on screen, or, off screen or behind the camera, a point far out
// along the direction to it from the middle of the screen, for the pointer at the edge.
internal readonly record struct MapContact( Vector2 Pixel, bool OnScreen, int Squad, FactionId Faction, int Ships );

internal static class MapContacts {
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
