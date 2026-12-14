using System.Numerics;

namespace FleetBattler;

internal readonly record struct MapSite( Vector2 Pixel, int Body, PlanetFacility Facility, int Remaining, int Duration,
    bool Producing = false, float OrbitRadius = 0 );
internal enum HoverKind { None, Ship, Site, Body }
internal readonly record struct MapHover( HoverKind Kind, int Index, Vector2 Target, Vector2 Pointer );

internal sealed partial class FleetHud {
    internal static string SiteName( PlanetFacility facility ) => FleetSimulation.Facility( facility ).Name;

    // Above this screen speed, keep orbital annotations next to the host rather than crossing its silhouette each pass.
    internal static bool OrbitLabelStationary( double radius, double period, float worldPerPixel, float speed ) =>
        radius > 0 && period > 0 && worldPerPixel > 0 &&
        radius * Math.Tau / period * (3600 * speed) > 120 * worldPerPixel;

    // What a finished orbital structure is for, drawn where it flies: its own function icon on a dark tile edged in its
    // role's colour, and for a producer the resource it makes beside it. At true scale the station itself is a speck, so
    // without this every structure reads as the same square. Structures whirling round a small moon line up beside it.
    internal static bool SiteBadgeShown( PlanetFacility facility ) =>
        facility != PlanetFacility.Yard && FleetSimulation.Facility( facility ).Layer == SiteLayer.Orbit;

    // The site whose tile (x, y, width, height in pixels) holds pixel, or -1.
    internal static int TileAt( ReadOnlySpan<Vector4> tiles, Vector2 pixel ) {
        for ( int i = 0; i < tiles.Length; ++i ) {
            var tile = tiles[i];
            if ( tile.Z > 0 && pixel.X >= tile.X && pixel.X < tile.X + tile.Z && pixel.Y >= tile.Y && pixel.Y < tile.Y + tile.W ) return i;
        }
        return -1;
    }

    internal static HudSprite? SiteProduct( PlanetFacility facility ) => HudSprites.Role( facility ) switch {
        SiteRole.Ore => HudSprite.Ore, SiteRole.Energy => HudSprite.Energy, SiteRole.Science => HudSprite.Science,
        SiteRole.Food => HudSprite.Food, SiteRole.People => HudSprite.Population, _ => null
    };

    // At true scale a finished orbital structure's tile stands still in a column on the left of its body, out of the way
    // of the moons and labels on the right, rather than riding the station round its orbit; a click on it opens the
    // body's site inventory. Off the true-scale map the station mesh is visible, so the badge sits just above it.
    private void SiteBadge( int index, MapSite site, Layout layout, in FlightHudFrame frame, Span<int> pinned ) {
        if ( !SiteBadgeShown( site.Facility ) ) return;
        var fleet = frame.Fleet;
        var point = site.Pixel / _canvas.Scale;
        var product = SiteProduct( site.Facility );
        float wide = product is null ? 16 : 26;
        if ( fleet.TrueScale ) {
            var host = frame.Bodies[site.Body] / _canvas.Scale;
            if ( host.W is < 0 or > 1 ) return;
            point = new( host.X - MathF.Max( host.Z + 12, 20 ) - wide + 8, host.Y + 18 * pinned[site.Body]++ );
        } else point.Y -= 16;
        float x = point.X - 8, y = point.Y - 8;
        if ( x < 20 || x + wide >= layout.Width - 20 || y < 60 || y + 16 >= layout.Bottom - 12 || layout.Blocks( point, fleet, frame.Planet ) ) return;
        var tint = RoleTint( HudSprites.Role( site.Facility ) );
        _canvas.Rect( x, y, wide, 16, Panel * new Vector4( 1, 1, 1, .86f ) );
        _canvas.Rect( x, y + 15, wide, 1, tint );
        _canvas.Sprite( HudSprites.For( site.Facility ), x + 1, y + 1, 14, tint );
        if ( product is { } made ) _canvas.Sprite( made, x + 16, y + 4, 9, tint );
        if ( (uint)index < (uint)frame.SiteBadges.Length ) frame.SiteBadges[index] = new Vector4( x, y, wide, 16 ) * _canvas.Scale;
    }

