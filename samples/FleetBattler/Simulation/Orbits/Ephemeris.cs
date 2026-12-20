using System.Text.Json;

namespace FleetBattler.Orbits;

// Three axes, in the ecliptic frame, of a frame an orbit is given in: identity for the ecliptic, or a planet's equator.
internal readonly record struct Basis( Vector3d X, Vector3d Y, Vector3d Z ) {
    internal static Basis Ecliptic => new( Vector3d.UnitX, Vector3d.UnitY, Vector3d.UnitZ );
    internal Vector3d Apply( Vector3d v ) => X * v.X + Y * v.Y + Z * v.Z;

    // The equator of a body whose north pole is at this unit vector, with x along its ascending node on the ecliptic.
    internal static Basis Equator( Vector3d pole ) {
        var node = Vector3d.Cross( Vector3d.UnitZ, pole );
        var x = node.Length < 1e-9 ? Vector3d.UnitX : node.Normalized;
        return new( x, Vector3d.Cross( pole, x ), pole );
    }
}

// Where every body of a system is, at true scale and on one clock. Bodies are columns indexed alike (structure of
// arrays) so a pass over them reads one array at a time: Parent, the gravitational parameter Mu (km³/s²), Radius (km),
// SphereOfInfluence (km), and the orbit about the parent with the frame it is given in. Parents come before their
// moons, so one forward pass places a whole system. Periods are not stored: they follow from each orbit's size and its
// parent's mass, so a moon's period and a ship's orbit beside it obey the same gravity.
internal sealed class Ephemeris {
    internal readonly int Count;
    internal readonly string[] Ids;
    internal readonly int[] Parent;
    internal readonly double[] Mu;
    internal readonly double[] Radius;
    internal readonly double[] SphereOfInfluence;
    internal readonly OrbitalElements[] Orbits;
    internal readonly Basis[] Frames;

    internal const double AstronomicalUnit = 149_597_870.7;
    internal const double Day = 86_400;
    // The Sun's gravitational parameter, km³/s², as bodies.json gives it: a star's mass in Suns is its gm over this.
    internal const double SunMu = 132_712_440_018.0;
    // G in km³ / (kg s²), for bodies whose mass is only known from their size.
    internal const double Gravitation = 6.674_30e-20;

    internal Ephemeris( string[] ids, int[] parent, double[] mu, double[] radius, OrbitalElements[] orbits, Basis[] frames ) {
        Count = ids.Length;
        if ( parent.Length != Count || mu.Length != Count || radius.Length != Count || orbits.Length != Count || frames.Length != Count )
            throw new ArgumentException( "Every ephemeris column needs one row per body." );
        for ( int i = 1; i < Count; ++i )
            if ( parent[i] < 0 || parent[i] >= i ) throw new ArgumentException( $"Body {i} must come after its parent." );
        (Ids, Parent, Mu, Radius, Orbits, Frames) = (ids, parent, mu, radius, orbits, frames);
        SphereOfInfluence = new double[Count];
        SphereOfInfluence[0] = double.PositiveInfinity;
        for ( int i = 1; i < Count; ++i ) {
            // Laplace's sphere of influence: inside it the body's own pull bends a passing orbit more than its parent's
            // tide does, so a ship there is followed on a conic about the body. A body too light to reach past its own
            // surface (a few-km moonlet) gets none, and ships stay on their parent's conic as they pass it.
            double soi = Orbits[i].SemiMajorAxis * Math.Pow( Mu[i] / Mu[parent[i]], 0.4 );
            SphereOfInfluence[i] = soi > Radius[i] * 1.5 ? soi : 0;
        }
    }

    internal int Find( string id ) => Array.FindIndex( Ids, candidate => string.Equals( candidate, id, StringComparison.OrdinalIgnoreCase ) );

    // The parameter of a body's orbit about its parent: both masses pull, so the pair turns about their barycentre.
    internal double OrbitMu( int body ) => Mu[Parent[body]] + Mu[body];
    internal double Period( int body ) => body == 0 ? double.PositiveInfinity : Orbits[body].Period( OrbitMu( body ) );

    // A body's position and velocity relative to its parent at time t.
    internal (Vector3d Position, Vector3d Velocity) Local( int body, double t ) {
        if ( body == 0 ) return default;
        // A coast checks every sphere about its body at the start and end of each step, for every ship, at the same few
        // instants each tick; those instants are primed once (see Prime) and read back here, bit for bit the same.
        if ( t == _primedAt[0] ) return (_primedPositions[0][body], _primedVelocities[0][body]);
        if ( t == _primedAt[1] ) return (_primedPositions[1][body], _primedVelocities[1][body]);
        return Solve( body, t );
    }

