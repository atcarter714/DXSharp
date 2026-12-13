using System.Numerics;

namespace FleetBattler;

// An interstellar leg flown inside a system: a ship climbing out to the system's edge on its way to another star, or a
// ship that has just crossed the edge braking in to the system's homeworld.
internal enum VoyageLeg : byte { Outbound, Inbound }

// Body is the world the leg leaves from or brakes into, and Near the ship's place relative to it. Far is the point on
// the system's edge where the leg crosses it, toward or from the other star. Bend swings the path wide of the star, so
// a ship whose destination lies behind the Sun never flies through it. Start and End are ticks of this system.
internal readonly record struct Voyage( VoyageLeg Leg, int Body, Vector3d Near, Vector3d Bend, WorldPoint Far, int Start, int End, bool Survey,
    int Star );

// How an interstellar trip is split: the climb out of the origin, the cruise between the stars and the braking in at
// the destination. The climb and the braking are flown where the player can see them; the cruise is off every chart.
internal readonly record struct VoyagePlan( int Exit, int Cruise, int Entry ) {
    internal int Total => Exit + Cruise + Entry;

    // pacing.json's exit and entry legs, never more than a quarter of the whole trip each, so research that shortens a
    // crossing shortens its climb and braking with it. The whole trip still takes what Pacing says it takes.
    internal static VoyagePlan Split( int total ) {
        var table = Pacing.Table;
        int exit = Math.Max( 1, Math.Min( table.InterstellarExitTicks, total / 4 ) );
        int entry = Math.Max( 1, Math.Min( table.InterstellarEntryTicks, total / 4 ) );
        return new( exit, Math.Max( 1, total - exit - entry ), entry );
    }
}

internal sealed partial class FleetSimulation {
    // Keyed by squad: every ship flying a leg flies it alone, in a squad of its own.
    private readonly Dictionary<int, Voyage> _voyages = new( );

    internal bool Voyaging( int ship ) => (uint)ship < (uint)Count && Alive( ship ) && _voyages.ContainsKey( SquadronOf( ship ) );
    internal Voyage? VoyageOf( int ship ) => Voyaging( ship ) ? _voyages[SquadronOf( ship )] : null;
    internal int VoyagingShips {
        get {
            int count = 0;
            foreach ( int squad in _voyages.Keys ) if ( _squads[squad].Alive != 0 ) ++count;
            return count;
        }
    }

    // The fraction of its leg a ship has flown, and how far it is from the star in this system's world units.
    internal (float Progress, double Distance, double Speed) VoyageStatus( int ship ) {
        if ( VoyageOf( ship ) is not { } voyage ) return (0, 0, 0);
        float progress = Math.Clamp( (float)(Tick - voyage.Start) / Math.Max( 1, voyage.End - voyage.Start ), 0, 1 );
        var star = _bodyStore.Poses[0].Center;
        var here = _ships.Positions[ship];
        double distance = Math.Sqrt( Square( here.X - star.X ) + Square( here.Y - star.Y ) + Square( here.Z - star.Z ) );
        var v = _ships.Velocities[ship];
        return (progress, distance, v.Length( ));
    }

    private static double Square( double value ) => value * value;

    // The way from this system toward another star, in this system's ecliptic: the galaxy chart's bearing, with the
    // chart's downward y turned up.
    internal Vector2 Bearing( int system ) {
        var delta = CelestialSystem.MapPositions[system] - CelestialSystem.MapPositions[SystemIndex];
        delta.Y = -delta.Y;
        return delta.LengthSquared( ) > 1e-12f ? Vector2.Normalize( delta ) : Vector2.UnitX;
    }

    // The ships selected leave their orbits and climb out toward another star. Each flies alone, and keeps its name,
    // fleet and damage; it leaves the system when its climb ends (Disembark). Returns the squads flying.
    internal int[] Embark( ReadOnlySpan<bool> selected, int destination, int ticks ) {
        var starts = new List<WorldPoint>( 8 );
        for ( int ship = 0; ship < Math.Min( selected.Length, Count ); ++ship )
            if ( selected[ship] && Alive( ship ) && FactionOf( ship ) == FactionId.Sol ) starts.Add( _ships.Positions[ship] );
        var hulls = RemoveTravelHulls( selected );
        var squads = SpawnTravelHulls( hulls, i => starts[i] );
        var far = EdgePoint( Bearing( destination ) );
        for ( int i = 0; i < squads.Length; ++i ) {
            int squad = squads[i];
            int body = VoyageBody( starts[i] );
            var near = Delta3( starts[i], _bodyStore.Poses[body].Center );
            _voyages[squad] = new( VoyageLeg.Outbound, body, near, Swing( starts[i], far ), far, Tick, Tick + Math.Max( 1, ticks ), false,
                destination );
            Hold( squad );
        }
        return squads;
    }

