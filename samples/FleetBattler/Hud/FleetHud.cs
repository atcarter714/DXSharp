using System.Numerics;
using DXSharp.Graphics;

namespace FleetBattler;

internal enum PlanetAction { None, Survey, Mine, Lab, Research, Yard, Industry, CancelSurvey, Orbit, Inspect, Depot, Drive, Close, Construction, Flyby }
internal readonly record struct BodyMenu( Vector2 Pixel, int Body );
internal enum HudAction { None, Panel, Pause, Speed, Slower, Galaxy, Wing, Squad, Planet, Context, Command, OpenYard, CloseYard, BuildShip, CancelShip, BuildSite, CancelSite, MergeFleets, SplitFleets, ToggleBuildCatalog, Stance, ShipService, CycleModule, ResearchPage, BuildLayer, Colonize, CancelColony, DesignHull, ScrollFleet, Briefing, ShipDetails, ExpeditionRoute, ResearchDetails, UpgradeSite, ResearchStart, YardPage, Climate, Navigate, ToggleLayer, TransitObjective, ExpandFleet, SelectShip, ToggleOutliner, FilterOutliner, ToggleColonyView, Rations, FoodRoute, EndFoodRoute, Exchange, TradePact, Mediate, BackClaim, YardTab, Rescue, Automate, QuickOrder, ToggleFeed, LedgerView, DeskTrade, SitePower, Decision, CloseIntel }
internal readonly record struct HudHit( HudAction Action, int Index = 0 );

internal sealed partial class FleetHud {
    // The theme's colours by the names the panels use. Members rather than a static import, which the Windows Forms
    // Label and Panel types would make ambiguous in the app.
    private static readonly Vector4 Panel = HudTheme.Panel, Well = HudTheme.Well, Active = HudTheme.Active,
        Disabled = HudTheme.Disabled, Label = HudTheme.Label, White = HudTheme.White;
    private readonly HudCanvas _canvas = new( );
    // Every panel closed, for hit tests that pass none. Never changed.
    private static readonly HudPanels Closed = new( );
    private readonly SampledTexture2D _atlas, _icons;

    // atlas is the art the panels show; icons the icon sheet from HudSprites.Load. Both, and any artwork a draw passes in
    // place of the atlas, must come from the same HudTextures so one descriptor heap holds them.
    internal FleetHud( SampledTexture2D atlas, SampledTexture2D icons ) => (_atlas, _icons) = (atlas, icons);
    // A HUD with no textures, for laying out frames in tests; it can't Record.
    internal FleetHud( ) => (_atlas, _icons) = (null!, null!);
    internal HudCanvas Canvas => _canvas;

    internal void RecordWorldBodies( GraphicsCommandList commands, PipelineState pipeline, GpuResource upload, FleetSimulation fleet,
        ReadOnlySpan<Vector4> bodies, WorldPoint star, int width, int height, float interpolation, ViewAxes axes,
        float worldPerPixel, float depthPerPixel ) {
        _canvas.Begin( width, height );
        AddWorldBodies( fleet, bodies, star, width, height, interpolation, axes, worldPerPixel, depthPerPixel );
        HudRenderer.Draw( commands, pipeline, upload, _canvas, width, height, _atlas, _icons, HudRenderer.WorldSpritesOffset );
    }

    // A ship camera's sky, drawn first: the fixed stars and the Sun as a bright disc with a soft glow. stars hold a
    // pixel and a brightness each; sun is the Sun's pixel, its radius in pixels, and a negative W when it is out of view.
    internal void RecordFeedSky( GraphicsCommandList commands, PipelineState pipeline, GpuResource upload, int width, int height,
        ReadOnlySpan<Vector3> stars, Vector4 sun ) {
        _canvas.Begin( width, height );
        foreach ( var star in stars ) {
            float size = star.Z > .55f ? 2 : 1;
            _canvas.AddPixels( new( MathF.Floor( star.X ), MathF.Floor( star.Y ), size, size ),
                new( star.Z * .86f, star.Z * .9f, star.Z, 1 ), uint.MaxValue, uint.MaxValue, GlyphKind.Fill );
        }
        if ( sun.W >= 0 ) {
            // Equal depths keep the first glyph drawn, so the core goes down before the glow around it.
            float core = MathF.Max( sun.Z, 2.5f );
            ReadOnlySpan<(float Size, Vector4 Tint)> layers = [
                (core, new( 1, .97f, .86f, 1 )), (core * 1.9f + 2, new( .42f, .36f, .24f, 1 )), (core * 3.4f + 4, new( .13f, .11f, .08f, 1 ))
            ];
            foreach ( var (size, tint) in layers ) {
                float half = size / .73f;
                _canvas.AddPixels( new( sun.X - half, sun.Y - half, half * 2, half * 2 ), tint, 0, 0, GlyphKind.Disc );
            }
        }
        HudRenderer.Draw( commands, pipeline, upload, _canvas, width, height, _atlas, _icons );
    }

    // A ship camera's planets and moons, after the sky with depth cleared. order lists them nearest first, because the
    // sprites share one depth and the first drawn keeps a pixel; kmPerPixel is each disc's own scale, which a
    // perspective lens gives every body.
    internal void RecordFeedBodies( GraphicsCommandList commands, PipelineState pipeline, GpuResource upload, FleetSimulation fleet,
        ReadOnlySpan<Vector4> bodies, ReadOnlySpan<int> order, ReadOnlySpan<float> kmPerPixel, WorldPoint star, int width, int height,
        float interpolation, ViewAxes axes ) {
        _canvas.Begin( width, height );
        _canvas.DepthPerPixel = 0;
        _canvas.View = axes;
        foreach ( int i in order ) AddWorldBody( fleet, i, bodies[i], star, width, height, interpolation, axes, kmPerPixel[i] );
        HudRenderer.Draw( commands, pipeline, upload, _canvas, width, height, _atlas, _icons, HudRenderer.WorldSpritesOffset );
    }

    private void AddWorldBodies( FleetSimulation fleet, ReadOnlySpan<Vector4> bodies, WorldPoint star, int width, int height,
        float interpolation, ViewAxes axes, float worldPerPixel, float depthPerPixel ) {
        _canvas.DepthPerPixel = depthPerPixel;
        _canvas.View = axes;
        for ( int i = CelestialSystem.OuterBelt; i < bodies.Length; ++i )
            AddWorldBody( fleet, i, bodies[i], star, width, height, interpolation, axes, worldPerPixel );
    }

    private void AddWorldBody( FleetSimulation fleet, int i, Vector4 center, WorldPoint star, int width, int height,
        float interpolation, ViewAxes axes, float worldPerPixel ) {
        float unit = MathF.Max( center.Z, 2 ), radius = unit * 2.2f;
        if ( center.W is < 0 or > 1 || center.X + radius < 0 || center.X - radius > width ||
             center.Y + radius < 0 || center.Y - radius > height ) return;
        ref readonly var world = ref fleet.CatalogBody( i );
        var position = fleet.VisualBody( i, interpolation ).Center;
        float spin = fleet.BodySpin( i, interpolation, world.RotationHours );
        uint packedSpin = (uint)Math.Clamp( (spin / MathF.Tau + .5f) * 65535f, 0, 65535 ) << 7;
        // Pack the world-space ray to the Sun in the sphere shader's screen frame.
        var toStar = Vector3.Normalize( axes.Project( WorldPoint.Delta( star, position ) ) );
        uint light = (uint)Math.Clamp( (MathF.Atan2( -toStar.Y, toStar.X ) / MathF.Tau + .5f) * 65535f, 0, 65535 )
            | (uint)Math.Clamp( (toStar.Z * .5f + .5f) * 65535f, 0, 65535 ) << 16;
        var occluder = Vector3.Zero;
        uint occluderEighths = 0;
        if ( world.Parent > 0 ) {
            var parent = fleet.VisualBody( world.Parent, interpolation );
            float unitKm = unit * worldPerPixel;
            occluder = axes.Project( WorldPoint.Delta( parent.Center, position ) ) / unitKm;
            occluder.Y = -occluder.Y;
            occluderEighths = (uint)Math.Clamp( parent.Radius / unitKm * 8, 0, 511 );
        }
        _canvas.AddPixels( new( center.X - radius, center.Y - radius, radius * 2, radius * 2 ),
            new( occluder, center.W ), packedSpin | ((uint)SurfaceCatalog.BodySlot( fleet, i ) << 1) | occluderEighths << 23, light,
            GlyphKind.Body );
    }

    // Draws the flight HUD for one frame: frame says what is on screen, panels which panels are open.
    internal void Record( GraphicsCommandList commands, PipelineState pipeline, GpuResource upload, in FlightHudFrame frame, HudPanels panels,
        DepthTarget? sceneDepth = null ) {
        if ( frame.Width < 350 || frame.Height < 240 ) return;
        // Scene depth is finished. The overlay uses depth independently to order its panels and text.
        if ( sceneDepth is not null ) commands.ClearDepthStencil( sceneDepth );
        Compose( frame, panels );
        Submit( commands, pipeline, upload, frame.Width, frame.Height );
    }

