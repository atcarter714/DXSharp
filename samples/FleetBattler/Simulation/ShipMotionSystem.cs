using System.Numerics;
using FleetBattler.Engine;

namespace FleetBattler;

// How a ship moves this tick, chosen while planning.
internal enum MotionMode : byte {
    // Dead, or not planned this tick. The integrator leaves it alone.
    Idle,
    // Formation steering toward a goal with separation from nearby ships.
    Steer,
    // Riding an orbit or transfer coast: snaps to the planned point and turns toward the planned aim.
    OnCourse,
    // Frontier combat: matches the contact's velocity at stand-off under gravity.
    Intercept,
}

// One ship's plan for this tick, written while planning and read once by the integrator. The fields are always read
// together, so they sit in one struct per ship rather than in separate columns.
internal struct MotionPlan {
    internal MotionMode Mode;
    internal int Squad;
    internal WorldPoint Goal;
    internal Vector2 Aim;
    // Engine output the plan asks for on a coast (0 to 1).
    internal float Drive;
    // The contact's velocity when planning started, so an intercept never reads a velocity another thread is writing.
    internal Vector2 ContactVelocity;
}

// Flight limits shared by every ship of one squad this tick.
internal readonly record struct SquadFlight( float OrbitalTurn, float Speed, float Response, float SteerTurn, FlightStats Flight );

// What the integrator needs from the world without knowing about solar systems or bodies.
internal interface IMotionField {
    Vector2 GravityAt( WorldPoint position );
    // Time compression for an intercept this far from its destination; 1 outside the Sun's system.
    float InterceptPace( float distance );
}

