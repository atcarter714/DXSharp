namespace FleetBattler.Orbits;

internal enum FlightMode : byte { Coast, Burn, Down }

// How a burn points. Inertial holds one direction fixed in space, the usual choice for a short burn or a course
// correction. Prograde follows the ship's velocity about its body, the way a long, low-thrust burn out of a parking orbit
// is flown: a fixed direction held through a third of an orbit would end up pushing sideways. Retrograde points against
// the velocity, the way a long capture or braking burn is flown.
internal enum Steering : byte { Inertial, Prograde, Retrograde }

// A planned burn: centred on Time (seconds since J2000), changing velocity by DeltaV (km/s, in the reference frame of
// the body the ship is about when the burn starts). A real engine can't change velocity at an instant, so the burn
// starts half its length early and runs until the delta-v is spent, pointed as Steer says.
internal readonly record struct Maneuver( double Time, Vector3d DeltaV, Steering Steer = Steering.Inertial );

// Every ship's flight state as columns, one row per ship, for the flight system to sweep over. Positions and velocities
// are km and km/s relative to the body whose sphere of influence holds the ship (Body), in the ecliptic frame; masses
// are tonnes. Rows are independent, so a batch job can run any range of them on any thread.
internal sealed class FlightStore {
    // How many sphere crossings a ship records per step; more are counted but not kept.
    internal const int EventSlots = 4;

    internal readonly int Capacity;
    internal int Count { get; private set; }

    internal readonly int[] Body;
    internal readonly Vector3d[] Position, Velocity;
    internal readonly double[] Tons, DryTons, ThrustKn, ExhaustKmS, CargoTons, CargoCapacity;
    internal double InertTons( int ship ) => DryTons[ship] + CargoTons[ship];
    internal readonly FlightMode[] Mode;
    internal readonly Maneuver[] Plan;
    internal readonly bool[] Planned;
    // The burn in progress: delta-v still to deliver and the fixed direction it is delivered in.
    internal readonly double[] BurnLeft;
    internal readonly Vector3d[] BurnAxis;
    internal readonly Steering[] BurnSteer;
    // Who the ship flies for (0 is nobody) and whether the player watches it, for the warp drops.
    internal readonly byte[] Faction;
    internal readonly bool[] Watched;
    // Sphere crossings and impacts during the last step: EventSlots per ship, and how many happened.
    internal readonly SphereChange[] Events;
    internal readonly int[] EventCount;

    internal FlightStore( int capacity ) {
        Capacity = capacity;
        Body = new int[capacity];
        Position = new Vector3d[capacity];
        Velocity = new Vector3d[capacity];
        Tons = new double[capacity];
        DryTons = new double[capacity];
        CargoTons = new double[capacity];
        CargoCapacity = new double[capacity];
        ThrustKn = new double[capacity];
        ExhaustKmS = new double[capacity];
        Mode = new FlightMode[capacity];
        Plan = new Maneuver[capacity];
        Planned = new bool[capacity];
        BurnLeft = new double[capacity];
        BurnAxis = new Vector3d[capacity];
        BurnSteer = new Steering[capacity];
        Faction = new byte[capacity];
        Watched = new bool[capacity];
        Events = new SphereChange[capacity * EventSlots];
        EventCount = new int[capacity];
    }

    // Adds a ship with full tanks at a state relative to body, and returns its row.
    internal int Add( in Drive drive, int body, Vector3d position, Vector3d velocity, byte faction = 0, bool watched = false ) {
        if ( Count == Capacity ) throw new InvalidOperationException( "The flight store is full." );
        int i = Count++;
        Body[i] = body;
        Position[i] = position;
        Velocity[i] = velocity;
        CargoCapacity[i] = drive.CargoCapacity;
        CargoTons[i] = drive.CargoCapacity;
        Tons[i] = drive.FullTons + CargoTons[i];
        DryTons[i] = drive.DryTons;
        ThrustKn[i] = drive.ThrustKn;
        ExhaustKmS[i] = drive.ExhaustKmS;
        Mode[i] = FlightMode.Coast;
        Planned[i] = false;
        BurnLeft[i] = 0;
        Faction[i] = faction;
        Watched[i] = watched;
        EventCount[i] = 0;
        return i;
    }

    // Puts a ship with full tanks into a given row, for a store whose rows follow another table's slots (the campaign's
    // ship slots). The row may be the next free one or one already in use, which is reset.
    internal void Put( int row, in Drive drive, int body, Vector3d position, Vector3d velocity, byte faction = 0, bool watched = false ) {
        if ( (uint)row > (uint)Count || row == Capacity ) throw new ArgumentOutOfRangeException( nameof(row) );
        if ( row == Count ) ++Count;
        Body[row] = body;
        Position[row] = position;
        Velocity[row] = velocity;
        CargoCapacity[row] = drive.CargoCapacity;
        CargoTons[row] = drive.CargoCapacity;
        Tons[row] = drive.FullTons + CargoTons[row];
        DryTons[row] = drive.DryTons;
        ThrustKn[row] = drive.ThrustKn;
        ExhaustKmS[row] = drive.ExhaustKmS;
        Mode[row] = FlightMode.Coast;
        Planned[row] = false;
        BurnLeft[row] = 0;
        Faction[row] = faction;
        Watched[row] = watched;
        EventCount[row] = 0;
    }

    // Adds a copy of another store's row, for trying a burn out before committing to it.
    internal int AddCopy( FlightStore source, int row ) {
        if ( Count == Capacity ) throw new InvalidOperationException( "The flight store is full." );
        int i = Count++;
        Body[i] = source.Body[row];
        Position[i] = source.Position[row];
        Velocity[i] = source.Velocity[row];
        Tons[i] = source.Tons[row];
        DryTons[i] = source.DryTons[row];
        CargoTons[i] = source.CargoTons[row];
        CargoCapacity[i] = source.CargoCapacity[row];
        ThrustKn[i] = source.ThrustKn[row];
        ExhaustKmS[i] = source.ExhaustKmS[row];
        Mode[i] = source.Mode[row];
        Plan[i] = source.Plan[row];
        Planned[i] = source.Planned[row];
        BurnLeft[i] = source.BurnLeft[row];
        BurnAxis[i] = source.BurnAxis[row];
        BurnSteer[i] = source.BurnSteer[row];
        Faction[i] = source.Faction[row];
        Watched[i] = source.Watched[row];
        EventCount[i] = 0;
        return i;
    }

    // Empties the store.
    internal void Clear( ) => Count = 0;

    // Replaces a ship's planned burn. A burn already under way finishes first.
    internal void Schedule( int ship, Maneuver maneuver ) {
        Plan[ship] = maneuver;
        Planned[ship] = maneuver.DeltaV.LengthSquared > 0;
    }

    internal double DeltaVLeft( int ship ) => Drive.DeltaV( Tons[ship], InertTons( ship ), ExhaustKmS[ship] );
    internal double BurnSeconds( int ship, double dv ) => Drive.BurnSeconds( Tons[ship], dv, ThrustKn[ship], ExhaustKmS[ship] );

    // When the planned burn lights: half its length before its centre, or when the ship's propellant would run out.
    internal double BurnStart( int ship ) {
        double dv = Math.Min( Plan[ship].DeltaV.Length, DeltaVLeft( ship ) );
        return Plan[ship].Time - BurnSeconds( ship, dv ) / 2;
    }

    internal CoastState State( int ship, double time ) => new( Body[ship], Position[ship], Velocity[ship], time );
}
