using DXSharp.Framework.Workloads;

namespace FleetBattler.Orbits;

// Moves every ship in a FlightStore through one step of the campaign clock, at whatever warp that step has.
//
// A coasting ship follows patched conics, which are exact, so a step can be a sixtieth of a second or a month and the
// ship lands in the same place. A burning ship feels its body's gravity and its own thrust, with its mass falling as
// propellant goes, which no conic describes; it is integrated with fourth-order Runge-Kutta in substeps short against
// its orbit (a few seconds in low orbit). The substeps are cut at the instant the burn ends, so a burn delivers the same
// delta-v and leaves the ship on the same conic whether the warp is real time or a month a second. Burns follow
// Tsiolkovsky exactly: what a substep delivers is exhaust speed times the log of the mass ratio.
//
// Gravity is the dominant body's alone, the same patched-conic model the coast uses, so a ship that stops burning
// continues exactly on the conic its burn left it on. After each substep the ship is checked against spheres of
// influence and the surface, as the coast checks itself.
//
// Each ship's row is independent, so the step is a batch job over rows (see IWorkScheduler) and runs threaded or
// inline with the same bits.
internal static class FlightSystem {
    // Substeps per orbit while burning, and per crossing of the current distance on an open path.
    private const double SubstepsPerOrbit = 720, SubstepsPerCrossing = 50;
    // Burns shorter than this many km/s are done.
    private const double SpentDeltaV = 1e-12;
    private const int ShipsPerBatch = 256;

    internal static void Step( Ephemeris system, FlightStore store, double time, double seconds, IWorkScheduler? scheduler = null ) {
        system.Prime( time );
        system.Prime( time + seconds );
        var job = new FlightJob( system, store, time, seconds );
        // A coasting ship costs a fraction of a microsecond, and this runs hundreds of times a frame at high speed. Handing
        // a few dozen ships to the thread pool every tick cost more than flying them, and allocated tasks each time, so
        // only a fleet in the hundreds is split across threads.
        (scheduler ?? InlineWorkScheduler.Instance).Run( job, store.Count, ShipsPerBatch );
    }

    private readonly record struct FlightJob( Ephemeris System, FlightStore Store, double Time, double Seconds ) : IBatchJob {
        public void Execute( WorkRange range ) {
            for ( int i = range.Start; i < range.End; ++i ) Advance( System, Store, i, Time, Seconds );
        }
    }

    // One ship through [time, time + seconds]: coast to the start of a planned burn, burn until its delta-v is spent or
    // its tanks run dry, and coast the rest.
    internal static void Advance( Ephemeris system, FlightStore store, int i, double time, double seconds ) {
        store.EventCount[i] = 0;
        double now = time, end = time + seconds;
        for ( int phase = 0; phase < 8 && now < end && store.Mode[i] != FlightMode.Down; ++phase ) {
            if ( store.Mode[i] == FlightMode.Burn ) {
                now = Burn( system, store, i, now, end );
                continue;
            }
            double until = store.Planned[i] ? Math.Clamp( store.BurnStart( i ), now, end ) : end;
            if ( until > now ) {
                Coast( system, store, i, now, until - now );
                now = until;
            }
            if ( store.Mode[i] == FlightMode.Down || !store.Planned[i] || store.BurnStart( i ) > now ) break;
            Light( store, i );
        }
    }

    // Starts the planned burn: its direction holds fixed in space, and it delivers what was planned or what the tanks hold.
    private static void Light( FlightStore store, int i ) {
        var dv = store.Plan[i].DeltaV;
        store.Planned[i] = false;
        double amount = Math.Min( dv.Length, store.DeltaVLeft( i ) );
        if ( !(amount > SpentDeltaV) ) return;
        store.Mode[i] = FlightMode.Burn;
        store.BurnLeft[i] = amount;
        store.BurnAxis[i] = dv.Normalized;
        store.BurnSteer[i] = store.Plan[i].Steer;
    }

