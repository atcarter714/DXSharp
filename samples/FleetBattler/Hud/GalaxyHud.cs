using System.Numerics;
using DXSharp.Graphics;

namespace FleetBattler;

internal enum GalaxyAction { None, Return, Star, Fleet, Move, FindScout, View, Pause, Slower, Faster, Survey, RosterRow, RosterClose, RosterPrevious, RosterNext, FusionResearch }

internal readonly record struct GalaxyHit( GalaxyAction Action, int System = -1 );
internal readonly record struct GalaxyRoute( int Source, int Destination, string Status, string? Block, int Selected,
    bool InTransit = false, float Progress = 0, bool CanSurvey = false, string? Quote = null, bool RallyCrew = false,
    bool FusionResearch = false, string? Readiness = null );

// How the galaxy chart is seen: zoom and pan on the screen, and the camera's turn about the chart's centre (Yaw, in
// radians) and its tilt from galaxy.json's default (Tilt, in degrees). Zooming or panning back out keeps the turn; Home
// resets everything.
internal readonly record struct GalaxyView( float Zoom, Vector2 Offset, float Yaw = 0, float Tilt = 0 ) {
    internal static GalaxyView Overview => new( 1, Vector2.Zero );
    internal float Scale => Zoom == 0 ? 1 : Zoom;

    internal GalaxyView ZoomAt( Vector2 cursor, float amount ) {
        float current = Scale;
        float next = Math.Clamp( current * amount, 1, 4 );
        if ( next == 1 ) return this with { Zoom = 1, Offset = Vector2.Zero };
        var offset = (cursor - new Vector2( .5f )) * (1 - next / current) + Offset * (next / current);
        return this with { Zoom = next, Offset = Limit( offset, next ) };
    }

    internal GalaxyView Pan( Vector2 delta ) => Zoom <= 1 ? this with { Zoom = 1, Offset = Vector2.Zero } : this with { Offset = Limit( Offset + delta, Zoom ) };

    // A drag across the screen turns the chart; a drag up or down tilts it, within galaxy.json's limits. delta is in
    // screen fractions, so a drag the width of the screen turns it half round.
    internal GalaxyView Turn( Vector2 delta ) {
        var chart = GalaxyChart.Current;
        float yaw = Yaw + delta.X * MathF.PI;
        yaw -= MathF.Tau * MathF.Floor( (yaw + MathF.PI) / MathF.Tau );
        float tilt = Math.Clamp( Tilt - delta.Y * 120, chart.MinTiltDegrees - chart.TiltDegrees, chart.MaxTiltDegrees - chart.TiltDegrees );
        return this with { Yaw = yaw, Tilt = tilt };
    }

    private static Vector2 Limit( Vector2 offset, float zoom ) =>
        Vector2.Clamp( offset, new( -(zoom - 1) * .5f ), new( (zoom - 1) * .5f ) );
}