    // Lays out the flight HUD for one frame on the canvas without touching the GPU, so tests can read what it drew.
    internal void Compose( in FlightHudFrame frame, HudPanels panels ) {
        var fleet = frame.Fleet;
        _calendar = fleet.FrontierProgression;
        _canvas.Begin( frame.Width, frame.Height );
        var layout = new Layout( frame.Width / _canvas.Scale, frame.Height / _canvas.Scale, panels );
        panels.FeedsShown = fleet.TrueScale && frame.Planet < 0 && frame.SelectionCount == 1 && frame.Selected.IsShip && fleet.Alive( frame.Selected.Ship );
        Span<char> text = stackalloc char[72];
        var siteTint = fleet.Contested || fleet.Owner == 1 ? SpaceDraw.Amber : fleet.Owner == 0 ? SpaceDraw.Cyan : Label;
        var site = fleet.Contested ? "CONTESTED" : fleet.Capturing == 0 ? "CYAN CAPTURING"
            : fleet.Capturing == 1 ? "AMBER CAPTURING" : fleet.Owner == 0 ? "CYAN CONTROL"
            : fleet.Owner == 1 ? "AMBER CONTROL" : "UNCLAIMED";

        PanelAt( 14, 12, layout.Width - 28, 41, SpaceDraw.Cyan );
        _canvas.FitText( fleet.SystemName, 23, 20, layout.ClockX - 32, 1.9f, White );
        text.TryWrite( $"ORE {fleet.Ore:D3}   SCI {fleet.Science:D3}", out int length );
        if ( !fleet.ChartOnly ) {
            if ( fleet.Frontier ) Wallet( fleet, 23, 38, food: true );
            else _canvas.Text( text[..length], 23, 39, 1.05f, Label );
        }
        ClockPanel( layout, frame.CampaignTick, frame.Speed, frame.Paused, "GALAXY", frame.Clock );
        if ( fleet.ChartOnly ) {
            for ( int i = 0; i < Math.Min( frame.Bodies.Length, CelestialSystem.OuterBelt ); ++i ) {
                var body = frame.Bodies[i];
                MapLabel( new( body.X, body.Y + body.Z ), fleet.BodyName( i ), layout, fleet, -1 );
            }
            ChartSummary( layout, fleet, frame.Planet );
            DrawMinorNotices( layout, frame.Notices, frame.NoticeNow );
            if ( frame.Briefing is { } chartBriefing ) DrawBriefing( layout, chartBriefing );
            return;
        }

        if ( HasOverlays( fleet ) ) DrawOverlayStrip( layout, panels.Layers );
        PanelAt( 14, 63, 157, layout.OutlinerHeight( fleet ), SpaceDraw.Cyan );
        _canvas.FitText( "FLEET OUTLINER", 23, 73, 112, 1, White );
        Button( 138, 64, 24, panels.OutlinerCollapsed ? "+" : "-", true );
        if ( !panels.OutlinerCollapsed ) {
            if ( fleet.Frontier ) {
                text.TryWrite( $"{fleet.CyanCount} OWN {fleet.AmberCount} FOES", out length );
                string filter = panels.OutlinerFilter switch { FleetFilter.Civilian => "CIV", FleetFilter.Naval => "NAVAL", _ => "ALL" };
                Button( 111, 85, 51, filter, true, panels.OutlinerFilter != FleetFilter.All );
                _canvas.FitText( text[..length], 23, 92, 86, .9f, Label );
            } else {
                text.TryWrite( $"{fleet.CyanCount} CYAN   {fleet.AmberCount} AMBER", out length );
                _canvas.FitText( text[..length], 23, 89, 139, 1.05f, Label );
            }
        }
        int offset = Math.Clamp( panels.FleetScroll, 0, layout.ScrollLimit( fleet ) );
        int skip = offset;
        int row = 0;
        foreach ( var entry in OutlinerRows( fleet, panels ) ) {
            if ( skip-- > 0 ) continue;
            if ( row >= layout.MaxRows( fleet ) ) break;
            int squad = entry.Squad;
            if ( entry.Ship == -2 ) {
                QuickOrderStrip( fleet, squad, 106 + row++ * 24 );
                continue;
            }
            if ( entry.Ship >= 0 ) {
                int ship = entry.Ship;
                float childTop = 106 + row++ * 24;
                bool chosen = ship < frame.SelectedShips.Length && frame.SelectedShips[ship];
                _canvas.Rect( 32, childTop, 123, 21, chosen ? Active : Well );
                if ( chosen ) _canvas.Rect( 32, childTop, 2, 21, SpaceDraw.Cyan );
                Art( HullArt( fleet.Role( squad ) ), 36, childTop, 24, 21 );
                _canvas.FitText( fleet.ShipName( ship ) ?? FleetSimulation.RoleName( fleet.Role( squad ) ), 64, childTop + 3, 78, .95f, chosen ? White : Label );
                DutyLine( fleet, new( squad, ship ), fleet.ArrivalForShip( ship ), frame.Speed, 64, childTop + 13, 78 );
                ReadinessGauges( fleet.Readiness( squad, ship ), 145, childTop + 2 );
                continue;
            }
            int alive = fleet.Frontier ? fleet.FleetStrength( squad ) : fleet.ShipCount( squad );
            var role = fleet.Role( squad );
            string shortRole = role is HullRole.Miner ? "MINER" : role is HullRole.Colony ? "COLONY" : FleetSimulation.RoleName( role );
            text.TryWrite( $"{squad + 1:D2} {shortRole} {alive:D2}", out length );
            if ( fleet.Frontier && alive > fleet.ShipCount( squad ) )
                text.TryWrite( $"FLEET {fleet.FleetId( squad ):D2} / {alive} HULLS", out length );
            if ( fleet.Frontier && FleetOutlinerName( fleet, squad ) is { } fleetName )
                length = CopyStatus( fleetName, text );
            bool active = frame.SelectionCount != 0 && frame.Selected.Squad == squad;
            if ( !frame.SelectedShips.IsEmpty ) {
                for ( int member = 0; member < fleet.SquadCount; ++member )
                    if ( (member == squad || fleet.Frontier && fleet.FleetId( member ) == fleet.FleetId( squad )) &&
                         fleet.AnySelectedInSquad( member, frame.SelectedShips ) ) { active = true; break; }
            }
            float rowTop = 106 + row++ * 24;
            if ( fleet.Frontier ) {
                _canvas.Rect( 23, rowTop, 132, 21, active ? Active : Well );
                Art( HullArt( fleet.Role( squad ) ), 23, rowTop, 30, 21 );
                if ( active ) _canvas.Rect( 23, rowTop, 2, 21, SpaceDraw.Cyan );
                _canvas.FitText( text[..length], 58, rowTop + 3, 66, .95f, active ? White : Label );
                DutyLine( fleet, new( squad ), fleet.ArrivalForFleet( squad ), frame.Speed, 58, rowTop + 13, 66 );
                ReadinessGauges( fleet.Readiness( squad ), 127, rowTop + 2 );
                if ( alive > 1 ) Button( 137, rowTop, 18, panels.ExpandedFleets.Contains( fleet.FleetId( squad ) ) ? "-" : "+", true );
            } else Button( 23, rowTop, 139, text[..length], alive != 0, active );
        }
        if ( !panels.OutlinerCollapsed && row == 0 )
            _canvas.Text( "NO MATCHING FLEETS", 23, 115, .95f, Label );

        if ( layout.ScrollLimit( fleet ) > 0 ) {
            var track = layout.FleetTrack( fleet );
            _canvas.Rect( track.X, track.Y, track.Z, track.W, Well );
            float thumb = track.W * layout.MaxRows( fleet ) / layout.OutlinerCount( fleet );
            _canvas.Rect( track.X, track.Y + (track.W - thumb) * offset / layout.ScrollLimit( fleet ), track.Z, thumb, SpaceDraw.Cyan );
        }

        if ( fleet.Frontier && layout.FleetControls( fleet ) + 21 < layout.Bottom ) {
            float top = layout.FleetControls( fleet );
            IconButton( 14, top, 76, HudIcon.Merge, "MERGE", fleet.CanMergeFleets( frame.SelectedShips ) );
            IconButton( 95, top, 76, HudIcon.Split, "SPLIT", fleet.CanSplitFleets( frame.SelectedShips ) );
        }
        if ( fleet.Frontier && frame.SelectionCount > 0 ) DrawFleetOrders( layout, fleet, frame.SelectedShips );
        if ( fleet.Frontier && frame.SelectionCount > 1 )
            GroupFlightCard( layout, fleet, frame.SelectedShips, frame.SelectionCount, frame.Speed );
        else if ( fleet.Frontier && frame.SurveyUnit is { } navigator )
            FlightCard( layout, fleet, navigator, frame.Speed );
        if ( panels.Decisions.Count > 0 ) DrawDecisions( layout, fleet, panels.Decisions );
        float right = layout.Right;
        PanelAt( right, 63, 171, 76, siteTint );
        if ( fleet.Frontier ) site = fleet.PirateControlledBody >= 0 ? "PIRATE BLOCKADE" : fleet.ExpeditionArrived ? fleet.ReceiverSecured ? "RECEIVER SECURED" : "RESTORE THE RECEIVER" : !fleet.Established ? "NO SOL PRESENCE" : fleet.Recovering ? "REBUILD THE FLEET" : fleet.ActiveRaids == 0 ? "SURVEY THE FRONTIER" : fleet.PirateControlledBody >= 0 ? "PIRATES RAIDING TRADE" : fleet.AmberCount > 0 ? "RAID IN PROGRESS" : "RAIDERS CLEARED";
        _canvas.Text( fleet.Frontier ? "FRONTIER" : "MINING RELAY", right + 9, 72, 1.35f, White );
        if ( fleet.BlockadedSites > 0 )
            _canvas.FitText( fleet.BlockadedSites == 1 ? $"BLOCKADE / {fleet.BodyName( fleet.PirateControlledBody )}" : $"{fleet.BlockadedSites} WORLDS BLOCKADED",
                right + 9, 89, 153, 1.1f, SpaceDraw.Amber );
        else _canvas.Text( site, right + 9, 89, 1.1f, siteTint );
        float fraction = fleet.CaptureTicks > 0 ? (float)fleet.CaptureTicks / FleetSimulation.CaptureDuration
            : fleet.Owner >= 0 ? 1 : 0;
        _canvas.Rect( right + 9, 108, 153, 2, Well );
        if ( fraction > 0 ) _canvas.Rect( right + 9, 108, 153 * fraction, 2, siteTint );
        if ( fleet.BlockadedSites > 0 ) {
            string interval = fleet.FrontierProgression ? $"{TimeLeft( Pacing.Table.EconomyCycleTicks, frame.Speed ):c}" : "CYCLE";
            text.TryWrite( $"-{fleet.BlockadeOrePerCycle} ORE -{fleet.BlockadeEnergyPerCycle} EN / {interval}", out length );
        }
        else if ( fleet.FrontierProgression && fleet.RaidWarningTicks > Pacing.Ticks( 30 ) ) length = CopyStatus( "RAIDERS / ETA UNKNOWN", text );
        else if ( fleet.RaidWarningTicks > 0 ) text.TryWrite( $"INBOUND / {TimeLeft( fleet.RaidWarningTicks, frame.Speed )}", out length );
        else if ( fleet.PowerShortage ) text.TryWrite( $"BROWNOUT {fleet.WeeklyPowerBalance:0.##} EN/WK", out length );
        else if ( fleet.OreRoyalty > 0 ) text.TryWrite( $"CERES COMBINE / {fleet.OreRoyalty}% ORE LEVY", out length );
        else if ( fleet.Frontier ) text.TryWrite( $"NAVAL {fleet.NavalUsed}+{fleet.NavalReserved}/{fleet.NavalCapacity}", out length );
        else text.TryWrite( $"WINGS {fleet.WingsBuilt}/{FleetSimulation.WingGoal}  AMBER {fleet.AmberCount}", out length );
        _canvas.FitText( text[..length], right + 9, 120, 153, 1.05f, fleet.BlockadedSites > 0 || fleet.PowerShortage ? SpaceDraw.Amber : Label );

        // Label the most important frame.Bodies first and drop any label that would overlap one already placed,
        // so the crowded inner system at full zoom shows the planets instead of a pile of names.
        bool names = !HasOverlays( fleet ) || (panels.Layers & HudLayers.Names) != 0;
        bool production = HasOverlays( fleet ) && (panels.Layers & HudLayers.Output) != 0;
        Span<int> productionOwner = stackalloc int[frame.Bodies.Length];
        Span<bool> pinnedMoons = stackalloc bool[frame.Bodies.Length];
        Span<BodyOutput> mapOutput = stackalloc BodyOutput[frame.Bodies.Length];
        Span<bool> includesMoons = stackalloc bool[frame.Bodies.Length];
        ResolveMapBodies( frame, _canvas.Scale, productionOwner, pinnedMoons );
        if ( production ) {
            for ( int body = 0; body < mapOutput.Length; ++body ) mapOutput[body] = fleet.OutputAt( body );
            CombineMapProduction( productionOwner, mapOutput, includesMoons );
        }
        Span<int> order = stackalloc int[frame.Bodies.Length];
        int ordered = 0;
        for ( int rank = 0; rank <= (fleet.TrueScale ? 4 : 0); ++rank )
            for ( int i = 0; i < order.Length; ++i )
                if ( !fleet.TrueScale || LabelRank( fleet, i, frame.Planet ) == rank ) order[ordered++] = i;
        foreach ( int i in order ) {
            if ( productionOwner[i] != i || fleet.TrueScale && frame.Bodies[i].W is < 0 or > 1 ) continue;
            var body = frame.Bodies[i] / _canvas.Scale;
            // A planet whose moons have folded into it at this zoom, with work of theirs folded in too, is named as the
            // sub-system its readout and tiles now sum.
            var name = fleet.TrueScale && FoldsWorkingMoons( fleet, frame, productionOwner, i ) ? $"{fleet.BodyName( i )} SYSTEM" : fleet.BodyName( i );
            float textWidth = _canvas.TextWidth( name.Length, 1 );
            float x = body.X - textWidth / 2, y = body.Y + body.Z + 9;
            bool pinned = pinnedMoons[i];
            // A fast moon's name and marker go round with it, since they are the only way to find and pick a body a few
            // pixels across; its yield readout stays put beside its planet, where it can be read at any warp.
            float readX = x, readY = y;
            if ( pinned ) {
                int host = fleet.CatalogBody( i ).Parent;
                var parent = frame.Bodies[host] / _canvas.Scale;
                int satelliteRow = 0;
                for ( int moon = host + 1; moon < i; ++moon )
                    if ( pinnedMoons[moon] && fleet.CatalogBody( moon ).Parent == host ) ++satelliteRow;
                float orbitPixels = (float)(fleet.Physical.Ephemeris.Orbits[i].Apoapse / (frame.WorldPerPixel * _canvas.Scale));
                float edge = MathF.Max( MathF.Min( orbitPixels, 116 ), MathF.Max( parent.Z,
                    _canvas.TextWidth( fleet.BodyName( host ).Length, 1 ) / 2 ) ) + 12;
                readY = parent.Y + 6 + 26 * satelliteRow;
                readX = parent.X + edge;
                if ( parent.X > layout.Width * .62f )
                    readX = parent.X - edge - textWidth;
                MoonMarker( body.X, body.Y, MathF.Max( body.Z, 2 ) + 3, i == frame.Planet ? SpaceDraw.Cyan : Label );
            }
            var labelBox = new Vector4( x - 4, y - 3, textWidth + 8, 7 * _canvas.GlyphPitch( 1 ) / _canvas.Scale + 6 );
            if ( x < 0 || x + textWidth > layout.Width || y < 3 || y > layout.Bottom - 12 ||
                layout.BlocksMapLabel( labelBox, fleet, frame.Planet, frame.SelectionCount != 0, panels.ShipDetails,
                    frame.SurveyUnit is not null ) ) continue;
            if ( !names ) {
                // With names hidden the readout takes the name's place under the world.
                if ( production && i > 0 )
                    ProductionReadout( readX + textWidth / 2, readY - 3, mapOutput[i], includesMoons[i], layout, fleet, frame.Planet,
                        frame.SelectionCount != 0, panels.ShipDetails, frame.SurveyUnit is not null );
                continue;
            }
            bool crowded = !_canvas.PlaceLabel( labelBox );
            if ( !crowded ) {
                if ( !frame.BodyLabels.IsEmpty ) frame.BodyLabels[i] = labelBox * _canvas.Scale;
                _canvas.Rect( labelBox.X, labelBox.Y, labelBox.Z, labelBox.W, Panel, 1 );
                _canvas.Text( name, x, y, 1, i == frame.Planet ? SpaceDraw.Cyan : i == 0 ? SpaceDraw.Amber : Label );
            }
            if ( i > 0 ) {
                bool blockade = !crowded && fleet.IsPirateControlled( i );
                if ( blockade ) _canvas.FitText( "BLOCKADE", x, y + 14, textWidth + 8, .85f, SpaceDraw.Amber );
                if ( production && (pinned || !crowded) )
                    ProductionReadout( readX + textWidth / 2, pinned ? readY - 3 : labelBox.Y + labelBox.W + (blockade ? 12 : 1), mapOutput[i], includesMoons[i], layout, fleet,
                        frame.Planet, frame.SelectionCount != 0, panels.ShipDetails, frame.SurveyUnit is not null );
                // At true scale the tiles and readouts say what a world has; the old corner squares only crowd it.
                if ( pinned || fleet.TrueScale ) continue;
                var status = fleet.Planet( i );
                if ( status.MineRemaining >= 0 ) FacilityMarker( body.X - body.Z - 6, body.Y - 4, status.MineRemaining, SpaceDraw.Amber );
                if ( status.LabRemaining >= 0 ) FacilityMarker( body.X + body.Z + 1, body.Y - 4, status.LabRemaining, SpaceDraw.Cyan );
            }
        }

        if ( HasOverlays( fleet ) ) {
            DrawContactPath( layout, frame );
            if ( (panels.Layers & HudLayers.Traffic) != 0 ) DrawHauls( layout, frame, panels );
            if ( (panels.Layers & HudLayers.Contacts) != 0 ) DrawContacts( layout, frame, panels );
        }

        if ( frame.WaitingDestination is { W: >= 0 and <= 1 } destination ) {
            destination /= _canvas.Scale;
            // Mark the body's actual position. At close zoom put the icon off the visible limb.
            var icon = new Vector2( destination.X, destination.Y - MathF.Max( 8, destination.Z ) - 12 );
            if ( icon.X >= 12 && icon.X <= layout.Width - 12 && icon.Y > 57 && icon.Y < layout.Bottom - 12 &&
                 !layout.BlocksMapLabel( new( icon.X - 8, icon.Y - 8, 16, 18 ), fleet, frame.Planet, frame.SelectionCount != 0,
                     panels.ShipDetails, frame.SurveyUnit is not null ) ) {
                _canvas.Rect( icon.X - 8, icon.Y - 8, 16, 16, Panel, 1 );
                Icon( HudIcon.Pause, icon.X - 5, icon.Y - 6, 10, EnergyTint );
                _canvas.Rect( icon.X - 2, icon.Y + 8, 4, 2, EnergyTint, 3 );
            }
        }

        if ( fleet.TrueScale ) {
            float nearest = 56;
            Vector2 anchor = default;
            for ( int i = 0; i < frame.KuiperLabels.Length; ++i ) {
                var candidate = frame.KuiperLabels[i] / _canvas.Scale;
                float distance = Vector2.DistanceSquared( candidate, new( layout.Width * 0.5f, 76 ) );
                if ( candidate.X < 175 || candidate.X > layout.Width - 185 || candidate.Y < 60 ||
                     candidate.Y > layout.Bottom - 13 || distance >= nearest * nearest ) continue;
                nearest = MathF.Sqrt( distance );
                anchor = frame.KuiperLabels[i];
            }
            if ( anchor != default ) MapLabel( anchor, "KUIPER BELT", layout, fleet, frame.Planet );
        }

        if ( frame.Beacon is { } beaconPixel ) {
            var p = beaconPixel / _canvas.Scale;
            if ( p.X >= 30 && p.X <= layout.Width - 30 && p.Y > 16 && p.Y < layout.Bottom - 15 && !layout.Blocks( p, fleet, frame.Planet ) ) {
                _canvas.Rect( p.X - 22, p.Y + 6, 44, 12, Panel, 1 );
                _canvas.Text( "RELAY", p.X - _canvas.TextWidth( 5, 1 ) / 2, p.Y + 9, 1, siteTint );
            }
        }

        if ( frame.Yard is { } yardPixel ) MapLabel( yardPixel, "YARD", layout, fleet, frame.Planet );
        if ( frame.Planet >= 0 && layout.PlanetVisible ) {
            if ( fleet.Frontier ) InspectPlanet( layout, fleet, frame.Planet, frame.SurveyUnit, frame.SelectedShips, frame.Speed, panels.BuildCatalog, panels.CatalogLayer, panels.ColonyView );
            else PlanetPanel( fleet, frame.Planet, right, frame.SurveyUnit );
        }
        else if ( layout.PlanetVisible && (frame.InspectedHaul is not null || frame.Intel is not null) ) {
            PanelAt( right, 147, 171, 91, SpaceDraw.Cyan );
            _canvas.Text( "INTEL", right + 9, 156, 1.35f, White );
            Button( right + 130, 151, 31, "X", true );
            if ( frame.InspectedHaul is { } inspected ) {
                bool hasFlightPlan = MapContacts.FilesFlightPlan( fleet, inspected );
                _canvas.FitText( fleet.FactionName( inspected.Operator ), right + 9, 174, 153, 1.1f, Label );
                _canvas.FitText( hasFlightPlan ? $"FILED / {fleet.BodyName( inspected.Origin )} TO {fleet.BodyName( inspected.Destination )}"
                        : IntelDestination( fleet, frame.Intel ), right + 9, 189, 153, .9f, SpaceDraw.Cyan );
                _canvas.FitText( $"HDG {inspected.Course:000} / {inspected.Speed:0.0} KM/S", right + 9, 203, 153, .9f, Label );
                if ( hasFlightPlan ) _canvas.FitText( $"CARGO / {inspected.Load.Units} {inspected.Load.Cargo}", right + 9, 217, 153, .9f, Label );
            } else if ( frame.Intel is { } observed ) {
                _canvas.FitText( $"{fleet.FactionName( observed.Faction )} / {observed.Ships} CONTACTS", right + 9, 174, 153, 1.1f, Label );
                _canvas.FitText( IntelDestination( fleet, observed ), right + 9, 189, 153, .9f, SpaceDraw.Cyan );
                _canvas.FitText( $"HDG {observed.Course:000} / {observed.Speed:0.0} KM/S", right + 9, 203, 153, .9f, Label );
                _canvas.Text( "ESTIMATED COAST TRACK", right + 9, 217, .9f, Label );
            }
        }
        else if ( layout.PlanetVisible ) {
            PanelAt( right, 147, 171, 91, SpaceDraw.Cyan );
            _canvas.Text( "SELECTION", right + 9, 156, 1.35f, White );
            if ( frame.SelectionCount == 0 ) text.TryWrite( $"NO SHIPS SELECTED", out length );
            else if ( frame.Selected.IsShip ) {
                if ( fleet.ShipName( frame.Selected.Ship ) is { } name ) length = CopyStatus( name, text );
                else text.TryWrite( $"SHIP {frame.Selected.Ship + 1:D2}  HULL {fleet.Hull( frame.Selected.Ship )}/{FleetSimulation.MaxHull( fleet.Role( frame.Selected.Squad ) )}", out length );
            }
            else if ( frame.SurveyUnit is { } unit ) text.TryWrite( $"SQUAD {unit.Squad + 1:D2}  {fleet.ShipCount( unit.Squad )} SHIPS", out length );
            else text.TryWrite( $"{(frame.SelectionCount < 0 ? fleet.ShipCount( frame.Selected.Squad ) : frame.SelectionCount)} SHIPS SELECTED", out length );
            _canvas.Text( text[..length], right + 9, 174, 1.1f, Label );
            if ( frame.SelectionCount > 1 )
                _canvas.FitText( ArrivalCaption( fleet.ArrivalForSelection( frame.SelectedShips ), fleet, frame.Speed, destination: true ),
                    right + 9, 192, 153, 1, SpaceDraw.Cyan );
            else if ( frame.SelectionCount != 0 ) {
                var plan = fleet.Plan( frame.Selected );
                if ( fleet.FuelRecipient( frame.Selected ) is >= 0 and var recipient )
                    text.TryWrite( $"FUEL / {fleet.ShipName( recipient ) ?? $"SHIP {recipient + 1:D2}"}", out length );
                else if ( plan.Body >= 0 && fleet.Frontier )
                    length = CopyStatus( ArrivalCaption( frame.Selected.IsShip ? fleet.ArrivalForShip( frame.Selected.Ship )
                        : fleet.ArrivalForFleet( frame.Selected.Squad ), fleet, frame.Speed ), text );
                else if ( plan.Body >= 0 ) text.TryWrite( $"ORBIT {fleet.BodyName( plan.Body )}", out length );
                else if ( plan.Target >= 0 ) text.TryWrite( $"ATTACK SHIP {plan.Target + 1:D2}", out length );
                else length = CopyStatus( plan.Order == FlightOrder.Move ? "MOVING TO WAYPOINT" : fleet.Frontier ? "PARKED IN ORBIT" : "HOLDING POSITION", text );
                _canvas.FitText( text[..length], right + 9, 192, 153, 1.05f, SpaceDraw.Cyan );
            }
            if ( frame.SelectionCount == 1 && frame.SurveyUnit is { } lead && fleet.Propellant( lead ) is { } fuel ) {
                text.TryWrite( $"PROP {fuel.Fraction:P0} / {fuel.DeltaV:F1} KM/S LEFT", out length );
                _canvas.FitText( text[..length], right + 9, 213, 153, 1, fuel.Fraction < .2f ? EnergyTint : Label );
                Progress( new( right + 9, 228 ), 153, fuel.Fraction, fuel.Fraction < .2f ? EnergyTint : SpaceDraw.Cyan );
            } else if ( fleet.Frontier && frame.SelectionCount == 1 && frame.Selected.IsShip && FleetSimulation.IsWarship( fleet.Role( frame.Selected.Squad ) ) ) {
                text.TryWrite( $"SHD {fleet.Shield( frame.Selected.Ship )}  ARM {fleet.Armor( frame.Selected.Ship )}", out length );
                _canvas.Text( text[..length], right + 9, 213, 1, Label );
            } else _canvas.Text( fleet.Frontier ? "F2 RENAME / RIGHT CLICK" : "RIGHT CLICK BODY", right + 9, 213, 1, Label );
            if ( fleet.Frontier && frame.SelectionCount > 0 ) {
                Button( right + 96, 151, 66, panels.ShipDetails ? "CLOSE" : "DETAILS", true );
                if ( panels.ShipDetails ) SelectionDetails( layout, fleet, frame.SelectedShips, frame.Selected, frame.Speed );
            }
        }

        if ( panels.FeedsShown ) DrawLocalSensors( layout, fleet, frame.Selected.Ship );

        if ( layout.YardVisible && !fleet.Frontier ) YardPanel( fleet, right, layout.Bottom - 71, frame.Speed );

        if ( frame.Drag is { } box ) {
            box /= _canvas.Scale;
            float w = box.Z - box.X, h = box.W - box.Y;
            _canvas.Rect( box.X, box.Y, w, 1, SpaceDraw.Cyan );
            _canvas.Rect( box.X, box.W, w, 1, SpaceDraw.Cyan );
            _canvas.Rect( box.X, box.Y, 1, h, SpaceDraw.Cyan );
            _canvas.Rect( box.Z, box.Y, 1, h, SpaceDraw.Cyan );
        }

        PanelAt( 14, layout.Bottom, layout.Width - 28, 50, SpaceDraw.Cyan );
        int routeTicks = frame.SelectionCount > 0 && fleet.Frontier && frame.SurveyUnit is not null ? fleet.ScheduledArrivalTicks( frame.Selected ) : 0;
        var phase = frame.SelectionCount > 0 && frame.SurveyUnit is not null ? fleet.RoutePhase( frame.Selected ) : NavigationPhase.Parked;
        int departure = phase == NavigationPhase.Window ? fleet.DepartureTicks( frame.Selected ) : 0;
        string? flightStatus = fleet.Frontier && frame.SelectionCount > 1 ? ArrivalCaption( fleet.ArrivalForSelection( frame.SelectedShips ), fleet, frame.Speed, destination: true )
            : phase == NavigationPhase.Stranded ? fleet.StrandedStatus( frame.Selected )
            : departure > 0 && routeTicks > 0 ? $"DEPART IN {TimeLeft( departure, frame.Speed )} / ARRIVAL IN {TimeLeft( routeTicks, frame.Speed )}"
            : departure > 0 ? $"DEPART IN {TimeLeft( departure, frame.Speed )}"
            : routeTicks > 0 ? $"{PhaseName( phase )} / ETA {TimeLeft( routeTicks, frame.Speed )}"
            : phase != NavigationPhase.Parked ? PhaseName( phase ) : null;
        string instruction = fleet.Recovering ? "FLEET LOST / REBUILD AT HOMEWORLD OR A YARD"
            : flightStatus ?? (fleet.Frontier ? fleet.Objective
            : fleet.Lost ? "DEFEAT / CYAN FLEET LOST"
            : fleet.Won ? fleet.AmberCount == 0 ? "VICTORY / AMBER DEFEATED" : "VICTORY / WING GOAL MET"
            : fleet.InBattle ? "ENGAGEMENT / RIGHT CLICK HOSTILE TO ATTACK"
            : frame.SelectionCount != 0 && fleet.Orbiting( frame.Selected ) ? "ORBIT ORDER ACTIVE"
            : frame.OreShort && fleet.Ore < fleet.CurrentWingCost ? "NEED ORE TO QUEUE A WING"
            : fleet.Owner == 0 ? "HOLD THE RELAY TO MINE ORE" : "CAPTURE THE RELAY OR DEFEAT AMBER");
        float instructionScale = layout.Width < 530 ? 1 : 1.16f;
        bool navigating = frame.NavigatorView is not null && Navigator( layout ) is not null;
        float instructionRight = navigating ? Navigator( layout )!.Value.X - 8 : layout.Width - 136;
        if ( !layout.PlanetVisible && frame.InspectedHaul is { } haul ) {
            string operatorName = fleet.FactionName( haul.Operator ).ToUpperInvariant( );
            bool filed = MapContacts.FilesFlightPlan( fleet, haul );
            instruction = filed
                ? $"INTEL / {operatorName} / FILED {fleet.BodyName( haul.Origin )} TO {fleet.BodyName( haul.Destination )}"
                : $"INTEL / {operatorName} / EST. TRACK / DESTINATION UNKNOWN";
            string cargo = filed ? $" / {haul.Load.Units} {haul.Load.Cargo.ToString().ToUpperInvariant()}" : "";
            _canvas.FitText( $"HDG {haul.Course:000} DEG / {haul.Speed:0.0} KM/S{cargo}", 23, layout.Bottom + 31,
                instructionRight - 23, 1, Label );
        } else if ( !layout.PlanetVisible && frame.Intel is { } intel ) {
            instruction = $"INTEL / {fleet.FactionName( intel.Faction )} / {intel.Ships} CONTACTS";
            string inferredDestination = IntelDestination( fleet, intel );
            _canvas.FitText( $"HDG {intel.Course:000} DEG / {intel.Speed:0.0} KM/S / {inferredDestination}",
                23, layout.Bottom + 31, instructionRight - 23, 1, Label );
        } else _canvas.FitText( navigating ? "F FOLLOW  /  SHIFT F SHIP VIEW  /  MID PAN  /  HOME RESET  /  END SYSTEM"
            : fleet.Frontier && layout.Width >= 650 ? "J MERGE  /  SHIFT J SPLIT  /  MID PAN  /  HOME RESET  /  END SYSTEM"
            : layout.Width >= 585 ? "MID PAN  /  SHIFT MID TILT  /  F FOCUS  /  HOME RESET"
            : "DRAG SELECT  /  RIGHT CLICK ORDER", 23, layout.Bottom + 31, instructionRight - 23, 1, Label );
        _canvas.FitText( instruction, 23, layout.Bottom + 9, instructionRight - 23, instructionScale,
            fleet.Won ? SpaceDraw.Cyan : fleet.Lost ? SpaceDraw.Amber : White );
        Button( layout.Width - 127, layout.Bottom + 14, 104, fleet.IsSol ? "EXPEDITION" : fleet.Frontier ? "ORDERS" : "QUEUE WING", fleet.Frontier || fleet.CanBuildWing );
        if ( navigating ) DrawNavigator( layout, fleet, frame.NavigatorView!.Value );
        if ( fleet.Frontier ) CommandPanel( layout, fleet, panels.CommandTab, panels.Dispatch, frame.Speed, panels.ResearchBranch, panels.LedgerView );
        if ( fleet.Frontier ) OperationsFeedback( layout, frame );
        if ( panels.YardInspector >= 0 && fleet.CanOpenYard( panels.YardInspector ) ) DrawShipyard( layout, fleet, panels.YardInspector, frame.Speed, panels.YardPage, panels.YardMilitary );
        if ( frame.HostileAlert is not null ) {
            float alertWidth = MathF.Min( layout.Width - 28, 318 ), x = (layout.Width - alertWidth) / 2;
            float y = layout.Bottom - 56;
            PanelAt( x, y, alertWidth, 48, SpaceDraw.Amber );
            _canvas.Text( "HOSTILE CONTACT", x + 9, y + 8, 1.28f, SpaceDraw.Amber );
            int characters = (int)((alertWidth - 18) / _canvas.TextWidth( 1, 1.05f ));
            _canvas.Text( frame.HostileAlert.AsSpan( 0, Math.Min( frame.HostileAlert.Length, characters ) ), x + 9, y + 29, 1.05f, White );
        }
        if ( panels.Menu is { } popup ) ContextPanel( layout, fleet, popup, frame.SurveyUnit, frame.SelectionCount != 0 );
        DrawMinorNotices( layout, frame.Notices, frame.NoticeNow );
        if ( panels.CommandTab == CommandTab.Fleet && frame.Designer is not null ) DrawDesigner( layout, fleet, frame.Designer, frame.Pointer );
        if ( HasOverlays( fleet ) && frame.Briefing is null ) DrawOverlayHint( layout, panels.Layers, frame.Pointer );
        if ( frame.Briefing is { } prompt ) DrawBriefing( layout, prompt );
    }

