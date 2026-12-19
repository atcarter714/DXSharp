namespace FleetBattler.Orbits;

// What a ship has been told to do: orbit Body at Radius km from its centre, or, when Ship is a flight row, close on that
// ship and hold station Standoff km behind it. A moon too small to have a sphere of influence (Phobos, Deimos and the
// moonlets) is met the same way as a ship: the pilot matches its orbit about the planet and holds station behind it.
internal enum TransitObjective : byte { Fuel, Balanced, Time }

internal readonly record struct PilotGoal( int Body, double Radius, int Ship = -1, double Standoff = 10, double BerthPhase = double.NaN,
    double Epoch = 0, TransitObjective Objective = TransitObjective.Fuel, OrbitalElements? BerthOrbit = null, bool Engagement = false ) {
    internal static PilotGoal Orbit( int body, double radius ) => new( body, radius );
    internal static PilotGoal Meet( int ship, double standoff = 10 ) => new( -1, 0, ship, standoff );
    internal bool HasBerth => Radius > 0 && (BerthOrbit.HasValue || double.IsFinite( BerthPhase ));

    // A station in a planet's sphere follows a circular orbit. At a moonlet without its own sphere, it follows
    // the moonlet's orbit about the parent with a small separation along the track.
    internal (Vector3d Position, Vector3d Velocity) BerthAt( Ephemeris system, double time ) {
        if ( BerthOrbit is { } orbit ) return Kepler.State( orbit, system.Mu[Body], time );
        if ( system.SphereOfInfluence[Body] <= 0 ) {
            double period = system.Period( Body );
            double gap = Radius * (1 + BerthPhase / Math.Tau);
            return system.Local( Body, time - gap / system.Orbits[Body].SemiMajorAxis * period / Math.Tau );
        }
        double rate = Math.Sqrt( system.Mu[Body] / (Radius * Radius * Radius) );
        var (sin, cos) = Math.SinCos( BerthPhase + (time - Epoch) * rate );
        return (new Vector3d( cos, sin, 0 ) * Radius, new Vector3d( -sin, cos, 0 ) * (Radius * rate));
    }
}

// What a pilot is doing, for the player to read.
internal enum PilotPhase : byte { Idle, Waiting, Departing, Cruising, Capturing, Trimming, Closing, Arrived, Stranded, Lost, Planning }
internal enum PilotFailure : byte { None, NoTransfer, Propellant, TargetLost, Range }

internal enum LegState : byte { None, Window, Departing, Cruise, Matching }

// One leg of a journey, flown in Frame's sphere of influence: toward Aim (a moon or planet of Frame, Target for the
// goal's ship or moonlet, or Escape for a climb out of one of Frame's children), leaving at Departure and arriving at
// Arrival. Excess is the hyperbolic excess velocity a departure from a parking orbit has to reach.
internal readonly record struct PilotLeg( LegState State, int Frame, int Aim, double Departure, double Arrival, Vector3d Excess, int Corrections ) {
    internal const int Target = -1, Escape = -2;
}

// Each ship's orders and the pilot's progress on them, one row per flight row.
internal sealed class PilotStore {
    internal readonly PilotGoal[] Goal;
    internal readonly bool[] Active;
    internal readonly PilotPhase[] Phase;
    internal readonly PilotFailure[] Failure;
    internal readonly double[] RequiredDeltaV;
    internal readonly PilotLeg[] Leg;
    // The arrival the pilot expects at the end of the leg it has yet to plan, worked out once from the ship's present
    // orbit (0 until asked for, NaN when no leg can be foreseen). Cleared with new orders and once a leg is planned.
    internal readonly double[] Foreseen;
    internal int InterceptSearches { get; set; }
    internal int SearchCursor { get; set; }
    // How many seconds of flight a hull needs to swing its nose right round. A course correction is planned at least
    // this far ahead, so the ship has turned to face the burn before it lights instead of firing with its nose the other
    // way. Zero leaves the default lead.
    internal double TurnSeconds { get; set; }

    internal PilotStore( int capacity ) {
        Goal = new PilotGoal[capacity];
        Active = new bool[capacity];
        Phase = new PilotPhase[capacity];
        Failure = new PilotFailure[capacity];
        RequiredDeltaV = new double[capacity];
        Leg = new PilotLeg[capacity];
        Foreseen = new double[capacity];
    }

    // New orders. Any burn the old orders planned is dropped; one already under way finishes.
    internal void Assign( FlightStore flight, int ship, in PilotGoal goal ) {
        Goal[ship] = goal;
        Active[ship] = true;
        Phase[ship] = goal.Ship >= 0 ? PilotPhase.Planning : PilotPhase.Idle;
        Failure[ship] = PilotFailure.None;
        RequiredDeltaV[ship] = 0;
        Leg[ship] = default;
        Foreseen[ship] = 0;
        flight.Planned[ship] = false;
    }

    internal void Release( int ship ) {
        Active[ship] = false;
        Phase[ship] = PilotPhase.Idle;
        Failure[ship] = PilotFailure.None;
        RequiredDeltaV[ship] = 0;
        Leg[ship] = default;
        Foreseen[ship] = 0;
    }
}

// Turns orders into burns. A pilot never flies a scripted path: each time its ship is coasting with nothing planned, it
// looks at where the ship really is and plans the next burn for the FlightSystem to fly, the way a flight dynamics team
// replans after every burn. Whatever a finite burn got wrong, the next plan starts from the result.
//
// The journey falls out of where the ship is against where the goal is in the tree of spheres of influence:
//
// - In the goal's own sphere: settle onto a circular orbit of the goal radius with burns at periapsis and apoapsis, after
//   setting the periapsis while still far out and capturing at it; or, to meet a ship or moonlet, intercept it by
//   Lambert's problem and match its velocity on arrival.
// - Above it (Earth, for the Moon; the Sun, for Mars from deep space): an intercept from the ship's own orbit, solved by
//   Lambert over a grid of departure delays and flight times, aimed beside the target so the ship arrives at its
//   planned periapsis instead of on the surface, with course corrections on the way.
// - Beside it (Earth, for Mars): wait in a circular parking orbit for the launch window, burn onto the departure
//   hyperbola at the point that sends it off along the window's excess velocity, then cruise and correct as above.
// - Below it (the Moon, for Earth): climb out onto an orbit about the parent that reaches the goal radius.
// - Elsewhere: climb out to a high orbit about the parent, inside the moon's own, and carry on from there.
internal static class Pilot {
    // How close a settled orbit's periapsis and apoapsis must be to the goal radius, and how far they may drift once
    // there before the pilot trims again. Burns smaller than MinBurn (km/s) aren't worth flying.
    private const double Tolerance = .02, Hold = .05, MinBurn = 5e-4;
    // A warship closes to this share of its weapon's reach, and once the target is inside nine tenths of that reach it
    // stops burning and fights from the orbit it is in: its guns reach, and a chase would only spend propellant.
    internal const double EngagementStandoff = .65, EngagementHold = .9;
    // Station-keeping trims are far smaller: a centimetre a second, enough to keep a held station for many orbits.
    private const double KeepBurn = .00025;
    private const double BerthBurn = 1e-5;
    // An orbit rounder than this has no apsis worth waiting for.
    private const double Circle = .005;
    // The slowest a ship leaves a planet's sphere, so a climb to a radius near the planet's own still gets out.
    private const double MinExcess = .2;
    // Where a ship that is only passing through a planet's sphere waits after leaving one of its moons, as a share of the
    // moon's distance: low enough that the rounded-out orbit never meets the moon again while the ship waits for its window,
    // high enough to stay out of the planet's well and between the large moons' orbits.
    private const double MoonClear = .8;
    // When the escape speed left at the edge of a planet's sphere, squared, passes this share of a course's excess speed
    // squared, the departure misses its excess by enough that the course's first correction is flown, broken or not.
    private const double EdgePull = .25;
    // When course corrections are flown, as fractions of a leg's flight time, and how soon before arrival matching starts.
    private static readonly double[] Fractions = [.05, .5, .85];
    // The most whole revolutions a chase goes round before it meets its target.
    private const int Laps = 3;
    private const double MatchLead = 3600;
    private const int Delays = 24, Flights = 24, Fine = 10;

    // Every piloted ship at time now, after a FlightSystem step.
    internal static void Step( Ephemeris system, FlightStore flight, PilotStore pilots, double now ) {
        // Fresh moving-target searches are expensive even with the shared Lambert solve. Let at most one
        // ship start one per tick; pilots with existing burns and coasts continue normally.
        pilots.InterceptSearches = 1;
        int count = flight.Count;
        if ( count > 0 ) {
            int start = pilots.SearchCursor % count;
            for ( int offset = 0; offset < count; ++offset )
                Update( system, flight, pilots, (start + offset) % count, now );
            pilots.SearchCursor = (start + 1) % count;
        }
        pilots.InterceptSearches = 0;
    }