// Integrates every planned ship one tick. Each ship reads its own plan, its own columns and last tick's positions of its
// neighbours, and writes only its own motion columns. That makes any split of the ships across threads give exactly the
// same result, so the work runs on the simulation's scheduler in batches.
//
// Every mode keeps clear of the bodies (see BodyClearance): steering and intercepts bend their course around a body, and
// every ship, coasting ones included, is held outside every body's surface.
internal sealed class ShipMotionSystem( ShipStore ships, SpatialGrid grid, IMotionField field, BodyClearance clearance, int shipCapacity,
    int squadCapacity ) {
    internal const float AvoidRadius = 2.55f;
    private const float ApproachGain = 1.8f, Dt = (float)FleetSimulation.StepSeconds;
    // Ships per batch. Large enough that scheduling costs little next to the work, small enough to share among workers.
    private const int BatchSize = 128;

    private readonly MotionPlan[] _plans = new MotionPlan[shipCapacity];
    private readonly SquadFlight[] _flights = new SquadFlight[squadCapacity];
    private int _count;

    // Clears every plan to Idle before a new round of planning.
    internal void BeginPlanning( int count ) {
        _count = count;
        Array.Clear( _plans, 0, count );
    }

    internal void SetFlight( int squad, in SquadFlight flight ) => _flights[squad] = flight;
    internal ref MotionPlan Plan( int ship ) => ref _plans[ship];

    // Moves every planned ship and returns when all of them are done.
    internal void Run( IWorkScheduler scheduler ) => scheduler.Run( new MoveJob( this ), _count, BatchSize );

    private readonly record struct MoveJob( ShipMotionSystem System ) : IBatchJob {
        public void Execute( WorkRange range ) => System.Move( range );
    }

    private void Move( WorkRange range ) {
        for ( int ship = range.Start; ship < range.End; ++ship ) {
            ref readonly var plan = ref _plans[ship];
            switch ( plan.Mode ) {
                case MotionMode.Steer: Steer( ship, plan, _flights[plan.Squad] ); break;
                case MotionMode.OnCourse: Coast( ship, plan, _flights[plan.Squad] ); break;
                case MotionMode.Intercept: Intercept( ship, plan, _flights[plan.Squad].Flight ); break;
            }
        }
    }

    private void Coast( int ship, in MotionPlan plan, in SquadFlight flight ) {
        var position = plan.Goal;
        var velocity = (position - ships.Positions[ship]) / Dt;
        clearance.Constrain( ref position, ref velocity );
        ships.Velocities[ship] = velocity;
        ships.Positions[ship] = position;
        ships.Headings[ship] = Steering.TurnToward( ships.Headings[ship], plan.Aim, flight.OrbitalTurn );
        float aligned = MathF.Max( 0, Vector2.Dot( ships.Headings[ship], plan.Aim ) );
        ships.Thrust[ship] = float.Lerp( ships.Thrust[ship], plan.Drive * aligned * aligned, 0.18f );
    }

    private void Steer( int ship, in MotionPlan plan, in SquadFlight flight ) {
        var goal = plan.Goal;
        var error = goal - ships.Positions[ship];
        var avoid = Separation( ship );
        var desired = clearance.Deflect( ships.Positions[ship], goal, error * ApproachGain + avoid );
        float speedSquared = desired.LengthSquared( );
        if ( speedSquared > flight.Speed * flight.Speed ) desired *= flight.Speed / MathF.Sqrt( speedSquared );
        if ( speedSquared > 0.25f ) {
            var wish = Vector2.Normalize( desired );
            ships.Headings[ship] = Steering.TurnToward( ships.Headings[ship], wish, flight.SteerTurn );
            desired *= 0.22f + 0.78f * MathF.Max( Vector2.Dot( ships.Headings[ship], wish ), 0 );
        }
        var velocity = Steering.Mix( ships.Velocities[ship], desired, flight.Response );
        if ( error.LengthSquared( ) < 0.0001f && velocity.LengthSquared( ) < 0.0001f && avoid == Vector2.Zero ) {
            ships.Positions[ship] = goal;
            velocity = Vector2.Zero;
        } else {
            var position = ships.Positions[ship] + velocity * Dt;
            clearance.Constrain( ref position, ref velocity );
            ships.Positions[ship] = position;
        }
        ships.Velocities[ship] = velocity;
        ships.Thrust[ship] = Math.Clamp( velocity.Length( ) / 20, 0, 1 );
    }

    // Pushes a ship away from neighbours closer than AvoidRadius. Neighbours are read at last tick's positions (planning
    // copied every living ship's position there), so the result never depends on which ships have already moved.
    private Vector2 Separation( int ship ) {
        var position = ships.PreviousPositions[ship];
        var cell = grid.Cell( position );
        var steering = Vector2.Zero;
        for ( int y = cell.Y - 1; y <= cell.Y + 1; ++y ) {
            for ( int x = cell.X - 1; x <= cell.X + 1; ++x ) {
                int other = grid.First( x, y );
                // Bound work even when a stress scenario piles many units into one cell.
                for ( int visited = 0; other >= 0 && visited < 6; ++visited, other = grid.Next( other ) ) {
                    if ( other == ship || (uint)other >= (uint)_count || ships.Hull[other] == 0 ) continue;
                    var delta = position - ships.PreviousPositions[other];
                    float distanceSquared = delta.LengthSquared( );
                    if ( distanceSquared >= AvoidRadius * AvoidRadius ) continue;
                    float distance = MathF.Sqrt( distanceSquared );
                    var away = distance > 0.001f ? delta / distance : new Vector2( ship < other ? -1 : 1, 0 );
                    steering += away * (AvoidRadius - distance) * 3.8f;
                }
            }
        }
        return steering;
    }

    private void Intercept( int ship, in MotionPlan plan, FlightStats flight ) {
        var displacement = plan.Goal - ships.Positions[ship];
        float distance = displacement.Length();
        // A chase across interplanetary space gets the same time compression as a paced transfer, easing back to true speed
        // and thrust within a couple of board radii of the contact, where the fight happens.
        float pace = field.InterceptPace( distance );
        float cruise = flight.Cruise * pace;
        // Match the contact's velocity at stand-off. The closing speed falls with remaining braking distance.
        float acceleration = flight.Acceleration * .42f * pace;
        float speed = MathF.Min( cruise * .72f, MathF.Sqrt( 2 * acceleration * distance ) );
        var closing = distance > .05f ? displacement * (speed / distance) : Vector2.Zero;
        ships.Velocities[ship] += field.GravityAt( ships.Positions[ship] ) * Dt;
        // Two ships intercepting each other would otherwise keep matching each other's velocity and race off the chart.
        var wanted = clearance.Deflect( ships.Positions[ship], plan.Goal, plan.ContactVelocity + closing );
        float wantedSpeed = wanted.Length();
        if ( wantedSpeed > cruise ) wanted *= cruise / wantedSpeed;
        var relative = wanted - ships.Velocities[ship];
        float correction = relative.Length();
        if ( correction < .03f ) {
            Advance( ship );
            ships.Thrust[ship] = float.Lerp( ships.Thrust[ship], 0, .18f );
            return;
        }
        var burn = relative / correction;
        ships.Headings[ship] = Steering.TurnToward( ships.Headings[ship], burn, FleetSimulation.OrbitalTurnStep * flight.TurnRate );
        float alignment = Math.Clamp( (Vector2.Dot( ships.Headings[ship], burn ) - .86f) / .14f, 0, 1 );
        float impulse = MathF.Min( correction, acceleration * Dt * alignment );
        ships.Velocities[ship] += burn * impulse;
        Advance( ship );
        ships.Thrust[ship] = float.Lerp( ships.Thrust[ship], impulse / (acceleration * Dt), .18f );
    }

    // Moves a free-flying ship by its velocity, held outside every body.
    private void Advance( int ship ) {
        var position = ships.Positions[ship] + ships.Velocities[ship] * Dt;
        clearance.Constrain( ref position, ref ships.Velocities[ship] );
        ships.Positions[ship] = position;
    }
}