    private static int CopyStatus( ReadOnlySpan<char> status, Span<char> destination ) {
        status.CopyTo( destination );
        return status.Length;
    }

    // What an assigned survey is doing: flying out, or scanning, and on the campaign calendar which orbit it is on.
    private static string SurveyPhase( FleetSimulation fleet, int body, PlanetStatus status ) =>
        !fleet.SurveyWorking( body ) ? "EN ROUTE" : status.SurveyOrbits == 0 ? "SCANNING" : $"ORBIT {status.SurveyOrbit}/{status.SurveyOrbits}";

    private void PlanetPanel( FleetSimulation fleet, int planet, float right, FleetSelection? surveyUnit ) {
        PanelAt( right, 147, 171, planet == 0 ? 43 : 184, SpaceDraw.Cyan );
        _canvas.Text( fleet.BodyName( planet ), right + 9, 156, 1.35f, White );
        if ( planet == 0 ) {
            _canvas.Text( "STELLAR BODY", right + 9, 174, 1.05f, Label );
            return;
        }

        var status = fleet.Planet( planet );
        Span<char> line = stackalloc char[32];
        line.TryWrite( $"{(status.SurveyUnit is null ? "SURVEY" : SurveyPhase( fleet, planet, status ))} {(int)(status.SurveyProgress * 100)} PCT", out int length );
        if ( status.Surveyed && fleet.HasDeposit( planet ) )
            line.TryWrite( $"DEPOSIT / {fleet.DepositYield( planet )} ORE", out length );
        _canvas.Text( status.Surveyed && !fleet.HasDeposit( planet ) ? "SURVEY COMPLETE" : line[..length], right + 9, 174, 1.1f, status.Surveyed ? SpaceDraw.Cyan : Label );
        ReadOnlySpan<char> surveyLabel = SurveyLabel( status, surveyUnit );
        Button( right + 9, 189, 153, surveyLabel, !fleet.Lost && (status.SurveyUnit is not null ||
            surveyUnit is { } unit && fleet.CanSurvey( unit, planet )) );
        Button( right + 9, 216, 153, status.MineRemaining == 0 ? "MINE ACTIVE" : status.MineRemaining > 0 ? "MINE BUILDING" : "MINE / 35 ORE",
            status.Surveyed && status.MineRemaining < 0 && fleet.Ore >= FleetSimulation.MineCost && !fleet.Lost );
        Button( right + 9, 243, 153, status.LabRemaining == 0 ? "LAB ACTIVE" : status.LabRemaining > 0 ? "LAB BUILDING" : "LAB / 45 ORE",
            status.Surveyed && status.LabRemaining < 0 && fleet.Ore >= FleetSimulation.LabCost && !fleet.Lost );
        Button( right + 9, 270, 153, fleet.WeaponUpgrade ? "WEAPONS UPGRADED" : "WEAPONS / 30 SCI",
            !fleet.WeaponUpgrade && fleet.Science >= FleetSimulation.UpgradeCost && !fleet.Lost );
        Button( right + 9, 297, 153, fleet.YardBody == planet ? "SHIPYARD HERE" : fleet.YardBody >= 0 ? "YARD ELSEWHERE" : "SHIPYARD / 55 ORE",
            fleet.YardBody < 0 && status.Surveyed && fleet.Ore >= FleetSimulation.YardCost && !fleet.Lost );
    }