internal sealed partial class FleetHud {
    internal void RecordGalaxy( GraphicsCommandList commands, PipelineState pipeline, GpuResource upload,
        int currentSystem, int width, int height, bool frontier, bool charted, ReadOnlySpan<int> hulls,
        GalaxyRoute route, int campaignTick, float speed, bool paused, Briefing? briefing = null, FleetSimulation? roster = null,
        CommandSelection? selected = null, int rosterPage = 0, ReadOnlySpan<FleetTransit> transfers = default, ReadOnlySpan<MinorNotice> notices = default, long noticeNow = 0, FleetCampaign? campaign = null, GalaxyView chart = default, int hovered = -1, FleetClockSample clock = default ) {
        if ( width < 350 || height < 240 ) return;
        _calendar = campaign?.Calendar ?? roster?.FrontierProgression ?? false;
        _canvas.Begin( width, height );
        var layout = new Layout( width / _canvas.Scale, height / _canvas.Scale );
        PanelAt( 14, 12, layout.Width - 28, 41, SpaceDraw.Cyan );
        Icon( HudIcon.Chart, 24, 22, 16, SpaceDraw.Cyan );
        _canvas.Text( "GALAXY MAP", 47, 24, 1.45f, White );
        if ( layout.Width >= 480 ) _canvas.Text( $"{CelestialSystem.SystemCount} SYSTEMS / {(chart.Zoom > 1 ? $"ZOOM {chart.Zoom:F1}X" : "OVERVIEW")}", 47, 40, .85f, Label );
        if ( layout.Width >= 720 ) _canvas.FitText( "WHEEL ZOOM / MID DRAG PAN / SHIFT TURNS / HOME", layout.Width - 327, 23, 220, .9f, Label );
        ClockPanel( layout, campaignTick, speed, paused, "RETURN", clock );
        var map = ChartArea( layout, frontier );
        _canvas.Text( "REGIONAL CHART", map.X + 8, map.Y + 8, .9f, Label );
        var stars = GalaxyChart.Current;
        DrawPlane( );
        // Every flight between the stars shows where it is now, whatever route is picked: its lane, dotted, and its
        // hulls on it. The picked route draws over the rest.
        if ( frontier ) {
            Span<(int Source, int Destination)> shown = stackalloc (int, int)[48];
            int shownCount = 0;
            foreach ( var flight in transfers ) {
                if ( (flight.Source, flight.Destination) == (route.Source, route.Destination) && route.InTransit ) continue;
                var lane = (flight.Source, flight.Destination);
                bool drawn = shownCount == shown.Length || shown[..shownCount].Contains( lane );
                if ( !drawn ) shown[shownCount++] = lane;
                DrawLane( flight.Source, flight.Destination, TransitProgress( flight, campaignTick ), true, !drawn, flight.Ships );
            }
            if ( route.Source != route.Destination )
                DrawLane( route.Source, route.Destination, route.Progress, route.InTransit, true, route.Selected );
        }

        void DrawLane( int source, int destination, float progress, bool flying, bool dots, int ships ) {
            if ( dots ) {
                for ( int i = 1; i < 15; ++i ) {
                    var p = ChartPoint( layout, Vector3.Lerp( stars.Stars[source], stars.Stars[destination], i / 15f ), frontier, chart ).At;
                    if ( InsideChart( layout, frontier, p ) )
                        _canvas.Rect( p.X - 1, p.Y - 1, 2, 2, i / 15f < progress ? SpaceDraw.Cyan : Label );
                }
            }
            if ( !flying ) return;
            var marker = TransitPoint( layout, source, destination, progress, frontier, chart );
            if ( !InsideChart( layout, frontier, marker ) ) return;
            Icon( HudIcon.Ship, marker.X - 6, marker.Y - 6, 13, EnergyTint );
            if ( ships > 1 && chart.Zoom >= 1.4f ) {
                Span<char> count = stackalloc char[6];
                ships.TryFormat( count, out int length );
                _canvas.Text( count[..length], marker.X + 8, marker.Y - 3, .8f, EnergyTint );
            }
        }

        // The chart's plane: rings about its centre, and a line from each star down to it, so height reads at a tilt.
        void DrawPlane( ) {
            var ring = Label * new Vector4( 1, 1, 1, .28f );
            for ( float radius = stars.RingSpacing; radius <= .52f; radius += stars.RingSpacing ) {
                int steps = (int)(radius * 260);
                for ( int k = 0; k < steps; ++k ) {
                    var (sine, cosine) = MathF.SinCos( MathF.Tau * k / steps );
                    var p = ChartPoint( layout, new( .5f + cosine * radius, 0, .5f + sine * radius ), frontier, chart ).At;
                    if ( InsideChart( layout, frontier, p ) ) _canvas.Rect( p.X - .5f, p.Y - .5f, 1, 1, ring );
                }
            }
            var drop = Label * new Vector4( 1, 1, 1, .4f );
            for ( int i = 0; i < CelestialSystem.SystemCount; ++i ) {
                var top = ChartPoint( layout, stars.Stars[i], frontier, chart ).At;
                var foot = ChartPoint( layout, stars.Foot( i ), frontier, chart ).At;
                float length = Vector2.Distance( top, foot );
                if ( length < 3 || !InsideChart( layout, frontier, top ) ) continue;
                for ( float d = 2; d < length; d += 3 ) {
                    var p = Vector2.Lerp( top, foot, d / length );
                    _canvas.Rect( p.X - .5f, p.Y - .5f, 1, 1, drop );
                }
                if ( InsideChart( layout, frontier, foot ) ) _canvas.Rect( foot.X - 1.5f, foot.Y - .5f, 3, 1, drop );
            }
        }

        // Far stars first, so nearer ones draw over them.
        Span<float> depth = stackalloc float[CelestialSystem.SystemCount];
        Span<int> order = stackalloc int[CelestialSystem.SystemCount];
        for ( int i = 0; i < order.Length; ++i ) { order[i] = i; depth[i] = stars.Project( i, chart ).Scale; }
        depth.Sort( order );
        foreach ( int i in order ) {
            var (center, nearness) = ChartPoint( layout, stars.Stars[i], frontier, chart );
            if ( !InsideChart( layout, frontier, center ) ) continue;
            bool hasFleet = frontier && i < hulls.Length && hulls[i] > 0;
            bool featured = i == route.Destination || i == currentSystem || i == hovered;
            bool authored = i < CelestialSystem.AuthoredCount;
            float temperature = authored ? 5300 : Exoplanets.Get( i ).Temperature;
            var tint = featured ? SpaceDraw.Cyan : Vector4.Lerp( new( .84f, .52f, .34f, 1 ),
                new( .64f, .80f, 1, 1 ), Math.Clamp( (temperature - 3400) / 3100, 0, 1 ) );
            bool marker = featured || hasFleet || authored;
            float diameter = (featured ? 17 : marker ? 11 : charted ? 8 : 7) * Math.Clamp( nearness, .75f, 1.35f );
            _canvas.AddPixels( new Vector4( center.X - diameter / 2, center.Y - diameter / 2, diameter, diameter ) * _canvas.Scale,
                tint, marker ? 1u : 0u, 0, GlyphKind.Disc );

            if ( featured || hasFleet || (authored && chart.Zoom >= 1.4f) ) {
                string name = i == 0 && frontier ? "SOL" : CelestialSystem.Systems[i];
                float textWidth = _canvas.TextWidth( name.Length, .93f );
                float left = center.X - textWidth / 2;
                _canvas.Rect( left - 4, center.Y + 10, textWidth + 8, 14, Panel, 1 );
                _canvas.Text( name, left, center.Y + 13, .93f, featured ? White : Label );
            }
            if ( hasFleet ) DrawFleetBadge( i, center, hulls[i] );
            if ( (i == hovered || i == route.Destination) && i != 0 && chart.Zoom >= 1.8f ) DrawOrrery( i );
        }

        // Zoomed in, the star in focus shows its worlds where they are today. Nothing steps a system no one is in: its
        // orbits are closed-form in time, so they are worked out only here, for this one star, at the campaign's date.
        void DrawOrrery( int system ) {
            Span<BodyPose> bodies = stackalloc BodyPose[CelestialSystem.FrontierBodyCount];
            CelestialSystem.Evaluate( system, campaignTick, 1, bodies, campaign: true );
            var star = bodies[0].Center.ToVector2( );
            float reach = OrreryReach;
            Vector3 Place( Vector2 at ) => stars.Stars[system] + new Vector3( (at.X - star.X) * reach, 0, (at.Y - star.Y) * reach );
            var path = Label * new Vector4( 1, 1, 1, .5f );
            ref readonly var profile = ref Exoplanets.Get( system );
            bool authored = system < CelestialSystem.AuthoredCount;
            for ( int ring = 0; ring < 2; ++ring ) {
                float axis = ring == 0 ? authored ? CelestialSystem.RockyAxis : profile.InnerAxis
                    : authored ? CelestialSystem.GiantAxis : profile.OuterAxis;
                for ( int k = 0; k < 40; ++k ) {
                    var (sine, cosine) = MathF.SinCos( MathF.Tau * k / 40 );
                    var p = ChartPoint( layout, Place( star + new Vector2( cosine, sine ) * axis ), frontier, chart ).At;
                    if ( InsideChart( layout, frontier, p ) ) _canvas.Rect( p.X - .5f, p.Y - .5f, 1, 1, path );
                }
            }
            Span<Vector2> worlds = stackalloc Vector2[3];
            OrreryWorlds( layout, system, campaignTick, frontier, chart, worlds );
            for ( int body = 1; body < 4; ++body ) {
                var p = worlds[body - 1];
                if ( !InsideChart( layout, frontier, p ) ) continue;
                float size = body == 2 ? 5 : body == 3 ? 2 : 4;
                _canvas.AddPixels( new Vector4( p.X - size / 2, p.Y - size / 2, size, size ) * _canvas.Scale,
                    body == 2 ? new( .82f, .7f, .52f, 1 ) : new( .62f, .66f, .72f, 1 ), 0, 0, GlyphKind.Disc );
            }
        }

        void DrawFleetBadge( int i, Vector2 center, int hulls ) {
            var badge = GalaxyBadge( center );
            _canvas.Rect( badge.X, badge.Y, badge.Z, badge.W, route.Source == i ? Active : Well );
            Icon( HudIcon.Ship, badge.X + 4, badge.Y + 4, 12, SpaceDraw.Cyan );
            Span<char> count = stackalloc char[6];
            hulls.TryFormat( count, out int length );
            _canvas.Text( count[..length], badge.X + 20, badge.Y + 6, 1, White );
        }
        if ( frontier ) DrawGalaxyRoute( layout, route, campaign?.OccupiedSystem( route.Destination ) );
        else {
            PanelAt( 14, layout.Bottom, layout.Width - 28, 45, SpaceDraw.Cyan );
            _canvas.Text( "SELECT A STAR SYSTEM TO ENTER", 23, layout.Bottom + 14, 1, Label );
        }
        if ( roster is not null && selected is not null ) {
            DrawGalaxyRoster( layout, roster, selected, rosterPage );
            if ( layout.Width >= 820 && selected.Count > 0 )
                SelectionDetails( layout, roster, selected.Ships, selected.Focus( roster ), speed, GalaxyDetailsArea( layout ) );
        }
        DrawMinorNotices( layout, notices, noticeNow );
        if ( briefing is { } prompt ) DrawBriefing( layout, prompt );
        Submit( commands, pipeline, upload, width, height );
    }

