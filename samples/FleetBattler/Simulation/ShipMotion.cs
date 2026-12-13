using System.Numerics;

namespace FleetBattler;

// Navigation's per-tick motion, in three stages so the heavy part can run on worker threads:
// 1. PlanMotion, one thread in squad order: each squad's order step and each ship's goal. Orders change here, and chase,
//    orbit and transfer planning read the whole fleet, so the stage stays sequential.
// 2. ShipMotionSystem.Run, on the scheduler: every ship steers, turns and integrates toward its planned goal, reading only
//    its neighbours' positions from before the stage, so any split across threads gives the same result.
// 3. TallySquads, one thread: squad centres and capture-zone counts, summed in slot order.
internal sealed partial class FleetSimulation : IMotionField {
    private readonly ShipMotionSystem _motion;
    private readonly BodyClearance _clearance;
    // What campaign ships see of each other's motion, or null on a skirmish board.
    private readonly TrafficSense? _traffic;

    // Links every living ship into its grid cell. Ships are pushed in reverse slot order, so each cell lists them ascending.
    private void RebuildGrid( ) {
        _grid.Clear();
        for ( int ship = Count - 1; ship >= 0; --ship ) {
            if ( Alive( ship ) ) _grid.Insert( ship, _ships.Positions[ship] );
        }
        _traffic?.Capture( _ships, Count );
    }

    // Moves every squad and its ships one tick. Returns how many cyan and amber squads hold the capture zone.
    private (int Cyan, int Amber) MoveSquads( ) {
        if ( TrueScale ) {
            MoveSolShips( );
            SteerVoyages( );
            return TallySquads( );
        }
        PlanMotion( );
        _motion.Run( Scheduler );
        SteerVoyages( );
        return TallySquads( );
    }

