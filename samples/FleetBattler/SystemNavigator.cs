using System.Numerics;

namespace FleetBattler;

// What the bottom-center navigator shows: the focused body, or the major body nearest the camera's
// distance from the star, with the next major bodies inward and outward. DistanceAu is negative outside Sol.
// MinorPrevious and MinorNext are the small arrows' stops among the small bodies around here (see Minor), and
// MinorIndex and MinorCount place the current body among them (MinorIndex is -1 when it is not one of them).
internal readonly record struct NavigatorView( int Current, int Previous, int Next, bool Focused, float DistanceAu,
    int MinorPrevious = -1, int MinorNext = -1, int MinorIndex = -1, int MinorCount = 0, bool Moons = false );

internal static class SystemNavigator {
    // The star and planets in Sol; elsewhere every body but the belt.
    internal static bool IsMajor( FleetSimulation fleet, int body ) {
        if ( body < 0 || body >= fleet.Bodies.Length ) return false;
        if ( !fleet.TrueScale ) return body != CelestialSystem.OuterBelt;
        ref readonly var data = ref fleet.CatalogBody( body );
        return body == 0 || data.Parent == 0 && data.Class is not (BodyClass.SmallBody or BodyClass.Moon);
    }

    // The body that orbits the star directly: a moon's planet, or the body itself.
    internal static int Host( FleetSimulation fleet, int body ) {
        if ( !fleet.TrueScale ) return body;
        while ( body > 0 && fleet.CatalogBody( body ).Parent > 0 ) body = fleet.CatalogBody( body ).Parent;
        return body;
    }

    internal static float StarDistance( FleetSimulation fleet, int body, float interpolation ) =>
        WorldPoint.Distance( fleet.VisualBody( body, interpolation ).Center, fleet.VisualBody( 0, interpolation ).Center );

    internal static NavigatorView Resolve( FleetSimulation fleet, int focusBody, WorldPoint focus, float interpolation ) {
        var star = fleet.VisualBody( 0, interpolation ).Center;
        bool focused = focusBody >= 0 && focusBody < fleet.Bodies.Length;
        int current = focused ? focusBody : -1;
        float reference = focused ? StarDistance( fleet, Host( fleet, focusBody ), interpolation ) : WorldPoint.Distance( focus, star );
        if ( !focused ) {
            float best = float.MaxValue;
            for ( int body = 0; body < fleet.Bodies.Length; ++body ) {
                if ( !IsMajor( fleet, body ) ) continue;
                float gap = MathF.Abs( StarDistance( fleet, body, interpolation ) - reference );
                if ( gap < best ) { best = gap; current = body; }
            }
            reference = StarDistance( fleet, current, interpolation );
        }
        int host = Host( fleet, current ), previous = -1, next = -1;
        float inner = -1, outer = float.MaxValue;
        for ( int body = 0; body < fleet.Bodies.Length; ++body ) {
            if ( body == host || !IsMajor( fleet, body ) ) continue;
            float distance = StarDistance( fleet, body, interpolation );
            if ( distance < reference && distance > inner ) { inner = distance; previous = body; }
            if ( distance > reference && distance < outer ) { outer = distance; next = body; }
        }
        // A moon steps back to its own planet first.
        if ( current != host ) previous = host;
        float au = fleet.TrueScale ? SolarCatalog.AuOf( StarDistance( fleet, current, interpolation ) / fleet.BoardRadius ) : -1;
        var (minorPrevious, minorNext, index, count, moons) = Minor( fleet, current );
        return new( current, previous, next, focused, au, minorPrevious, minorNext, index, count, moons );
    }