    // Whether every ship of a departure has reached the edge (or been lost on the way).
    internal bool ReachedEdge( ReadOnlySpan<int> squads ) {
        foreach ( int squad in squads )
            if ( _squads[squad].Alive != 0 && _voyages.TryGetValue( squad, out var voyage ) && voyage.Leg == VoyageLeg.Outbound &&
                 Tick < voyage.End ) return false;
        return true;
    }

    // The ships of a departure that reached the edge leave the system for the cruise, as they are now.
    internal ExpeditionHull[] Disembark( ReadOnlySpan<int> squads ) {
        var leaving = new bool[Count];
        foreach ( int squad in squads ) {
            if ( !_voyages.Remove( squad, out var voyage ) || voyage.Leg != VoyageLeg.Outbound ) continue;
            ref var state = ref _squads[squad];
            for ( int ship = state.First; ship < state.First + state.Count; ++ship ) if ( Alive( ship ) ) leaving[ship] = true;
        }
        return RemoveTravelHulls( leaving );
    }

    // Ships out of the cruise cross this system's edge from source's side and brake in to the homeworld. The first
    // arrival opens the system, as ReceiveTravelHulls does.
    internal void EnterSystem( ReadOnlySpan<ExpeditionHull> hulls, ResourceCost supplies, bool survey, int source, int ticks ) {
        bool firstArrival = OpenArrival( supplies );
        var far = EdgePoint( Bearing( source ) );
        var along = new Vector2( (float)(far.X - _bodyStore.Poses[0].Center.X), (float)(far.Y - _bodyStore.Poses[0].Center.Y) );
        var across = Vector2.Normalize( new Vector2( -along.Y, along.X ) );
        float spacing = (float)(NavigationRadius * 0.004);
        var copies = hulls.ToArray( );
        var squads = SpawnTravelHulls( copies, i => far + across * (spacing * (i - (copies.Length - 1) * 0.5f)) );
        var home = _bodyStore.Poses[Homeworld].Center;
        double low = TrueScale ? Orbits.Pilot.Parking( SolSystem, Homeworld ) : OrbitRadius( Homeworld, 1 );
        var toward = Vector2.Normalize( new Vector2( (float)(far.X - home.X), (float)(far.Y - home.Y) ) );
        for ( int i = 0; i < squads.Length; ++i ) {
            int squad = squads[i];
            var start = _ships.Positions[_squads[squad].First];
            var near = new Vector3d( toward.X * low, toward.Y * low, 0 );
            _voyages[squad] = new( VoyageLeg.Inbound, Homeworld, near, Swing( home, start ), start, Tick, Tick + Math.Max( 1, ticks ), survey,
                source );
            Hold( squad );
        }
        if ( firstArrival ) SpawnFirstContact( );
    }

    // Moves every ship flying a leg along it, after the rest of the fleet has moved. A ship whose braking ends this tick
    // settles into orbit about the homeworld.
    private void SteerVoyages( ) {
        if ( _voyages.Count == 0 ) return;
        double seconds = TrueScale ? SolSeconds( WorldTick + 1 ) - SolSeconds( WorldTick ) : StepSeconds;
        List<int>? settled = null;
        foreach ( var (squad, voyage) in _voyages ) {
            ref var state = ref _squads[squad];
            if ( state.Alive == 0 ) continue;
            var here = VoyagePoint( voyage, Tick + 1 );
            var next = VoyagePoint( voyage, Tick + 2 );
            var velocity = new Vector2( (float)((next.X - here.X) / seconds), (float)((next.Y - here.Y) / seconds) );
            for ( int ship = state.First; ship < state.First + state.Count; ++ship ) {
                if ( !Alive( ship ) ) continue;
                _ships.Positions[ship] = here;
                _ships.Velocities[ship] = velocity;
                // A torch ship climbs out nose first and turns round to brake tail first.
                if ( velocity.LengthSquared( ) > 1e-12f ) {
                    var facing = Vector2.Normalize( voyage.Leg == VoyageLeg.Inbound ? -velocity : velocity );
                    _ships.Headings[ship] = _ships.Headings[ship].LengthSquared( ) < 0.5f ? facing
                        : Steering.TurnToward( _ships.Headings[ship], facing, OrbitalTurnStep );
                }
                _ships.Thrust[ship] = 1;
            }
            state.Center = state.Anchor = here;
            if ( voyage.Leg == VoyageLeg.Inbound && Tick + 1 >= voyage.End ) (settled ??= new( )).Add( squad );
        }
        if ( settled is null ) return;
        foreach ( int squad in settled ) {
            var voyage = _voyages[squad];
            _voyages.Remove( squad );
            Park( squad, voyage.Body, Tick + 1 );
            ref var state = ref _squads[squad];
            for ( int ship = state.First; ship < state.First + state.Count; ++ship ) _ships.Thrust[ship] = 0;
            if ( !voyage.Survey || state.Role != HullRole.Scout ) continue;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
                if ( BeginSurvey( new( squad, state.First ), body ) ) break;
        }
    }

