using System.Numerics;
using DXSharp.Graphics;
using StbImageSharp;

namespace FleetBattler;

internal sealed partial class FleetHud {
    private const float InspectorTop = 147, SiteTop = 92;
    private enum Tile : uint { Scout, Miner, Corvette, Yard, Mine, Lab, Receiver, Flyby, Burn }

    internal static SampledTexture2D LoadAtlas( HudTextures textures, GraphicsCommandList commands ) {
        var operations = ReadArt( "OperationsAtlas.jpg" );
        var navigation = ReadArt( "NavigationAtlas.jpg" );
        var receiver = ReadArt( "ReceiverBriefing.jpg" );
        int tileWidth = operations.Width / 3, tileHeight = operations.Height / 2;
        if ( tileWidth * 3 != operations.Width || tileHeight * 2 != operations.Height ||
             receiver.Width != tileWidth || receiver.Height != tileHeight || navigation.Width != 2 * tileWidth || navigation.Height != tileHeight )
            throw new InvalidDataException( "Fleet HUD artwork does not match the atlas tile dimensions." );
        int stride = 4 * operations.Width;
        var pixels = new byte[stride * tileHeight * 3];
        operations.Data.CopyTo( pixels, 0 );
        int rowBytes = receiver.Width * 4;
        for ( int row = 0; row < tileHeight; ++row ) {
            navigation.Data.AsSpan( row * rowBytes * 2, rowBytes * 2 ).CopyTo( pixels.AsSpan( operations.Data.Length + row * stride + rowBytes ) );
            receiver.Data.AsSpan( row * rowBytes, rowBytes ).CopyTo( pixels.AsSpan( operations.Data.Length + row * stride ) );
        }
        return textures.Upload( commands, operations.Width, tileHeight * 3, pixels, srgb: true );

        static ImageResult ReadArt( string name ) {
            using var stream = File.OpenRead( Path.Combine( AppContext.BaseDirectory, "Art", name ) );
            return ImageResult.FromStream( stream, ColorComponents.RedGreenBlueAlpha );
        }
    }

    private static Tile HullArt( HullRole role ) => role switch {
        HullRole.Scout => Tile.Scout, HullRole.Miner or HullRole.Colony or HullRole.Freighter or HullRole.Prospector or HullRole.Tanker => Tile.Miner, _ => Tile.Corvette
    };

    private void Art( Tile tile, float x, float y, float width, float height, bool lit = true, bool crop = false ) =>
        _canvas.Add( new( x, y, width, height ), lit ? Vector4.One : new( 0.32f, 0.41f, 0.49f, 1 ), (uint)tile, crop ? 1u : 0u, GlyphKind.AtlasTile );


    private static string PhaseName( NavigationPhase phase ) => phase switch {
        NavigationPhase.GravityAssist => "GRAVITY ASSIST", NavigationPhase.Burn => "DEPARTURE BURN", NavigationPhase.Coast => "COAST",
        NavigationPhase.Brake => "BRAKING BURN", NavigationPhase.Correction => "COURSE CORRECTION",
        NavigationPhase.Intercept => "INTERCEPT", NavigationPhase.Turnover => "TURNOVER", NavigationPhase.Window => "AWAITING DEPARTURE",
        NavigationPhase.Settling => "SETTLING INTO ORBIT", NavigationPhase.Planning => "PLOTTING INTERCEPT",
        NavigationPhase.Approach => "CAPTURE APPROACH",
        NavigationPhase.Stranded => "STRANDED", _ => "PARKED"
    };

