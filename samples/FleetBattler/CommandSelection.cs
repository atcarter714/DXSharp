using System.Numerics;

namespace FleetBattler;

internal enum SelectionMode { Replace, Add, Toggle }

internal sealed class CommandSelection {
    private readonly bool[] _ships;

    private readonly int[] _generations;

    internal CommandSelection( int capacity ) {
        _ships = new bool[capacity];
        _generations = new int[capacity];
    }

    internal ReadOnlySpan<bool> Ships => _ships;
    internal int Count { get; private set; }
    internal int Primary { get; private set; } = -1;
    internal FleetSelection Focus( FleetSimulation fleet ) =>
        Primary >= 0 ? new( fleet.SquadronOf( Primary ), Count == 1 ? Primary : -1 ) : new( 0 );

    internal FleetSelection? SurveyUnit( FleetSimulation fleet ) {
        if ( Primary < 0 ) return null;
        int squad = fleet.SquadronOf( Primary );
        if ( Count == 1 ) return new( squad, Primary );
        if ( Count != fleet.ShipCount( squad ) ) return null;
        for ( int ship = Primary + 1; ship < fleet.Count; ++ship )
            if ( _ships[ship] && fleet.SquadronOf( ship ) != squad ) return null;
        return new( squad );
    }

    internal void Clear( ) {
        Array.Clear( _ships );
        Count = 0;
        Primary = -1;
    }

    internal void Prune( FleetSimulation fleet ) {
        Count = 0;
        Primary = -1;
        for ( int i = 0; i < fleet.Count; ++i ) {
            if ( !_ships[i] ) continue;
            // A ship flying out to another star, or braking in from one, takes no orders until it settles.
            if ( !fleet.Alive( i ) || _generations[i] != fleet.ShipGeneration( i ) || fleet.Voyaging( i ) ) {
                _ships[i] = false;
                continue;
            }
            if ( Primary < 0 ) Primary = i;
            ++Count;
        }
    }

    internal void Click( FleetSimulation fleet, int ship, bool squad, SelectionMode mode ) {
        if ( squad && ship >= 0 ) { Squadron( fleet, fleet.SquadronOf( ship ), mode ); return; }
        if ( mode == SelectionMode.Replace ) Clear( );
        if ( ship >= 0 && fleet.Alive( ship ) && fleet.SideOf( ship ) == 0 ) Include( fleet, ship, mode );
        Prune( fleet );
    }

    internal void Squadron( FleetSimulation fleet, int squad, SelectionMode mode ) {
        if ( mode == SelectionMode.Replace ) Clear( );
        if ( (uint)squad < (uint)fleet.SquadCount ) {
            int id = fleet.FleetId( squad );
            for ( int i = 0; i < fleet.Count; ++i )
                if ( fleet.Alive( i ) && fleet.SideOf( i ) == 0 && fleet.FleetId( fleet.SquadronOf( i ) ) == id ) Include( fleet, i, mode );
        }
        Prune( fleet );
    }

    internal void All( FleetSimulation fleet ) {
        Clear( );
        for ( int i = 0; i < fleet.Count; ++i )
            if ( fleet.Alive( i ) && fleet.SideOf( i ) == 0 ) Include( fleet, i, SelectionMode.Add );
        Prune( fleet );
    }

    internal void Box( FleetSimulation fleet, Vector4 rectangle, Matrix4x4 viewProjection, WorldPoint origin, Vector2 dimensions, SelectionMode mode, float interpolation = 1 ) {
        if ( mode == SelectionMode.Replace ) Clear( );
        for ( int i = 0; i < fleet.Count; ++i ) {
            if ( !fleet.Alive( i ) || fleet.SideOf( i ) != 0 ) continue;
            var pixel = Project( fleet.VisualPosition( i, interpolation ), origin, viewProjection, dimensions );
            if ( pixel.X >= rectangle.X && pixel.X <= rectangle.Z && pixel.Y >= rectangle.Y && pixel.Y <= rectangle.W )
                Include( fleet, i, mode );
        }
        Prune( fleet );
    }

    internal static int Hit( FleetSimulation fleet, Vector2 pixel, Matrix4x4 viewProjection, WorldPoint origin, Vector2 dimensions, int faction, float interpolation = 1 ) {
        if ( !fleet.CanSeeContacts ) return -1;
        float best = MathF.Pow( MathF.Max( 11, dimensions.Y * 0.013f ), 2 );
        int result = -1;
        for ( int i = 0; i < fleet.Count; ++i ) {
            if ( !fleet.Alive( i ) ) continue;
            int side = fleet.SideOf( i );
            if ( faction == -2 ? !fleet.IsHostile( (int)FactionId.Sol, side ) : faction >= 0 && side != faction ) continue;
            float distance = Vector2.DistanceSquared( pixel, Project( fleet.VisualPosition( i, interpolation ), origin, viewProjection, dimensions ) );
            if ( distance >= best ) continue;
            best = distance;
            result = i;
        }
        return result;
    }