    private static string FleetOutlinerName( FleetSimulation fleet, int squad ) =>
        fleet.FleetDisplayName( squad );

    private const int RosterRows = 5;
    private static Vector4 GalaxyDetailsArea( Layout layout ) => new( 14, 63, 297, Math.Min( 246, layout.Height - 84 ) );
    private static Vector4 RosterArea( Layout layout ) => new( layout.Width - 214, 62, 200, 181 );
    private static int RosterSize( FleetSimulation roster ) {
        int count = 0;
        for ( int squad = 0; squad < roster.SquadCount; ++squad )
            if ( roster.IsPlayerSquad( squad ) && roster.IsFleetLeader( squad ) ) ++count;
        return count;
    }

    private static int RosterSquad( FleetSimulation roster, int index ) {
        for ( int squad = 0; squad < roster.SquadCount; ++squad )
            if ( roster.IsPlayerSquad( squad ) && roster.IsFleetLeader( squad ) && index-- == 0 ) return squad;
        return -1;
    }

    private void DrawGalaxyRoster( Layout layout, FleetSimulation roster, CommandSelection selected, int page ) {
        var area = RosterArea( layout );
        float x = area.X, y = area.Y;
        _canvas.Overlay = 1;
        PanelAt( x, y, area.Z, area.W, SpaceDraw.Cyan );
        _canvas.FitText( $"{roster.SystemName} / FLEET OUTLINER", x + 9, y + 9, 155, 1.15f, White );
        Button( x + 172, y + 4, 22, "X", true );
        Span<char> number = stackalloc char[6];
        for ( int row = 0; row < RosterRows; ++row ) {
            int squad = RosterSquad( roster, page * RosterRows + row );
            if ( squad < 0 ) break;
            float top = y + 33 + row * 23;
            int id = roster.FleetId( squad );
            bool active = false, idle = true;
            for ( int ship = 0; ship < roster.Count; ++ship ) {
                if ( !roster.Alive( ship ) || roster.FleetId( roster.SquadronOf( ship ) ) != id ) continue;
                active |= selected.Ships[ship];
                idle &= roster.TravelReady( ship );
            }
            _canvas.Rect( x + 7, top, 186, 20, active ? Active : Well );
            Icon( idle ? HudIcon.Ship : HudIcon.Orders, x + 12, top + 5, 10, idle ? SpaceDraw.Cyan : EnergyTint );
            var name = FleetOutlinerName( roster, squad );
            _canvas.FitText( name, x + 27, top + 7, 135, 1, White );
            roster.FleetStrength( squad ).TryFormat( number, out int length );
            _canvas.Text( number[..length], x + 167, top + 7, 1, Label );
        }
        Button( x + 9, y + 151, 28, "-", page > 0 );
        Button( x + 163, y + 151, 28, "+", (page + 1) * RosterRows < RosterSize( roster ) );
        _canvas.Text( "SHIFT ADD / CTRL TOGGLE", x + 39, y + 160, 0.9f, Label );
        _canvas.Overlay = 0;
    }