    private void FlightCard( Layout layout, FleetSimulation fleet, FleetSelection unit, float speed ) {
        float top = layout.FlightCardTop( fleet );
        if ( top + 80 >= layout.Bottom ) return;
        PanelAt( 14, top, 157, 74, SpaceDraw.Cyan );
        var phase = fleet.RoutePhase( unit );
        if ( phase == NavigationPhase.Window ) Icon( HudIcon.Pause, 23, top + 6, 14, EnergyTint );
        else Art( phase == NavigationPhase.GravityAssist ? Tile.Flyby : Tile.Burn, 20, top + 5, 20, 16 );
        _canvas.Text( "FLIGHT PLAN", 45, top + 8, 1.25f, White );
        var plan = fleet.Plan( unit );
        _canvas.FitText( plan.Body >= 0 ? fleet.BodyName( plan.Body ) :
            phase == NavigationPhase.Intercept ? "HOSTILE TARGET" : "STELLAR ORBIT", 23, top + 25, 138, 1.05f, Label );
        string status = fleet.Service( unit ) switch {
            ServiceOrder.Repair => phase == NavigationPhase.Parked ? "AT YARD / REPAIR" : "TRANSFER / REPAIR",
            ServiceOrder.Refit => phase == NavigationPhase.Parked ? "AT YARD / REFIT" : "TRANSFER / REFIT",
            ServiceOrder.Retreat => "RETREATING",
            _ => phase == NavigationPhase.Stranded ? fleet.StrandedStatus( unit ) : PhaseName( phase )
        };
        _canvas.FitText( status, 23, top + 41, 138, .9f, SpaceDraw.Cyan );
        if ( fleet.RouteFuelRequired( unit ) is > 0 and var required && fleet.Propellant( unit ) is { } fuel ) {
            _canvas.FitText( $"{required:F1} NEEDED / {fuel.DeltaV:F1} KM/S", 23, top + 56, 138, .8f, EnergyTint );
            Progress( new( 23, top + 69 ), 138, fuel.Fraction, EnergyTint );
            return;
        }
        int remaining = fleet.ScheduledArrivalTicks( unit ), departure = fleet.DepartureTicks( unit ),
            capture = phase == NavigationPhase.Approach ? fleet.CaptureBurnTicks( unit ) : 0;
        if ( (remaining == 0 && departure == 0 && capture == 0) || phase == NavigationPhase.Stranded ) return;
        Progress( new( 23, top + 69 ), 138, fleet.RouteProgress( unit ),
            phase == NavigationPhase.Brake ? EnergyTint : SpaceDraw.Cyan );
        Span<char> text = stackalloc char[24];
        int length;
        if ( departure > 0 ) text.TryWrite( $"DEPART IN {TimeLeft( departure, speed )}", out length );
        else if ( capture > 0 ) text.TryWrite( $"BURN IN {TimeLeft( capture, speed )}", out length );
        else text.TryWrite( $"ARRIVAL IN {TimeLeft( remaining, speed )}", out length );
        _canvas.FitText( text[..length], 23, top + 56, 138, 1, Label );
    }

    private void GroupFlightCard( Layout layout, FleetSimulation fleet, ReadOnlySpan<bool> selected, int count, float speed ) {
        float top = layout.FlightCardTop( fleet );
        if ( top + 80 >= layout.Bottom ) return;
        var arrival = fleet.ArrivalForSelection( selected );
        PanelAt( 14, top, 157, 74, SpaceDraw.Cyan );
        _canvas.Text( "GROUP FLIGHT PLAN", 23, top + 8, 1.15f, White );
        _canvas.FitText( arrival.Body >= 0 ? $"{fleet.BodyName( arrival.Body )} / {count} SHIPS" : $"{count} SHIPS SELECTED",
            23, top + 25, 138, .9f, Label );
        _canvas.FitText( arrival.Status is ArrivalStatus.Scheduled or ArrivalStatus.Estimated
            ? $"LAST ETA {TimeLeft( arrival.Ticks, speed ):c}" : ArrivalCaption( arrival, fleet, speed ), 23, top + 41, 138, .9f, SpaceDraw.Cyan );
        int next = int.MaxValue;
        for ( int ship = 0; ship < Math.Min( fleet.Count, selected.Length ); ++ship ) {
            if ( !selected[ship] || !fleet.Alive( ship ) ) continue;
            int departure = fleet.DepartureTicks( new( fleet.SquadronOf( ship ), ship ) );
            if ( departure > 0 ) next = Math.Min( next, departure );
        }
        _canvas.FitText( next == int.MaxValue ? "DETAILS FOR SHIP PLANS" : $"NEXT LAUNCH {TimeLeft( next, speed ):c}",
            23, top + 56, 138, .85f, Label );
    }