    private void OperationsFeedback( Layout layout, in FlightHudFrame frame ) {
        var fleet = frame.Fleet;
        var bodies = frame.Bodies;
        var sites = frame.Sites;
        var hover = frame.Hover;
        float speed = frame.Speed;
        int planet = frame.Planet;
        Span<int> pinnedSites = stackalloc int[bodies.Length];
        pinnedSites.Clear( );
        Span<int> pinnedBadges = stackalloc int[bodies.Length];
        pinnedBadges.Clear( );
        for ( int index = 0; index < sites.Length; ++index ) {
            var site = sites[index];
            if ( site.Remaining <= 0 && site.Facility != PlanetFacility.Yard ) {
                SiteBadge( index, site, layout, frame, pinnedBadges );
                continue;
            }
            var point = site.Pixel / _canvas.Scale;
            // Work in orbit stands still beside its body too, left of the finished structures' tiles.
            if ( fleet.TrueScale && site.OrbitRadius > 0 ) {
                var host = bodies[site.Body] / _canvas.Scale;
                point = new( host.X - MathF.Max( host.Z + 84, 104 ), host.Y - 6 + 23 * pinnedSites[site.Body]++ );
            }
            if ( site.Remaining <= 0 ) {
                if ( site.Facility == PlanetFacility.Yard )
                    MapLabel( point * _canvas.Scale, fleet.YardAt( site.Body ) == 0 ? "SHIPYARD" : "CIVILIAN DOCK", layout, fleet, planet );
                continue;
            }
            if ( point.X < 28 || point.X >= layout.Width - 28 || point.Y < 70 || point.Y >= layout.Bottom - 17 ||
                 layout.Blocks( point, fleet, planet ) ) continue;
            bool enRoute = !site.Producing && fleet.SiteEnRoute( site.Body, site.Facility );
            string status = enRoute ? "EN ROUTE" : site.Producing ? "BUILDING SHIP" : "CONSTRUCTION";
            if ( !_canvas.PlaceLabel( new( point.X - _canvas.TextWidth( status.Length, 1 ) / 2 - 2, point.Y + 10, _canvas.TextWidth( status.Length, 1 ) + 4, 18 ) ) ) continue;
            // What is going up, beside how far along it is.
            SiteIcon( site.Facility, point.X - 35, point.Y + 8, 12, !enRoute );
            Progress( point + new Vector2( -19, 12 ), 38, 1 - (float)site.Remaining / site.Duration, enRoute ? Label : SpaceDraw.Amber );
            _canvas.Text( status, point.X - _canvas.TextWidth( status.Length, 1 ) / 2, point.Y + 18, 1, enRoute ? Label : SpaceDraw.Amber );
        }
        for ( int body = 1; body < bodies.Length; ++body ) {
            var status = fleet.Planet( body );
            if ( status.SurveyUnit is null ) continue;
            var p = new Vector2( bodies[body].X, bodies[body].Y + bodies[body].Z ) / _canvas.Scale + new Vector2( 0, 22 );
            if ( fleet.TrueScale && !frame.BodyLabels.IsEmpty ) {
                var label = frame.BodyLabels[body] / _canvas.Scale;
                if ( label.Z <= 0 ) continue;
                p = new( label.X + label.Z / 2, label.Y + label.W + 2 );
            }
            if ( p.X >= 20 && p.X < layout.Width - 20 && p.Y >= 55 && p.Y < layout.Bottom - 12 &&
                 !layout.Blocks( p, fleet, planet ) )
                Progress( p + new Vector2( -16, 0 ), 32, status.SurveyProgress, SpaceDraw.Cyan );
        }
        if ( hover.Kind == HoverKind.None ) return;

        Span<char> title = stackalloc char[42], detail = stackalloc char[55];
        int titleLength, detailLength;
        float targetRadius = 10;
        var tint = SpaceDraw.Cyan;
        switch ( hover.Kind ) {
            case HoverKind.Ship:
                int ship = hover.Index;
                var role = fleet.Role( fleet.SquadronOf( ship ) );
                var faction = fleet.FactionOf( ship );
                var attitude = fleet.Relationship( FactionId.Sol, faction );
                tint = attitude == Disposition.Allied ? SpaceDraw.Cyan : attitude == Disposition.Hostile ? SpaceDraw.Amber : SpaceDraw.Neutral;
                title.TryWrite( $"{Factions.Name( faction )} / {fleet.ShipName( ship ) ?? FleetSimulation.RoleName( role )}", out titleLength );
                detail.TryWrite( $"{attitude.ToString().ToUpperInvariant()} / HULL {fleet.Hull( ship )}  SHIELD {fleet.Shield( ship )}  ARMOR {fleet.Armor( ship )}", out detailLength );
                break;
            case HoverKind.Site:
                var site = sites[hover.Index];
                titleLength = CopyStatus( site.Facility == PlanetFacility.Yard && fleet.YardAt( site.Body ) != 0 && site.Remaining <= 0
                    ? "CIVILIAN DOCK" : SiteName( site.Facility ), title );
                if ( !site.Producing && fleet.SiteEnRoute( site.Body, site.Facility ) )
                    detailLength = CopyStatus( "CONSTRUCTOR EN ROUTE", detail );
                else if ( site.Remaining > 0 )
                    detail.TryWrite( $"{TimeLeft( site.Remaining, speed )} LEFT / {fleet.BodyName( site.Body )}", out detailLength );
                else detail.TryWrite( $"ONLINE / {fleet.BodyName( site.Body )} / CLICK TO INSPECT", out detailLength );
                break;
            default:
                int body = hover.Index;
                titleLength = CopyStatus( fleet.BodyName( body ), title );
                targetRadius = MathF.Max( 10, bodies[body].Z / _canvas.Scale + 3 );
                var status = fleet.Planet( body );
                if ( body == 0 ) detailLength = CopyStatus( "SYSTEM PRIMARY", detail );
                else if ( fleet.RequiresDrive( body ) && !fleet.DriveUpgrade ) detailLength = CopyStatus( "REQUIRES LONG BURN DRIVE", detail );
                else if ( status.SurveyUnit is not null )
                    detail.TryWrite( $"SURVEY {(status.SurveyOrbits > 0 && fleet.SurveyWorking( body ) ? $"ORBIT {status.SurveyOrbit}/{status.SurveyOrbits} " : "")}{(int)(status.SurveyProgress * 100)} PCT", out detailLength );
                else if ( fleet.HasDeposit( body ) )
                    detail.TryWrite( $"DEPOSIT  {fleet.DepositYield( body )} ORE PER CYCLE", out detailLength );
                else if ( status.Find is { } find ) detail.TryWrite( $"SURVEYED / {find.Name}", out detailLength );
                else detailLength = CopyStatus( status.Surveyed ? "SURVEYED / CLICK TO INSPECT" : "UNSURVEYED / SELECT A SCOUT", detail );
                break;
        }
        var target = hover.Target / _canvas.Scale;
        var anchor = hover.Pointer / _canvas.Scale;
        float w = Math.Clamp( MathF.Max( _canvas.TextWidth( titleLength, 1.1f ), _canvas.TextWidth( detailLength, 1 ) ) + 19, 142, layout.Width - 20 );
        var pos = Vector2.Clamp( anchor + new Vector2( 18, 15 ), new( 7, 56 ), new( layout.Width - w - 7, layout.Bottom - 51 ) );
        _canvas.Overlay = 3;
        for ( int x = -1; x <= 1; x += 2 ) {
            for ( int y = -1; y <= 1; y += 2 ) {
                var corner = target + new Vector2( x, y ) * targetRadius;
                _canvas.Rect( corner.X - (x > 0 ? 6 : 0), corner.Y, 7, 1, tint );
                _canvas.Rect( corner.X, corner.Y - (y > 0 ? 6 : 0), 1, 7, tint );
            }
        }
        PanelAt( pos.X, pos.Y, w, 42, tint );
        _canvas.Text( title[..titleLength], pos.X + 9, pos.Y + 8, 1.1f, White );
        _canvas.Text( detail[..detailLength], pos.X + 9, pos.Y + 26, 1, Label );
        _canvas.Overlay = 0;
    }

    private void Progress( Vector2 pos, float width, float progress, Vector4 tint ) {
        _canvas.Rect( pos.X - 1, pos.Y - 1, width + 2, 5, Panel, 1 );
        _canvas.Rect( pos.X, pos.Y, width, 3, Well );
        if ( progress > 0 ) _canvas.Rect( pos.X, pos.Y, width * Math.Clamp( progress, 0, 1 ), 3, tint, 3 );
    }
}