    private static GalaxyHit HitGalaxyRoster( Layout layout, Vector2 p, FleetSimulation roster, int page ) {
        var a = RosterArea( layout );
        if ( Contains( p, a.X + 172, a.Y + 4, 22, 21 ) ) return new( GalaxyAction.RosterClose );
        if ( page > 0 && Contains( p, a.X + 9, a.Y + 151, 28, 21 ) ) return new( GalaxyAction.RosterPrevious );
        if ( (page + 1) * RosterRows < RosterSize( roster ) && Contains( p, a.X + 163, a.Y + 151, 28, 21 ) ) return new( GalaxyAction.RosterNext );
        for ( int row = 0; row < RosterRows; ++row )
            if ( Contains( p, a.X + 7, a.Y + 33 + row * 23, 186, 20 ) && RosterSquad( roster, page * RosterRows + row ) is >= 0 and var squad )
                return new( GalaxyAction.RosterRow, squad );
        return default;
    }

    private static Vector4 RouteArea( Layout layout ) {
        float width = MathF.Min( 230, layout.Width - 28 );
        return new( layout.Width - width - 14, layout.Height - 176, width, 162 );
    }

    private static Vector4 ChartArea( Layout layout, bool frontier ) {
        float right = frontier && layout.Width >= 620 ? RouteArea( layout ).X - 24 : layout.Width - 18;
        return new( 18, 58, right - 18, MathF.Max( 1, layout.Height - 82 ) );
    }