    private void InspectPlanet( Layout layout, FleetSimulation fleet, int body, FleetSelection? unit, ReadOnlySpan<bool> selectedShips, float speed, bool catalog,
        SiteLayer catalogLayer, bool colonyView = false ) {
        float x = layout.InspectorX, y = InspectorTop, width = layout.InspectorWidth;
        PanelAt( x, y, width, body == 0 ? 60 : layout.InspectorHeight, catalog ? EnergyTint : SpaceDraw.Cyan );
        bool refuel = fleet.RefuelsAt( body );
        _canvas.FitText( fleet.BodyName( body ), x + 10, y + 8, width - (refuel ? 104 : 45), 1.6f, White );
        if ( refuel ) _canvas.Text( "REFUEL", x + width - 90, y + 13, 1, EnergyTint );
        Button( x + width - 29, y + 6, 21, "X", true );
        string kind = fleet.BodyClassName( body );
        string bodyInfo = body > 0 && fleet.Planet( body ).Surveyed ? $"{kind} / HAB {fleet.Habitability( body )}%" : kind;
        _canvas.FitText( bodyInfo,
            x + 10, y + 28, width - 91, 1.03f, Label );
        if ( body == 0 ) return;

        var status = fleet.Planet( body );
        Span<char> text = stackalloc char[58];
        int length;
        var colony = fleet.Colony( body );
        bool warn = false;
        var colonyUnit = status.Surveyed && colony.Population == 0 ? fleet.FindColonyShip( body, selectedShips ) : null;
        if ( colony.Ship is not null ) {
            text.TryWrite( $"{(fleet.Settling( body ) ? "SETTLING" : "COLONY SHIP EN ROUTE")} / {TimeLeft( colony.WorkRemaining, speed )}", out length );
            Progress( new( x + 10, y + 56 ), width - 20, 1 - (float)colony.WorkRemaining / fleet.ColonyLandingTicks, SpaceDraw.Cyan );
        } else if ( colony.Population > 0 && fleet.FoodActive && !fleet.HomeworldExports( body ) ) {
            int cover = fleet.FoodCoverTenths( body );
            warn = fleet.FoodWarning( body );
            if ( fleet.FoodShortageWeeks( body ) > 0 ) text.TryWrite( $"POP {colony.Population}/{colony.Housing} / FOOD SHORTAGE", out length );
            else text.TryWrite( $"POP {colony.Population}/{colony.Housing} / FOOD {cover / 10}.{cover % 10} WK", out length );
        } else if ( colony.Population > 0 )
            text.TryWrite( $"POP {colony.Population}/{colony.Housing} / {(fleet.ColonySupplied( body ) ? "SUPPLIED" : "NEEDS POWER OR DEPOT")}", out length );
        else if ( status.Surveyed ) {
            if ( fleet.Colonizable( body ) && fleet.ColonyBlock( body, colonyUnit ) is { } need && (colonyUnit is not null || fleet.DepotAt( body ) == 0) )
                length = CopyStatus( need, text );
            else if ( colonyUnit is not null && fleet.FoodActive && fleet.ColonyBlock( body, colonyUnit ) is null )
                text.TryWrite( $"LANDING / {FleetSimulation.ColonyLandingPopulation} FOUNDERS / {FleetSimulation.FoundingProvisions} FOOD", out length );
            else text.TryWrite( $"SURVEYED / {fleet.DepositYield( body )} ORE POTENTIAL", out length );
        }
        else if ( status.SurveyUnit is { } scout ) {
            var name = scout.IsShip ? fleet.ShipName( scout.Ship ) : fleet.FirstShipName( scout.Squad );
            text.TryWrite( $"{name ?? "SCOUT"} / {SurveyPhase( fleet, body, status )} {(int)(status.SurveyProgress * 100)} PCT", out length );
            Progress( new( x + 10, y + 56 ), width - 20, status.SurveyProgress, ScienceTint );
        } else length = CopyStatus( fleet.RequiresDrive( body ) && !fleet.DriveUpgrade ? "OUT OF RANGE / RESEARCH DRIVE" : "UNSURVEYED / ASSIGN SCOUT", text );
        // The status line stops short of the scan or settle button beside it.
        bool headButton = status.SurveyUnit is not null || !status.Surveyed && unit is { } scanner && fleet.CanSurvey( scanner, body ) ||
            status.Surveyed && fleet.Colonizable( body ) && colony.Population == 0;
        float statusWidth = headButton ? width - 91 : width - 20;
        if ( fleet.IsPirateControlled( body ) )
            _canvas.FitText( "BLOCKADE / LOST ORE AND POWER / SITE DAMAGE", x + 10, y + 45, statusWidth, 1, SpaceDraw.Amber );
        else _canvas.FitText( text[..length], x + 10, y + 45, statusWidth, 1, warn ? SpaceDraw.Amber : status.Surveyed ? SpaceDraw.Cyan : Label );
        if ( status.SurveyUnit is not null || !status.Surveyed && unit is { } selected && fleet.CanSurvey( selected, body ) )
            Button( x + width - 66, y + 30, 57, status.SurveyUnit is null ? "SCAN" : "CANCEL", true );
        if ( status.Surveyed && fleet.Colonizable( body ) && colony.Population == 0 )
            Button( x + width - 77, y + 30, 68, colony.Ship is null ? "SETTLE" : "CANCEL",
                colony.Ship is not null || fleet.ColonyBlock( body, colonyUnit ) is null );

        var slots = fleet.Slots( body );
        int surface = fleet.OccupiedSlots( body, SiteLayer.Surface ), orbital = fleet.OccupiedSlots( body, SiteLayer.Orbit );
        if ( catalog ) {
            // The two construction layers as tabs, the one shown lit.
            Button( x + 9, y + 61, 70, "SURFACE", true, catalogLayer == SiteLayer.Surface );
            Button( x + 81, y + 61, 58, "ORBIT", true, catalogLayer == SiteLayer.Orbit );
        }
        else if ( ShowClimate( fleet, body ) ) {
            int remaining = fleet.ClimateRemaining( body );
            Button( x + 9, y + 61, 104, remaining > 0 ? $"CLIMATE {TimeLeft( remaining, speed ):c}" :
                remaining == 0 ? "CLIMATE +20" : "CONDITION WORLD", remaining < 0 );
        } else if ( FoodButton( layout, fleet, body ) is null ) {
            text.TryWrite( $"S {surface}/{fleet.SurfaceWorkLimit( body )}  O {orbital}/{slots.Orbit}", out length );
            _canvas.Text( text[..length], x + 10, y + 68, 1, Label );
        }
        bool colonyPage = colonyView && !catalog && ShowsColonyPage( fleet, body );
        bool exchangePage = colonyView && !catalog && !ShowsColonyPage( fleet, body ) && ShowsExchangePage( fleet, body );
        if ( !catalog && FoodButton( layout, fleet, body ) is { } food )
            Button( food, y + 61, 52, colonyPage || exchangePage ? "SITES" : ShowsColonyPage( fleet, body ) ? "FOOD" : "TRADE", true, colonyPage || exchangePage );
        IconButton( x + width - 66, y + 61, 57, catalog ? HudIcon.Orders : HudIcon.Build, catalog ? "SITES" : "BUILD", true );
        if ( fleet.CanOpenYard( body ) && !catalog )
            IconButton( x + width - 127, y + 61, 57, HudIcon.Yard, "YARD", true );
        _canvas.Text( catalog ? catalogLayer == SiteLayer.Orbit ? "ORBITAL CONSTRUCTION" : "SURFACE CONSTRUCTION" : colonyPage ? "COLONY SUPPLY" : exchangePage ? "BELT EXCHANGE" : "SITE INVENTORY",
            x + 10, y + 84, 1, catalog ? EnergyTint : SpaceDraw.Cyan );
        if ( colonyPage ) {
            ColonySupply( layout, fleet, body, unit, speed );
            return;
        }
        if ( exchangePage ) {
            ExchangePage( layout, fleet, body );
            return;
        }

        int row = 0;
        Span<PlanetFacility> sites = stackalloc PlanetFacility[FleetSimulation.FacilityCount];
        int rowCount = SiteRows( fleet, body, catalog, catalogLayer, sites );
        float pitch = layout.SiteRow( rowCount, catalog );
        float textSize = Math.Clamp( MathF.Floor( (pitch - 5) * _canvas.Scale / 14 ) / _canvas.Scale, .01f, 1 );
        float glyphHeight = 7 * _canvas.GlyphPitch( textSize ) / _canvas.Scale;
        bool singleLine = 2 * glyphHeight + 5 > pitch;
        foreach ( var facility in sites[..rowCount] ) {
            var plan = fleet.SitePlan( facility );
            int remaining = fleet.SiteRemaining( body, facility );
            float top = y + SiteTop + 5 + row++ * pitch;
            string? block = catalog ? fleet.ConstructionBlock( body, facility, unit ) : null;
            bool available = catalog && block is null, online = remaining == 0, project = remaining > 0;
            _canvas.Rect( x + 8, top, width - 16, pitch - 2, available || online ? Active : Well );
            // The structure's icon on a dark tile, in the colour of what it makes.
            float tile = pitch - 4, icon = MathF.Min( 26, tile - 2 );
            _canvas.Rect( x + 9, top + 1, 32, tile, Panel, 3 );
            SiteIcon( facility, x + 25 - icon / 2, top + 1 + (tile - icon) / 2, icon, available || remaining >= 0 );
            float titleY = top + (singleLine ? (pitch - glyphHeight - 2) / 2 : 1);
            float detailY = singleLine ? titleY : top + glyphHeight + 3;
            float detailX = x + (singleLine ? width * .57f : 45);
            float detailWidth = x + width - detailX;
            float titleWidth = singleLine ? detailX - x - 49 : width - 77;
            _canvas.FitText( remaining < 0 && fleet.EmergencySolar( facility ) ? $"EMERGENCY {plan.Name}" : plan.Name,
                x + 45, titleY, titleWidth, textSize, White );
            if ( project ) {
                var worker = fleet.SiteWorker( body, facility );
                bool enRoute = fleet.SiteEnRoute( body, facility );
                int id = worker is { IsShip: true } assigned ? assigned.Ship + 1 : (worker?.Squad ?? -1) + 1;
                bool paused = fleet.SitePaused( body, facility );
                if ( plan.Layer == SiteLayer.Surface ) text.TryWrite( $"LOCAL CREW / {TimeLeft( remaining, speed )}", out length );
                else if ( paused ) text.TryWrite( $"PAUSED / {TimeLeft( remaining, speed )} LEFT / CLICK TO RESUME", out length );
                else if ( enRoute && worker is { } builder && fleet.RoutePhase( builder ) == NavigationPhase.Stranded )
                    length = CopyStatus( fleet.StrandedStatus( builder ), text );
                else if ( enRoute ) text.TryWrite( $"EN ROUTE / UNIT {id:D2}", out length );
                else text.TryWrite( $"UNIT {id:D2} / {TimeLeft( remaining, speed )}", out length );
                _canvas.Rect( x + width - 28, top + 3, 18, pitch - 7, Well );
                _canvas.Text( "X", x + width - 23, top + (pitch - glyphHeight - 2) / 2, textSize, SpaceDraw.Amber );
                if ( !enRoute )
                    Progress( new( x + 45, top + pitch - 6 ), width - 77, 1f - (float)remaining / fleet.ConstructionDuration( facility ),
                        paused ? Disabled : SpaceDraw.Amber );
            } else if ( online && fleet.SitePoweredDown( body, facility ) ) {
                text.TryWrite( $"POWERED DOWN / SAVES {fleet.ProductionRate( fleet.PowerSaving( body, facility ) ):0.#} EN/WK / CLICK TO RESTART", out length );
                _canvas.FitText( text[..length], detailX, detailY, detailWidth - 8, textSize, SpaceDraw.Amber );
                continue;
            } else if ( online ) {
                int upgrade = fleet.SiteUpgradeRemaining( body, facility );
                // A structure that draws power can be switched off from its row, to ride out a brownout.
                if ( fleet.PowerBlock( body, facility ) is null )
                    _canvas.Text( "OFF", x + width - 54, top + (pitch - glyphHeight - 2) / 2, textSize, fleet.PowerShortage ? SpaceDraw.Amber : Label );
                var (amount, kindText) = facility switch {
                    PlanetFacility.Mine or PlanetFacility.Skimmer => (fleet.ExtractionIncome( body, fleet.Tick ), "ORE TOTAL / CYCLE"),
                    PlanetFacility.SurfaceStore => (250, "ORE CAP / 100 ENERGY"),
                    PlanetFacility.OrbitalStore => (180, "ORE CAP / 250 ENERGY"),
                    PlanetFacility.Lab or PlanetFacility.Observatory => (fleet.SiteOutput( body, facility ), "SCI / CYCLE"),
                    PlanetFacility.Solar or PlanetFacility.Soletta => (fleet.SolarYield( fleet.SiteOutput( body, facility ), body ), $"EN / CYCLE / {fleet.ArraySunlight( body )}% SUN"),
                    PlanetFacility.SurfaceReactor => (fleet.SiteOutput( body, facility ), "ENERGY / CYCLE"),
                    PlanetFacility.Platform => (fleet.SiteOutput( body, facility ), "GUARD RATING"),
                    PlanetFacility.MassDriver => (fleet.SiteOutput( body, facility ), "ORE LIFTED / CYCLE"),
                    PlanetFacility.Hydroponics or PlanetFacility.Bioreactor => (fleet.FarmOutput( body, facility ), fleet.PowerShortage ? "FOOD/WK / BROWNOUT" : "FOOD / WEEK"),
                    PlanetFacility.Greenhouse => (fleet.FarmOutput( body, facility ), $"FOOD / WEEK / {fleet.Sunlight( body )}% SUN"),
                    PlanetFacility.Datacenter or PlanetFacility.ComputeStation => (fleet.SiteCompute( body, facility ),
                        fleet.PowerShortage ? "COMPUTE / NO POWER" : SiteClimateText( fleet, body, FleetSimulation.Facility( facility ).Layer )),
                    _ => (fleet.SiteOutput( body, facility ), "NAVAL CAPACITY")
                };
                int integrity = fleet.SiteIntegrity( body, facility );
                if ( integrity < 100 ) text.TryWrite( $"INTEGRITY {integrity}% / {(fleet.IsPirateControlled( body ) ? "BLOCKADED" : fleet.Energy == 0 ? "REPAIR NEEDS POWER" : "REPAIRING")}", out length );
                else if ( fleet.CrewShortfall( body, facility ) is { } shortHanded ) {
                    // Short of hands: say so in amber, so the reason for the low figure is on the row.
                    text.TryWrite( $"+{(kindText.Contains( "/ CYCLE", StringComparison.Ordinal ) ? fleet.ProductionRate( amount ) : amount):0.##} {shortHanded}", out length );
                    _canvas.FitText( text[..length], detailX, detailY, detailWidth - 57, textSize, SpaceDraw.Amber );
                    continue;
                }
                else if ( upgrade > 0 && plan.UpgradeLevels > 1 )
                    text.TryWrite( $"REFIT {fleet.NextUpgradeName( body, facility )} / {TimeLeft( upgrade, speed )}", out length );
                else if ( upgrade > 0 ) text.TryWrite( $"UPGRADING / {TimeLeft( upgrade, speed )}", out length );
                else {
                    decimal displayed = kindText.Contains( "/ CYCLE", StringComparison.Ordinal ) ? fleet.ProductionRate( amount ) : amount;
                    int level = fleet.SiteUpgradeLevel( body, facility );
                    text.TryWrite( $"+{displayed:0.##} {kindText}{(level > 0 ? LevelMarks[Math.Min( level, LevelMarks.Length - 1 )] : "")}", out length );
                }
                if ( upgrade <= 0 && fleet.SiteUpgradeLevel( body, facility ) < plan.UpgradeLevels )
                    _canvas.Text( "UP", x + width - 26, top + (pitch - glyphHeight - 2) / 2, textSize, fleet.UpgradeBlock( body, facility ) is null ? EnergyTint : Disabled );
            } else if ( block is not null && block.StartsWith( "NEED " ) ) {
                // Short of the price: keep the price on the row and say what is missing beside it.
                var cost = fleet.ConstructionCost( facility );
                string price = FormatPrice( cost.Ore, cost.Energy, cost.Science );
                string priceStatus = singleLine ? block : $"{price} / {block}";
                _canvas.FitText( priceStatus, detailX, detailY, detailWidth - 8, textSize, SpaceDraw.Amber );
                continue;
            } else if ( block is not null ) length = CopyStatus( block, text );
            else {
                var cost = fleet.ConstructionCost( facility );
                _canvas.FitText( FormatPrice( cost.Ore, cost.Energy, cost.Science ), detailX, detailY, detailWidth - 27, textSize, Label );
                Icon( HudIcon.Build, x + width - 24, top + MathF.Max( 1, (pitch - 13) / 2 ), 11, EnergyTint );
                continue;
            }
            float reserved = project ? 31 : online ? 58 : 8;
            _canvas.FitText( text[..length], detailX, detailY, detailWidth - reserved, textSize, online ? SpaceDraw.Cyan : Label );
        }
        if ( row == 0 ) _canvas.Text( !catalog ? "NO SITES BUILT OR ASSIGNED" : slots.For( catalogLayer ) == 0
            ? "NO BUILDABLE SLOTS HERE" : "ALL COMPATIBLE TYPES ASSIGNED", x + 10, y + SiteTop + 19, 1, Label );
        if ( !catalog ) {
            float footer = y + layout.InspectorHeight - 15;
            SiteSlotStrip( "SURFACE", x + 10, footer, slots.Surface, surface, fleet.SurfaceWorkLimit( body ) );
            SiteSlotStrip( "ORBIT", x + 111, footer, slots.Orbit, orbital, slots.Orbit );
        }
    }