    internal static void Update( Ephemeris system, FlightStore flight, PilotStore pilots, int ship, double now ) {
        if ( !pilots.Active[ship] ) return;
        if ( flight.Mode[ship] == FlightMode.Down ) {
            pilots.Phase[ship] = PilotPhase.Lost;
            return;
        }
        if ( flight.Mode[ship] == FlightMode.Burn || flight.Planned[ship] || pilots.Phase[ship] == PilotPhase.Stranded ) return;
        var goal = pilots.Goal[ship];
        if ( goal.Ship >= 0 && flight.Mode[goal.Ship] == FlightMode.Down ) {
            pilots.Phase[ship] = PilotPhase.Stranded;
            pilots.Failure[ship] = PilotFailure.TargetLost;
            return;
        }
        var context = new Context( system, flight, pilots, ship, now );
        int body = flight.Body[ship], frame = context.GoalFrame;
        if ( PassingThrough( context, frame ) ) return;
        if ( body == frame ) {
            if ( context.Meets ) Close( context );
            else Settle( context, goal.Radius, true );
            return;
        }
        if ( Under( system, frame, body ) ) {
            int aim = Toward( system, body, frame );
            Transfer( context, aim, context.ArrivalRadius( aim ) );
            return;
        }
        int parent = system.Parent[body];
        if ( frame == parent ) {
            if ( context.Meets ) Window( context, PilotLeg.Target, context.TargetRadius );
            else Escape( context, goal.Radius );
            return;
        }
        if ( Under( system, frame, parent ) ) {
            int aim = Toward( system, parent, frame );
            Window( context, aim, context.ArrivalRadius( aim ) );
            return;
        }
        // Bound for somewhere beyond the parent's sphere: climb out of the moon onto an orbit about the parent a little
        // inside the moon's own and leave the parent from there. Dropping to a low parking orbit first spends a capture deep
        // in the parent's well, more than a scout's tanks hold at Jupiter, only to climb back out of it again.
        Escape( context, double.NaN );
    }

    // How long a pilot spends lining up with a berth once it has come down to the berth's height: the intercept may
    // chase round the berth's orbit for up to Laps revolutions to save propellant, so a forecast allows half of that and
    // one more. Zero for a goal with no berth in a planet's sphere.
    internal static double Rendezvous( Ephemeris system, in PilotGoal goal ) {
        if ( !goal.HasBerth || goal.BerthOrbit is not null || goal.Body <= 0 || system.SphereOfInfluence[goal.Body] <= 0 ) return 0;
        return (Laps + 1) / 2.0 * Math.Tau * Math.Sqrt( goal.Radius * goal.Radius * goal.Radius / system.Mu[goal.Body] );
    }

    // When the ship should reach the aim of the leg it is about to plan, before it plans it: the same intercept or launch
    // window search the pilot will run once the ship is ready to leave, from the orbit it is in now. A ship still trimming
    // its orbit, or waiting out the last burn of an earlier leg, has no leg yet, and a forecast taken from a Hohmann
    // transfer misses both the cheaper slower course the search prefers and the wait for its window. NaN when the next
    // leg is a climb out (the arrival depends on the legs after it) or no course exists.
    internal static double Forecast( Ephemeris system, FlightStore flight, PilotStore pilots, int ship, double now ) {
        if ( !pilots.Active[ship] || flight.Mode[ship] == FlightMode.Down ) return double.NaN;
        var context = new Context( system, flight, pilots, ship, now );
        if ( !context.Orbit.Bound ) return double.NaN;
        int body = flight.Body[ship], frame = context.GoalFrame;
        if ( body == frame ) return double.NaN;
        double earliest = now + 120;
        if ( Under( system, frame, body ) ) {
            int aim = Toward( system, body, frame );
            var course = Intercept( context, aim, context.ArrivalRadius( aim ), earliest );
            return course.Valid ? course.Arrival : double.NaN;
        }
        int parent = system.Parent[body];
        if ( body == 0 || !(frame == parent ? context.Meets : Under( system, frame, parent )) ) return double.NaN;
        int target = frame == parent ? PilotLeg.Target : Toward( system, parent, frame );
        var window = Launch( context, target, target == PilotLeg.Target ? context.TargetRadius : context.ArrivalRadius( target ),
            now + context.Orbit.Period( context.Mu ) + 3600 );
        return window.Valid ? window.Arrival : double.NaN;
    }

    // A sphere the ship only crosses on its way somewhere else, such as the Moon's on the climb out of Earth's: it keeps
    // its leg and coasts on through, as long as its path clears the surface and leaves the sphere again. Settling there
    // would spend the voyage's propellant on a capture nobody asked for. The crossing bends the path a little; the
    // corrections on the leg take that out once the ship is back in the leg's own sphere.
    private static bool PassingThrough( in Context c, int frame ) {
        int body = c.Body;
        var leg = c.Leg;
        if ( body == 0 || body == frame || Under( c.System, frame, body ) || leg.Frame == body || leg.Aim == body ) return false;
        if ( leg.State is not (LegState.Departing or LegState.Cruise) ) return false;
        var orbit = c.Orbit;
        if ( orbit.Bound || orbit.Periapse < Safe( c.System, body ) ) return false;
        c.Phase = leg.State == LegState.Departing ? PilotPhase.Departing : PilotPhase.Cruising;
        return true;
    }

    // Everything one decision needs, gathered once.
    private readonly struct Context( Ephemeris system, FlightStore flight, PilotStore pilots, int ship, double now ) {
        internal readonly Ephemeris System = system;
        internal readonly FlightStore Flight = flight;
        internal readonly PilotStore Pilots = pilots;
        internal readonly int Ship = ship;
        internal readonly double Now = now;
        internal PilotGoal Goal => Pilots.Goal[Ship];
        internal int Body => Flight.Body[Ship];
        internal double Mu => System.Mu[Body];
        internal Vector3d Position => Flight.Position[Ship];
        internal Vector3d Velocity => Flight.Velocity[Ship];
        internal OrbitalElements Orbit => Kepler.Elements( Position, Velocity, Mu, Now );
        internal PilotPhase Phase { get => Pilots.Phase[Ship]; set => Pilots.Phase[Ship] = value; }
        internal PilotLeg Leg { get => Pilots.Leg[Ship]; set => Pilots.Leg[Ship] = value; }

        // Whether the goal is a ship or moonlet to meet rather than an orbit to settle into.
        internal bool Meets => Goal.Ship >= 0 || Goal.HasBerth || (Goal.Body > 0 && System.SphereOfInfluence[Goal.Body] <= 0);

        // The body whose sphere holds the goal.
        internal int GoalFrame {
            get {
                var goal = Goal;
                if ( goal.Ship >= 0 ) return Flight.Body[goal.Ship];
                return System.SphereOfInfluence[goal.Body] > 0 ? goal.Body : System.Parent[goal.Body];
            }
        }

        internal double Standoff => Goal.Ship >= 0 || Goal.HasBerth ? Goal.Standoff : Math.Max( 3 * System.Radius[Goal.Body], 20 );
        internal bool CircularBerth => Goal.HasBerth && Goal.BerthOrbit is null && System.SphereOfInfluence[Goal.Body] > 0;

        // The ship or moonlet to meet at time t, relative to its frame, with the standoff point behind it. A ship is
        // assumed to coast on its present conic.
        internal (Vector3d Position, Vector3d Velocity) TargetAt( double t ) {
            var goal = Goal;
            if ( goal.BerthOrbit is not null ) return goal.BerthAt( System, t );
            if ( CircularBerth ) {
                double speed = Math.Sqrt( System.Mu[goal.Body] / goal.Radius );
                return goal.BerthAt( System, t - Standoff / speed );
            }
            var (position, velocity) = goal.Ship >= 0
                ? Kepler.Propagate( Flight.Position[goal.Ship], Flight.Velocity[goal.Ship], System.Mu[Flight.Body[goal.Ship]], t - Now )
                : goal.HasBerth ? goal.BerthAt( System, t ) : System.Local( goal.Body, t );
            return (position - velocity.Normalized * Standoff, velocity);
        }

        internal double TargetRadius => TargetAt( Now ).Position.Length;

        // Where an arrival at a body should put its periapsis: the goal radius at the goal, the target's distance when the
        // goal is a ship or moonlet there, or the orbit of the next body down on the way to a deeper goal.
        internal double ArrivalRadius( int aim ) {
            int frame = GoalFrame;
            if ( aim == frame ) return Meets ? TargetRadius : Goal.Radius;
            return System.Orbits[Toward( System, aim, frame )].SemiMajorAxis;
        }

        // The aim of a leg at time t, relative to its frame: a body's centre, or the target.
        internal (Vector3d Position, Vector3d Velocity) AimAt( int aim, double t ) => aim >= 0 ? System.Local( aim, t ) : TargetAt( t );
    }

    // ----- Settling into orbit -----

    // Brings the ship onto a circular orbit of radius about the body it is in, and says whether it is already there.
    // final marks the goal orbit, which the pilot reports as Arrived and holds with some slack.
    private static bool Settle( in Context c, double radius, bool final ) {
        var system = c.System;
        int body = c.Body;
        double mu = c.Mu, safe = Safe( system, body ), sphere = system.SphereOfInfluence[body];
        radius = Math.Clamp( radius, safe * 1.01, body == 0 ? double.MaxValue : sphere * .5 );
        var r = c.Position;
        var v = c.Velocity;
        var orbit = c.Orbit;
        double rp = orbit.Periapse, ra = orbit.Apoapse, distance = r.Length;
        double tolerance = final && c.Phase == PilotPhase.Arrived ? Hold : Tolerance;
        if ( orbit.Bound && Math.Abs( rp / radius - 1 ) < tolerance && Math.Abs( ra / radius - 1 ) < tolerance ) {
            if ( final ) c.Phase = PilotPhase.Arrived;
            return true;
        }
        c.Phase = orbit.Bound && rp >= safe && ra < 3 * radius ? PilotPhase.Trimming : PilotPhase.Capturing;
        bool inbound = Vector3d.Dot( r, v ) < 0;
        // Falling in from far out: set the periapsis now, while a small push across the path still moves it a long way.
        // A slow ship arrives higher than the goal, where its long capture burn can't sink it into the ground.
        if ( inbound && (!orbit.Bound || ra > 3 * radius) && distance > 3 * radius ) {
            double arrive = ArrivalPeriapsis( c, orbit, radius );
            if ( Math.Abs( rp / arrive - 1 ) > .1 ) {
                AimPeriapsis( c, arrive );
                return false;
            }
        }
        // Falling into the body with no room left to do it gently.
        if ( inbound && rp < safe ) {
            AimPeriapsis( c, Math.Max( radius, safe * 1.05 ) );
            return false;
        }
        if ( !orbit.Bound && body != 0 ) {
            if ( inbound ) Capture( c, orbit, Math.Max( radius, rp * 1.02 ) );
            else Brake( c, Math.Max( distance * 1.5, radius ) );
            return false;
        }
        if ( rp < safe ) {
            Apsis( c, orbit, false, Math.Min( radius, ra ) );
            return false;
        }
        if ( body != 0 && ra > sphere * .8 ) {
            Apsis( c, orbit, true, Math.Max( radius, rp ) );
            return false;
        }
        // Trim at the apsis nearer the goal radius, so the burn at the other one is the small one.
        bool atPeriapsis = Math.Abs( Math.Log( rp / radius ) ) <= Math.Abs( Math.Log( ra / radius ) );
        if ( ApsisChange( mu, atPeriapsis ? rp : ra, atPeriapsis ? ra : rp, radius ) < MinBurn ) atPeriapsis = !atPeriapsis;
        if ( ApsisChange( mu, atPeriapsis ? rp : ra, atPeriapsis ? ra : rp, radius ) < MinBurn ) {
            if ( final ) c.Phase = PilotPhase.Arrived;
            return true;
        }
        Apsis( c, orbit, atPeriapsis, radius );
        return false;
    }