    // Where a leg puts its ship at tick: a curve from the ship's place by its body to the edge point, bowed out by Bend.
    // The climb starts at rest beside the body and gathers speed all the way to the edge; the braking starts at the
    // edge at speed and sheds it until the ship stops beside the homeworld, moving with it.
    private WorldPoint VoyagePoint( in Voyage voyage, int tick ) {
        double u = Math.Clamp( (double)(tick - voyage.Start) / Math.Max( 1, voyage.End - voyage.Start ), 0, 1 );
        double s = voyage.Leg == VoyageLeg.Outbound ? u * u : 1 - (1 - u) * (1 - u);
        var body = _bodyStore.Poses[voyage.Body].Center;
        var near = body.Offset( voyage.Near.X, voyage.Near.Y, voyage.Near.Z );
        // Outbound runs near -> far; inbound runs far -> near, the same curve backwards.
        double t = voyage.Leg == VoyageLeg.Outbound ? s : 1 - s;
        double wNear = 1 - t * t, wBend = 2 * t * (1 - t), wFar = t * t;
        return new WorldPoint(
            wNear * near.X + wBend * voyage.Bend.X + wFar * voyage.Far.X,
            wNear * near.Y + wBend * voyage.Bend.Y + wFar * voyage.Far.Y,
            wNear * near.Z + wBend * voyage.Bend.Z + wFar * voyage.Far.Z );
    }

    // The point on this system's edge in a direction from its star.
    private WorldPoint EdgePoint( Vector2 direction ) {
        var star = _bodyStore.Poses[0].Center;
        double reach = NavigationRadius;
        return new WorldPoint( star.X + direction.X * reach, star.Y + direction.Y * reach, star.Z );
    }

    // The sideways bow that keeps a leg clear of the star: square to the line from the star to the ship's start, on the
    // side the edge point lies (or ahead in the start's orbit when the edge is straight behind the star), and longer
    // the farther out the start is.
    private Vector3d Swing( WorldPoint start, WorldPoint far ) {
        var star = _bodyStore.Poses[0].Center;
        var radial = new Vector2( (float)(start.X - star.X), (float)(start.Y - star.Y) );
        double r = radial.Length( );
        var side = r > 1e-9 ? new Vector2( -radial.Y, radial.X ) / (float)r : Vector2.UnitY;
        var out_ = new Vector2( (float)(far.X - star.X), (float)(far.Y - star.Y) );
        if ( Vector2.Dot( side, out_ ) < -1e-6f * out_.Length( ) ) side = -side;
        double length = 1.5 * r + 0.02 * NavigationRadius;
        return new Vector3d( side.X * length, side.Y * length, 0 );
    }

    // The body a leg starts beside: the one whose sphere holds the start in true scale, otherwise the nearest body.
    private int VoyageBody( WorldPoint point ) {
        if ( TrueScale ) return SolHost( point );
        int best = 0;
        double nearest = double.MaxValue;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            var center = _bodyStore.Poses[body].Center;
            double d = Square( point.X - center.X ) + Square( point.Y - center.Y );
            if ( d < nearest ) (nearest, best) = (d, body);
        }
        return best;
    }

    private static Vector3d Delta3( WorldPoint a, WorldPoint b ) => new( a.X - b.X, a.Y - b.Y, a.Z - b.Z );

    // A ship flying a leg follows it, not a pilot or the board's steering: its flight row stands down.
    private void Hold( int squad ) {
        ref var state = ref _squads[squad];
        state.Order = new Order { Target = state.Center };
        if ( !TrueScale ) return;
        for ( int ship = state.First; ship < state.First + state.Count; ++ship ) Ground( ship );
    }

    private bool HeldOnVoyage( int ship ) => _voyages.Count != 0 && _voyages.ContainsKey( SquadronOf( ship ) );

    private void AppendVoyages( Action<uint> append ) {
        append( (uint)_voyages.Count );
        foreach ( var (squad, voyage) in _voyages.OrderBy( entry => entry.Key ) ) {
            append( (uint)squad ); append( (uint)voyage.Leg ); append( (uint)voyage.Body ); append( (uint)voyage.Start ); append( (uint)voyage.End );
            append( (uint)voyage.Star ); append( voyage.Survey ? 1u : 0u );
        }
    }
}