    private static string FormatPrice( int ore, int energy, int science ) =>
        science > 0 ? $"{ore} ORE / {energy} EN / {science} SCI" : $"{ore} ORE / {energy} EN";

    private void SiteSlotStrip( string label, float x, float y, int slots, int occupied, int staffed ) {
        _canvas.Text( label, x, y + 2, 1, Label );
        float left = x + _canvas.TextWidth( label.Length, 1 ) + 6;
        if ( slots == 0 ) { _canvas.Text( "0", left, y + 2, 1, Disabled ); return; }
        for ( int slot = 0; slot < slots; ++slot ) {
            float cell = left + 12 * slot;
            _canvas.Rect( cell, y, 9, 9, slot < occupied ? SpaceDraw.Cyan : slot < staffed ? Label : Disabled );
            if ( slot >= occupied ) _canvas.Rect( cell + 1, y + 1, 7, 7, Well, 3 );
        }
    }

    // The rows the inspector lists: in the build catalog every type this layer can hold, with built ones after the rest, so
    // a depot or yard that is already up stays in view with its status; otherwise just what the body has.
    private static int SiteRows( FleetSimulation fleet, int body, bool catalog, SiteLayer catalogLayer, Span<PlanetFacility> rows ) {
        if ( catalog ) return fleet.CatalogSites( body, catalogLayer, rows );
        int count = 0;
        foreach ( var facility in FleetSimulation.Facilities )
            if ( fleet.SiteRemaining( body, facility ) >= 0 ) rows[count++] = facility;
        return count;
    }

