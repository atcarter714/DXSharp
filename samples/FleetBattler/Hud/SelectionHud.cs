using System.Numerics;

namespace FleetBattler;

internal sealed partial class FleetHud {
    private string ArrivalCaption( FleetArrival arrival, FleetSimulation fleet, float speed, bool destination = false ) {
        string label = arrival.Status switch {
            ArrivalStatus.Scheduled => $"ETA {TimeLeft( arrival.Ticks, speed ):c}",
            ArrivalStatus.Estimated => $"EST ETA {TimeLeft( arrival.Ticks, speed ):c}",
            ArrivalStatus.Planning => "ETA PENDING",
            ArrivalStatus.Settling => "ORBIT INSERTION",
            ArrivalStatus.Approach => $"CAPTURE BURN IN {TimeLeft( arrival.Ticks, speed ):c}",
            ArrivalStatus.OutOfRange => "ROUTE OUT OF RANGE",
            ArrivalStatus.Stranded => "STRANDED",
            ArrivalStatus.Mixed => "MULTIPLE DESTINATIONS",
            ArrivalStatus.Leaving => $"LEAVING / EDGE IN {TimeLeft( arrival.Ticks, speed ):c}",
            ArrivalStatus.Braking => $"BRAKING / ORBIT IN {TimeLeft( arrival.Ticks, speed ):c}",
            _ => "PARKED"
        };
        return destination && arrival.Body >= 0 ? $"{fleet.BodyName( arrival.Body )} / {label}" : label;
    }

    private static Vector4 SelectionDetailsArea( Layout layout ) =>
        new( layout.Width - 311, 242, 297, MathF.Min( 246, FeedStackTop( layout ) - 248 ) );