    // The tangential burn at an apsis of radius here (the other apsis at there) that moves the other apsis to radius.
    private static double ApsisChange( double mu, double here, double there, double radius ) {
        double now = Math.Sqrt( mu * (2 / here - 2 / (here + there)) ), wanted = Math.Sqrt( mu * (2 / here - 2 / (here + radius)) );
        return Math.Abs( wanted - now );
    }

    // A burn centred on the next periapsis or apoapsis that moves the opposite apsis to radius, flown along or against
    // the velocity so a long burn stays tangential. A circular orbit has its apsides wherever the ship is, so the burn
    // goes as soon as it can.
    private static void Apsis( in Context c, in OrbitalElements orbit, bool periapsis, double radius ) {
        double mu = c.Mu, mean = periapsis ? 0 : Math.PI, earliest = c.Now + 30;
        for ( int pass = 0; pass < 3; ++pass ) {
            double node = orbit.Eccentricity < Circle ? earliest : NextMean( orbit, mu, c.Now, mean, earliest );
            var (position, velocity) = Kepler.State( orbit, mu, node );
            double here = position.Length, speed = velocity.Length;
            double wanted = Math.Sqrt( mu * (2 / here - 2 / (here + radius)) );
            var dv = velocity / speed * (wanted - speed);
            double half = c.Flight.BurnSeconds( c.Ship, dv.Length ) / 2;
            if ( node - half >= c.Now + 30 ) {
                Schedule( c, new( node, dv, wanted > speed ? Steering.Prograde : Steering.Retrograde ) );
                return;
            }
            earliest = c.Now + 30 + half;
        }
    }

    // A push across the path, now, that moves the periapsis to radius without changing the orbit's energy. At periapsis
    // the speed is √(2E + 2μ/rp), so the angular momentum that puts the periapsis at rp is √(2μ·rp + 2E·rp²). A push
    // along v̂×ĥ changes the angular momentum by the push times the ship's distance along its path from the body.
    private static void AimPeriapsis( in Context c, double radius ) {
        double mu = c.Mu, node = c.Now + 60;
        for ( int pass = 0; pass < 3; ++pass ) {
            var (r, v) = Kepler.Propagate( c.Position, c.Velocity, mu, node - c.Now );
            double energy = v.LengthSquared / 2 - mu / r.Length;
            double target = energy < 0 ? Math.Min( radius, -mu / (2 * energy) * .98 ) : radius;
            double wanted = Math.Sqrt( Math.Max( 0, 2 * mu * target + 2 * energy * target * target ) );
            var momentum = Vector3d.Cross( r, v );
            double h = momentum.Length;
            var normal = h > 1e-9 * r.Length * v.Length ? momentum / h : Across( v );
            double lever = Vector3d.Dot( r, v.Normalized );
            if ( Math.Abs( lever ) < 1e-3 * r.Length ) return;
            var dv = Vector3d.Cross( v.Normalized, normal ) * ((h - wanted) / lever);
            if ( dv.Length < MinBurn ) return;
            double half = c.Flight.BurnSeconds( c.Ship, dv.Length ) / 2;
            if ( node - half >= c.Now + 30 || pass == 2 ) {
                Schedule( c, new( Math.Max( node, c.Now + 30 + half ), dv ) );
                return;
            }
            node = c.Now + 30 + half;
        }
    }

    // Where to put the periapsis of an arrival for a capture into a circular orbit of radius. A finite burn centred on the
    // periapsis spends its first half before it and slows the ship below the speed the impulsive plan assumes, so the
    // orbit it leaves dips under the plan; for a ship with a weak drive arriving fast, the dip reaches the ground. A
    // trial copy of the ship flies the capture on this arrival's own hyperbola (or ellipse) with its periapsis at the
    // radius; while it ends too low, the periapsis goes up by twice what the burn lost and the trial flies again. The
    // orbit the capture leaves is then trimmed down to the goal by short burns.
    private static double ArrivalPeriapsis( in Context c, in OrbitalElements orbit, double radius ) {
        double mu = c.Mu, safe = Safe( c.System, c.Body ) * 1.01;
        var position = c.Position;
        var velocity = c.Velocity;
        var normal = Vector3d.Cross( position, velocity );
        if ( normal.LengthSquared < 1e-18 ) return radius;
        normal = normal.Normalized;
        var eccentricity = Vector3d.Cross( velocity, normal * normal.Length ) / mu - position.Normalized;
        var toward = eccentricity.LengthSquared > 1e-12 ? eccentricity.Normalized : position.Normalized;
        double energy = velocity.LengthSquared / 2 - mu / position.Length;
        double periapsis = Math.Max( radius, safe );
        var trial = new FlightStore( 1 );
        for ( int round = 0; round < 4; ++round ) {
            double speed = Math.Sqrt( Math.Max( 0, 2 * energy + 2 * mu / periapsis ) ), circular = Math.Sqrt( mu / periapsis );
            if ( speed <= circular ) return periapsis;
            double seconds = c.Flight.BurnSeconds( c.Ship, speed - circular );
            // Too short a burn to dip at all, against the time the ship takes to sweep past the periapsis.
            if ( seconds < .1 * periapsis / speed ) return periapsis;
            var (start, startVelocity) = Kepler.Propagate( toward * periapsis, Vector3d.Cross( normal, toward ) * speed, mu, -seconds - 600 );
            trial.Clear( );
            int row = trial.AddCopy( c.Flight, c.Ship );
            trial.Body[row] = c.Body;
            trial.Position[row] = start;
            trial.Velocity[row] = startVelocity;
            trial.Mode[row] = FlightMode.Coast;
            var burn = TransferPlanner.Capture( mu, start, startVelocity, c.Now, periapsis * 1.02 ) with { Steer = Steering.Retrograde };
            if ( burn.DeltaV.LengthSquared == 0 ) return periapsis;
            trial.Schedule( row, burn );
            double end = burn.Time + seconds / 2 + 60;
            FlightSystem.Advance( c.System, trial, row, c.Now, end - c.Now );
            double low = trial.Mode[row] == FlightMode.Down ? c.System.Radius[c.Body]
                : trial.Body[row] != c.Body ? periapsis : Kepler.Elements( trial.Position[row], trial.Velocity[row], mu, end ).Periapse;
            if ( low >= safe ) return periapsis;
            periapsis += 2 * Math.Max( periapsis - low, periapsis * .02 );
        }
        return Math.Min( periapsis, c.System.SphereOfInfluence[c.Body] * .3 );
    }

    // A capture burn at the coming periapsis, leaving an orbit with the given apoapsis. A finite burn loses some of its
    // effect to gravity, so trial copies of the ship fly it until it leaves the ship bound well inside the sphere.
    private static void Capture( in Context c, in OrbitalElements orbit, double apoapsis ) {
        double mu = c.Mu, sphere = c.System.SphereOfInfluence[c.Body];
        apoapsis = Math.Min( apoapsis, sphere * .3 );
        var burn = TransferPlanner.Capture( mu, c.Position, c.Velocity, c.Now, apoapsis ) with { Steer = Steering.Retrograde };
        double half = c.Flight.BurnSeconds( c.Ship, burn.DeltaV.Length ) / 2;
        if ( burn.DeltaV.LengthSquared == 0 || burn.Time - half < c.Now + 30 ) {
            Brake( c, apoapsis );
            return;
        }
        var trial = new FlightStore( 1 );
        for ( int round = 0; round < 6; ++round ) {
            trial.Clear( );
            trial.AddCopy( c.Flight, c.Ship );
            trial.Schedule( 0, burn );
            double end = burn.Time + trial.BurnSeconds( 0, burn.DeltaV.Length ) / 2 + 60;
            FlightSystem.Advance( c.System, trial, 0, c.Now, end - c.Now );
            if ( trial.Body[0] != c.Body || trial.Mode[0] != FlightMode.Coast ) break;
            var after = Kepler.Elements( trial.Position[0], trial.Velocity[0], mu, end );
            if ( after.Bound && after.Apoapse < sphere * .6 ) break;
            burn = burn with { DeltaV = burn.DeltaV * 1.1 };
        }
        Schedule( c, burn );
    }