    private void PlanMotion( ) {
        _motion.BeginPlanning( Count );
        _clearance.Rebuild( _bodyStore, (float)StepSeconds );
        for ( int i = 0; i < SquadCount; ++i ) {
            ref var squad = ref _squads[i];
            if ( squad.Alive == 0 ) continue;
            var flight = Frontier ? Flight( i ) : default;
            float orbitalTurn = Frontier ? OrbitalTurnStep * flight.TurnRate : OrbitalTurnStep;
            var attitude = AttitudeTuning.Current;
            float spinRate = Frontier ? attitude.SpinRate * flight.TurnRate : 0, spinAcceleration = Frontier ? attitude.SpinAcceleration * flight.TurnRate : 0;
            _motion.SetFlight( i, new SquadFlight(
                OrbitalTurn: orbitalTurn,
                Speed: Frontier ? 1.3f * flight.Cruise : MaxSpeed,
                Response: Frontier ? Math.Clamp( Response * flight.Acceleration / 55, 0.04f, 0.24f ) : Response,
                SteerTurn: Frontier ? TurnStep * flight.TurnRate : TurnStep,
                Flight: flight, SpinRate: spinRate, SpinAcceleration: spinAcceleration ) );
            // A campaign formation swings round slower than its hulls turn, so its slots never outrun the ships.
            float formationRate = spinRate * attitude.FormationSpin, formationAcceleration = spinAcceleration * attitude.FormationSpin;
            Vector2 squadAim = squad.Direction;
            if ( squad.Order.Pursuit != 0 ) squad.Order = FollowPursuit( new( i ), squad.Order, squad.Center );
            if ( squad.Order.Enemy != 0 ) {
                squad.Anchor = Chase( ref squad.Order, squad.Center, SquadVelocity( i ), i, out var facing );
                squad.Direction = Frontier
                    ? Steering.Rotate( squad.Direction, ref squad.Spin, facing, formationRate, formationAcceleration, (float)StepSeconds ) : facing;
                if ( Frontier && squad.Faction == 0 && squad.Order.Enemy == 0 )
                    squad.Order = ResumeOrbit( new( i ), squad.Center );
            } else {
                var tangent = Vector2.UnitX;
                squad.Anchor = Frontier && squad.Order.Body != 0 ? Navigate( ref squad.Order, out tangent, out squadAim )
                    : Resolve( ref squad.Order, squad.Alive, out tangent );
                if ( squad.Order.Body != 0 ) squad.Direction = Frontier
                    ? Steering.Rotate( squad.Direction, ref squad.Spin, tangent, formationRate, formationAcceleration, (float)StepSeconds ) : tangent;
                else if ( Frontier && WorldPoint.DistanceSquared( squad.Order.Target, squad.Center ) > 0.25f )
                    squad.Direction = Steering.Rotate( squad.Direction, ref squad.Spin, Vector2.Normalize( squad.Order.Target - squad.Center ),
                        formationRate, formationAcceleration, (float)StepSeconds );
            }
            int end = squad.First + squad.Count;
            for ( int ship = squad.First; ship < end; ++ship ) {
                if ( !Alive( ship ) ) continue;
                _ships.PreviousPositions[ship] = _ships.Positions[ship];
                _ships.PreviousHeadings[ship] = _ships.Headings[ship];
                ref var solo = ref _ships.Orders[ship];
                if ( solo.Detached && solo.Pursuit != 0 ) solo = FollowPursuit( new( i, ship ), solo, _ships.Positions[ship] );
                var slot = squad.Anchor + RotateSlot( _ships.Offsets[ship], squad.Direction );
                if ( solo.Rejoining && WorldPoint.DistanceSquared( _ships.Positions[ship], slot ) <= 0.3f ) solo = default;
                bool onCourse = Frontier && !solo.Rejoining && (solo.Detached ? solo.Body != 0 : squad.Order.Body != 0);
                ref var plan = ref _motion.Plan( ship );
                plan.Squad = i;
                plan.Aim = squadAim;
                plan.Goal = solo.Detached
                    ? solo.Enemy != 0 ? Chase( ref solo, _ships.Positions[ship], _ships.Velocities[ship], i, out _ )
                        : onCourse ? Navigate( ref solo, out _, out plan.Aim ) : Resolve( ref solo, 1, out _ )
                    : slot;
                int contact = (solo.Detached ? solo.Enemy : squad.Order.Enemy) - 1;
                if ( Frontier && Alive( contact ) ) {
                    plan.Mode = MotionMode.Intercept;
                    plan.ContactVelocity = _ships.Velocities[contact];
                    continue;
                }
                if ( Frontier && squad.Faction == 0 && solo.Detached && solo.Body == 0 && solo.Enemy == 0 )
                    solo = ResumeOrbit( new( i, ship ), _ships.Positions[ship] );
                plan.Mode = onCourse ? MotionMode.OnCourse : MotionMode.Steer;
            }
        }
    }

    // Squad centres and capture-zone holders, summed in slot order after every ship has moved. Only formation-steering
    // ships count toward the zone; ships on a coast or an intercept are passing through.
    private (int Cyan, int Amber) TallySquads( ) {
        int cyan = 0, amber = 0;
        for ( int i = 0; i < SquadCount; ++i ) {
            ref var squad = ref _squads[i];
            if ( squad.Alive == 0 ) continue;
            WorldSum sum = default;
            int inZone = 0;
            int end = squad.First + squad.Count;
            for ( int ship = squad.First; ship < end; ++ship ) {
                if ( !Alive( ship ) ) continue;
                sum.Add( _ships.Positions[ship] );
                if ( _motion.Plan( ship ).Mode == MotionMode.Steer &&
                     WorldPoint.DistanceSquared( _ships.Positions[ship], Site ) <= SiteRadius * SiteRadius ) ++inZone;
            }
            squad.Center = sum.Mean( squad.Alive );
            if ( inZone * 2 >= squad.Alive ) {
                if ( squad.Faction == 0 ) ++cyan;
                else ++amber;
            }
        }
        return (cyan, amber);
    }

    Vector2 IMotionField.GravityAt( WorldPoint position ) => GravityAt( position );
    float IMotionField.InterceptPace( float distance ) =>
        TrueScale ? Math.Clamp( distance / (2 * BoardRadius), 1, 1 / PaceRatio ) : 1;
}