    private void SelectionDetails( Layout layout, FleetSimulation fleet, ReadOnlySpan<bool> selected, FleetSelection unit, float speed,
        Vector4? area = null ) {
        var panel = area ?? SelectionDetailsArea( layout );
        if ( panel.W < 90 ) return;
        float x = panel.X, y = panel.Y;
        PanelAt( x, y, panel.Z, panel.W, SpaceDraw.Cyan );
        bool single = unit.IsShip && fleet.Alive( unit.Ship );
        var role = fleet.Role( unit.Squad );
        Art( HullArt( role ), x + 9, y + 9, 56, 39 );
        Span<char> line = stackalloc char[66];
        string heading = single ? fleet.ShipName( unit.Ship ) ?? FleetSimulation.RoleName( role ) : "FLEET READINESS";
        _canvas.FitText( heading, x + 74, y + 8, 210, 1.4f, White );
        var (count, hull, maximum) = MeasureSelection( fleet, selected );
        var navigation = single ? fleet.RoutePhase( unit ) : NavigationPhase.Parked;
        if ( single ) {
            // The ship's class and what it is for, under its name, so a named hull never reads as a mystery.
            var definition = GameCatalog.Hull( role );
            _canvas.FitText( $"{definition.Name} CLASS / {(FleetSimulation.IsWarship( role ) ? "WARSHIP" : "CIVILIAN")}", x + 74, y + 22, 212, .95f,
                FleetSimulation.IsWarship( role ) ? EnergyTint : ScienceTint );
            _canvas.FitText( definition.Purpose, x + 74, y + 32, 212, .8f, Label );
            var order = fleet.Plan( unit );
            var phase = navigation == NavigationPhase.Parked && fleet.TrueScale && order.Body > 0 &&
                fleet.Physical.Ephemeris.SphereOfInfluence[order.Body] <= 0 ? "HOLD STATION" : PhaseName( navigation );
            string position = order.Body >= 0 ? fleet.BodyName( order.Body ) : order.Target >= 0 ? "HOSTILE CONTACT" : "OPEN SPACE";
            _canvas.FitText( $"{position} / {phase}", x + 74, y + 43, 212, 1, SpaceDraw.Cyan );
        } else {
            line.TryWrite( $"{count} HULLS / {fleet.SelectionStance( selected )}", out int n );
            _canvas.FitText( line[..n], x + 74, y + 32, 212, 1, SpaceDraw.Cyan );
        }

        if ( single ) { hull = fleet.Hull( unit.Ship ); maximum = FleetSimulation.MaxHull( role ); }
        Icon( HudIcon.Health, x + 10, y + 59, 13, SpaceDraw.Cyan );
        line.TryWrite( $"HULL {hull}/{maximum}", out int length );
        _canvas.Text( line[..length], x + 29, y + 62, 1, White );
        Progress( new( x + 151, y + 64 ), 132, maximum == 0 ? 0 : (float)hull / maximum, SpaceDraw.Cyan );
        if ( panel.W < 120 ) return;
        if ( !single ) {
            _canvas.FitText( ArrivalCaption( fleet.ArrivalForSelection( selected ), fleet, speed, destination: true ),
                x + 10, y + 83, 275, 1, SpaceDraw.Cyan );
            int row = 0, limit = Math.Max( 0, (int)((panel.W - 112) / 15) );
            for ( int ship = 0; ship < Math.Min( selected.Length, fleet.Count ) && row < limit; ++ship ) {
                if ( !selected[ship] || !fleet.Alive( ship ) ) continue;
                string name = fleet.ShipName( ship ) ?? FleetSimulation.RoleName( fleet.Role( fleet.SquadronOf( ship ) ) );
                var arrival = fleet.ArrivalForShip( ship );
                _canvas.FitText( name, x + 10, y + 101 + row * 15, 91, .8f, White );
                _canvas.FitText( ArrivalCaption( arrival, fleet, speed, destination: true ), x + 105, y + 101 + row++ * 15, 180, .8f, Label );
            }
            if ( row < count ) _canvas.FitText( $"{count - row} MORE IN OUTLINER", x + 10, y + 101 + row * 15, 275, .8f, Label );
            else {
                float compositionTop = 108 + row * 15;
                DrawComposition( fleet, selected, x + 10, y + compositionTop, panel.W - compositionTop - 7 );
            }
            return;
        }

        var fuel = fleet.Propellant( unit );
        if ( fuel is { } propellant )
            line.TryWrite( $"PROPELLANT {propellant.Fraction:P0} / {propellant.DeltaV:F1} KM/S LEFT", out length );
        else {
            var flight = fleet.Flight( unit.Squad );
            line.TryWrite( $"CRUISE {flight.Cruise:F0} / THRUST {flight.Acceleration:F0}", out length );
        }
        Icon( HudIcon.Retreat, x + 10, y + 81, 12, EnergyTint );
        _canvas.FitText( line[..length], x + 29, y + 84, 252, 1, Label );
        if ( fuel is { } gauge ) Progress( new( x + 29, y + 96 ), 252, gauge.Fraction, gauge.Fraction < .2f ? EnergyTint : SpaceDraw.Cyan );
        int ticks = fleet.ScheduledArrivalTicks( unit );
        int departure = fleet.DepartureTicks( unit );
        if ( navigation == NavigationPhase.Stranded ) length = CopyStatus( fleet.StrandedStatus( unit ), line );
        else if ( fleet.FuelRecipient( unit ) is >= 0 and var recipient )
            line.TryWrite( $"FUEL DELIVERY / {fleet.ShipName( recipient ) ?? FleetSimulation.RoleName( fleet.Role( fleet.SquadronOf( recipient ) ) )}", out length );
        else if ( departure > 0 ) line.TryWrite( $"DEPART IN {TimeLeft( departure, speed )}", out length );
        else if ( ticks > 0 ) line.TryWrite( $"ARRIVAL IN {TimeLeft( ticks, speed )}", out length );
        else if ( navigation != NavigationPhase.Parked ) length = CopyStatus( PhaseName( navigation ), line );
        else line.TryWrite( $"{FleetSimulation.RoleName( role )} / {fleet.Service( unit )}", out length );
        Icon( HudIcon.Orders, x + 10, y + 99, 12, ScienceTint );
        _canvas.FitText( line[..length], x + 29, y + 102, 256, 1, Label );
        int detailTop = 123;
        if ( fuel is { } local && panel.W >= 155 ) {
            double required = fleet.RouteFuelRequired( unit );
            if ( required > 0 ) {
                _canvas.FitText( $"PLAN NEEDS {required:F2} KM/S / HAVE {local.DeltaV:F2}", x + 11, y + detailTop, 275, 1, EnergyTint );
                string recovery = local.Fraction < .99f ? "REFUEL OR PICK A CLOSER DESTINATION"
                    : !fleet.DriveUpgrade ? $"RESEARCH {FleetSimulation.Tech( ResearchTopic.Drive ).Name} / REFIT AT PORT"
                    : "TRY A FLYBY, DIFFERENT WINDOW OR DRIVE FIT";
                _canvas.FitText( recovery, x + 11, y + detailTop + 13, 275, .9f, Label );
            } else if ( fleet.RefuelsAt( local.Body ) )
                _canvas.FitText( $"AUTO REFUEL IN ORBIT AT {fleet.BodyName( local.Body )}", x + 11, y + detailTop, 275, 1, EnergyTint );
            else {
                _canvas.FitText( "AUTO REFUEL IN ORBIT AT EARTH, LUNA, OR COLONIES", x + 11, y + detailTop, 275, 1, EnergyTint );
                _canvas.FitText( fleet.NeedsPropellant( unit.Ship ) ? fleet.RescueUnderWay( unit.Ship ) ? "TANKER ON THE WAY"
                    : "PRESS RESCUE OR USE FUEL ON THIS SHIP IN THE OUTLINER" : "OR SELECT A DONOR AND SHIFT-RIGHT-CLICK THIS SHIP",
                    x + 11, y + detailTop + 13, 275, 1, EnergyTint );
            }
            detailTop += 30;
        }
        if ( role == HullRole.Tanker && panel.W >= detailTop + 14 ) {
            _canvas.FitText( $"FUEL HOLD {fleet.FuelCargo( unit.Ship ):F0} T / AUTO-FEEDS DRIVE", x + 11, y + detailTop, 275, 1, EnergyTint );
            detailTop += 15;
        }
        if ( fleet.DutyText( unit.Squad ) is { } duty && panel.W >= detailTop + 14 ) {
            _canvas.FitText( duty, x + 11, y + detailTop, 275, 1, EnergyTint );
            detailTop += 15;
        }
        if ( !FleetSimulation.IsWarship( role ) ) {
            if ( panel.W >= detailTop + 20 )
                _canvas.WrapText( role switch {
                    HullRole.Scout => "SURVEY UNSCANNED BODIES. HOLDS POSITION WHILE ITS SENSOR SWEEP RUNS.",
                    HullRole.Miner => "BUILDS AND SERVICES ORBITAL SITES. REQUIRES A SURVEY BEFORE CONSTRUCTION.",
                    HullRole.Tanker => "SHIFT-RIGHT-CLICK A FRIENDLY SHIP ON THE MAP OR IN THE OUTLINER TO SEND THIS TANKER. RESCUE FINDS A SHIP RUNNING LOW. RELOADS AT SUPPLIED ORBITS.",
                    HullRole.Prospector => "MINES ORE AT AN ASTEROID BELT. ON AUTO IT RETURNS TO THE NEAREST BELT IT CAN REACH.",
                    HullRole.Freighter => "CARRIES FOOD TO COLONIES. ON AUTO IT TAKES THE COLONY WHOSE STORES RUN OUT SOONEST.",
                    HullRole.Colony => "CARRIES SETTLERS TO A SURVEYED BODY WITH A LANDING DEPOT.",
                    _ => "CIVILIAN SUPPORT HULL."
                }, x + 11, y + detailTop, 275, panel.W - detailTop - 5, 1, Label );
            return;
        }
        if ( panel.W < detailTop + 22 ) return;
        var fit = fleet.Loadout( unit.Ship );
        line.TryWrite( $"SHIELD {fleet.Shield( unit.Ship )}/{fit.Shield}   ARMOR {fleet.Armor( unit.Ship )}/{fit.Armor}", out length );
        _canvas.Text( line[..length], x + 11, y + detailTop, 1, White );
        for ( int i = 0; i < (int)ModuleSlot.Count && detailTop + 31 + 14 * i < panel.W; ++i ) {
            float top = y + detailTop + 20 + 14 * i;
            _canvas.Rect( x + 9, top, 279, 13, Well );
            Icon( HudSprites.For( (ModuleSlot)i, GameCatalog.Module( ModuleSlot.Weapon, fit.Variant( ModuleSlot.Weapon ) ).Family ),
                x + 11, top + 2, 9, Label );
            _canvas.Text( ModuleLabels[i], x + 27, top + 3, 0.93f, Label );
            _canvas.FitText( fit.Installed( (ModuleSlot)i ), x + 99, top + 3, 184, 0.93f, White );
        }
    }

