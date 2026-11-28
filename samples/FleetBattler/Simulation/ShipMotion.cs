using System.Numerics;

namespace FleetBattler;

// Navigation's per-tick motion: the spatial grid, then each squad's anchor and each ship's step toward its formation slot,
// orbit, transfer coast or combat intercept.
internal sealed partial class FleetSimulation {
    // Links every living ship into its grid cell. Ships are pushed in reverse slot order, so each cell lists them ascending.
    private void RebuildGrid( ) {
        _grid.Clear();
        for ( int ship = Count - 1; ship >= 0; --ship ) {
            if ( !Alive( ship ) ) continue;
            var cell = Cell( _ships.Positions[ship] );
            long index = (long)cell.Y * _gridSide + cell.X;
            _ships.NextInCell[ship] = _grid.GetValueOrDefault( index, -1 );
            _grid[index] = ship;
        }
    }

    // Moves every squad and its ships one tick. Returns how many cyan and amber squads hold the capture zone.
    private (int Cyan, int Amber) MoveSquads( ) {
        int cyan = 0, amber = 0;
        for ( int i = 0; i < SquadCount; ++i ) {
            ref var squad = ref _squads[i];
            if ( squad.Alive == 0 ) continue;
            var flight = Frontier ? Flight( i ) : default;
            float orbitalTurn = Frontier ? OrbitalTurnStep * flight.TurnRate : OrbitalTurnStep;
            float localSpeed = Frontier ? 1.3f * flight.Cruise : MaxSpeed;
            float localResponse = Frontier ? Math.Clamp( Response * flight.Acceleration / 55, 0.04f, 0.24f ) : Response;
            float squadDrive = 0;
            Vector2 squadAim = squad.Direction;
            if ( squad.Order.Enemy != 0 ) {
                squad.Anchor = Chase( ref squad.Order, squad.Center, i, out var facing );
                squad.Direction = facing;
                if ( Frontier && squad.Faction == 0 && squad.Order.Enemy == 0 )
                    squad.Order = PlotTransfer( new( i ), 0, false, squad.Center );
            } else {
                var tangent = Vector2.UnitX;
                squad.Anchor = Frontier && squad.Order.Body != 0 ? Navigate( ref squad.Order, out tangent, out squadAim, out squadDrive )
                    : Resolve( ref squad.Order, squad.Alive, out tangent );
                if ( squad.Order.Body != 0 ) squad.Direction = Frontier
                    ? TurnToward( squad.Direction, tangent, orbitalTurn ) : tangent;
            }
            var sum = Vector2.Zero;
            int inZone = 0;
            int end = squad.First + squad.Count;
            for ( int ship = squad.First; ship < end; ++ship ) {
                if ( !Alive( ship ) ) continue;
                _ships.PreviousPositions[ship] = _ships.Positions[ship];
                _ships.PreviousHeadings[ship] = _ships.Headings[ship];
                ref var solo = ref _ships.Orders[ship];
                var slot = squad.Anchor + RotateSlot( _ships.Offsets[ship], squad.Direction );
                if ( solo.Rejoining && Vector2.DistanceSquared( _ships.Positions[ship], slot ) <= 0.3f ) solo = default;
                bool onCourse = Frontier && !solo.Rejoining && (solo.Detached ? solo.Body != 0 : squad.Order.Body != 0);
                float thrust = squadDrive;
                var aim = squadAim;
                var goal = solo.Detached
                    ? solo.Enemy != 0 ? Chase( ref solo, _ships.Positions[ship], i, out _ )
                        : onCourse ? Navigate( ref solo, out _, out aim, out thrust ) : Resolve( ref solo, 1, out _ )
                    : slot;
                int contact = (solo.Detached ? solo.Enemy : squad.Order.Enemy) - 1;
                if ( Frontier && Alive( contact ) ) {
                    FlyCombatIntercept( ship, contact, goal, flight );
                    sum += _ships.Positions[ship];
                    continue;
                }
                if ( Frontier && squad.Faction == 0 && solo.Detached && solo.Body == 0 && solo.Enemy == 0 )
                    solo = PlotTransfer( new( i, ship ), 0, false, _ships.Positions[ship] );
                if ( onCourse ) {
                    _ships.Velocities[ship] = (goal - _ships.Positions[ship]) / (float)StepSeconds;
                    _ships.Positions[ship] = goal;
                    _ships.Headings[ship] = TurnToward( _ships.Headings[ship], aim, orbitalTurn );
                    float aligned = MathF.Max( 0, Vector2.Dot( _ships.Headings[ship], aim ) );
                    _ships.Thrust[ship] = float.Lerp( _ships.Thrust[ship], thrust * aligned * aligned, 0.18f );
                    sum += goal;
                    continue;
                }
                var error = goal - _ships.Positions[ship];
                var avoid = Separation( ship );
                var desired = error * ApproachGain + avoid;
                float speedSquared = desired.LengthSquared( );
                if ( speedSquared > localSpeed * localSpeed ) desired *= localSpeed / MathF.Sqrt( speedSquared );
                if ( speedSquared > 0.25f ) {
                    var wish = Vector2.Normalize( desired );
                    _ships.Headings[ship] = TurnToward( _ships.Headings[ship], wish, Frontier ? TurnStep * flight.TurnRate : TurnStep );
                    desired *= 0.22f + 0.78f * MathF.Max( Vector2.Dot( _ships.Headings[ship], wish ), 0 );
                }
                var velocity = Mix( _ships.Velocities[ship], desired, localResponse );
                if ( error.LengthSquared( ) < 0.0001f && velocity.LengthSquared( ) < 0.0001f && avoid == Vector2.Zero ) {
                    _ships.Positions[ship] = goal;
                    velocity = Vector2.Zero;
                } else _ships.Positions[ship] += velocity * (float)StepSeconds;
                _ships.Velocities[ship] = velocity;
                _ships.Thrust[ship] = Math.Clamp( velocity.Length( ) / 20, 0, 1 );
                sum += _ships.Positions[ship];
                if ( Vector2.DistanceSquared( _ships.Positions[ship], Site ) <= SiteRadius * SiteRadius ) ++inZone;
            }
            squad.Center = sum / squad.Alive;
            if ( inZone * 2 >= squad.Alive ) {
                if ( squad.Faction == 0 ) ++cyan;
                else ++amber;
            }
        }
        return (cyan, amber);
    }
}