    private static bool InsideChart( Layout layout, bool frontier, Vector2 point ) {
        var area = ChartArea( layout, frontier );
        return Contains( point, area.X, area.Y, area.Z, area.W );
    }

    internal static Vector4 GalaxyAreaPixel( int width, int height, bool frontier ) {
        float scale = HudCanvas.ScaleFor( width, height );
        return ChartArea( new( width / scale, height / scale ), frontier ) * scale;
    }

    internal static Vector2 GalaxyNodePixel( int index, int width, int height, bool frontier, GalaxyView chart = default ) {
        float scale = HudCanvas.ScaleFor( width, height );
        return GalaxyNode( new( width / scale, height / scale ), index, frontier, chart ) * scale;
    }

    private static Vector2 GalaxyNode( Layout layout, int index, bool frontier, GalaxyView chart ) =>
        ChartPoint( layout, GalaxyChart.Current.Stars[index], frontier, chart ).At;

    // Where a point of the 3D chart lands on the screen, and its nearness as a scale for its marker.
    private static (Vector2 At, float Nearness) ChartPoint( Layout layout, Vector3 point, bool frontier, GalaxyView chart ) {
        var area = ChartArea( layout, frontier );
        float diameter = MathF.Min( area.Z, area.W );
        var diskSize = new Vector2( diameter * 1.17f, diameter * .98f );
        var center = new Vector2( area.X + area.Z / 2, area.Y + area.W / 2 );
        var offset = chart.Offset * new Vector2( layout.Width, layout.Height );
        var (projected, nearness) = GalaxyChart.Current.Project( point, chart );
        return (center + projected * diskSize * chart.Scale + offset, nearness);
    }

    // Where a star's inner world, giant and moon sit on the chart at a campaign tick, worked out from their closed-form
    // orbits for this star alone; the system itself is never stepped.
    private static void OrreryWorlds( Layout layout, int system, int tick, bool frontier, GalaxyView chart, Span<Vector2> worlds ) {
        Span<BodyPose> bodies = stackalloc BodyPose[CelestialSystem.FrontierBodyCount];
        CelestialSystem.Evaluate( system, tick, 1, bodies, campaign: true );
        var star = bodies[0].Center.ToVector2( );
        float reach = OrreryReach;
        var at = GalaxyChart.Current.Stars[system];
        for ( int body = 1; body <= worlds.Length; ++body ) {
            var offset = bodies[body].Center.ToVector2( ) - star;
            worlds[body - 1] = ChartPoint( layout, at + new Vector3( offset.X * reach, 0, offset.Y * reach ), frontier, chart ).At;
        }
    }

