using System.Numerics;
using DXSharp.Framework.Workloads;

namespace FleetBattler;

// How a ship moves this tick, chosen while planning.
internal enum MotionMode : byte {
    // Dead, or not planned this tick. The integrator leaves it alone.
    Idle,
    // Formation steering toward a goal with separation from nearby ships.
    Steer,
    // Riding an orbit or transfer: burns to follow the planned course, under gravity and within the hull's thrust.
    OnCourse,
    // Frontier combat: matches the contact's velocity at stand-off under gravity.
    Intercept,
}

// One ship's plan for this tick, written while planning and read once by the integrator. The fields are always read
// together, so they sit in one struct per ship rather than in separate columns.
internal struct MotionPlan {
    internal MotionMode Mode;
    internal int Squad;
    // Where the ship should be at the end of the tick. On a course this is the next point of the planned orbit or transfer.
    internal WorldPoint Goal;
    // Which way the ship should face when it isn't burning hard, such as along a transfer's cruise or its orbit.
    internal Vector2 Aim;
    // The contact's velocity when planning started, so an intercept never reads a velocity another thread is writing.
    internal Vector2 ContactVelocity;
}

// Flight limits shared by every ship of one squad this tick. SpinRate and SpinAcceleration are the campaign hull's
// attitude limits in radians a second and a second squared (see AttitudeTuning); skirmish boards turn by OrbitalTurn and
// SteerTurn, radians a tick.
internal readonly record struct SquadFlight( float OrbitalTurn, float Speed, float Response, float SteerTurn, FlightStats Flight,
    float SpinRate = 0, float SpinAcceleration = 0 );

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
// every ship, coasting ones included, is held outside every body's surface. On the frontier every mode also keeps clear
// of other ships (see TrafficSense): it flies a little sideways to widen any pass that would come too close.
//
// On the frontier a ship's velocity only changes by gravity and by its own engines, held to the hull's acceleration. A
// ship on course follows its planned orbit or transfer the way a pilot flies one: it reads the course's velocity and
// acceleration off the planned points, burns for the difference from what gravity already gives, and corrects any drift
// with a burn that never asks for more than the drive can brake. So a ship joining an orbit slows into it with a burn,
// and one that falls behind its course catches up the same way, never by moving to the planned point. A ship flying in
// formation or to a point in open space flies the same way: it wants a velocity toward its goal, and burns for it under
// gravity, turning to face any hard burn, so it never stops dead, turns on the spot or hangs in a gravity well for free.
//
// traffic is the campaign's TrafficSense, or null on a skirmish board, whose ships keep the classic arcade steering.
internal sealed class ShipMotionSystem( ShipStore ships, SpatialGrid grid, IMotionField field, BodyClearance clearance, int shipCapacity,
    int squadCapacity, TrafficSense? traffic = null ) {
    internal const float AvoidRadius = 2.55f;
    private const float ApproachGain = 1.8f, Dt = (float)FleetSimulation.StepSeconds;
    // How hard a ship on course corrects drift: velocity error falls with rate VelocityGain, and the wanted closing speed is
    // PositionGain per unit of distance off course, which together damp critically at three radians a second.
    private const float VelocityGain = 6, PositionGain = 1.5f;
    // The share of full thrust that attitude thrusters and drive gimbals give whichever way the ship faces. The rest comes
    // from the main drive only as the ship turns to face the burn.
    private const float Vernier = 0.25f;
    // Ships per batch. Large enough that scheduling costs little next to the work, small enough to share among workers.
    private const int BatchSize = 128;

    private readonly MotionPlan[] _plans = new MotionPlan[shipCapacity];
    private readonly SquadFlight[] _flights = new SquadFlight[squadCapacity];
    // Each ship's course as of the last tick it flew one: the planned point, the course velocity read from it, and how many
    // points in a row it has followed (0 to 2). Settled is where this system left the ship, so a ship that anything else
    // moves, such as a new ship or one parked in orbit, starts its course afresh instead of reading a jump as a velocity.
    private readonly WorldPoint[] _courseGoal = new WorldPoint[shipCapacity];
    private readonly Vector2[] _courseVelocity = new Vector2[shipCapacity];
    private readonly WorldPoint[] _settled = new WorldPoint[shipCapacity];
    private readonly byte[] _courseDepth = new byte[shipCapacity];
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
            if ( plan.Mode != MotionMode.OnCourse ) _courseDepth[ship] = 0;
            switch ( plan.Mode ) {
                case MotionMode.Steer: Steer( ship, plan, _flights[plan.Squad] ); break;
                case MotionMode.OnCourse: Coast( ship, plan, _flights[plan.Squad] ); break;
                case MotionMode.Intercept: Intercept( ship, plan, _flights[plan.Squad] ); break;
            }
        }
    }

    private void Coast( int ship, in MotionPlan plan, in SquadFlight flight ) {
        var position = ships.Positions[ship];
        var velocity = ships.Velocities[ship];
        // Where the course is now and how fast it moves, and the velocity and acceleration that take it to the planned
        // point by the end of the tick, read off its last three points. With the integrator below, a ship already on the
        // course stays on it exactly by burning for that acceleration less gravity. A new course assumes the ship already
        // moves with it, and gets its acceleration from the next tick on.
        int depth = position == _settled[ship] ? _courseDepth[ship] : 0;
        var now = depth > 0 ? _courseGoal[ship] : position;
        var nowVelocity = depth > 1 ? _courseVelocity[ship] : velocity;
        var nextVelocity = depth > 0 ? (plan.Goal - now) / Dt : velocity;
        var courseAcceleration = depth > 1 ? (nextVelocity - nowVelocity) / Dt : Vector2.Zero;
        _courseGoal[ship] = plan.Goal;
        _courseVelocity[ship] = nextVelocity;
        _courseDepth[ship] = (byte)Math.Min( depth + 1, 2 );

        float limit = MathF.Max( flight.Flight.Acceleration, 1 );
        var gravity = field.GravityAt( position );
        var burn = CourseBurn( now - position, nowVelocity - velocity, courseAcceleration, gravity, limit );
        if ( traffic is not null ) burn += traffic.Dodge( ship, flight.Flight.Cruise ) * VelocityGain;
        Burn( ship, burn, gravity, limit, flight, plan.Aim );
        _settled[ship] = ships.Positions[ship];
    }

    // Flies one tick of a burn under gravity. The ship swings its nose from rest toward the burn as the burn grows (see
    // AttitudeTuning.Aim), turning with the hull's spin rate and spin acceleration, so it eases into and out of every turn.
    // Only Vernier of full thrust is there whichever way it faces; the rest comes from the main drive as the ship lines up
    // with the burn, and anything past what is there is left unburnt.
    private void Burn( int ship, Vector2 burn, Vector2 gravity, float limit, in SquadFlight flight, Vector2 rest ) {
        var position = ships.Positions[ship];
        var velocity = ships.Velocities[ship];
        float wanted = burn.Length( );
        var direction = wanted > 1e-5f ? burn / wanted : rest;
        var aim = AttitudeTuning.Current.Aim( rest, direction, wanted / limit );
        ships.Headings[ship] = Steering.Rotate( ships.Headings[ship], ref ships.Spins[ship], aim, flight.SpinRate, flight.SpinAcceleration, Dt );
        float aligned = MathF.Max( 0, Vector2.Dot( ships.Headings[ship], direction ) );
        float available = limit * (Vernier + (1 - Vernier) * aligned * aligned);
        if ( wanted > available ) {
            burn *= available / wanted;
            wanted = available;
        }
        velocity += (burn + gravity) * Dt;
        position += velocity * Dt;
        clearance.Constrain( ref position, ref velocity );
        ships.Velocities[ship] = velocity;
        ships.Positions[ship] = position;
        // The plume shows the main drive, so a burn the ship faces lights it and a small correction barely does.
        ships.Thrust[ship] = float.Lerp( ships.Thrust[ship], wanted / limit * aligned, 0.18f );
    }

    // The thrust that keeps a ship on its course: the course's own acceleration, less what gravity already supplies, plus
    // a correction toward the course. The correction asks for a closing speed the drive can still brake from within the
    // remaining distance, so a ship far off course closes without overshooting it. Error is how far the course is ahead of
    // the ship, and slip how much faster the course moves.
    internal static Vector2 CourseBurn( Vector2 error, Vector2 slip, Vector2 courseAcceleration, Vector2 gravity, float limit ) {
        float gap = error.Length( );
        float closing = MathF.Min( gap * PositionGain, MathF.Sqrt( limit * gap ) );
        var approach = gap > 1e-6f ? error * (closing / gap) : Vector2.Zero;
        return courseAcceleration + (slip + approach) * VelocityGain - gravity;
    }

    private void Steer( int ship, in MotionPlan plan, in SquadFlight flight ) {
        if ( flight.Flight.Acceleration > 0 ) {
            Fly( ship, plan, flight );
            return;
        }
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

    // Formation flying and moves to a point on the frontier. The wish is the skirmish steering's: toward the goal, around
    // bodies and apart from squad mates, at no more than the squad's speed. It is flown like a course: the ship closes no
    // faster than its drive can brake from, burns for the difference between the wish and its velocity less what gravity
    // gives, adds any dodge, and turns to face a hard burn. Holding station in a gravity well takes a steady burn, and a
    // ship that arrives keeps station by burning rather than being set down on its goal.
    private void Fly( int ship, in MotionPlan plan, in SquadFlight flight ) {
        var position = ships.Positions[ship];
        float limit = MathF.Max( flight.Flight.Acceleration, 1 );
        var error = plan.Goal - position;
        float gap = error.Length( );
        float closing = MathF.Min( MathF.Min( gap * ApproachGain, MathF.Sqrt( limit * gap ) ), flight.Speed );
        var wish = gap > 1e-6f ? error * (closing / gap) : Vector2.Zero;
        if ( traffic is not null ) wish += traffic.Dodge( ship, flight.Flight.Cruise );
        wish = clearance.Deflect( position, plan.Goal, wish + Separation( ship ) );
        float speed = wish.Length( );
        if ( speed > flight.Speed ) wish *= flight.Speed / speed;
        var gravity = field.GravityAt( position );
        var burn = (wish - ships.Velocities[ship]) * VelocityGain - gravity;
        // Unhurried, a ship faces the way it is going, or the formation's way once it has arrived.
        var rest = speed > .5f ? wish / speed : plan.Aim;
        Burn( ship, burn, gravity, limit, flight, rest );
    }

    // Pushes a ship away from neighbours closer than AvoidRadius. Neighbours are read at last tick's positions (planning
    // copied every living ship's position there), so the result never depends on which ships have already moved.
    private Vector2 Separation( int ship ) {
        var position = ships.PreviousPositions[ship];
        var cell = grid.Cell( position );
        var steering = Vector2.Zero;
        for ( long y = cell.Y - 1; y <= cell.Y + 1; ++y ) {
            for ( long x = cell.X - 1; x <= cell.X + 1; ++x ) {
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

    private void Intercept( int ship, in MotionPlan plan, in SquadFlight squadFlight ) {
        var flight = squadFlight.Flight;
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
        // Speed is measured against the contact, not the Sun: a contact in orbit around a planet carries the planet's
        // velocity around the Sun, and the chaser has to carry it too before it can close at cruise speed. Capping the
        // velocity against the Sun instead left a chaser trailing for good behind any contact moving faster than its
        // cruise, such as raiders orbiting Jupiter or Mars.
        var dodge = traffic?.Dodge( ship, flight.Cruise ) ?? Vector2.Zero;
        var wanted = clearance.Deflect( ships.Positions[ship], plan.Goal, plan.ContactVelocity + closing + dodge );
        var relativeWanted = wanted - plan.ContactVelocity;
        float relativeSpeed = relativeWanted.Length();
        if ( relativeSpeed > cruise ) wanted = plan.ContactVelocity + relativeWanted * (cruise / relativeSpeed);
        var relative = wanted - ships.Velocities[ship];
        float correction = relative.Length();
        if ( correction < .03f ) {
            Advance( ship );
            ships.Thrust[ship] = float.Lerp( ships.Thrust[ship], 0, .18f );
            return;
        }
        var burn = relative / correction;
        ships.Headings[ship] = Steering.Rotate( ships.Headings[ship], ref ships.Spins[ship], burn, squadFlight.SpinRate, squadFlight.SpinAcceleration, Dt );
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