    // The small arrows' stops, from what is around the current body. At a planet with moons they cycle the planet and its
    // moons, innermost first. Anywhere else they step through the small bodies that circle the star, inner to outer,
    // each followed by its own moons (Pluto, then Charon, Styx and the rest); from the star or a moonless planet they
    // step to the nearest of those inward and outward. Moons says which of the two lists it is.
    internal static (int Previous, int Next, int Index, int Count, bool Moons) Minor( FleetSimulation fleet, int current ) {
        if ( !fleet.TrueScale || current < 0 || current >= fleet.Bodies.Length ) return (-1, -1, -1, 0, false);
        int host = Host( fleet, current );
        Span<int> stops = stackalloc int[fleet.Bodies.Length];
        int count = 0;
        bool moons = host > 0 && IsMajor( fleet, host ) && Satellites( fleet, host, stops, ref count, withHost: true ) > 1;
        if ( !moons ) {
            count = 0;
            Span<int> loose = stackalloc int[fleet.Bodies.Length];
            int found = 0;
            for ( int body = 1; body < fleet.Bodies.Length; ++body )
                if ( fleet.CatalogBody( body ).Parent == 0 && !IsMajor( fleet, body ) && Shows( fleet, body ) ) loose[found++] = body;
            SortByAxis( fleet, loose[..found] );
            foreach ( int body in loose[..found] ) Satellites( fleet, body, stops, ref count, withHost: true );
        }
        var list = stops[..count];
        int index = list.IndexOf( current );
        if ( index >= 0 )
            return count < 2 ? (-1, -1, index, count, moons) : (list[(index + count - 1) % count], list[(index + 1) % count], index, count, moons);
        // Not one of the stops (the star, or a planet with no moons): the nearest small bodies inward and outward.
        float reference = host == 0 ? 0 : fleet.CatalogBody( host ).Axis;
        int inward = -1, outward = -1;
        foreach ( int body in list ) {
            ref readonly var data = ref fleet.CatalogBody( body );
            if ( data.Parent != 0 ) continue;
            if ( data.Axis < reference ) inward = body;
            else if ( outward < 0 ) outward = body;
        }
        return (inward, outward, -1, count, moons);
    }

    // Writes body (when withHost) and then its moons, innermost first; returns how many it wrote.
    private static int Satellites( FleetSimulation fleet, int body, Span<int> stops, ref int count, bool withHost ) {
        int start = count;
        if ( withHost ) stops[count++] = body;
        int first = count;
        for ( int moon = 1; moon < fleet.Bodies.Length; ++moon )
            if ( fleet.CatalogBody( moon ).Parent == body && Shows( fleet, moon ) ) stops[count++] = moon;
        SortByAxis( fleet, stops[first..count] );
        return count - start;
    }

    private static void SortByAxis( FleetSimulation fleet, Span<int> bodies ) {
        for ( int i = 1; i < bodies.Length; ++i )
            for ( int j = i; j > 0 && fleet.CatalogBody( bodies[j] ).Axis < fleet.CatalogBody( bodies[j - 1] ).Axis; --j )
                (bodies[j], bodies[j - 1]) = (bodies[j - 1], bodies[j]);
    }

    private static bool Shows( FleetSimulation fleet, int body ) => fleet.IsSol || body != CelestialSystem.OuterBelt;

    // Frame the planet and its nearby moons. Distant satellites remain reachable by zooming out.
    internal static float FrameZoom( FleetSimulation fleet, int body ) {
        if ( fleet.TrueScale && body == 0 ) return SolarCatalog.Axis( 1.7f ) * 1.15f;
        float extent = fleet.Bodies[body].Radius * 6 / fleet.BoardRadius;
        if ( fleet.TrueScale ) {
            float nearby = fleet.Bodies[body].Radius * 30 / fleet.BoardRadius;
            float closest = float.PositiveInfinity;
            for ( int moon = 1; moon < fleet.Bodies.Length; ++moon ) {
                ref readonly var satellite = ref fleet.CatalogBody( moon );
                if ( satellite.Parent != body ) continue;
                closest = MathF.Min( closest, satellite.Axis );
                if ( satellite.Axis <= nearby ) extent = MathF.Max( extent, satellite.Axis * 1.3f );
            }
            if ( closest > nearby && float.IsFinite( closest ) ) extent = MathF.Max( extent, closest * 1.3f );
        }
        return extent;
    }
}