    private static string SurveyLabel( PlanetStatus status, FleetSelection? selected ) =>
        status.Surveyed ? "SURVEY COMPLETE" : status.SurveyUnit is not null ? "SURVEY IN PROGRESS"
        : selected is not null ? "SURVEY BODY" : "SELECT A SCOUT";

    private void YardPanel( FleetSimulation fleet, float right, float top, float speed ) {
        PanelAt( right, top, 171, 63, SpaceDraw.Cyan );
        _canvas.Text( "ORBITAL SHIPYARD", right + 9, top + 8, 1.2f, White );
        Span<char> text = stackalloc char[40];
        int length;
        if ( fleet.Lost ) text.TryWrite( $"SHIPYARD OFFLINE", out length );
        else if ( fleet.YardRemaining < 0 ) text.TryWrite( $"SURVEY A WORLD", out length );
        else if ( fleet.YardRemaining > 0 ) text.TryWrite( $"CONSTRUCTION {Seconds( fleet.YardRemaining )} SEC", out length );
        else if ( fleet.QueuedWings == 0 ) text.TryWrite( $"IDLE  /  WING {fleet.CurrentWingCost} ORE", out length );
        else text.TryWrite( $"QUEUE {fleet.QueuedWings}  /  {Seconds( fleet.WingRemaining )} SEC", out length );
        _canvas.Text( text[..length], right + 9, top + 24, 1, Label );
        if ( fleet.QueuedWings > 0 ) {
            _canvas.Rect( right + 9, top + 36, 153, 2, Well );
            _canvas.Rect( right + 9, top + 36, 153 * (1f - (float)fleet.WingRemaining / fleet.ActiveWingDuration), 2, SpaceDraw.Cyan, 3 );
        }
        Button( right + 9, top + 40, 153, fleet.IndustryUpgrade ? "INDUSTRY UPGRADED" : "INDUSTRY / 24 SCI",
            !fleet.IndustryUpgrade && fleet.Science >= FleetSimulation.IndustryCost && !fleet.Lost );

        int Seconds( int ticks ) => (int)Math.Ceiling( ticks * FleetSimulation.StepSeconds / (speed) );
    }

