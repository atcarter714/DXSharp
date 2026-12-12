using System.Numerics;

namespace FleetBattler;

// What the bottom-center navigator shows: the focused body, or the major body nearest the camera's
// distance from the star, with the next major bodies inward and outward. DistanceAu is negative outside Sol.
internal readonly record struct NavigatorView( int Current, int Previous, int Next, bool Focused, float DistanceAu );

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
        return new( current, previous, next, focused, au );
    }

    // Frame the planet and its nearby moons. Distant satellites remain reachable by zooming out.
    internal static float FrameZoom( FleetSimulation fleet, int body ) {
        if ( fleet.TrueScale && body == 0 ) return SolarCatalog.Axis( 1.7f ) * 1.15f;
        float extent = fleet.Bodies[body].Radius * 6 / fleet.BoardRadius;
        if ( fleet.TrueScale ) {
            float nearby = fleet.Bodies[body].Radius * 30 / fleet.BoardRadius;
            float closest = float.PositiveInfinity;
            for ( int moon = 1; moon < CelestialSystem.BodyCount; ++moon ) {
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
