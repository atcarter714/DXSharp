using System.Numerics;

namespace FleetBattler;

// What the last system frame put on screen: the viewport, the camera matrices, interpolation, and where bodies and
// sites landed in pixels. Drawing writes it once a frame; input reads it to turn clicks into picks and world points.
internal sealed class FrameView( int siteSlots ) {
    internal Size Viewport;
    // The matrices are built around Origin, the camera's render origin (see CameraFrame).
    internal Matrix4x4 ViewProjection, InverseViewProjection;
    internal WorldPoint Origin;
    internal float Interpolation = 1;
    internal readonly Vector4[] ScreenBodies = new Vector4[CelestialSystem.BodyCount];
    internal readonly Vector4[] BodyLabels = new Vector4[CelestialSystem.BodyCount];
    internal readonly MapSite[] ScreenSites = new MapSite[siteSlots];
    // Where the HUD last drew each site's icon tile beside its body, in pixels (x, y, width, height), so a click on the
    // tile picks the site; zero width when the site has no tile.
    internal readonly Vector4[] SiteBadges = new Vector4[siteSlots];
    internal int SiteCount;
    internal NavigatorView? Navigator;
    internal readonly MapHaul[] Traffic = new MapHaul[FleetSimulation.Freight.MaxVoyages + FleetSimulation.OrganizationCount];
    internal readonly bool[] TrafficShown = new bool[FleetSimulation.Freight.MaxVoyages + FleetSimulation.OrganizationCount];
    internal int TrafficCount;
    internal FleetSimulation? TrafficFleet;
    internal readonly MapContact[] Contacts = new MapContact[64];
    internal readonly bool[] ContactsShown = new bool[64];
    internal int ContactCount;

    internal ForeignContact? PickContact( FleetSimulation fleet, Vector2 pixel ) {
        if ( !ReferenceEquals( TrafficFleet, fleet ) ) return null;
        float distance = 72 * MathF.Pow( HudCanvas.ScaleFor( Viewport.Width, Viewport.Height ), 2 );
        int best = -1;
        for ( int i = 0; i < ContactCount; ++i ) {
            if ( !ContactsShown[i] ) continue;
            float gap = Vector2.DistanceSquared( Contacts[i].Pixel, pixel );
            if ( gap >= distance ) continue;
            distance = gap;
            best = Contacts[i].Ship;
        }
        return fleet.Alive( best ) ? new( best, fleet.ShipGeneration( best ) ) : null;
    }

    internal CivilianContact? PickTraffic( FleetSimulation fleet, Vector2 pixel ) => ReferenceEquals( TrafficFleet, fleet )
        ? MapContacts.PickTraffic( Traffic.AsSpan( 0, TrafficCount ), TrafficShown.AsSpan( 0, TrafficCount ), pixel,
            HudCanvas.ScaleFor( Viewport.Width, Viewport.Height ) ) : null;

    internal Vector4? WaitingDestination( FleetSimulation fleet, FleetSelection unit ) {
        if ( fleet.RoutePhase( unit ) != NavigationPhase.Window ) return null;
        var plan = fleet.Plan( unit );
        if ( plan.Body >= 0 && plan.Body < fleet.Bodies.Length && plan.Order != FlightOrder.Move )
            return ScreenBodies[plan.Body];
        WorldPoint? point = fleet.TrackedRouteTarget( unit, Interpolation ) ?? (plan.Order == FlightOrder.Move ? plan.Destination : null);
        if ( point is not { } target ) return null;
        var local = WorldPoint.Delta( target, Origin );
        var clip = Vector4.Transform( new Vector4( local.X, local.Z, local.Y, 1 ), ViewProjection );
        return new Vector4( (clip.X / clip.W + 1) * Viewport.Width / 2, (1 - clip.Y / clip.W) * Viewport.Height / 2, 0, clip.Z / clip.W );
    }

    // The point on the system plane under a pixel.
    internal bool TryPick( Point pixel, out WorldPoint point ) {
        bool hit = TryPick( pixel, Viewport, InverseViewProjection, out var local );
        point = Origin + local;
        return hit;
    }