    // Bottom-center body navigator: previous, current body, next, with small arrows inside the big ones that step through
    // the moons or small bodies around here. Hidden when the bar is too narrow to keep the status text.
    private static Vector4? Navigator( Layout layout ) {
        const float width = 268;
        float x = (layout.Width - width) / 2;
        return x < 230 ? null : new( x, layout.Bottom + 8, width, 34 );
    }

    private static readonly uint[] LeftArrow = [16, 24, 28, 30, 28, 24, 16];

    private void DrawNavigator( Layout layout, FleetSimulation fleet, NavigatorView view ) {
        if ( Navigator( layout ) is not { } bar ) return;
        float x = bar.X, y = bar.Y;
        _canvas.Rect( x, y, bar.Z, bar.W, Well, 1 );
        _canvas.Rect( x, y, bar.Z, 1, view.Focused ? SpaceDraw.Cyan : Label, 2 );
        _canvas.Rect( x + 2, y + 6, 22, 22, view.Previous >= 0 ? Active : Panel );
        _canvas.Rect( x + bar.Z - 24, y + 6, 22, 22, view.Next >= 0 ? Active : Panel );
        _canvas.Bitmap( LeftArrow, x + 10, y + 13, 1.15f, view.Previous >= 0 ? White : Disabled );
        _canvas.Text( ">", x + bar.Z - 16, y + 13, 1.15f, view.Next >= 0 ? White : Disabled );
        // The small arrows: moons at a planet that has them, otherwise the small bodies circling the star.
        _canvas.Rect( x + 27, y + 9, 13, 16, view.MinorPrevious >= 0 ? Active : Panel );
        _canvas.Rect( x + bar.Z - 40, y + 9, 13, 16, view.MinorNext >= 0 ? Active : Panel );
        _canvas.Bitmap( LeftArrow, x + 31, y + 14, .8f, view.MinorPrevious >= 0 ? White : Disabled );
        _canvas.Text( ">", x + bar.Z - 36, y + 14, .8f, view.MinorNext >= 0 ? White : Disabled );
        if ( view.Current < 0 ) return;
        // A shaded disc in the body's own color stands in for its icon; clicking it focuses the body.
        var color = fleet.TrueScale ? new Vector4( fleet.CatalogBody( view.Current ).Color, 1 ) : view.Current == 0 ? SpaceDraw.Amber : Label;
        _canvas.Add( new( x + 44, y + 4, 26, 26 ), color * 1.6f, 0, 0, GlyphKind.Disc );
        _canvas.FitText( fleet.BodyName( view.Current ), x + 76, y + 7, bar.Z - 120, 1.2f, view.Focused ? SpaceDraw.Cyan : White );
        Span<char> where = stackalloc char[16];
        int at;
        if ( view.MinorIndex > 0 && view.Moons ) where.TryWrite( $"MOON {view.MinorIndex}/{view.MinorCount - 1}", out at );
        else if ( view.MinorIndex == 0 && view.Moons ) where.TryWrite( $"{view.MinorCount - 1} MOON{(view.MinorCount == 2 ? "" : "S")}", out at );
        else if ( view.MinorIndex >= 0 ) where.TryWrite( $"MINOR {view.MinorIndex + 1}/{view.MinorCount}", out at );
        else { (view.Focused ? "FOCUSED" : "NEAREST").AsSpan( ).CopyTo( where ); at = 7; }
        Span<char> line = stackalloc char[32];
        int length;
        if ( view.DistanceAu >= 0 ) line.TryWrite( $"{view.DistanceAu:0.00} AU  /  {where[..at]}", out length );
        else { where[..at].CopyTo( line ); length = at; }
        _canvas.FitText( line[..length], x + 76, y + 22, bar.Z - 120, .9f, Label );
    }