    private static void Coast( Ephemeris system, FlightStore store, int i, double now, double seconds ) {
        Span<SphereChange> changes = stackalloc SphereChange[FlightStore.EventSlots];
        var state = PatchedConics.Coast( system, store.State( i, now ), seconds, changes, out int count );
        for ( int k = 0; k < count; ++k ) Record( store, i, k < changes.Length ? changes[k] : default );
        store.Body[i] = state.Body;
        store.Position[i] = state.Position;
        store.Velocity[i] = state.Velocity;
        if ( count > 0 && count <= changes.Length && changes[count - 1].Event == CoastEvent.Impact ) store.Mode[i] = FlightMode.Down;
    }

    private static void Record( FlightStore store, int i, in SphereChange change ) {
        int slot = store.EventCount[i]++;
        if ( slot < FlightStore.EventSlots ) store.Events[i * FlightStore.EventSlots + slot] = change;
    }

    // Integrates the burn from now toward end and returns when it stopped: end, the instant the delta-v ran out, or the
    // instant the tanks did.
    private static double Burn( Ephemeris system, FlightStore store, int i, double now, double end ) {
        double thrust = store.ThrustKn[i], exhaust = store.ExhaustKmS[i], flow = Drive.Flow( thrust, exhaust );
        var axis = store.BurnAxis[i];
        var steer = store.BurnSteer[i];
        while ( now < end && store.BurnLeft[i] > SpentDeltaV ) {
            int body = store.Body[i];
            double mu = system.Mu[body], tons = store.Tons[i];
            var r = store.Position[i];
            var v = store.Velocity[i];
            double toSpend = Drive.BurnSeconds( tons, store.BurnLeft[i], thrust, exhaust );
            double toDry = (tons - store.InertTons( i )) / flow;
            double h = Math.Min( Math.Min( end - now, MaxSubstep( mu, r, v ) ), Math.Min( toSpend, toDry ) );
            Integrate( mu, steer, axis, thrust, tons, flow, h, ref r, ref v );
            double after = tons - flow * h;
            bool spent = h == toSpend, dry = h == toDry;
            store.BurnLeft[i] = spent || dry ? 0 : store.BurnLeft[i] - exhaust * Math.Log( tons / after );
            store.Tons[i] = dry ? store.InertTons( i ) : after;
            store.Position[i] = r;
            store.Velocity[i] = v;
            now += h;
            Recapture( system, store, i, now );
            if ( store.Mode[i] == FlightMode.Down ) return now;
        }
        if ( store.BurnLeft[i] <= SpentDeltaV ) store.Mode[i] = FlightMode.Coast;
        return now;
    }

    private static double MaxSubstep( double mu, Vector3d r, Vector3d v ) {
        double distance = r.Length, speed = Math.Max( v.Length, 1e-9 );
        double alpha = 2 / distance - speed * speed / mu;
        double crossing = distance / speed / SubstepsPerCrossing;
        return alpha > 0 ? Math.Min( crossing, Math.Tau / Math.Sqrt( mu * alpha * alpha * alpha ) / SubstepsPerOrbit ) : crossing;
    }

    // One RK4 step of gravity plus thrust, with mass falling linearly over the step. Prograde and retrograde burns point
    // along or against each stage's own velocity, and an inertial burn holds the axis.
    private static void Integrate( double mu, Steering steer, Vector3d axis, double thrust, double tons, double flow, double h, ref Vector3d r, ref Vector3d v ) {
        Vector3d Acceleration( Vector3d position, Vector3d velocity, double t ) {
            double distance = position.Length;
            var direction = steer switch {
                Steering.Prograde => velocity.Normalized,
                Steering.Retrograde => -velocity.Normalized,
                _ => axis,
            };
            return position * (-mu / (distance * distance * distance)) + direction * Drive.Acceleration( thrust, tons - flow * t );
        }
        var k1v = Acceleration( r, v, 0 );
        var k1r = v;
        var k2r = v + k1v * (h / 2);
        var k2v = Acceleration( r + k1r * (h / 2), k2r, h / 2 );
        var k3r = v + k2v * (h / 2);
        var k3v = Acceleration( r + k2r * (h / 2), k3r, h / 2 );
        var k4r = v + k3v * h;
        var k4v = Acceleration( r + k3r * h, k4r, h );
        r += (k1r + k2r * 2 + k3r * 2 + k4r) * (h / 6);
        v += (k1v + k2v * 2 + k3v * 2 + k4v) * (h / 6);
    }