    private (Vector3d Position, Vector3d Velocity) Solve( int body, double t ) {
        var (position, velocity) = Kepler.State( Orbits[body], OrbitMu( body ), t );
        return (Frames[body].Apply( position ), Frames[body].Apply( velocity ));
    }

    private readonly double[] _primedAt = [double.NaN, double.NaN];
    private readonly Vector3d[][] _primedPositions = new Vector3d[2][], _primedVelocities = new Vector3d[2][];
    private int _primedNext;

    // Solves every body's local state at t once, so later reads at t cost nothing. Only the thread that runs the
    // simulation primes, and never while a batch job is reading (see FlightSystem.Step); two instants are kept, the
    // step's start and end, so the next step's start is already there.
    internal void Prime( double t ) {
        if ( t == _primedAt[0] || t == _primedAt[1] || !double.IsFinite( t ) ) return;
        int slot = _primedNext;
        _primedNext ^= 1;
        _primedAt[slot] = double.NaN;
        var positions = _primedPositions[slot] ??= new Vector3d[Count];
        var velocities = _primedVelocities[slot] ??= new Vector3d[Count];
        for ( int body = 1; body < Count; ++body ) (positions[body], velocities[body]) = Solve( body, t );
        _primedAt[slot] = t;
    }

    // Every body's position and velocity relative to the system's star at time t (seconds since J2000).
    internal void Evaluate( double t, Span<Vector3d> positions, Span<Vector3d> velocities ) {
        positions[0] = velocities[0] = Vector3d.Zero;
        for ( int i = 1; i < Count; ++i ) {
            var (position, velocity) = Local( i, t );
            positions[i] = positions[Parent[i]] + position;
            velocities[i] = velocities[Parent[i]] + velocity;
        }
    }

    // A body's position relative to the star at time t, walking up its parents.
    internal Vector3d PositionOf( int body, double t ) {
        var position = Vector3d.Zero;
        for ( ; body > 0; body = Parent[body] ) position += Local( body, t ).Position;
        return position;
    }

    internal (Vector3d Position, Vector3d Velocity) StateOf( int body, double t ) {
        Vector3d position = default, velocity = default;
        for ( ; body > 0; body = Parent[body] ) {
            var local = Local( body, t );
            position += local.Position;
            velocity += local.Velocity;
        }
        return (position, velocity);
    }

    private static Ephemeris? _sol;
    internal static Ephemeris Sol => _sol ??= Load( "bodies" );

    // A system's ephemeris from its content file: bodies.json for Sol, proxima.json for Proxima. See SystemCatalog.
    internal static Ephemeris Load( string file ) {
        using var document = FleetContent.Read( file, "bodies" );
        return Parse( document.RootElement, file );
    }

    private const double Degrees = Math.PI / 180;