    // Where the inspector puts its FOOD button, or null when the body keeps no food account or there is no room: beside the
    // climate order when that shows, otherwise in its place at the left of the build row.
    private static float? FoodButton( Layout layout, FleetSimulation fleet, int body ) {
        if ( !ShowsColonyPage( fleet, body ) && !ShowsExchangePage( fleet, body ) ) return null;
        float x = layout.InspectorX, width = layout.InspectorWidth;
        float left = ShowClimate( fleet, body ) ? x + 117 : x + 9;
        float limit = fleet.CanOpenYard( body ) ? x + width - 127 : x + width - 66;
        return left + 52 <= limit - 4 ? left : null;
    }

    private static bool ShowClimate( FleetSimulation fleet, int body ) => fleet.Researched( ResearchTopic.ClimateEngineering ) &&
        fleet.Planet( body ).Surveyed && fleet.Colonizable( body ) && fleet.NaturalHabitability( body ) is >= 20 and < 70;

    private static HudHit HitInspector( Layout layout, Vector2 point, int body, FleetSimulation fleet, bool catalog, SiteLayer catalogLayer, bool colonyView = false ) {
        float x = layout.InspectorX, width = layout.InspectorWidth;
        if ( !Contains( point, x, InspectorTop, width, body == 0 ? 60 : layout.InspectorHeight ) ) return default;
        if ( Contains( point, x + width - 29, InspectorTop + 6, 21, 21 ) ) return Planet( PlanetAction.Close );
        if ( body == 0 ) return new( HudAction.Panel );
        var status = fleet.Planet( body );
        if ( !status.Surveyed && Contains( point, x + width - 66, InspectorTop + 30, 57, 21 ) )
            return Planet( status.SurveyUnit is null ? PlanetAction.Survey : PlanetAction.CancelSurvey );
        if ( status.Surveyed && fleet.Colonizable( body ) && fleet.Colony( body ) is { Population: 0 } colony &&
             Contains( point, x + width - 77, InspectorTop + 30, 68, 21 ) )
            return new( colony.Ship is null ? HudAction.Colonize : HudAction.CancelColony, body );
        if ( !catalog && ShowClimate( fleet, body ) && Contains( point, x + 9, InspectorTop + 61, 104, 21 ) )
            return new( HudAction.Climate, body );
        if ( catalog && Contains( point, x + 9, InspectorTop + 61, 70, 21 ) ) return new( HudAction.BuildLayer, 1 + (int)SiteLayer.Surface );
        if ( catalog && Contains( point, x + 81, InspectorTop + 61, 58, 21 ) ) return new( HudAction.BuildLayer, 1 + (int)SiteLayer.Orbit );
        if ( !catalog && FoodButton( layout, fleet, body ) is { } food && Contains( point, food, InspectorTop + 61, 52, 21 ) )
            return new( HudAction.ToggleColonyView, body );
        if ( Contains( point, x + width - 66, InspectorTop + 61, 57, 21 ) ) return new( HudAction.ToggleBuildCatalog );
        if ( !catalog && fleet.CanOpenYard( body ) && Contains( point, x + width - 127, InspectorTop + 61, 57, 21 ) )
            return new( HudAction.OpenYard, body );
        if ( colonyView && !catalog && ShowsColonyPage( fleet, body ) ) {
            var supply = HitColonySupply( layout, point, fleet, body );
            return supply.Action != HudAction.None ? supply : new( HudAction.Panel );
        }
        if ( colonyView && !catalog && ShowsExchangePage( fleet, body ) ) {
            var exchange = HitExchange( layout, point, fleet, body );
            return exchange.Action != HudAction.None ? exchange : new( HudAction.Panel );
        }
        int row = 0;
        Span<PlanetFacility> sites = stackalloc PlanetFacility[FleetSimulation.FacilityCount];
        int rowCount = SiteRows( fleet, body, catalog, catalogLayer, sites );
        float pitch = layout.SiteRow( rowCount, catalog );
        foreach ( var facility in sites[..rowCount] ) {
            float top = InspectorTop + SiteTop + 5 + row++ * pitch;
            if ( !Contains( point, x + 8, top, width - 16, pitch - 2 ) ) continue;
            if ( catalog && fleet.SiteRemaining( body, facility ) < 0 ) return new( HudAction.BuildSite, (int)facility );
            if ( fleet.SiteRemaining( body, facility ) > 0 && point.X >= x + width - 28 )
                return new( HudAction.CancelSite, (int)facility );
            // A paused site's row sends the selected constructor back to finish it.
            if ( fleet.SitePaused( body, facility ) ) return new( HudAction.BuildSite, (int)facility );
            // A powered-down row restarts on a click; a working one's OFF switch powers it down.
            if ( fleet.SitePoweredDown( body, facility ) ) return new( HudAction.SitePower, (int)facility );
            if ( fleet.PowerBlock( body, facility ) is null && point.X >= x + width - 57 && point.X < x + width - 31 )
                return new( HudAction.SitePower, (int)facility );
            if ( fleet.SiteRemaining( body, facility ) == 0 && FleetSimulation.Facility( facility ).UpgradeBonus > 0 &&
                 fleet.SiteUpgradeRemaining( body, facility ) <= 0 &&
                 fleet.SiteUpgradeLevel( body, facility ) < FleetSimulation.Facility( facility ).UpgradeLevels && point.X >= x + width - 29 )
                return new( HudAction.UpgradeSite, (int)facility );
            if ( facility == PlanetFacility.Yard && fleet.YardAt( body ) == 0 ) return new( HudAction.OpenYard, body );
            break;
        }
        return new( HudAction.Panel );

        static HudHit Planet( PlanetAction action ) => new( HudAction.Planet, (int)action );
    }