    // A burn against the velocity, as soon as it can light, that leaves the ship bound with the given apoapsis or so.
    private static void Brake( in Context c, double apoapsis ) {
        double mu = c.Mu, node = c.Now + 60;
        for ( int pass = 0; pass < 2; ++pass ) {
            var (r, v) = Kepler.Propagate( c.Position, c.Velocity, mu, node - c.Now );
            double distance = r.Length, speed = v.Length;
            double wanted = Math.Sqrt( mu * (2 / distance - 2 / (distance + Math.Max( apoapsis, distance ))) );
            if ( wanted >= speed ) return;
            var dv = v / speed * (wanted - speed);
            double half = c.Flight.BurnSeconds( c.Ship, dv.Length ) / 2;
            if ( pass == 1 ) {
                Schedule( c, new( node, dv, Steering.Retrograde ) );
                return;
            }
            node = c.Now + 30 + half;
        }
    }

    // ----- Transfers -----

    // A leg toward aim, a body inside the ship's own sphere: plan an intercept from the ship's present orbit, then fly
    // its corrections. On arrival the ship crosses into aim's sphere and the next decision takes over from there.
    private static void Transfer( in Context c, int aim, double radius ) {
        var leg = c.Leg;
        int body = c.Body;
        if ( leg.Frame == body && leg.Aim == aim && leg.State is LegState.Departing or LegState.Cruise ) {
            if ( c.Now <= leg.Arrival + Slack( leg ) ) {
                c.Leg = leg with { State = LegState.Cruise };
                c.Phase = PilotPhase.Cruising;
                Correct( c, radius );
                Approach( c, aim );
                return;
            }
        }
        c.Leg = default;
        // A safe bound eccentric orbit is already a valid Lambert departure state.
        // Do not circularize a heliocentric transfer just because the destination changed.
        var orbit = c.Orbit;
        if ( c.Body == 0 && orbit.Bound && orbit.Periapse >= Safe( c.System, c.Body ) ) {
            Depart( c, aim, radius );
            return;
        }
        if ( !Ready( c, out double settle ) ) {
            Settle( c, settle, false );
            return;
        }
        Depart( c, aim, radius );
    }

    // A small body's sphere is too small to stop in. A ship reaching an asteroid as fast as the transfer leaves it (Pallas,
    // tilted and eccentric, comes up at eleven kilometres a second) crosses the whole sphere in an hour, and the capture
    // planned about the periapsis lights too late to do anything but put the ship into the ground. A body this small
    // barely bends a path or pays back a burn deep in its well, so braking before the sphere costs nothing: the ship sheds
    // the extra speed in open space, along the line it is already on, and drifts in slow enough to capture inside. Planets
    // and large moons keep their deep periapsis captures, where the same burn is worth more.
    private const double SmallWell = 1, SphereShare = .15, ApproachMargin = 1.2;

    private static void Approach( in Context c, int aim ) {
        var system = c.System;
        if ( aim < 0 || c.Flight.Planned[c.Ship] ) return;
        double sphere = system.SphereOfInfluence[aim];
        if ( !(sphere > 0) || Math.Sqrt( 2 * system.Mu[aim] / system.Radius[aim] ) >= SmallWell ) return;
        var (where, moving) = c.AimAt( aim, c.Now );
        Vector3d offset = c.Position - where, relative = c.Velocity - moving;
        if ( Vector3d.Dot( offset, relative ) >= 0 ) return;
        double speed = relative.Length, entry = EntrySpeed( c, sphere );
        if ( speed <= entry * 1.05 ) return;
        double seconds = c.Flight.BurnSeconds( c.Ship, speed - entry );
        double start = ApproachMargin * sphere + (speed + entry) / 2 * seconds;
        double wait = (offset.Length - start) / speed;
        if ( wait > MatchLead ) return;
        double node = c.Now + Math.Max( wait, 30 ) + seconds / 2, mu = c.Mu;
        var (_, shipVelocity) = Kepler.Propagate( c.Position, c.Velocity, mu, node - c.Now );
        var closing = shipVelocity - c.AimAt( aim, node ).Velocity;
        var dv = -closing.Normalized * Math.Min( closing.Length - entry, c.Flight.DeltaVLeft( c.Ship ) );
        if ( dv.Length < MinBurn ) return;
        Schedule( c, new( node, dv ) );
        c.Leg = c.Leg with { Corrections = Fractions.Length, Arrival = node + seconds / 2 + ApproachMargin * sphere / entry };
    }

    // The fastest a ship may cross into a small body's sphere and still stop well inside it: its burn to shed that speed
    // covers no more than a share of the sphere's radius.
    private static double EntrySpeed( in Context c, double sphere ) {
        double low = 0, high = 50;
        for ( int i = 0; i < 40; ++i ) {
            double mid = (low + high) / 2;
            if ( c.Flight.BurnSeconds( c.Ship, mid ) * mid / 2 <= SphereShare * sphere ) low = mid;
            else high = mid;
        }
        return Math.Max( low, MinBurn );
    }

    // A fresh intercept from the ship's own orbit toward aim.
    private static void Depart( in Context c, int aim, double radius ) {
        if ( !BeginIntercept( c, aim ) ) return;
        double available = c.Flight.DeltaVLeft( c.Ship );
        if ( available < MinBurn ) {
            Strand( c, PilotFailure.Propellant );
            return;
        }
        double earliest = c.Now + 120;
        double period = c.Orbit.Period( c.Mu );
        double rejectedCost = double.PositiveInfinity;
        for ( int attempt = 0; attempt < 3; ++attempt ) {
            var course = Intercept( c, aim, radius, earliest );
            if ( course.Valid ) {
                double half = c.Flight.BurnSeconds( c.Ship, course.Burn.Length ) / 2;
                if ( course.Departure - half < c.Now + 30 ) course = Intercept( c, aim, radius, c.Now + 60 + half );
            }
            if ( course.Valid ) {
                if ( course.Cost > available ) rejectedCost = Math.Min( rejectedCost, course.Cost );
                else if ( Aimed( c, course, aim, radius ) is { } burn ) {
                    if ( burn.DeltaV.Length <= available ) {
                        Schedule( c, burn );
                        c.Leg = new( LegState.Departing, c.Body, aim, burn.Time, course.Arrival, course.Excess, 0 );
                        c.Phase = aim == PilotLeg.Target ? PilotPhase.Closing : PilotPhase.Departing;
                        return;
                    }
                    rejectedCost = Math.Min( rejectedCost, burn.DeltaV.Length );
                }
            }
            earliest = Math.Max( earliest, course.Departure ) + (double.IsFinite( period ) ? period / 4 : 3600);
        }
        if ( double.IsFinite( rejectedCost ) ) Strand( c, PilotFailure.Range, rejectedCost );
        else Strand( c, PilotFailure.NoTransfer );
    }

    // Whether the ship is in an orbit it can plan a departure from: bound, clear of the surface, well inside its sphere
    // and close to circular. If not, the radius to settle at first.
    private static bool Ready( in Context c, out double settle ) {
        var orbit = c.Orbit;
        int body = c.Body;
        double safe = Safe( c.System, body ), sphere = c.System.SphereOfInfluence[body];
        // A ship arriving on a path that already clears the surface (a hyperbola aimed past the planet toward a moon's
        // orbit, say) settles at that height, not all the way down at the parking orbit: the capture is cheaper and the
        // long burn stays far from the ground.
        bool high = orbit.Periapse >= safe, clear = orbit.Bound && high;
        settle = high ? Math.Min( orbit.Periapse, body == 0 ? double.MaxValue : sphere * .3 ) : Parking( c.System, body );
        return clear && orbit.Eccentricity < .05 && (body == 0 || orbit.Apoapse < sphere * .5);
    }

    // How long after a leg's planned arrival the pilot gives up on it and plans again.
    private static double Slack( in PilotLeg leg ) => Math.Max( (leg.Arrival - leg.Departure) * .25, 7200 );

    // A course correction on the leg, when its time comes: Lambert's problem again from where the ship really is to
    // where the aim will be, aimed beside it for the planned periapsis.
    private static void Correct( in Context c, double radius ) {
        var leg = c.Leg;
        if ( leg.Corrections >= Fractions.Length ) return;
        double at = leg.Departure + (leg.Arrival - leg.Departure) * Fractions[leg.Corrections];
        if ( c.Now < at ) return;
        c.Leg = leg with { Corrections = leg.Corrections + 1 };
        double mu = c.Mu, node = c.Now + Math.Max( 600, c.Pilots.TurnSeconds );
        if ( leg.Arrival - node < 3600 ) return;
        for ( int pass = 0; pass < 2; ++pass ) {
            var (r, v) = Kepler.Propagate( c.Position, c.Velocity, mu, node - c.Now );
            var solution = Solve( c, leg.Aim, radius, r, v, node, leg.Arrival, Vector3d.Cross( r, v ).Normalized );
            if ( !solution.Valid || (leg.Aim >= 0 && !ClearsHost( c, r, solution.Departure, node, leg.Arrival )) ) return;
            var dv = solution.Departure - v;
            if ( dv.Length < MinBurn ) return;
            double half = c.Flight.BurnSeconds( c.Ship, dv.Length ) / 2;
            // The second pass's burn, worked out from the later node, can come out a little longer than the first's: it
            // lights as soon as it can rather than not at all.
            if ( node - half >= c.Now + 30 || pass == 1 ) {
                if ( dv.Length > c.Flight.DeltaVLeft( c.Ship ) ) {
                    Strand( c, PilotFailure.Propellant, dv.Length );
                    return;
                }
                Schedule( c, new( Math.Max( node, c.Now + 30 + half ), dv ) );
                return;
            }
            node = c.Now + 30 + half;
        }
    }