    // Lower ranks are labelled first: the selected body, the Sun, planets, then small bodies and moons.
    private static int LabelRank( FleetSimulation fleet, int body, int planet ) {
        if ( body == planet ) return 0;
        if ( body == 0 ) return 1;
        ref readonly var data = ref fleet.CatalogBody( body );
        return data.Parent > 0 ? 4 : data.Class is BodyClass.SmallBody or BodyClass.Moon ? 3 : 2;
    }

    private static string IntelDestination( FleetSimulation fleet, ContactIntel? intel ) =>
        intel is { Destination: >= 0 } seen ? $"POSSIBLE {fleet.BodyName( seen.Destination )} PASS" : "DESTINATION UNKNOWN";

    private Vector4 MapLabel( Vector2 pixel, string label, Layout layout, FleetSimulation fleet, int planet ) {
        var p = pixel / _canvas.Scale;
        float width = _canvas.TextWidth( label.Length, 1 );
        var box = new Vector4( p.X - width / 2 - 4, p.Y + 6, width + 8, 15 );
        if ( p.X - width < 0 || p.X + width > layout.Width || p.Y < 12 || p.Y >= layout.Bottom - 20 || layout.Blocks( p, fleet, planet ) ||
             !_canvas.PlaceLabel( box ) ) return default;
        _canvas.Rect( box.X, box.Y, box.Z, box.W, Panel, 1 );
        _canvas.Text( label, p.X - width / 2, p.Y + 9, 1, SpaceDraw.Neutral );
        return box * _canvas.Scale;
    }

    private void ContextPanel( Layout layout, FleetSimulation fleet, BodyMenu menu, FleetSelection? unit, bool hasSelection ) {
        var area = layout.Context( menu, _canvas.Scale, fleet.Frontier );
        _canvas.Overlay = 2;
        PanelAt( area.X, area.Y, area.Z, area.W, SpaceDraw.Cyan );
        _canvas.Text( fleet.BodyName( menu.Body ), area.X + 9, area.Y + 8, 1.3f, White );
        Button( area.X + 9, area.Y + 23, area.Z - 18, "INSPECT BODY", true );
        Button( area.X + 9, area.Y + 47, area.Z - 18, "ENTER ORBIT", hasSelection );
        if ( menu.Body > 0 ) {
            var status = fleet.Planet( menu.Body );
            Span<char> text = stackalloc char[32];
            Button( area.X + 9, area.Y + 71, area.Z - 18, status.SurveyUnit is null ? SurveyLabel( status, unit ) : "CANCEL SURVEY",
                status.SurveyUnit is not null || unit is { } selection && fleet.CanSurvey( selection, menu.Body ) );
            Button( area.X + 9, area.Y + 95, area.Z - 18, fleet.Frontier ? "BUILD CATALOG" : fleet.YardAt( menu.Body ) >= 0 ? "SHIPYARD ASSIGNED" : "SHIPYARD / 55 ORE",
                fleet.Frontier || fleet.YardBody < 0 && status.Surveyed && fleet.Ore >= FleetSimulation.YardCost && !fleet.Lost );
            if ( fleet.Frontier ) IconButton( area.X + 9, area.Y + 119, area.Z - 18, HudIcon.Flyby,
                $"FLYBY TO {fleet.BodyName( fleet.FlybyDestination( menu.Body ) )}", hasSelection );
        }
        _canvas.Overlay = 0;
    }

    private void PanelAt( float x, float y, float width, float height, Vector4 accent ) {
        _canvas.Rect( x, y, width, height, Panel, 1 );
        _canvas.Rect( x, y, 2, height, accent );
    }

    private void Button( float x, float y, float width, ReadOnlySpan<char> label, bool enabled, bool selected = false ) {
        _canvas.Rect( x, y, width, 21, selected ? Active : Well );
        if ( selected ) _canvas.Rect( x, y, 2, 21, SpaceDraw.Cyan, 3 );
        // A one- or two-letter label (+, -, <) centers in the whole button: its padding alone can leave no room for a glyph.
        if ( label.Length <= 2 ) {
            float w = _canvas.TextWidth( label.Length, 1.04f );
            _canvas.Text( label, x + MathF.Max( 1, (width - w) / 2 ), y + 7, 1.04f, selected ? White : enabled ? SpaceDraw.Cyan : Disabled );
            return;
        }
        _canvas.FitText( label, x + 6, y + 7, width - 12, 1.04f, selected ? White : enabled ? SpaceDraw.Cyan : Disabled );
    }

    // Whether a moon with structures or output folds into body at this zoom.
    private static bool FoldsWorkingMoons( FleetSimulation fleet, in FlightHudFrame frame, ReadOnlySpan<int> owner, int body ) {
        for ( int moon = 1; moon < owner.Length; ++moon ) {
            if ( moon == body ) continue;
            int root = moon;
            while ( owner[root] != root ) root = owner[root];
            if ( root != body ) continue;
            if ( fleet.OutputAt( moon ).Any ) return true;
            foreach ( var site in frame.Sites ) if ( site.Body == moon ) return true;
        }
        return false;
    }

    private void FacilityMarker( float x, float y, int remaining, Vector4 color ) {
        _canvas.Rect( x, y, 7, 7, Panel, 1 );
        _canvas.Rect( x + 1, y + 1, 5, 5, remaining == 0 ? color : Label );
        _canvas.Rect( x - 2, y + 3, 2, 1, color );
        _canvas.Rect( x + 7, y + 3, 2, 1, color );
    }