    private readonly partial record struct Layout {
        internal float InspectorWidth => Width < 590 ? 227 : 282;
        internal float InspectorX => Width - InspectorWidth - 14;
        internal float InspectorHeight => MathF.Min( 302, Bottom - InspectorTop - 6 );
        internal float InspectorRow => MathF.Min( 30, (InspectorHeight - SiteTop - 22) / 8 );
        // Eight rows fill the panel above the slot footer. A longer list shares the panel more tightly; the build list has no
        // footer under it, so its rows take that space too. (A mass driver shares its rig's slot, so a full world can list nine.)
        internal float SiteRow( int rows, bool catalog ) =>
            rows <= 8 ? InspectorRow : MathF.Min( 30, (InspectorHeight - SiteTop - (catalog ? 8 : 22)) / rows );
        internal float FleetControls( FleetSimulation fleet ) => 70 + OutlinerHeight( fleet );
        internal float FlightCardTop( FleetSimulation fleet ) => FleetControls( fleet ) + (fleet.TrueScale ? 128 : 107);
    }

    // A datacenter's row says how cold its site is, because cold-logic research pays off only at cold sites.
    private static string SiteClimateText( FleetSimulation fleet, int body, SiteLayer layer ) => fleet.Climate( body, layer ) switch {
        FleetSimulation.SiteClimate.Hot => $"COMPUTE / {fleet.SiteKelvin( body, layer )} K HOT",
        FleetSimulation.SiteClimate.Cold => $"COMPUTE / {fleet.SiteKelvin( body, layer )} K COLD",
        FleetSimulation.SiteClimate.DeepCold => $"COMPUTE / {fleet.SiteKelvin( body, layer )} K DEEP COLD",
        _ => $"COMPUTE / {fleet.SiteKelvin( body, layer )} K"
    };

    // The mark after a row's figure for each finished upgrade: II for the first, III for the second refit, and so on.
    private static readonly string[] LevelMarks = ["", " / II", " / III", " / IV", " / V", " / VI", " / VII"];
}