    // A planned course: depart at Departure with Burn (an intercept from the ship's own orbit) or with excess velocity
    // Excess (a departure from a parking orbit), arriving at Arrival, at a cost in km/s. A broken course leaves within
    // the parking orbit's plane and turns into the arrival's plane at the midpoint correction.
    private readonly record struct Course( double Departure, double Arrival, Vector3d Burn, Vector3d Excess, double Cost, bool Broken = false ) {
        internal bool Valid => Arrival > Departure;
    }

    // Lambert to the aim at arrival from r1 at departure. A body is aimed beside, a distance across the arriving excess
    // velocity that makes the hyperbola about it reach its periapsis at radius, on the side that sends the ship round it
    // the same way as the transfer goes: b = rp·√(1 + 2μ/(rp·v∞²)).
    // A target is chased the cheapest way, whole revolutions first if that costs less, from the velocity v1 the ship has.
    private static Lambert.Solution Solve( in Context c, int aim, double radius, Vector3d r1, Vector3d v1, double departure, double arrival, Vector3d normal ) {
        var (position, velocity) = c.AimAt( aim, arrival );
        double mu = c.System.Mu[c.Body];
        if ( aim < 0 ) return Chase( r1, v1, position, velocity, arrival - departure, mu, normal );
        var solution = Lambert.Solve( r1, position, arrival - departure, mu, normal );
        if ( !solution.Valid ) return solution;
        var excess = solution.Arrival - velocity;
        double speed = excess.LengthSquared;
        var side = Vector3d.Cross( excess, normal );
        if ( speed < 1e-12 || side.LengthSquared < 1e-24 ) return solution;
        double miss = radius * Math.Sqrt( 1 + 2 * c.System.Mu[aim] / (radius * speed) );
        return Lambert.Solve( r1, position + side.Normalized * miss, arrival - departure, mu, normal );
    }

    // The cheapest way from r1 (moving at v1) to r2 (moving at v2) in this time: directly, or round the body up to Laps
    // whole times first on the lower- or higher-energy transfer, counting both the burn out and the burn to match.
    private static Lambert.Solution Chase( Vector3d r1, Vector3d v1, Vector3d r2, Vector3d v2, double seconds, double mu, Vector3d normal ) {
        var best = Lambert.Solve( r1, r2, seconds, mu, normal );
        double bestCost = best.Valid ? (best.Departure - v1).Length + (best.Arrival - v2).Length : double.PositiveInfinity;
        for ( int laps = 1; laps <= Laps; ++laps ) {
            var (lower, upper) = Lambert.Revolutions( r1, r2, seconds, mu, normal, laps );
            Consider( lower );
            Consider( upper );
        }
        return best;

        void Consider( Lambert.Solution solution ) {
            if ( !solution.Valid ) return;
            double cost = (solution.Departure - v1).Length + (solution.Arrival - v2).Length;
            if ( cost < bestCost ) (best, bestCost) = (solution, cost);
        }
    }

    // What arriving costs: the capture into a circular orbit of radius about a body, or the velocity match with a target.
    private static double ArrivalCost( in Context c, int aim, Vector3d excess, double radius ) {
        if ( aim < 0 ) return excess.Length;
        double mu = c.System.Mu[aim];
        return Math.Sqrt( excess.LengthSquared + 2 * mu / radius ) - Math.Sqrt( mu / radius );
    }

    // The cheapest intercept of aim from the ship's own conic: a grid of departure delays from earliest over one
    // synodic period (or one orbit of the ship, whichever is shorter) against flight times about a Hohmann transfer's,
    // then a finer grid about the best. Transfers that would graze the body are thrown out.
    private static Course Intercept( in Context c, int aim, double radius, double earliest ) {
        var system = c.System;
        int body = c.Body;
        double mu = c.Mu, safe = Safe( system, body );
        var r0 = c.Position;
        var v0 = c.Velocity;
        var orbit = c.Orbit;
        var normal = Vector3d.Cross( r0, v0 ).Normalized;
        double period = orbit.Bound ? orbit.Period( mu ) : double.PositiveInfinity;
        double reach = c.AimAt( aim, c.Now ).Position.Length, here = orbit.Bound ? orbit.SemiMajorAxis : r0.Length;
        double aimPeriod = AimPeriod( c, aim );
        double synodic = 1 / Math.Abs( 1 / period - 1 / aimPeriod );
        double span = double.IsFinite( period ) ? Math.Min( synodic, period * (body == 0 ? 2 : 1) ) : Ephemeris.Day;
        double hohmann = Math.PI * Math.Sqrt( Math.Pow( (here + reach) / 2, 3 ) / mu );
        double shortest = hohmann * (aim < 0 ? .2 : .4), longest = hohmann * (aim < 0 ? 2 * (Laps + 1) : 1.6);

        Course best = default;
        double bestScore = double.PositiveInfinity;
        var context = c;
        double Try( double departure, double flight ) {
            if ( departure < earliest || flight <= 0 ) return double.PositiveInfinity;
            var (r1, v1) = Kepler.Propagate( r0, v0, mu, departure - context.Now );
            var (position, velocity) = context.AimAt( aim, departure + flight );
            var solution = aim < 0 ? Chase( r1, v1, position, velocity, flight, mu, normal ) : Lambert.Solve( r1, position, flight, mu, normal );
            if ( !solution.Valid ) return double.PositiveInfinity;
            var transfer = Kepler.Elements( r1, solution.Departure, mu, departure );
            if ( transfer.Periapse < safe ) return double.PositiveInfinity;
            double cost = (solution.Departure - v1).Length + ArrivalCost( context, aim, solution.Arrival - velocity, radius );
            double score = ScoreCourse( context.Goal.Objective, cost, departure + flight - context.Now, hohmann, context.Flight.DeltaVLeft( context.Ship ) );
            if ( score < bestScore ) { bestScore = score; best = new( departure, departure + flight, solution.Departure - v1, solution.Arrival - velocity, cost ); }
            return score;
        }
        Search( Try, earliest, span, shortest, longest, c.Goal.Ship >= 0 );
        if ( !best.Valid ) return best;
        // The best cell again, aimed beside the body.
        var (start, startVelocity) = Kepler.Propagate( r0, v0, mu, best.Departure - c.Now );
        var aimed = Solve( c, aim, radius, start, startVelocity, best.Departure, best.Arrival, normal );
        if ( !aimed.Valid ) return default;
        var arrive = c.AimAt( aim, best.Arrival ).Velocity;
        return best with { Burn = aimed.Departure - startVelocity, Excess = aimed.Arrival - arrive };
    }

    // How long the aim takes to go round its frame once.
    private static double AimPeriod( in Context c, int aim ) {
        if ( aim >= 0 ) return c.System.Period( aim );
        var goal = c.Goal;
        if ( goal.BerthOrbit is { } berth ) return berth.Period( c.System.Mu[goal.Body] );
        if ( goal.HasBerth && c.System.SphereOfInfluence[goal.Body] > 0 )
            return Math.Tau * Math.Sqrt( Math.Pow( goal.Radius, 3 ) / c.System.Mu[goal.Body] );
        if ( goal.Ship < 0 ) return c.System.Period( goal.Body );
        var orbit = Kepler.Elements( c.Flight.Position[goal.Ship], c.Flight.Velocity[goal.Ship], c.System.Mu[c.Flight.Body[goal.Ship]], c.Now );
        return orbit.Period( c.System.Mu[c.Flight.Body[goal.Ship]] );
    }

    // A coarse grid of departures over span from earliest against flight times from shortest to longest, then a finer
    // grid about the cheapest cell. attempt returns a cell's cost (infinity for none) and keeps the best course itself.
    private static void Search( Func<double, double, double> attempt, double earliest, double span, double shortest, double longest, bool intercept = false ) {
        int delays = intercept ? 8 : Delays, flights = intercept ? 10 : Flights, fine = intercept ? 5 : Fine;
        double departureStep = span / delays, flightStep = (longest - shortest) / (flights - 1);
        double bestCost = double.PositiveInfinity, bestDeparture = earliest, bestFlight = shortest;
        for ( int i = 0; i < delays; ++i )
            for ( int j = 0; j < flights; ++j ) {
                double departure = earliest + departureStep * i, flight = shortest + flightStep * j;
                double cost = attempt( departure, flight );
                if ( cost < bestCost ) (bestCost, bestDeparture, bestFlight) = (cost, departure, flight);
            }
        if ( !double.IsFinite( bestCost ) ) return;
        for ( int i = 0; i < fine; ++i )
            for ( int j = 0; j < fine; ++j )
                attempt( bestDeparture + departureStep * (2.0 * i / (fine - 1) - 1), bestFlight + flightStep * (2.0 * j / (fine - 1) - 1) );
    }