    // Sol from bodies.json. Planets, dwarf planets, asteroids and comets give J2000 heliocentric elements in the ecliptic
    // (JPL's approximate elements for the planets): axisAu, eccentricity, inclination, ascendingNode, perihelionLongitude
    // and meanLongitude, in degrees. A moon gives its distance in radii of its planet (planetRadii), or in km where the
    // radii are rounded for the drawn system (axisKm), and its inclination to
    // the equator its planet spins in, or to the ecliptic for the few whose orbits follow the Sun's pull (plane: ecliptic), and its
    // phase as the fraction of an orbit past periapsis at J2000. Masses are gm in km³/s²; a body with no measured mass
    // gets one from its size and a density by class.
    internal static Ephemeris Parse( JsonElement root, string file = "bodies" ) {
        var rows = root.GetProperty( "bodies" ).EnumerateArray( ).ToArray( );
        int count = rows.Length;
        var ids = new string[count];
        var parent = new int[count];
        var mu = new double[count];
        var radius = new double[count];
        var orbits = new OrbitalElements[count];
        var frames = new Basis[count];
        var poles = new Vector3d[count];
        var ordered = new JsonElement[count];
        foreach ( var row in rows ) {
            int index = row.GetProperty( "index" ).GetInt32( );
            if ( index < 0 || index >= count || ordered[index].ValueKind != JsonValueKind.Undefined )
                throw new InvalidDataException( $"{file}.json body index {index} is out of range or repeated." );
            ordered[index] = row;
        }
        for ( int i = 0; i < count; ++i ) {
            var row = ordered[i];
            ids[i] = row.GetProperty( "id" ).GetString( ) ?? "";
            parent[i] = i == 0 ? -1 : row.GetProperty( "parent" ).GetInt32( );
            if ( i > 0 && (parent[i] < 0 || parent[i] >= i) ) throw new InvalidDataException( $"{file}.json body {ids[i]} must follow its parent." );
            radius[i] = Required( row, "radiusKm", .1, 1e7 );
            mu[i] = row.TryGetProperty( "gm", out var gm ) ? Positive( gm.GetDouble( ), ids[i], "gm" ) : MassFromSize( radius[i], Text( row, "class" ) );
            double tilt = Optional( row, "axialTilt", 0 ) * Degrees, lean = Optional( row, "poleLongitude", 0 ) * Degrees;
            // The pole a body spins about counterclockwise. Uranus, Venus and Pluto turn backwards about their north poles
            // (negative rotationHours), and their regular moons go round the way they spin.
            double spin = Optional( row, "rotationHours", 24 ) < 0 ? -1 : 1;
            poles[i] = new Vector3d( Math.Sin( tilt ) * Math.Cos( lean ), Math.Sin( tilt ) * Math.Sin( lean ), Math.Cos( tilt ) ) * spin;
            if ( i == 0 ) { frames[i] = Basis.Ecliptic; continue; }
            double e = Optional( row, "eccentricity", 0 );
            if ( e is < 0 or >= 1 ) throw new InvalidDataException( $"{file}.json body {ids[i]} needs an eccentricity in [0, 1)." );
            if ( row.TryGetProperty( "axisAu", out var au ) ) {
                double node = Optional( row, "ascendingNode", 0 ) * Degrees;
                double perihelion = Optional( row, "perihelionLongitude", node / Degrees ) * Degrees;
                double longitude = row.TryGetProperty( "meanLongitude", out var l ) ? l.GetDouble( ) * Degrees : Optional( row, "phase", 0 ) * Math.Tau + perihelion;
                orbits[i] = new( au.GetDouble( ) * AstronomicalUnit, e, Optional( row, "inclination", 0 ) * Degrees, node, perihelion - node, longitude - perihelion, 0 );
                frames[i] = Basis.Ecliptic;
            } else {
                double axis = row.TryGetProperty( "axisKm", out var km ) ? km.GetDouble( ) : Required( row, "planetRadii", 1, 10_000 ) * radius[parent[i]];
                double inclination = Optional( row, "inclination", 0 );
                if ( row.TryGetProperty( "retrogradeOrbit", out var retrograde ) && retrograde.GetBoolean( ) && inclination < 90 ) inclination = 180 - inclination;
                frames[i] = Text( row, "plane" ) == "ecliptic" ? Basis.Ecliptic : Basis.Equator( poles[parent[i]] );
                orbits[i] = new( axis, e, inclination * Degrees, Optional( row, "ascendingNode", 0 ) * Degrees,
                    Optional( row, "periapsisArgument", 0 ) * Degrees, Optional( row, "phase", 0 ) * Math.Tau, 0 );
                if ( axis * (1 - e) <= radius[parent[i]] + radius[i] ) throw new InvalidDataException( $"{file}.json body {ids[i]} would orbit inside its planet." );
            }
        }
        return new( ids, parent, mu, radius, orbits, frames );

        static string Text( JsonElement row, string key ) => row.TryGetProperty( key, out var value ) ? value.GetString( ) ?? "" : "";
        static double Optional( JsonElement row, string key, double fallback ) => row.TryGetProperty( key, out var value ) ? value.GetDouble( ) : fallback;
        double Required( JsonElement row, string key, double min, double max ) {
            string id = Text( row, "id" );
            if ( !row.TryGetProperty( key, out var value ) ) throw new InvalidDataException( $"{file}.json body {id} requires '{key}'." );
            double number = value.GetDouble( );
            return number >= min && number <= max ? number : throw new InvalidDataException( $"{file}.json body {id} '{key}' is out of range." );
        }
        double Positive( double value, string id, string key ) => value > 0 ? value : throw new InvalidDataException( $"{file}.json body {id} '{key}' must be positive." );
    }

    // A small body's mass from its mean radius: rocky asteroids about 2.5 g/cm³, icy moons and comets about 1.
    internal static double MassFromSize( double radiusKm, string bodyClass ) {
        double density = bodyClass is "SmallBody" or "Terrestrial" ? 2.5e12 : 1.0e12;
        return Gravitation * density * 4.0 / 3 * Math.PI * radiusKm * radiusKm * radiusKm;
    }
}