    // After a burn substep: a ship that burned into the surface is down, and one that burned across a sphere of influence
    // is re-expressed about its new body, as a coast would.
    private static void Recapture( Ephemeris system, FlightStore store, int i, double now ) {
        int body = store.Body[i];
        var r = store.Position[i];
        if ( r.Length < system.Radius[body] ) {
            store.Mode[i] = FlightMode.Down;
            Record( store, i, new( now, CoastEvent.Impact, body, body, r, store.Velocity[i] ) );
            return;
        }
        var (center, motion) = system.StateOf( body, now );
        var state = PatchedConics.Capture( system, center + r, motion + store.Velocity[i], now );
        if ( state.Body == body ) return;
        var change = system.Parent[state.Body] == body ? CoastEvent.Entered : CoastEvent.Left;
        Record( store, i, new( now, change, body, state.Body, state.Position, state.Velocity ) );
        store.Body[i] = state.Body;
        store.Position[i] = state.Position;
        store.Velocity[i] = state.Velocity;
    }

    // The highest warp the clock may run at for the next step, so the player sees what matters. A watched ship's burn
    // plays over at least the calendar's BurnFrames frames; a watched ship about to light its engine slows the clock so
    // the step doesn't jump past the start; hostile ships near each other hold the clock at the contact warp. The physics
    // is right at any warp, so this only decides what the player gets to watch.
    internal static int WarpCap( FlightStore store, CampaignClock clock ) {
        var calendar = clock.Calendar;
        int cap = calendar.Warps.Length - 1;
        double now = clock.Seconds;
        for ( int i = 0; i < store.Count; ++i ) {
            if ( !store.Watched[i] || store.Mode[i] == FlightMode.Down ) continue;
            if ( store.Mode[i] == FlightMode.Burn ) {
                double left = store.BurnSeconds( i, store.BurnLeft[i] );
                cap = Math.Min( cap, clock.LevelFor( left / calendar.BurnFrames ) );
            } else if ( store.Planned[i] ) {
                double start = store.BurnStart( i ), length = (store.Plan[i].Time - start) * 2;
                if ( start - now <= calendar.Warps[cap] * CampaignClock.RealStep )
                    cap = Math.Min( cap, clock.LevelFor( Math.Max( start - now, length / calendar.BurnFrames ) ) );
            }
        }
        // Contacts: ships of two different factions about the same body and within range. Ships about different bodies
        // are a sphere of influence apart, far outside any weapon's reach. Pairwise, which is fine for the hundreds of
        // ships a campaign flies; a spatial grid takes over when fleets grow.
        double range = calendar.ContactKm * calendar.ContactKm;
        if ( cap > calendar.ContactWarp && range > 0 )
            for ( int i = 0; i < store.Count && cap > calendar.ContactWarp; ++i ) {
                if ( store.Faction[i] == 0 || store.Mode[i] == FlightMode.Down ) continue;
                for ( int j = i + 1; j < store.Count; ++j ) {
                    if ( store.Faction[j] == 0 || store.Faction[j] == store.Faction[i] || store.Body[j] != store.Body[i] || store.Mode[j] == FlightMode.Down ) continue;
                    if ( (store.Position[j] - store.Position[i]).LengthSquared < range ) {
                        cap = calendar.ContactWarp;
                        break;
                    }
                }
            }
        return cap;
    }
}