    // Map units per board unit in the zoomed-in orrery: a star's belt lands a twentieth of the chart out.
    private const float OrreryReach = .05f / CelestialSystem.BeltAxis;

    internal static void GalaxyOrreryPixels( int system, int tick, int width, int height, GalaxyView chart, Span<Vector2> worlds ) {
        float scale = HudCanvas.ScaleFor( width, height );
        OrreryWorlds( new( width / scale, height / scale ), system, tick, true, chart, worlds );
        for ( int i = 0; i < worlds.Length; ++i ) worlds[i] *= scale;
    }

    // How far along a flight between the stars is at this campaign tick.
    internal static float TransitProgress( FleetTransit flight, int tick ) =>
        flight.Arrival <= flight.Departure ? 1 : Math.Clamp( (float)(tick - flight.Departure) / (flight.Arrival - flight.Departure), 0, 1 );

    // A flight's place on the chart: along the straight line between its stars, in three dimensions.
    private static Vector2 TransitPoint( Layout layout, int source, int destination, float progress, bool frontier, GalaxyView chart ) {
        var stars = GalaxyChart.Current.Stars;
        return ChartPoint( layout, Vector3.Lerp( stars[source], stars[destination], Math.Clamp( progress, 0, 1 ) ), frontier, chart ).At;
    }

    // The screen pixel of a flight's marker, for hit tests and checks.
    internal static Vector2 GalaxyTransitPixel( FleetTransit flight, int tick, int width, int height, GalaxyView chart = default ) {
        float scale = HudCanvas.ScaleFor( width, height );
        return TransitPoint( new( width / scale, height / scale ), flight.Source, flight.Destination, TransitProgress( flight, tick ), true, chart ) * scale;
    }

    private static Vector4 GalaxyBadge( Vector2 center ) => new( center.X + 12, center.Y - 10, 40, 21 );

    private static Vector4 RouteButton( Vector4 panel, int index ) =>
        new( panel.X + 9 + (index % 2) * ((panel.Z - 13) / 2), panel.Y + 103 + 25 * (index / 2), (panel.Z - 24) / 2, 21 );

    private void DrawGalaxyRoute( Layout layout, GalaxyRoute route, FleetSimulation? colony ) {
        var panel = RouteArea( layout );
        float x = panel.X, y = panel.Y, w = panel.Z;
        _canvas.Overlay = 2;
        PanelAt( x, y, w, panel.W, SpaceDraw.Cyan );
        Icon( HudIcon.Chart, x + 10, y + 8, 16, SpaceDraw.Cyan );
        string destination = route.Destination == 0 ? "SOL" : CelestialSystem.Systems[route.Destination];
        string source = route.Source == 0 ? "SOL" : CelestialSystem.Systems[route.Source];
        _canvas.FitText( route.RallyCrew ? $"FIRST CROSSING / {destination}" : destination, x + 33, y + 10, w - 45, 1.5f, White );
        string summary = colony is not null && route.Source == route.Destination
            ? $"FACTION STORES / {colony.Ore} ORE   {colony.Energy} ENERGY   {colony.Science} SCI"
            : $"FROM {source} / {route.Selected} HULLS SELECTED";
        _canvas.FitText( summary, x + 10, y + 32, w - 20, .95f, Label );
        if ( route.InTransit ) {
            _canvas.FitText( route.Status, x + 10, y + 52, w - 20, 1, Label );
            Progress( new( x + 10, y + 74 ), w - 20, route.Progress, SpaceDraw.Cyan );
        } else {
            _canvas.FitText( route.Quote ?? "LOCAL SYSTEM", x + 10, y + 50, w - 20, 1, EnergyTint );
            _canvas.WrapText( route.Block ?? "READY TO DEPART", x + 10, y + 68, w - 20, 22, 1, route.Block is null ? SpaceDraw.Cyan : Label );
            if ( route.Readiness is { } readiness ) _canvas.FitText( readiness, x + 10, y + 91, w - 20, .86f, Label );
            for ( int i = 0; i < 4; ++i ) {
                var button = RouteButton( panel, i );
                var action = RouteAction( route, i );
                GalaxyButton( button.X, button.Y, button.Z, action, route.RallyCrew, action != GalaxyAction.Move || route.Block is null );
            }
        }
        _canvas.Overlay = 0;
    }