    // Tunes an intercept burn for the ship that flies it. A finite burn leaves the ship a little off the impulsive plan,
    // so trial copies fly it and Lambert's problem from where each copy ends up says how far off the velocity is. A short
    // burn takes the whole difference. A long one, following the ship's velocity, grows or shrinks by the part along the
    // path and moves earlier or later round the orbit for the part across it, which turns the departure the same way;
    // the course corrections take out what is left out of the plane.
    private static Maneuver? Aimed( in Context c, in Course course, int aim, double radius ) {
        double mu = c.Mu, rate = c.Velocity.Length / c.Position.Length;
        var (start, startVelocity) = Kepler.Propagate( c.Position, c.Velocity, mu, course.Departure - c.Now );
        var normal = Vector3d.Cross( c.Position, c.Velocity ).Normalized;
        var steer = SteerFor( c, course.Burn, start, startVelocity );
        var trial = new FlightStore( 1 );
        // Ship and moonlet rendezvous use a separate multi-revolution solver and a velocity match at arrival.
        bool rendezvous = aim == PilotLeg.Target;
        Maneuver? best = null;
        // Keep a safe trial that needs at most 1 km/s of correction. A velocity-following burn can lose the radial
        // push a lunar departure needs, so try an inertial burn if it cannot get onto the transfer.
        double bestError = 1;
        for ( int style = 0; style < (steer == Steering.Inertial ? 1 : 2); ++style ) {
            var burn = new Maneuver( course.Departure, course.Burn, style == 0 ? steer : Steering.Inertial );
            for ( int round = 0; round <= 6; ++round ) {
                if ( rendezvous && round == 6 ) return burn;
                if ( !rendezvous && burn.DeltaV.Length > c.Flight.DeltaVLeft( c.Ship ) ) break;
                trial.Clear( );
                trial.AddCopy( c.Flight, c.Ship );
                trial.Schedule( 0, burn );
                double end = burn.Time + trial.BurnSeconds( 0, burn.DeltaV.Length ) / 2 + 60;
                if ( end >= course.Arrival ) break;
                FlightSystem.Advance( c.System, trial, 0, c.Now, end - c.Now );
                if ( trial.Mode[0] == FlightMode.Down ) break;
                if ( aim >= 0 && trial.Body[0] == aim ) return burn;
                if ( trial.Body[0] != c.Body || trial.Mode[0] != FlightMode.Coast ) break;
                if ( !rendezvous && !ClearsHost( c, trial.Position[0], trial.Velocity[0], end, course.Arrival ) ) break;
                var solution = Solve( c, aim, radius, trial.Position[0], trial.Velocity[0], end, course.Arrival, normal );
                if ( !solution.Valid ) break;
                var velocity = trial.Velocity[0];
                var miss = solution.Departure - velocity;
                double error = miss.Length;
                if ( error < bestError ) (best, bestError) = (burn, error);
                if ( error < 1e-5 ) return burn;
                if ( burn.Steer == Steering.Inertial ) {
                    burn = burn with { DeltaV = burn.DeltaV + miss };
                    continue;
                }
                var heading = velocity.Normalized;
                var up = Vector3d.Cross( trial.Position[0], velocity ).Normalized;
                var ahead = Vector3d.Cross( up, heading );
                double sign = burn.Steer == Steering.Prograde ? 1 : -1;
                double size = burn.DeltaV.Length + Vector3d.Dot( miss, heading ) * sign;
                double time = burn.Time + Vector3d.Dot( miss, ahead ) / velocity.Length / rate;
                if ( size <= 0 ) break;
                if ( time - trial.BurnSeconds( 0, size ) / 2 < c.Now + 30 ) time = burn.Time;
                burn = burn with { Time = time, DeltaV = burn.DeltaV.Normalized * size };
            }
            if ( rendezvous ) return burn;
            if ( best is not null ) break;
        }
        return best;
    }

    private static bool ClearsHost( in Context c, Vector3d position, Vector3d velocity, double time, double encounter ) {
        var orbit = Kepler.Elements( position, velocity, c.Mu, time );
        if ( orbit.Periapse >= Safe( c.System, c.Body ) ) return true;
        if ( Vector3d.Dot( position, velocity ) < 0 ) return false;
        // An outbound trajectory can have its previous periapsis below the surface and still clear the host on this leg.
        return !orbit.Bound || NextMean( orbit, c.Mu, time, 0, time ) > encounter + 600;
    }

    // Tunes a burn out of a parking orbit for the ship that flies it, as TransferPlanner.Refine does, and also tilts it:
    // trial copies fly the burn, and the hyperbola each leaves on is compared with the one wanted. Too slow, and the burn
    // grows by Newton's rule on v∞² = v² - 2μ/r; turned within its plane, the burn moves earlier or later round the
    // orbit; tilted out of it, the burn leans the same angle out of the plane at its periapsis speed.
    private static Maneuver Tune( in Context c, Maneuver burn, Vector3d excess ) {
        double mu = c.Mu, wanted = excess.Length, rate = c.Velocity.Length / c.Position.Length;
        var away = excess / wanted;
        var trial = new FlightStore( 1 );
        for ( int round = 0; round < 6; ++round ) {
            trial.Clear( );
            trial.AddCopy( c.Flight, c.Ship );
            trial.Schedule( 0, burn );
            double end = burn.Time + trial.BurnSeconds( 0, burn.DeltaV.Length ) / 2 + 60;
            FlightSystem.Advance( c.System, trial, 0, c.Now, end - c.Now );
            if ( trial.Body[0] != c.Body || trial.Mode[0] != FlightMode.Coast ) break;
            var orbit = Kepler.Elements( trial.Position[0], trial.Velocity[0], mu, end );
            if ( orbit.Bound ) {
                burn = burn with { DeltaV = burn.DeltaV * 1.1 };
                continue;
            }
            var (p, q) = Kepler.Axes( orbit );
            double turn = Math.Acos( -1 / orbit.Eccentricity ), speed = Math.Sqrt( -mu / orbit.SemiMajorAxis );
            var asymptote = p * Math.Cos( turn ) + q * Math.Sin( turn );
            var normal = Vector3d.Cross( p, q );
            double angle = Math.Atan2( Vector3d.Dot( normal, Vector3d.Cross( asymptote, away ) ), Vector3d.Dot( asymptote, away ) );
            double lean = Math.Asin( Math.Clamp( Vector3d.Dot( away, normal ), -1, 1 ) );
            double fast = Math.Sqrt( speed * speed + 2 * mu / orbit.Periapse );
            if ( burn.Steer != Steering.Inertial ) lean = 0;
            if ( Math.Abs( angle ) < 1e-5 && Math.Abs( lean ) < 1e-5 && Math.Abs( wanted - speed ) < 1e-5 ) break;
            var dv = burn.Steer == Steering.Inertial ? burn.DeltaV + normal * (fast * lean) : burn.DeltaV;
            double size = dv.Length, more = (wanted - speed) * speed / fast;
            double time = burn.Time + angle / rate;
            if ( time - trial.BurnSeconds( 0, size + more ) / 2 < c.Now + 30 ) time = burn.Time;
            burn = burn with { Time = time, DeltaV = dv * ((size + more) / size) };
        }
        return burn;
    }

    // A long burn mostly along or against the ship's motion follows its velocity, so it does the same work all the way
    // round; a short one, or one mostly sideways, holds a fixed direction.
    private static Steering SteerFor( in Context c, Vector3d dv, Vector3d position, Vector3d velocity ) {
        double mu = c.Mu, alpha = 2 / position.Length - velocity.LengthSquared / mu;
        double period = alpha > 0 ? Math.Tau / Math.Sqrt( mu * alpha * alpha * alpha ) : double.PositiveInfinity;
        if ( c.Flight.BurnSeconds( c.Ship, dv.Length ) < period * .02 ) return Steering.Inertial;
        double along = Vector3d.Dot( dv.Normalized, velocity.Normalized );
        return along > .7 ? Steering.Prograde : along < -.7 ? Steering.Retrograde : Steering.Inertial;
    }

    // ----- Meeting a ship or moonlet -----

    // Closes on the target in the ship's own sphere: an intercept by Lambert's problem, corrections on a long one, a
    // burn that matches the target's velocity on arrival, and another, shorter intercept if that left the ship off the
    // mark. The ship holds station once it is near enough and slow enough against the target: close to the standoff
    // point, or anywhere within the standoff of the target itself. A few kilometres off the exact point are not worth
    // another intercept, whose finite burns would miss by as much again and set the ship chasing the point for ever.
    private static void Close( in Context c ) {
        var (position, velocity) = c.TargetAt( c.Now );
        double distance = (c.Position - position).Length, drift = (c.Velocity - velocity).Length;
        var target = position + velocity.Normalized * c.Standoff;
        double beside = (c.Position - target).Length;
        if ( c.Goal.Engagement && beside >= c.Standoff * .55 && beside <= c.Standoff * 1.35 && drift < .1 ) {
            c.Phase = PilotPhase.Arrived;
            c.Leg = default;
            return;
        }
        if ( c.Goal.Engagement && c.Body != 0 && !c.Flight.Planned[c.Ship] && distance <= c.Standoff / EngagementStandoff * EngagementHold ) {
            var held = c.Orbit;
            if ( held.Bound && held.Periapse >= Safe( c.System, c.Body ) && held.Apoapse < c.System.SphereOfInfluence[c.Body] * .5 ) {
                c.Phase = PilotPhase.Arrived;
                c.Leg = default;
                return;
            }
        }
        double near = Math.Max( c.Standoff * .5, 5 ), slow = .005, around = c.Standoff;
        // A held station swings a little about its place, as two orbits a few kilometres apart do, so it holds with slack.
        if ( c.Phase == PilotPhase.Arrived ) (near, slow, around) = (near * 4, slow * 4, around * 3);
        bool arrived = (distance < near || beside <= around) && drift < slow;
        if ( c.Goal.HasBerth ) {
            // Construction and station keeping must agree on the actual berth, not the
            // offset intercept point. Leave margin inside the construction envelope.
            var (berthPosition, berthVelocity) = c.Goal.BerthAt( c.System, c.Now );
            double berthDistance = (c.Position - berthPosition).Length;
            double berthDrift = (c.Velocity - berthVelocity).Length;
            arrived = arrived && berthDistance <= c.Goal.Standoff * 1.5 && berthDrift <= .015;
        }
        if ( arrived ) {
            c.Phase = PilotPhase.Arrived;
            c.Leg = default;
            if ( c.Goal.BerthOrbit is not null ) return;
            if ( c.CircularBerth ) KeepBerth( c );
            else if ( !c.Goal.Engagement ) Keep( c, target, velocity );
            return;
        }
        if ( c.Body != 0 ) {
            var orbit = c.Orbit;
            // A ship that fell in from far out, such as one coming home from the Moon, still swings out to where it came
            // from. An intercept planned from up there is a slow chase round that long orbit, for weeks, so it first
            // comes down to the target's height and closes from there.
            bool fallingIn = orbit.Apoapse > 3 * c.TargetRadius && c.Leg is not { Aim: PilotLeg.Target, State: LegState.Cruise };
            if ( !orbit.Bound || orbit.Periapse < Safe( c.System, c.Body ) || fallingIn ) {
                c.Leg = default;
                // Capture near the encounter orbit. Circularizing at the current, distant position adds a second
                // descent that the interplanetary flight's propellant estimate never budgeted.
                Settle( c, c.TargetRadius, false );
                return;
            }
        }
        var leg = c.Leg;
        if ( leg.Frame == c.Body && leg.Aim == PilotLeg.Target && leg.State is LegState.Departing or LegState.Cruise &&
            c.Now <= leg.Arrival + Slack( leg ) ) {
            c.Leg = leg with { State = LegState.Cruise };
            c.Phase = PilotPhase.Closing;
            Correct( c, 0 );
            if ( c.Flight.Planned[c.Ship] ) return;
            Match( c );
            return;
        }
        c.Leg = default;
        Depart( c, PilotLeg.Target, position.Length );
    }