    // What a click at pixel would hit on the flight HUD drawn with the same panels.
    internal static HudHit Hit( Vector2 pixel, int width, int height, FleetSimulation fleet, int planet, HudPanels? panels = null,
        bool hasSelection = false, Briefing? briefing = null, bool navigator = false ) {
        panels ??= Closed;
        if ( width < 350 || height < 240 ) return default;
        float scale = HudCanvas.ScaleFor( width, height );
        var layout = new Layout( width / scale, height / scale, panels );
        var p = pixel / scale;
        if ( briefing is { } open ) return HitBriefing( layout, p, open.Later );
        if ( fleet.ChartOnly ) return HitChart( layout, p, planet );
        if ( panels.Menu is { } popup ) {
            var area = layout.Context( popup, scale, fleet.Frontier );
            if ( Contains( p, area.X, area.Y, area.Z, area.W ) ) {
                float row = p.Y - area.Y - 23;
                if ( p.X >= area.X + 9 && p.X < area.X + area.Z - 9 && row >= 0 && row % 24 < 21 ) {
                    var action = (int)(row / 24) switch {
                        0 => PlanetAction.Inspect, 1 => PlanetAction.Orbit,
                        2 when popup.Body > 0 => fleet.Planet( popup.Body ).SurveyUnit is null ? PlanetAction.Survey : PlanetAction.CancelSurvey,
                        3 when popup.Body > 0 => fleet.Frontier ? PlanetAction.Construction : PlanetAction.Yard,
                        4 when popup.Body > 0 && fleet.Frontier => PlanetAction.Flyby, _ => PlanetAction.None
                    };
                    if ( action != PlanetAction.None ) return new( HudAction.Context, (int)action );
                }
                return new( HudAction.Panel );
            }
            return default;
        }
        if ( fleet.Frontier ) {
            if ( panels.YardInspector >= 0 && fleet.CanOpenYard( panels.YardInspector ) ) {
                var yard = HitShipyard( layout, p, fleet, panels.YardInspector, panels.YardPage, panels.YardMilitary );
                if ( yard.Action != HudAction.None ) return yard;
            }
            var command = HitCommand( layout, p, fleet, panels.CommandTab, panels.Dispatch, panels.ResearchBranch, panels.LedgerView );
            if ( command.Action != HudAction.None ) return command;
        }
        if ( fleet.Frontier && planet >= 0 && layout.PlanetVisible ) {
            var inspector = HitInspector( layout, p, planet, fleet, panels.BuildCatalog, panels.CatalogLayer, panels.ColonyView );
            if ( inspector.Action != HudAction.None ) return inspector;
        }
        if ( panels.Decisions.Count > 0 && HitDecisions( layout, p, fleet, panels.Decisions.Count ) is { Action: not HudAction.None } decision ) return decision;
        if ( fleet.Frontier && layout.FleetControls( fleet ) + 21 < layout.Bottom ) {
            float top = layout.FleetControls( fleet );
            if ( Contains( p, 14, top, 76, 21 ) ) return new( HudAction.MergeFleets );
            if ( Contains( p, 95, top, 76, 21 ) ) return new( HudAction.SplitFleets );
        }
        if ( fleet.Frontier && hasSelection ) {
            var orders = HitFleetOrders( layout, p, fleet );
            if ( orders.Action != HudAction.None ) return orders;
        }
        if ( fleet.Frontier && planet < 0 && layout.PlanetVisible && !hasSelection &&
             (panels.InspectedForeign is not null || panels.InspectedTraffic is not null) &&
             Contains( p, layout.Right + 130, 151, 31, 21 ) ) return new( HudAction.CloseIntel );
        if ( fleet.Frontier && planet < 0 && layout.PlanetVisible && hasSelection ) {
            if ( Contains( p, layout.Right + 96, 151, 66, 21 ) ) return new( HudAction.ShipDetails );
            if ( fleet.TrueScale && panels.FeedsShown && HitFeeds( layout, p ) is { Action: not HudAction.None } feed ) return feed;
            if ( panels.ShipDetails ) {
                var panel = SelectionDetailsArea( layout );
                if ( Contains( p, panel.X, panel.Y, panel.Z, panel.W ) ) return new( HudAction.Panel );
            }
        }
        if ( !layout.Blocks( p, fleet, planet ) ) return default;
        if ( Contains( p, 138, 64, 24, 21 ) ) return new( HudAction.ToggleOutliner );
        if ( fleet.Frontier && !panels.OutlinerCollapsed && Contains( p, 111, 85, 51, 21 ) )
            return new( HudAction.FilterOutliner );
        var track = layout.FleetTrack( fleet );
        int limit = layout.ScrollLimit( fleet );
        if ( limit > 0 && Contains( p, track.X - 2, track.Y, track.Z + 4, track.W ) )
            return new( HudAction.ScrollFleet, Math.Clamp( (int)MathF.Round( limit * (p.Y - track.Y) / track.W ), 0, limit ) );
        var clock = HitClock( layout, p );
        if ( clock.Action != HudAction.None ) return clock;
        if ( HasOverlays( fleet ) && HitOverlays( layout, p ) is { Action: HudAction.ToggleLayer } overlay ) return overlay;
        if ( navigator && Navigator( layout ) is { } bar ) {
            if ( Contains( p, bar.X, bar.Y, 26, bar.W ) ) return new( HudAction.Navigate, -1 );
            if ( Contains( p, bar.X + bar.Z - 26, bar.Y, 26, bar.W ) ) return new( HudAction.Navigate, 1 );
            if ( Contains( p, bar.X + 26, bar.Y, 16, bar.W ) ) return new( HudAction.Navigate, -2 );
            if ( Contains( p, bar.X + bar.Z - 42, bar.Y, 16, bar.W ) ) return new( HudAction.Navigate, 2 );
            if ( Contains( p, bar.X + 42, bar.Y, bar.Z - 84, bar.W ) ) return new( HudAction.Navigate, 0 );
        }
        if ( Contains( p, layout.Width - 127, layout.Bottom + 14, 104, 21 ) ) return fleet.IsSol ? new( HudAction.ExpeditionRoute ) : fleet.Frontier ? new( HudAction.Command, (int)CommandAction.Orders ) : new( HudAction.Wing );
        if ( !panels.OutlinerCollapsed && p.X >= 23 && p.X < 162 && p.Y >= 106 ) {
            float rowY = p.Y - 106;
            int wanted = (int)(rowY / 24);
            if ( wanted < layout.MaxRows( fleet ) && rowY % 24 < 21 ) {
                wanted += Math.Clamp( panels.FleetScroll, 0, limit );
                foreach ( var entry in OutlinerRows( fleet, panels ) ) {
                    if ( wanted-- != 0 ) continue;
                    if ( entry.Ship == -2 ) return p.X < 32 ? new( HudAction.Panel )
                        : new( HudAction.QuickOrder, entry.Squad * (int)QuickOrder.Count + (int)QuickOrderAt( p.X ) );
                    if ( entry.Ship >= 0 ) return new( HudAction.SelectShip, entry.Ship );
                    if ( fleet.Frontier && p.X >= 137 && fleet.FleetStrength( entry.Squad ) > 1 ) return new( HudAction.ExpandFleet, entry.Squad );
                    return new( HudAction.Squad, entry.Squad );
                }
            }
        }
        if ( layout.YardVisible && !fleet.Frontier && Contains( p, layout.Right + 9, layout.Bottom - 31, 153, 21 ) )
            return new( HudAction.Planet, (int)PlanetAction.Industry );
        if ( !fleet.Frontier && planet > 0 && layout.PlanetVisible && Contains( p, layout.Right + 9, 189, 153, 129 ) ) {
            float rowY = p.Y - 189;
            if ( rowY % 27 < 21 ) return new( HudAction.Planet, 1 + (int)(rowY / 27) );
        }
        return new( HudAction.Panel );
    }

    // The camera's picture inside its panel, or zero when the panel is folded or has no room.
    private static Vector4 ObservationArea( Layout layout ) {
        var camera = FeedPanels( layout ).Camera;
        return camera.W > FeedBar ? new( camera.X + 5, camera.Y + FeedBar, 161, CameraPicture ) : default;
    }

    internal static Vector4 ObservationBox( int width, int height, HudPanels panels ) {
        float scale = HudCanvas.ScaleFor( width, height );
        return ObservationArea( new Layout( width / scale, height / scale, panels ) ) * scale;
    }

    private const float FeedWidth = 171, FeedBar = 21, CameraPicture = 90.5625f, ScopeFull = 166, ScopeLeast = 142, FeedTop = 242;

    // The ship's live camera and local sensor scope stack in the bottom-right corner, camera lowest, out of the way of
    // the panels above. Each folds to its title bar with the button at the bar's right end, and a panel with no room
    // shows its bar alone. Rectangles are (x, y, width, height); the scope's height is 0 when not even its bar fits.
    private static (Vector4 Camera, Vector4 Scope) FeedPanels( Layout layout ) {
        float bottom = layout.Bottom - 6, x = layout.Right;
        float cameraHeight = layout.Panels?.CameraCollapsed == true || bottom - (FeedBar + CameraPicture + 6) < FeedTop
            ? FeedBar : FeedBar + CameraPicture + 6;
        var camera = new Vector4( x, bottom - cameraHeight, FeedWidth, cameraHeight );
        float room = camera.Y - 6 - FeedTop;
        float scopeHeight = room < FeedBar ? 0 : layout.Panels?.ScopeCollapsed == true || room < ScopeLeast ? FeedBar : MathF.Min( ScopeFull, room );
        return (camera, new( x, camera.Y - 6 - scopeHeight, FeedWidth, scopeHeight ));
    }

    internal static (Vector4 Camera, Vector4 Scope) FeedPanelsForTest( int width, int height, HudPanels panels ) {
        float scale = HudCanvas.ScaleFor( width, height );
        return FeedPanels( new Layout( width / scale, height / scale, panels ) );
    }

    // The top of the feed stack while it shows, or the HUD's bottom edge when it does not.
    private static float FeedStackTop( Layout layout ) {
        if ( layout.Panels?.FeedsShown != true ) return layout.Bottom;
        var (camera, scope) = FeedPanels( layout );
        return scope.W > 0 ? scope.Y : camera.Y;
    }

    private static HudHit HitFeeds( Layout layout, Vector2 p ) {
        var (camera, scope) = FeedPanels( layout );
        if ( Contains( p, camera.X + FeedWidth - 26, camera.Y, 26, FeedBar ) ) return new( HudAction.ToggleFeed, 0 );
        if ( scope.W > 0 && Contains( p, scope.X + FeedWidth - 26, scope.Y, 26, FeedBar ) ) return new( HudAction.ToggleFeed, 1 );
        if ( Contains( p, camera.X, camera.Y, camera.Z, camera.W ) || Contains( p, scope.X, scope.Y, scope.Z, scope.W ) ) return new( HudAction.Panel );
        return default;
    }

