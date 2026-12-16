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

    // Groups finished orbital structures by the body their tiles gather under (owner, resolved to its root) and their
    // kind: tiles[key] is the first site of each group and count[key] its size, key = owner * FacilityCount + facility.
    internal static void GroupSiteTiles( ReadOnlySpan<MapSite> sites, ReadOnlySpan<int> owner, Span<int> tiles, Span<int> count ) {
        tiles.Fill( -1 );
        count.Clear( );
        for ( int index = 0; index < sites.Length; ++index ) {
            var site = sites[index];
            if ( site.Remaining > 0 || site.Facility == PlanetFacility.Yard || !SiteBadgeShown( site.Facility ) ) continue;
            int key = owner[site.Body] * FleetSimulation.FacilityCount + (int)site.Facility;
            if ( tiles[key] < 0 ) tiles[key] = index;
            ++count[key];
        }
    }

    // UI pixels under which a moon's tiles and work fold into its planet's column.
    internal const float AnnotationFold = 110;

    internal static HudSprite? SiteProduct( PlanetFacility facility ) => HudSprites.Role( facility ) switch {
        SiteRole.Ore => HudSprite.Ore, SiteRole.Energy => HudSprite.Energy, SiteRole.Science => HudSprite.Science,
        SiteRole.Food => HudSprite.Food, SiteRole.People => HudSprite.Population, _ => null
    };

    // At true scale a finished orbital structure's tile stands still in a column on the left of its body, out of the way
    // of the moons and labels on the right, rather than riding the station round its orbit; a click on it opens the
    // body's site inventory. Off the true-scale map the station mesh is visible, so the badge sits just above it.
    // When the map is zoomed out far enough that a moon's label folds into its planet's, its tiles fold in too: one tile
    // for each kind of structure in the planet's sub-system, pinned beside the planet with how many there are, so the
    // Earth and Luna (or Jupiter and its moons) read as one summary instead of tiles fighting over the same spot.
    private void SiteBadge( int index, MapSite site, Layout layout, in FlightHudFrame frame, Span<int> pinned, int anchor = -1, int count = 1 ) {
        if ( !SiteBadgeShown( site.Facility ) ) return;
        var fleet = frame.Fleet;
        var point = site.Pixel / _canvas.Scale;
        var product = SiteProduct( site.Facility );
        float wide = product is null ? 16 : 26;
        Span<char> tally = stackalloc char[6];
        int tallyLength = 0;
        if ( count > 1 && tally.TryWrite( $"x{count}", out tallyLength ) ) wide += _canvas.TextWidth( tallyLength, .85f ) + 3;
        if ( anchor < 0 ) anchor = site.Body;
        if ( fleet.TrueScale ) {
            var projected = frame.Bodies[anchor];
            if ( projected.W is < 0 or > 1 ) return;
            var host = projected / _canvas.Scale;
            point = new( host.X - MathF.Max( host.Z + 12, 20 ) - wide + 8, host.Y + 18 * pinned[anchor]++ );
        } else point.Y -= 16;
        float x = point.X - 8, y = point.Y - 8;
        var bounds = new Vector4( x, y, wide, 16 );
        if ( x < 20 || x + wide >= layout.Width - 20 || y < 60 || y + 16 >= layout.Bottom - 12 ||
             layout.Blocks( point, fleet, frame.Planet ) || !_canvas.PlaceLabel( bounds ) ) return;
        var tint = RoleTint( HudSprites.Role( site.Facility ) );
        _canvas.Rect( x, y, wide, 16, Panel * new Vector4( 1, 1, 1, .86f ) );
        _canvas.Rect( x, y + 15, wide, 1, tint );
        _canvas.Sprite( HudSprites.For( site.Facility ), x + 1, y + 1, 14, tint );
        if ( product is { } made ) _canvas.Sprite( made, x + 16, y + 4, 9, tint );
        if ( tallyLength > 0 ) _canvas.Text( tally[..tallyLength], x + (product is null ? 17 : 27), y + 5, .85f, tint );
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
        // Which body each world's annotations gather under at this zoom: itself, or its planet when it sits too close
        // to the planet on screen to stand alone.
        Span<int> owner = stackalloc int[bodies.Length];
        Span<bool> pinnedMoons = stackalloc bool[bodies.Length];
        ResolveMapBodies( frame, _canvas.Scale, owner, pinnedMoons );
        // Tiles and work labels stack in a column beside their world, so a moon folds in for them sooner than its name
        // does: once it is close enough on screen that the two columns would overlap.
        if ( fleet.TrueScale )
            for ( int i = 1; i < owner.Length; ++i ) {
                if ( owner[i] != i || i == frame.Planet || i == frame.TrackedBody || fleet.CatalogBody( i ).Parent is not (> 0 and var host) ) continue;
                if ( pinnedMoons[i] || fleet.Physical.Ephemeris.Orbits[i].Apoapse < AnnotationFold * frame.WorldPerPixel * _canvas.Scale )
                    owner[i] = host;
            }
        for ( int i = 0; i < owner.Length; ++i ) while ( owner[owner[i]] != owner[i] ) owner[i] = owner[owner[i]];
        // At system scale the production strip already identifies what the world makes. Group its structures
        // into one entry that opens the body's inventory.
        Span<int> overviewCount = stackalloc int[bodies.Length];
        Span<int> overviewSite = stackalloc int[bodies.Length];
        overviewCount.Clear( );
        overviewSite.Fill( -1 );
        bool summary = fleet.TrueScale && frame.WorldPerPixel * _canvas.Scale > 2000;
        if ( summary ) {
            for ( int index = 0; index < sites.Length; ++index ) {
                var site = sites[index];
                if ( site.Remaining > 0 || !SiteBadgeShown( site.Facility ) ) continue;
                int host = owner[site.Body];
                if ( host == planet ) continue;
                if ( overviewSite[host] < 0 || sites[overviewSite[host]].Body != host && site.Body == host )
                    overviewSite[host] = index;
                ++overviewCount[host];
            }
            for ( int host = 1; host < overviewSite.Length; ++host ) {
                int index = overviewSite[host];
                if ( index < 0 ) continue;
                var projected = bodies[host];
                if ( projected.W is < 0 or > 1 ) continue;
                var at = projected / _canvas.Scale;
                string count = overviewCount[host].ToString( );
                float wide = 16 + _canvas.TextWidth( count.Length, .85f );
                var box = new Vector4( at.X - MathF.Max( at.Z, 8 ) - wide - 7, at.Y - 7, wide, 14 );
                if ( box.X < 18 || box.Y < 57 || box.X + box.Z > layout.Width || box.Y + box.W >= layout.Bottom ||
                     layout.BlocksMapLabel( box, fleet, planet, frame.SelectionCount != 0, false, frame.SurveyUnit is not null ) ||
                     !_canvas.PlaceLabel( box ) ) continue;
                _canvas.Rect( box.X, box.Y, box.Z, box.W, Panel, 1 );
                Icon( HudIcon.Build, box.X + 2, box.Y + 2, 10, Label );
                _canvas.Text( count, box.X + 14, box.Y + 4, .85f, Label );
                if ( index < frame.SiteBadges.Length ) frame.SiteBadges[index] = box * _canvas.Scale;
            }
        }
        // Finished structures: one tile per kind in each sub-system that has folded together, with its count.
        Span<int> tiles = stackalloc int[bodies.Length * FleetSimulation.FacilityCount];
        Span<int> tileCount = stackalloc int[bodies.Length * FleetSimulation.FacilityCount];
        GroupSiteTiles( sites, owner, tiles, tileCount );
        for ( int index = 0; index < sites.Length; ++index ) {
            var site = sites[index];
            if ( site.Remaining > 0 || site.Facility == PlanetFacility.Yard || !SiteBadgeShown( site.Facility ) ) continue;
            if ( summary && owner[site.Body] != planet ) continue;
            int key = owner[site.Body] * FleetSimulation.FacilityCount + (int)site.Facility;
            // A folded group draws once, at its planet; a world standing alone keeps one tile per structure.
            if ( owner[site.Body] == site.Body && tileCount[key] == 1 || !fleet.TrueScale ) SiteBadge( index, site, layout, frame, pinnedBadges );
            else if ( tiles[key] == index ) SiteBadge( index, site, layout, frame, pinnedBadges, owner[site.Body], tileCount[key] );
        }
        // Work under way on worlds folded into their planet is summed into one line beside the planet.
        Span<int> foldedWork = stackalloc int[bodies.Length];
        foldedWork.Clear( );
        Span<float> foldedProgress = stackalloc float[bodies.Length];
        foldedProgress.Clear( );
        for ( int index = 0; index < sites.Length; ++index ) {
            var site = sites[index];
            if ( site.Remaining <= 0 && site.Facility != PlanetFacility.Yard ) continue;
            var point = site.Pixel / _canvas.Scale;
            if ( fleet.TrueScale && site.Remaining > 0 && owner[site.Body] != site.Body ) {
                int host = owner[site.Body];
                ++foldedWork[host];
                foldedProgress[host] = MathF.Max( foldedProgress[host], 1 - (float)site.Remaining / Math.Max( 1, site.Duration ) );
                continue;
            }
            // Work in orbit stands still beside its body too, left of the finished structures' tiles.
            if ( fleet.TrueScale && site.OrbitRadius > 0 ) {
                var projected = bodies[site.Body];
                if ( projected.W is < 0 or > 1 ) continue;
                var host = projected / _canvas.Scale;
                point = new( host.X - MathF.Max( host.Z + 84, 104 ), host.Y - 6 + 23 * pinnedSites[site.Body]++ );
            }
            if ( site.Remaining <= 0 ) {
                if ( site.Facility == PlanetFacility.Yard ) {
                    var badge = MapLabel( point * _canvas.Scale, fleet.YardAt( site.Body ) == 0 ? "SHIPYARD" : "CIVILIAN DOCK", layout, fleet, planet );
                    if ( index < frame.SiteBadges.Length ) frame.SiteBadges[index] = badge;
                }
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
        Span<char> line = stackalloc char[24];
        for ( int body = 1; body < bodies.Length; ++body ) {
            if ( foldedWork[body] == 0 ) continue;
            var projected = bodies[body];
            if ( projected.W is < 0 or > 1 ) continue;
            var host = projected / _canvas.Scale;
            var point = new Vector2( host.X - MathF.Max( host.Z + 84, 104 ), host.Y - 6 + 23 * pinnedSites[body]++ );
            if ( !line.TryWrite( $"{foldedWork[body]} MOON BUILDS", out int lineLength ) ) continue;
            float lineWidth = _canvas.TextWidth( lineLength, 1 );
            if ( point.X < 28 || point.X >= layout.Width - 28 || point.Y < 70 || point.Y >= layout.Bottom - 17 || layout.Blocks( point, fleet, planet ) ||
                 !_canvas.PlaceLabel( new( point.X - lineWidth / 2 - 2, point.Y + 10, lineWidth + 4, 18 ) ) ) continue;
            Progress( point + new Vector2( -19, 12 ), 38, foldedProgress[body], SpaceDraw.Amber );
            _canvas.Text( line[..lineLength], point.X - lineWidth / 2, point.Y + 18, 1, SpaceDraw.Amber );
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
                title.TryWrite( $"{fleet.FactionName( faction )} / {fleet.ShipName( ship ) ?? FleetSimulation.RoleName( role )}", out titleLength );
                if ( attitude == Disposition.Allied )
                    detail.TryWrite( $"HULL {fleet.Hull( ship )} / SHIELD {fleet.Shield( ship )} / ARMOR {fleet.Armor( ship )}", out detailLength );
                else
                    detail.TryWrite( $"{attitude.ToString().ToUpperInvariant()} / SELECT CONTACT FOR INTEL", out detailLength );
                break;
            case HoverKind.Site:
                var site = sites[hover.Index];
                int host = owner[site.Body];
                if ( summary && overviewSite[host] == hover.Index && overviewCount[host] > 1 ) {
                    title.TryWrite( $"{overviewCount[host]} ORBITAL SITES / {fleet.BodyName( host )}", out titleLength );
                    detail.TryWrite( $"CLICK TO INSPECT {fleet.BodyName( site.Body )}", out detailLength );
                    break;
                }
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