    private void GalaxyButton( float x, float y, float width, GalaxyAction action, bool rallyCrew, bool enabled ) {
        var (icon, label, narrow) = action switch {
            GalaxyAction.FindScout => rallyCrew ? (HudIcon.Crew, "RALLY CREW", "CREW" ) : (HudIcon.Crew, "FIND SCOUT", "SCOUT"),
            GalaxyAction.Move => rallyCrew ? (HudIcon.Launch, "LAUNCH EXPEDITION", "LAUNCH") : (HudIcon.Launch, "MOVE FLEET", "MOVE"),
            GalaxyAction.Survey => (HudIcon.Science, "SURVEY", "SURVEY"),
            GalaxyAction.FusionResearch => (HudIcon.Science, "CROSSING RESEARCH", "RESEARCH"),
            GalaxyAction.View => (HudIcon.Chart, "VIEW SYSTEM", "VIEW"),
            _ => (HudIcon.Ship, "", "")
        };
        if ( label.Length == 0 ) return;
        IconButton( x, y, width, icon, _canvas.TextWidth( label.Length, 1 ) <= width - 22 ? label : narrow,
            enabled: enabled, active: enabled && action == GalaxyAction.Move );
    }

    private static GalaxyAction RouteAction( GalaxyRoute route, int index ) => index switch {
        0 => GalaxyAction.View,
        1 => GalaxyAction.FindScout,
        2 when route.Destination != route.Source => GalaxyAction.Move,
        3 when route.CanSurvey => GalaxyAction.Survey,
        3 when route.FusionResearch => GalaxyAction.FusionResearch,
        _ => GalaxyAction.None
    };

    internal static GalaxyHit HitGalaxy( Vector2 pixel, int width, int height, bool frontier, ReadOnlySpan<int> hulls, GalaxyRoute route, FleetSimulation? roster = null, int rosterPage = 0, GalaxyView chart = default ) {
        if ( width < 350 || height < 240 ) return default;
        float scale = HudCanvas.ScaleFor( width, height );
        var layout = new Layout( width / scale, height / scale );
        var p = pixel / scale;
        var clock = HitClock( layout, p ).Action;
        if ( clock != HudAction.None ) return new( clock switch {
            HudAction.Galaxy => GalaxyAction.Return, HudAction.Pause => GalaxyAction.Pause,
            HudAction.Slower => GalaxyAction.Slower, _ => GalaxyAction.Faster
        } );
        var rosterArea = RosterArea( layout );
        if ( roster is not null && Contains( p, rosterArea.X, rosterArea.Y, rosterArea.Z, rosterArea.W ) )
            return HitGalaxyRoster( layout, p, roster, rosterPage );
        var details = GalaxyDetailsArea( layout );
        if ( roster is not null && route.Selected > 0 && layout.Width >= 820 &&
             Contains( p, details.X, details.Y, details.Z, details.W ) ) return default;
        if ( frontier ) {
            var panel = RouteArea( layout );
            if ( Contains( p, panel.X, panel.Y, panel.Z, panel.W ) ) {
                if ( !route.InTransit ) {
                    for ( int index = 0; index < 4; ++index ) {
                        var button = RouteButton( panel, index );
                        if ( !Contains( p, button.X, button.Y, button.Z, button.W ) ) continue;
                        var action = RouteAction( route, index );
                        return action == GalaxyAction.Move && route.Block is not null ? default : new( action );
                    }
                }
                return default;
            }
        }
        if ( frontier ) {
            for ( int i = 0; i < hulls.Length; ++i ) {
                var badge = GalaxyBadge( GalaxyNode( layout, i, frontier, chart ) );
                if ( hulls[i] > 0 && Contains( p, badge.X, badge.Y, badge.Z, badge.W ) ) return new( GalaxyAction.Fleet, i );
            }
        }
        int closest = -1;
        float distance = float.PositiveInfinity;
        for ( int i = 0; i < CelestialSystem.SystemCount; ++i ) {
            var center = GalaxyNode( layout, i, frontier, chart );
            if ( !InsideChart( layout, frontier, center ) ) continue;
            float candidate = Vector2.DistanceSquared( p, center );
            float reach = i == route.Destination ? 14 : 10;
            if ( candidate <= reach * reach && candidate < distance ) { closest = i; distance = candidate; }
        }
        if ( closest >= 0 ) return new( GalaxyAction.Star, closest );
        return default;
    }
}