    // Local geometric contact scope. This is not an omniscient galaxy map or a camera feed.
    private void DrawLocalSensors( Layout layout, FleetSimulation fleet, int ship ) {
        var (camera, panel) = FeedPanels( layout );
        PanelAt( camera.X, camera.Y, camera.Z, camera.W, SpaceDraw.Cyan );
        var (body, contact) = fleet.CameraSubject( ship );
        string subject = contact >= 0 ? "HOSTILE CONTACT" : body > 0 ? fleet.BodyName( body ) : "EXTERNAL";
        _canvas.FitText( $"LIVE CAMERA / {subject}", camera.X + 9, camera.Y + 7, FeedWidth - 40, 1, White );
        Button( camera.X + FeedWidth - 26, camera.Y, 26, layout.Panels?.CameraCollapsed == true ? "+" : "-", true );
        if ( panel.W <= 0 ) return;
        float x = panel.X, y = panel.Y;
        PanelAt( x, y, panel.Z, panel.W, SpaceDraw.Cyan );
        _canvas.FitText( "LOCAL SENSOR SCOPE", x + 9, y + 7, FeedWidth - 40, 1.1f, White );
        Button( x + FeedWidth - 26, y, 26, layout.Panels?.ScopeCollapsed == true || panel.W < ScopeLeast ? "+" : "-", panel.W >= ScopeLeast || layout.Panels?.ScopeCollapsed == true );
        if ( panel.W < ScopeLeast ) return;
        const float range = 50000;
        float cx = x + 85, cy = y + 77, radius = 49;
        _canvas.Rect( cx - radius, cy - radius, radius * 2, radius * 2, Well, 1 );
        _canvas.Rect( cx - radius, cy, radius * 2, 1, Label );
        _canvas.Rect( cx, cy - radius, 1, radius * 2, Label );
        for ( int ring = 1; ring <= 2; ++ring ) {
            float r = radius * ring / 2;
            for ( int i = 0; i < 64; ++i ) {
                float angle = i * MathF.Tau / 64;
                _canvas.Rect( cx + MathF.Cos( angle ) * r, cy + MathF.Sin( angle ) * r, 1, 1, Label );
            }
        }
        var origin = fleet.Positions[ship];
        int contacts = 0;
        for ( int other = 0; other < fleet.Count; ++other ) {
            if ( other == ship || !fleet.Alive( other ) ) continue;
            var delta = WorldPoint.Delta( fleet.Positions[other], origin );
            if ( delta.LengthSquared() > range * range || !fleet.CanSeeContacts && fleet.SideOf( other ) != fleet.SideOf( ship ) ) continue;
            ++contacts;
            var tint = fleet.IsHostile( fleet.SideOf( ship ), fleet.SideOf( other ) ) ? HostileTint :
                fleet.SideOf( other ) == fleet.SideOf( ship ) ? SpaceDraw.Cyan : Label;
            _canvas.Rect( cx + delta.X / range * radius - 2, cy - delta.Y / range * radius - 2, 4, 4, tint, 3 );
        }
        _canvas.Rect( cx - 2, cy - 2, 5, 5, White, 3 );
        _canvas.FitText( $"50,000 KM / {contacts} CONTACTS", x + 9, y + 132, 153, .95f, Label );
        if ( panel.W >= 157 ) _canvas.Text( "ECLIPTIC / SHIP RELATIVE", x + 9, y + 147, .85f, Label );
    }

    private static bool Contains( Vector2 p, float x, float y, float width, float height ) =>
        p.X >= x && p.X < x + width && p.Y >= y && p.Y < y + height;

    // Shared enumeration for rendering, hit-testing and scrolling.
    private static IEnumerable<(int Squad, int Ship)> OutlinerRows( FleetSimulation fleet, HudPanels? panels ) {
        if ( panels?.OutlinerCollapsed == true ) yield break;
        for ( int squad = 0; squad < fleet.SquadCount; ++squad ) {
            if ( !fleet.IsPlayerSquad( squad ) || fleet.Frontier && !fleet.IsFleetLeader( squad ) ) continue;
            bool naval = FleetSimulation.IsWarship( fleet.Role( squad ) );
            if ( fleet.Frontier && (panels?.OutlinerFilter == FleetFilter.Civilian && naval ||
                                    panels?.OutlinerFilter == FleetFilter.Naval && !naval) ) continue;
            yield return (squad, -1);
            // The quick-order strip sits under the fleet last picked in the outliner.
            if ( fleet.Frontier && panels is not null && panels.OrderFleet == fleet.FleetId( squad ) ) yield return (squad, -2);
            if ( !fleet.Frontier || fleet.FleetStrength( squad ) <= 1 || panels is null ||
                 !panels.ExpandedFleets.Contains( fleet.FleetId( squad ) ) ) continue;
            int id = fleet.FleetId( squad );
            for ( int ship = 0; ship < fleet.Count; ++ship ) {
                if ( !fleet.Alive( ship ) || fleet.SideOf( ship ) != 0 ) continue;
                int member = fleet.SquadronOf( ship );
                if ( fleet.FleetId( member ) == id ) yield return (member, ship);
            }
        }
    }

    private readonly partial record struct Layout( float Width, float Height, HudPanels? Panels = null ) {
        internal float Right => Width - 185;
        internal float ClockX => (Width - 184) * 0.5f;
        internal float Bottom => Height - 64;
        internal bool PlanetVisible => Bottom >= 339;
        internal bool YardVisible => Bottom >= 410;
        internal int MaxRows( FleetSimulation fleet ) {
            // Keep the controls and flight plan in view when a merged fleet opens on a shorter window.
            // Waiting decisions keep room for their header and up to two rows under the flight plan, scrolling the outliner sooner.
            int waiting = Panels is { } panels ? Math.Min( panels.Decisions.Count, 2 ) : 0;
            int reserved = fleet.Frontier ? 70 + 46 + (fleet.TrueScale ? 128 : 107) + 81 + (waiting > 0 ? (int)(DecisionHeader + 3 + DecisionPitch * waiting) : 0) : 113;
            return Math.Clamp( (int)((Bottom - reserved) / 24), 1, 8 );
        }

        internal int OutlinerCount( FleetSimulation fleet ) {
            int count = 0;
            foreach ( var entry in OutlinerRows( fleet, Panels ) ) ++count;
            return count;
        }
        internal float OutlinerHeight( FleetSimulation fleet ) => Panels?.OutlinerCollapsed == true ? 29 :
            46 + 24 * Math.Clamp( OutlinerCount( fleet ), 1, MaxRows( fleet ) );
        internal int ScrollLimit( FleetSimulation fleet ) => Math.Max( 0, OutlinerCount( fleet ) - MaxRows( fleet ) );
        internal Vector4 FleetTrack( FleetSimulation fleet ) => new( 160, 106, 5, 24 * Math.Min( OutlinerCount( fleet ), MaxRows( fleet ) ) );

        internal Vector4 Context( BodyMenu menu, float scale, bool frontier ) {
            float width = Math.Clamp( Width - 12, 1, 213 );
            float height = menu.Body == 0 ? 75 : frontier ? 147 : 123;
            var pos = Vector2.Clamp( menu.Pixel / scale + new Vector2( 9, 4 ), new( 6, 6 ), new( Width - width - 6, Height - height - 6 ) );
            return new( pos.X, pos.Y, width, height );
        }

        internal bool Blocks( Vector2 p, FleetSimulation fleet, int planet ) =>
            BlocksMapLabel( new( p, 0, 0 ), fleet, planet, false, false, false );

        internal bool BlocksMapLabel( Vector4 label, FleetSimulation fleet, int planet, bool selected, bool details, bool flightPlan ) =>
            Overlaps( label, 14, 12, Width - 28, 41 ) ||
            HasOverlays( fleet ) && OverlayStrip( this ) is { Z: > 0 } strip && Overlaps( label, strip.X - 4, strip.Y - 4, strip.Z + 8, strip.W + 8 ) ||
            Overlaps( label, 14, 63, 157, OutlinerHeight( fleet ) ) ||
            Panels is { Decisions.Count: > 0 } open && Overlaps( label, 14, DecisionTop( fleet ), DecisionWidth, DecisionHeight( fleet, open.Decisions.Count ) ) ||
            Overlaps( label, Right, 63, 171, 76 ) ||
            PlanetVisible && (fleet.Frontier && planet >= 0
                ? Overlaps( label, InspectorX, 147, InspectorWidth, planet == 0 ? 60 : InspectorHeight )
                : Overlaps( label, Right, 147, 171, planet > 0 ? 184 : planet == 0 ? 43 : 91 )) ||
            YardVisible && (!fleet.Frontier || planet < 0) && Overlaps( label, Right, Bottom - 71, 171, 63 ) ||
            fleet.Frontier && selected && Overlaps( label, 14, FleetControls( fleet ), 157, flightPlan && FlightCardTop( fleet ) + 80 < Bottom ? FlightCardTop( fleet ) - FleetControls( fleet ) + 74 : fleet.TrueScale ? 122 : 97 ) ||
            fleet.Frontier && selected && details && planet < 0 && PlanetVisible && OverlapsDetails( label ) ||
            fleet.TrueScale && selected && planet < 0 && Panels?.FeedsShown == true && FeedStackTop( this ) is var feeds && Overlaps( label, Right, feeds, FeedWidth, Bottom - 6 - feeds ) ||
            Overlaps( label, 14, Bottom, Width - 28, 50 );

        private bool OverlapsDetails( Vector4 label ) {
            var panel = SelectionDetailsArea( this );
            return panel.W >= 90 && Overlaps( label, panel.X, panel.Y, panel.Z, panel.W );
        }

        private static bool Overlaps( Vector4 box, float x, float y, float width, float height ) =>
            box.X + box.Z >= x && box.X < x + width && box.Y + box.W >= y && box.Y < y + height;
    }

    internal static bool ScrollOutliner( Vector2 pixel, int width, int height, FleetSimulation fleet, int delta, ref int offset, HudPanels? panels = null ) {
        if ( width < 350 || height < 240 ) return false;
        float scale = HudCanvas.ScaleFor( width, height );
        var layout = new Layout( width / scale, height / scale, panels );
        if ( !Contains( pixel / scale, 14, 63, 157, layout.OutlinerHeight( fleet ) ) ) return false;
        offset = Math.Clamp( offset - delta, 0, layout.ScrollLimit( fleet ) );
        return true;
    }

    private void Submit( GraphicsCommandList commands, PipelineState pipeline, GpuResource upload, int width, int height, SampledTexture2D? texture = null ) =>
        HudRenderer.Draw( commands, pipeline, upload, _canvas, width, height, texture ?? _atlas, _icons );
}