    private static (int Count, int Hull, int Maximum) MeasureSelection( FleetSimulation fleet, ReadOnlySpan<bool> selected ) {
        int count = 0, hull = 0, maximum = 0;
        for ( int ship = 0; ship < Math.Min( fleet.Count, selected.Length ); ++ship ) {
            if ( !selected[ship] || !fleet.Alive( ship ) ) continue;
            ++count;
            hull += fleet.Hull( ship );
            maximum += FleetSimulation.MaxHull( fleet.Role( fleet.SquadronOf( ship ) ) );
        }
        return (count, hull, maximum);
    }

    private void DrawComposition( FleetSimulation fleet, ReadOnlySpan<bool> selected, float x, float y, float height ) {
        Span<int> roles = stackalloc int[Enum.GetValues<HullRole>().Length];
        for ( int ship = 0; ship < Math.Min( fleet.Count, selected.Length ); ++ship )
            if ( selected[ship] && fleet.Alive( ship ) ) ++roles[(int)fleet.Role( fleet.SquadronOf( ship ) )];
        Span<char> line = stackalloc char[32];
        int row = 0;
        for ( int i = 0; i < roles.Length && (row + 1) * 23 <= height; ++i ) {
            if ( roles[i] == 0 ) continue;
            float top = y + row++ * 23;
            var role = (HullRole)i;
            _canvas.Rect( x, top, 276, 21, Well );
            Art( HullArt( role ), x + 1, top + 1, 27, 19 );
            line.TryWrite( $"{FleetSimulation.RoleName( role )} / {roles[i]}", out int length );
            _canvas.Text( line[..length], x + 35, top + 7, 1, White );
        }
    }
}