    // Holding station: the ship's orbit takes the target's energy, so the two go round in the same time and the ship only
    // swings a little about its place beside the target. Without this, a ship a few kilometres above or below the target
    // slowly falls behind or pulls ahead of it, and leaves the station within an orbit or two to plan another intercept.
    private static void Keep( in Context c, Vector3d target, Vector3d targetVelocity ) {
        double r = c.Position.Length, speed = targetVelocity.LengthSquared + 2 * c.Mu * (1 / r - 1 / target.Length);
        if ( !(speed > 0) || targetVelocity.LengthSquared < 1e-18 ) return;
        var normal = Vector3d.Cross( target, targetVelocity ).Normalized;
        var radial = c.Position.Normalized;
        var tangent = Vector3d.Cross( normal, radial ).Normalized;
        if ( !(tangent.LengthSquared > .5) ) return;
        // Match the orbital energy and use the tangent here. The target's tangent at a
        // different orbital phase would introduce a radial impulse at every correction.
        double radialSpeed = Vector3d.Dot( targetVelocity, target.Normalized );
        var dv = tangent * Math.Sqrt( Math.Max( 0, speed - radialSpeed * radialSpeed ) ) + radial * radialSpeed - c.Velocity;
        if ( dv.Length < KeepBurn || dv.Length > c.Flight.DeltaVLeft( c.Ship ) ) return;
        c.Flight.Schedule( c.Ship, new( c.Now + 30 + c.Flight.BurnSeconds( c.Ship, dv.Length ) / 2, dv ) );
    }

    // At a circular berth, match the target's period using the tangent at the ship's burn position.
    // Copying a different point's tangent adds radial velocity and can push the ship out of the working berth.
    private static void KeepBerth( in Context c ) {
        const double lead = 30;
        var (position, velocity) = Kepler.Propagate( c.Position, c.Velocity, c.Mu, lead );
        double speedSquared = c.Mu * (2 / position.Length - 1 / c.Goal.Radius);
        if ( speedSquared <= 0 ) return;
        var tangent = new Vector3d( -position.Y, position.X, 0 ).Normalized;
        var dv = tangent * Math.Sqrt( speedSquared ) - velocity;
        if ( dv.Length < BerthBurn || dv.Length > c.Flight.DeltaVLeft( c.Ship ) ) return;
        c.Flight.Schedule( c.Ship, new( c.Now + lead + c.Flight.BurnSeconds( c.Ship, dv.Length ) / 2, dv ) );
    }

    // The burn at the leg's arrival that leaves the ship moving with the target, planned once arrival is close.
    private static void Match( in Context c ) {
        var leg = c.Leg;
        double mu = c.Mu, node = leg.Arrival;
        for ( int pass = 0; pass < 2; ++pass ) {
            var (_, shipVelocity) = Kepler.Propagate( c.Position, c.Velocity, mu, node - c.Now );
            var (_, targetVelocity) = c.TargetAt( node );
            var dv = targetVelocity - shipVelocity;
            double half = c.Flight.BurnSeconds( c.Ship, dv.Length ) / 2;
            if ( node - half - c.Now > MatchLead ) return;
            if ( node - half >= c.Now + 30 || pass == 1 ) {
                if ( dv.Length >= MinBurn ) Schedule( c, new( Math.Max( node, c.Now + 30 + half ), dv ) );
                c.Leg = leg with { State = LegState.Matching };
                return;
            }
            node = c.Now + 30 + half;
        }
    }

    // ----- Leaving a planet -----

    // A leg from the ship's planet (or moon) to aim, a sibling in the parent's sphere or the target there: park, wait for
    // the launch window, then burn out of the parking orbit onto the departure hyperbola. Once the ship crosses into the
    // parent's sphere, the transfer or the approach flies the rest of the leg.
    private static void Window( in Context c, int aim, double radius ) {
        var system = c.System;
        int body = c.Body, parent = system.Parent[body];
        var leg = c.Leg;
        bool planned = leg.Frame == parent && leg.Aim == aim && leg.State is LegState.Window or LegState.Departing;
        if ( planned && leg.State == LegState.Departing ) {
            if ( !c.Orbit.Bound ) {
                c.Phase = PilotPhase.Departing;
                return;
            }
            planned = false;
        }
        if ( !Ready( c, out double settle ) ) {
            if ( !planned ) c.Leg = default;
            Settle( c, settle, false );
            return;
        }
        if ( planned && c.Now > leg.Departure + Ephemeris.Day ) planned = false;
        double parking = c.Orbit.Period( c.Mu );
        if ( !planned ) {
            if ( !BeginIntercept( c, aim ) ) return;
            var course = Launch( c, aim, radius, c.Now + parking + 3600 );
            if ( !course.Valid || course.Cost > c.Flight.DeltaVLeft( c.Ship ) ) {
                c.Leg = default;
                if ( course.Valid ) Strand( c, PilotFailure.Range, course.Cost );
                else Strand( c, PilotFailure.NoTransfer );
                return;
            }
            // A broken course saves its plane change for the midpoint, so it skips the early correction that would pay it
            // at once; but leaving a giant planet slowly, the planet's pull at the edge of its sphere (which the patched
            // course does not count) leaves the ship well off the planned excess. That early correction costs little; left
            // to the midpoint turn it grows to most of a scout's tanks, so such a course keeps it.
            bool edgePull = system.SphereOfInfluence[body] > 0 && 2 * system.Mu[body] / system.SphereOfInfluence[body] > EdgePull * course.Excess.LengthSquared;
            leg = new( LegState.Window, parent, aim, course.Departure, course.Arrival, course.Excess, course.Broken && !edgePull ? 1 : 0 );
            c.Leg = leg;
        }
        if ( c.Now < leg.Departure - 2 * parking - 3600 ) {
            c.Phase = PilotPhase.Waiting;
            return;
        }
        var flat = Flat( c, leg.Excess );
        var burn = Leave( c, flat, leg.Departure );
        burn = Tune( c, burn, flat );
        Schedule( c, burn );
        c.Leg = leg with { State = LegState.Departing, Departure = burn.Time };
        c.Phase = PilotPhase.Departing;
    }

    // A climb out of the ship's planet (or moon) onto an orbit about the parent that reaches radius from the parent's
    // centre: leaving along or against the planet's own motion with the speed that orbit needs where the planet is. NaN
    // keeps the ship high: it falls to an orbit a little inside the planet's own, rounds it out there clear of the
    // planet's path, and the launch window leaves from it.
    private static void Escape( in Context c, double radius ) {
        var system = c.System;
        int body = c.Body, parent = system.Parent[body];
        var leg = c.Leg;
        if ( leg.Frame == parent && leg.Aim == PilotLeg.Escape && leg.State == LegState.Departing ) {
            if ( !c.Orbit.Bound ) {
                c.Phase = PilotPhase.Departing;
                return;
            }
        }
        c.Leg = default;
        if ( !Ready( c, out double settle ) ) {
            Settle( c, settle, false );
            return;
        }
        var (position, velocity) = system.Local( body, c.Now );
        double distance = position.Length;
        if ( double.IsNaN( radius ) ) radius = Math.Max( distance * MoonClear, Parking( system, parent ) );
        double speed = Math.Sqrt( system.Mu[parent] * 2 * radius / (distance * (distance + radius)) );
        var excess = velocity.Normalized * speed - velocity;
        if ( excess.Length < MinExcess ) excess = (excess.LengthSquared > 1e-12 ? excess.Normalized : velocity.Normalized) * MinExcess;
        excess = Flat( c, excess );
        var burn = Leave( c, excess, c.Now );
        burn = Tune( c, burn, excess );
        Schedule( c, burn );
        c.Leg = new( LegState.Departing, parent, PilotLeg.Escape, burn.Time, burn.Time, excess, 0 );
        c.Phase = PilotPhase.Departing;
    }