    // Pan and wheel zoom work in the screen-facing plane through the focus, including at nearly edge-on tilt.
    internal bool TryViewPoint( Point pixel, out WorldPoint point ) =>
        TryViewPoint( pixel, Viewport, InverseViewProjection, Origin, out point );

    internal static bool TryViewPoint( Point pixel, Size viewport, Matrix4x4 inverse, WorldPoint origin, out WorldPoint point ) {
        point = default;
        if ( pixel.X < 0 || pixel.Y < 0 || pixel.X >= viewport.Width || pixel.Y >= viewport.Height ) return false;
        float x = 2 * (pixel.X + .5f) / viewport.Width - 1;
        float y = 1 - 2 * (pixel.Y + .5f) / viewport.Height;
        var local = Vector4.Transform( new Vector4( x, y, 0, 0 ), inverse );
        var offset = new Vector3( local.X, local.Z, local.Y );
        if ( !float.IsFinite( offset.X ) || !float.IsFinite( offset.Y ) || !float.IsFinite( offset.Z ) ) return false;
        point = origin + offset;
        return true;
    }

    internal int PickSite( Vector2 pixel ) => FleetHud.TileAt( SiteBadges.AsSpan( 0, SiteCount ), pixel );

    // Where a picked site is shown: the centre of its tile beside the body, or where it flies when it has none.
    internal Vector2 SitePoint( int site ) {
        var tile = SiteBadges[site];
        return tile.Z > 0 ? new( tile.X + tile.Z / 2, tile.Y + tile.W / 2 ) : ScreenSites[site].Pixel;
    }

    internal int PickBody( FleetSimulation fleet, Point pixel ) {
        int body = -1;
        float closest = 1;
        for ( int i = 0; i < fleet.Bodies.Length; ++i ) {
            var screen = ScreenBodies[i];
            if ( fleet.TrueScale && screen.W is < 0 or > 1 ) continue;
            var label = BodyLabels[i];
            if ( label.Z > 0 && pixel.X >= label.X && pixel.X < label.X + label.Z &&
                 pixel.Y >= label.Y && pixel.Y < label.Y + label.W ) return i;
            float radius = MathF.Max( 8, screen.Z );
            if ( fleet.TrueScale && fleet.CatalogBody( i ).Parent > 0 && label.Z <= 0 ) {
                var parent = ScreenBodies[fleet.CatalogBody( i ).Parent];
                var separation = new Vector2( screen.X - parent.X, screen.Y - parent.Y );
                if ( separation.LengthSquared( ) < MathF.Pow( MathF.Max( 8, parent.Z ) + radius, 2 ) ) continue;
            }
            float distance = Vector2.DistanceSquared( new( pixel.X, pixel.Y ), new( screen.X, screen.Y ) ) / (radius * radius);
            if ( distance >= closest ) continue;
            closest = distance;
            body = i;
        }
        return body;
    }

    // The plane point under a pixel, relative to the origin the inverse matrix was built around.
    internal static bool TryPick( Point pixel, Size viewport, Matrix4x4 inverse, out Vector2 point ) {
        point = default;
        if ( viewport.Width <= 0 || viewport.Height <= 0 ||
             pixel.X < 0 || pixel.Y < 0 || pixel.X >= viewport.Width || pixel.Y >= viewport.Height ) return false;
        float x = 2 * (pixel.X + 0.5f) / viewport.Width - 1;
        float y = 1 - 2 * (pixel.Y + 0.5f) / viewport.Height;
        var near = Vector4.Transform( new Vector4( x, y, 0, 1 ), inverse );
        var far = Vector4.Transform( new Vector4( x, y, 1, 1 ), inverse );
        var from = new Vector3( near.X, near.Y, near.Z ) / near.W;
        var direction = new Vector3( far.X, far.Y, far.Z ) / far.W - from;
        if ( MathF.Abs( direction.Y ) < 0.00001f ) return false;
        var hit = from - direction * (from.Y / direction.Y);
        point = new( hit.X, hit.Z );
        return float.IsFinite( point.X ) && float.IsFinite( point.Y );
    }
}