    // The first reason the selected squads or ships would refuse an orbit order, grouped as Issue groups them, or null.
    internal string? OrbitBlock( FleetSimulation fleet, int body ) {
        Prune( fleet );
        if ( Count == 0 || fleet.Lost ) return null;
        Span<int> selectedPerSquad = stackalloc int[fleet.SquadCount];
        selectedPerSquad.Clear( );
        for ( int i = 0; i < fleet.Count; ++i )
            if ( _ships[i] && fleet.Alive( i ) ) ++selectedPerSquad[fleet.SquadronOf( i )];
        for ( int squad = 0; squad < selectedPerSquad.Length; ++squad ) {
            if ( selectedPerSquad[squad] == 0 || selectedPerSquad[squad] != fleet.ShipCount( squad ) ) continue;
            if ( fleet.OrbitBlock( new( squad ), body ) is { } block ) return block;
            selectedPerSquad[squad] = 0;
        }
        for ( int ship = 0; ship < fleet.Count; ++ship ) {
            if ( !_ships[ship] || !fleet.Alive( ship ) ) continue;
            int squad = fleet.SquadronOf( ship );
            if ( selectedPerSquad[squad] > 0 && fleet.OrbitBlock( new( squad, ship ), body ) is { } block ) return block;
        }
        return null;
    }

    // The first selected unit's word on an order it took but can't start at once (see FleetSimulation.RouteNotice).
    internal string? RouteNotice( FleetSimulation fleet, int body ) {
        for ( int ship = 0; ship < fleet.Count; ++ship ) {
            if ( !_ships[ship] || !fleet.Alive( ship ) ) continue;
            int squad = fleet.SquadronOf( ship );
            if ( fleet.RouteNotice( fleet.FliesAlone( ship ) ? new( squad, ship ) : new( squad ), body ) is { } notice ) return notice;
        }
        return null;
    }

    internal bool Issue( FleetSimulation fleet, WorldPoint destination, int orbit = -1, int hostile = -1, int flyby = -1 ) {
        Prune( fleet );
        if ( Count == 0 || fleet.Lost ) return false;
        bool issued = false;
        Span<int> selectedPerSquad = stackalloc int[fleet.SquadCount];
        selectedPerSquad.Clear( );
        WorldSum sum = default;
        for ( int i = 0; i < fleet.Count; ++i ) {
            if ( !_ships[i] || !fleet.Alive( i ) ) continue;
            ++selectedPerSquad[fleet.SquadronOf( i )];
            sum.Add( fleet.Positions[i] );
        }
        var centroid = sum.Mean( Count );
        for ( int squad = 0; squad < selectedPerSquad.Length; ++squad ) {
            if ( selectedPerSquad[squad] == 0 || selectedPerSquad[squad] != fleet.ShipCount( squad ) ) continue;
            // Preserve squad-level order identity for complete selections. Sol's pilot
            // already plans each member from its individual physical flight row.
            Order( new( squad ), fleet.Center( squad ) );
            selectedPerSquad[squad] = 0;
        }
        for ( int ship = 0; ship < fleet.Count; ++ship ) {
            if ( !_ships[ship] || !fleet.Alive( ship ) ) continue;
            int squad = fleet.SquadronOf( ship );
            if ( selectedPerSquad[squad] > 0 ) Order( new( squad, ship ), fleet.Positions[ship] );
        }

        return issued;

        void Order( FleetSelection selection, WorldPoint center ) {
            if ( hostile >= 0 ) { issued |= fleet.Attack( selection, hostile ); }
            else if ( flyby >= 0 ) issued |= fleet.FlyPast( selection, flyby );
            else if ( orbit >= 0 ) issued |= fleet.Orbit( selection, orbit );
            else {
                if ( fleet.TrueScale ) { issued |= fleet.Move( selection, destination ); return; }
                var offset = center - centroid;
                float length = offset.Length( );
                if ( length > 16 ) offset *= 16 / length;
                issued |= fleet.Move( selection, destination + offset );
            }
        }
    }

    private void Include( FleetSimulation fleet, int ship, SelectionMode mode ) {
        _ships[ship] = mode != SelectionMode.Toggle || !_ships[ship] || _generations[ship] != fleet.ShipGeneration( ship );
        _generations[ship] = fleet.ShipGeneration( ship );
    }

    // A world point in pixels, for a matrix built around origin (see CameraFrame).
    internal static Vector2 Project( WorldPoint world, WorldPoint origin, Matrix4x4 matrix, Vector2 dimensions ) =>
        Project( world - origin, matrix, dimensions, (float)(world.Z - origin.Z) );

    // A point already relative to the matrix's origin, in pixels. height is its height above the origin, which only
    // Sol's points have.
    internal static Vector2 Project( Vector2 world, Matrix4x4 matrix, Vector2 dimensions, float height = 0 ) {
        var clip = Vector4.Transform( new Vector4( world.X, 0.1f + height, world.Y, 1 ), matrix );
        return (new Vector2( clip.X, -clip.Y ) / clip.W + Vector2.One) * dimensions * 0.5f;
    }
}
