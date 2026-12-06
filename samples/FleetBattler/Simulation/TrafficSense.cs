using System.Numerics;

namespace FleetBattler;

// What a campaign ship sees of the traffic around it, and the dodge it burns for. Each tick the sense takes a snapshot of
// every living ship's position and velocity from before anything moves, and buckets the ships in a coarse grid of
// SenseRadius cells. A ship then looks at the ships in its own and the eight cells around it, works out for each one
// where the two will pass closest if neither changes course, and if that pass comes inside Clearance within Horizon
// seconds, asks for a sideways velocity that widens it in time. Both ships in a meeting see the same pass from opposite
// sides, so they dodge opposite ways without having to agree on it.
//
// The dodge is a velocity the ship wants, not a move: ShipMotionSystem adds it to the velocity the ship's mode is
// flying for, and the ship burns for the sum within what its engines can give, turning to face a hard burn. So a dodge
// costs thrust and time like any other change of course, and as the pass widens the dodge fades and the ship's own
// course correction brings it back.
//
// Ships of one squad are left to the formation, which already keeps them apart, and ships moving together (in one orbit,
// or escorting each other) never close, so they never dodge. Reads only touch the snapshot, so ship batches on any thread
// see the same traffic and the result is the same however the work is split.
internal sealed class TrafficSense {
    // How far a ship looks, and the grid's cell size: a 3x3 block of cells always covers it.
    internal const float SenseRadius = 32;
    // How far ahead a ship looks for a close pass, in seconds of game time.
    internal const float Horizon = 1.5f;
    // The pass distance a ship keeps from any other.
    internal const float Clearance = ShipMotionSystem.AvoidRadius * 1.5f;
    // The most sideways speed a dodge asks for, as a share of the squad's cruise, so a dodge bends a course rather than
    // abandoning it.
    internal const float DodgeShare = .5f;
    // Ships read per cell, so a crowd of thousands in one place still costs a bounded amount per ship.
    private const int PerCell = 8;

    private readonly SpatialGrid _grid;
    private readonly WorldPoint[] _positions;
    private readonly Vector2[] _velocities;
    private readonly int[] _squads;
    private readonly bool[] _present;

    internal TrafficSense( int capacity, float navigationRadius ) {
        _grid = new SpatialGrid( capacity, navigationRadius, SenseRadius );
        _positions = new WorldPoint[capacity];
        _velocities = new Vector2[capacity];
        _squads = new int[capacity];
        _present = new bool[capacity];
    }

    // Snapshots the ships in slots below count. Ships with no hull left are not seen.
    internal void Capture( ShipStore ships, int count ) {
        _grid.Clear( );
        for ( int ship = count - 1; ship >= 0; --ship ) {
            bool present = ships.Hull[ship] > 0;
            _present[ship] = present;
            if ( !present ) continue;
            _positions[ship] = ships.Positions[ship];
            _velocities[ship] = ships.Velocities[ship];
            _squads[ship] = ships.SquadOf[ship];
            _grid.Insert( ship, ships.Positions[ship] );
        }
    }

    // The sideways velocity this ship should add to what it flies for, to keep every pass in sight at Clearance or wider,
    // at most DodgeShare of cruise. Zero when nothing is closing.
    internal Vector2 Dodge( int ship, float cruise ) {
        if ( (uint)ship >= (uint)_present.Length || !_present[ship] ) return Vector2.Zero;
        var position = _positions[ship];
        var velocity = _velocities[ship];
        int squad = _squads[ship];
        var cell = _grid.Cell( position );
        var dodge = Vector2.Zero;
        for ( long y = cell.Y - 1; y <= cell.Y + 1; ++y ) {
            for ( long x = cell.X - 1; x <= cell.X + 1; ++x ) {
                int other = _grid.First( x, y );
                for ( int read = 0; other >= 0 && read < PerCell; ++read, other = _grid.Next( other ) ) {
                    if ( other == ship || _squads[other] == squad ) continue;
                    dodge += Pass( position - _positions[other], velocity - _velocities[other] );
                }
            }
        }
        float most = cruise * DodgeShare;
        float wanted = dodge.Length( );
        return wanted > most ? dodge * (most / wanted) : dodge;
    }

    // The sideways velocity that widens one pass to Clearance by the time it happens. offset is this ship's position
    // relative to the other and closing its velocity relative to the other. The pass happens at time t =
    // -offset.closing / |closing|^2, and the gap then is offset + closing * t, so a shortfall s needs s / t more speed
    // along the gap. Both ships ask for it, which leaves a margin for the time each takes to burn. A pass that is nearly
    // head-on turns to the closing velocity's left, which the other ship sees as its own left too, since its closing
    // velocity is the opposite one.
    //
    // The ask changes smoothly, so a ship eases into and out of a dodge instead of twitching: it fades in over the last
    // part of Horizon as a pass comes into view, and once the pass is behind, the ships keep easing apart only while they
    // are still inside Clearance, by the same rule with the gap they have now.
    internal static Vector2 Pass( Vector2 offset, Vector2 closing ) {
        float speedSquared = closing.LengthSquared( );
        if ( speedSquared < 1e-4f ) return Vector2.Zero;
        float t = -Vector2.Dot( offset, closing ) / speedSquared;
        if ( t > Horizon ) return Vector2.Zero;
        var gap = t > 0 ? offset + closing * t : offset;
        float miss = gap.Length( );
        if ( miss >= Clearance ) return Vector2.Zero;
        var side = miss > 1e-3f ? gap / miss : Vector2.Normalize( new Vector2( -closing.Y, closing.X ) );
        float fade = Math.Clamp( (Horizon - t) / (Horizon * (1 - FadeFrom)), 0, 1 );
        // A pass a fraction of a second away asks for more than any drive can give; the cap in Dodge keeps it to what a
        // dodge may ask, and the floor on t keeps the sum finite.
        return side * ((Clearance - miss) / MathF.Max( t, .2f ) * fade * fade * (3 - 2 * fade));
    }

    // The share of Horizon from which a pass coming into view starts to count fully.
    private const float FadeFrom = .7f;
}