    // The burn out of the ship's near-circular parking orbit onto the hyperbola that leaves with this excess velocity,
    // on the pass nearest the time target. The hyperbola's periapsis is the burn point, and its outgoing asymptote lies
    // acos(-1/e) round from it, so the burn goes at the point of the parking orbit that angle back from the excess
    // velocity. When the excess velocity leans out of the orbit plane no point lines up exactly; the pilot takes the one
    // that costs least, counting the miss in direction, and the course corrections take out what is left.
    private static Maneuver Leave( in Context c, Vector3d excess, double target ) {
        double mu = c.Mu;
        var orbit = c.Orbit;
        double period = orbit.Period( mu ), radius = c.Position.Length, speed = excess.Length;
        var normal = Vector3d.Cross( c.Position, c.Velocity ).Normalized;
        var away = excess / speed;
        double turn = Math.Acos( -1 / (1 + radius * speed * speed / mu) );
        double fast = Math.Sqrt( speed * speed + 2 * mu / radius ), circular = Math.Sqrt( mu / radius );
        var x = c.Position / radius;
        var y = Vector3d.Cross( normal, x );
        double bestAngle = 0, bestCost = double.PositiveInfinity;
        for ( int k = 0; k < 720; ++k ) {
            double angle = k * Math.PI / 360;
            var (sin, cos) = Math.SinCos( angle );
            var periapsis = x * cos + y * sin;
            double lean = Vector3d.Dot( periapsis, away );
            var side = away - periapsis * lean;
            if ( side.LengthSquared < 1e-18 ) continue;
            double miss = Math.Abs( Math.Acos( Math.Clamp( lean, -1, 1 ) ) - turn );
            double cost = (side.Normalized * fast - Vector3d.Cross( normal, periapsis ) * circular).Length + speed * miss;
            if ( cost < bestCost ) (bestCost, bestAngle) = (cost, angle);
        }
        double first = c.Now + bestAngle / Math.Tau * period;
        double node = first + Math.Round( (target - first) / period ) * period;
        double half = c.Flight.BurnSeconds( c.Ship, Math.Abs( fast - circular ) ) / 2;
        while ( node - half < c.Now + 30 ) node += period;
        var (r, v) = Kepler.State( orbit, mu, node );
        var point = r.Normalized;
        var across = away - point * Vector3d.Dot( point, away );
        var dv = across.Normalized * Math.Sqrt( speed * speed + 2 * mu / r.Length ) - v;
        return new( node, dv, SteerFor( c, dv, r, v ) );
    }

    // The launch window from the ship's planet to aim in the parent's sphere: Lambert's problem from the planet to the
    // aim over a synodic period of departures, costed as the burn out of the parking orbit plus the arrival. The burn
    // leaves within the parking orbit's plane, so the part of the excess velocity out of that plane is paid by a course
    // correction: in full just after leaving, or, on a broken course, as the turn into the arrival's plane halfway.
    private static Course Launch( in Context c, int aim, double radius, double earliest ) {
        var system = c.System;
        int body = c.Body, parent = system.Parent[body];
        double mu = system.Mu[parent], local = system.Mu[body], parking = c.Position.Length;
        var (r0, v0) = system.Local( body, c.Now );
        var normal = Vector3d.Cross( r0, v0 ).Normalized;
        var plane = Vector3d.Cross( c.Position, c.Velocity ).Normalized;
        double reach = c.AimAt( aim, c.Now ).Position.Length;
        double synodic = 1 / Math.Abs( 1 / system.Period( body ) - 1 / AimPeriod( c, aim ) );
        double span = Math.Min( synodic, 3 * 365.25 * Ephemeris.Day );
        double hohmann = Math.PI * Math.Sqrt( Math.Pow( (r0.Length + reach) / 2, 3 ) / mu );
        Course best = default;
        double bestScore = double.PositiveInfinity;
        var context = c;
        double Try( double departure, double flight ) {
            if ( departure < earliest || flight <= 0 ) return double.PositiveInfinity;
            var (r1, v1) = system.Local( body, departure );
            var (position, velocity) = context.AimAt( aim, departure + flight );
            var solution = Lambert.Solve( r1, position, flight, mu, normal );
            if ( !solution.Valid ) return double.PositiveInfinity;
            var excess = solution.Departure - v1;
            double tilt = Vector3d.Dot( excess, plane );
            var flat = excess - plane * tilt;
            double leave = Math.Sqrt( flat.LengthSquared + 2 * local / parking ) - Math.Sqrt( local / parking );
            double cost = leave + Math.Abs( tilt ) + ArrivalCost( context, aim, solution.Arrival - velocity, radius );
            bool broken = false;
            var (middle, drift) = Kepler.Propagate( r1, v1 + flat, mu, flight / 2 );
            var turn = Lambert.Solve( middle, position, flight / 2, mu, Vector3d.Cross( middle, drift ).Normalized );
            if ( turn.Valid ) {
                double split = leave + (turn.Departure - drift).Length + ArrivalCost( context, aim, turn.Arrival - velocity, radius );
                if ( split < cost ) (cost, broken) = (split, true);
            }
            double score = ScoreCourse( context.Goal.Objective, cost, departure + flight - context.Now, hohmann, context.Flight.DeltaVLeft( context.Ship ) );
            if ( score < bestScore ) { bestScore = score; best = new( departure, departure + flight, Vector3d.Zero, broken ? flat : excess, cost, broken ); }
            return score;
        }
        Search( Try, earliest, span, hohmann * .4, hohmann * 1.6, c.Goal.Ship >= 0 );
        return best;
    }

    internal static double ScoreCourse( TransitObjective objective, double deltaV, double elapsed, double nominal, double available ) {
        if ( !double.IsFinite( deltaV ) || !double.IsFinite( elapsed ) || deltaV < 0 || elapsed < 0 ) return double.PositiveInfinity;
        if ( objective == TransitObjective.Fuel ) return deltaV;
        // Feasible candidates always outrank infeasible ones; retain the cheapest infeasible
        // candidate for the existing pilot's explicit propellant failure reporting.
        if ( deltaV > available ) return 1e12 + deltaV;
        double time = elapsed / Math.Max( 1, nominal );
        double fuel = deltaV / Math.Max( .001, available );
        double score = objective == TransitObjective.Time ? time + fuel * .01 : time * .35 + fuel * .65;
        // A course that spends the tanks to the last drop arrives dry: the finite burns and course corrections always
        // cost a little more than the plan, and a ship short of its capture burn flies straight past the body. Courses
        // that keep a reserve come first; a tight one is flown only when nothing else reaches.
        return deltaV > available - Reserve( available ) ? 1e6 + score : score;
    }

    // ----- Helpers -----

    // The propellant a planned course leaves for corrections and the losses of finite burns.
    internal static double Reserve( double available ) => Math.Min( available * .08, .6 );

    private static bool BeginIntercept( in Context c, int aim ) {
        if ( c.Goal.Ship < 0 && !(c.Goal.HasBerth && aim == PilotLeg.Target) ) return true;
        if ( c.Pilots.InterceptSearches > 0 ) {
            --c.Pilots.InterceptSearches;
            return true;
        }
        c.Phase = PilotPhase.Planning;
        return false;
    }

    // Plans the burn, or strands the ship when its tanks are dry.
    private static void Schedule( in Context c, Maneuver burn ) {
        if ( c.Flight.DeltaVLeft( c.Ship ) < MinBurn ) {
            Strand( c, PilotFailure.Propellant );
            return;
        }
        c.Flight.Schedule( c.Ship, burn );
    }

    private static void Strand( in Context c, PilotFailure reason, double requiredDeltaV = 0 ) {
        c.Phase = PilotPhase.Stranded;
        c.Pilots.Failure[c.Ship] = reason;
        c.Pilots.RequiredDeltaV[c.Ship] = requiredDeltaV;
    }

    // The part of an excess velocity within the ship's orbit plane: a burn out of the parking orbit can only leave along
    // that plane without turning it, which costs far more than the course correction that takes out the rest.
    private static Vector3d Flat( in Context c, Vector3d excess ) {
        var normal = Vector3d.Cross( c.Position, c.Velocity ).Normalized;
        var flat = excess - normal * Vector3d.Dot( excess, normal );
        return flat.Length < MinExcess ? excess : flat;
    }

    // The next time after earliest that an orbit reaches mean anomaly mean (0 for periapsis, π for apoapsis).
    private static double NextMean( in OrbitalElements orbit, double mu, double now, double mean, double earliest ) {
        double motion = orbit.MeanMotion( mu ), period = Math.Tau / motion;
        double angle = (mean - orbit.MeanAnomaly) % Math.Tau;
        if ( angle < 0 ) angle += Math.Tau;
        double t = now + angle / motion;
        if ( t < earliest ) t += Math.Ceiling( (earliest - t) / period ) * period;
        return t;
    }

    // A unit vector square to v, for a straight fall that has no orbit plane of its own.
    private static Vector3d Across( Vector3d v ) {
        var side = Vector3d.Cross( v, Vector3d.UnitZ );
        if ( side.LengthSquared < 1e-12 * v.LengthSquared ) side = Vector3d.Cross( v, Vector3d.UnitX );
        return side.Normalized;
    }

    // The lowest a periapsis may safely sit, and a low parking orbit: a few percent of the body's radius up.
    private static double Safe( Ephemeris system, int body ) => system.Radius[body] * 1.02 + 20;
    internal static double Parking( Ephemeris system, int body ) => system.Radius[body] + Math.Clamp( system.Radius[body] * .06, 50, 5000 );

    // Whether body lies somewhere inside ancestor's sphere.
    private static bool Under( Ephemeris system, int body, int ancestor ) {
        for ( int b = body; b > 0; ) {
            b = system.Parent[b];
            if ( b == ancestor ) return true;
        }
        return false;
    }

    // The child of ancestor on the way down to body.
    private static int Toward( Ephemeris system, int ancestor, int body ) {
        while ( system.Parent[body] != ancestor ) body = system.Parent[body];
        return body;
    }
}
