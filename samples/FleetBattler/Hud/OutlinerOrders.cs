using System.Numerics;

namespace FleetBattler;

// The fleet outliner's order line, readiness gauges and the quick orders under the fleet last picked in it.
internal enum QuickOrder { Home, Fuel, Repair, Duty, Count }

internal sealed partial class FleetHud {
    private const float StripWidth = 30;

    // What the unit is doing, in a few words: the order, where, and when it gets there.
    private string DutyCaption( FleetSimulation fleet, FleetSelection unit, FleetArrival arrival, float speed ) {
        var duty = fleet.Duty( unit );
        int planned = fleet.Plan( unit ).Body;
        int body = planned >= 0 ? planned : arrival.Body;
        string at = body >= 0 ? fleet.BodyName( body ) : "";
        string eta = arrival.Ticks > 0 && arrival.Status is ArrivalStatus.Scheduled or ArrivalStatus.Estimated
            ? $" {TimeLeft( arrival.Ticks, speed ):c}" : "";
        return duty switch {
            FleetDuty.Auto => fleet.DutyText( unit.Squad ) ?? "AUTO",
            FleetDuty.Voyage or FleetDuty.Stranded => ArrivalCaption( arrival, fleet, speed ),
            FleetDuty.Attack => "ATTACKING",
            FleetDuty.Survey => $"SURVEY {at}{eta}",
            FleetDuty.Repair => $"REPAIR AT {at}{eta}",
            FleetDuty.Refit => $"REFIT AT {at}{eta}",
            FleetDuty.Return => $"RETURN TO {at}{eta}",
            FleetDuty.FuelRun => "FUEL DELIVERY",
            FleetDuty.Orbiting => arrival.Body >= 0 ? $"ORBIT {fleet.BodyName( arrival.Body )}" : "PARKED",
            FleetDuty.Transfer when arrival.Status == ArrivalStatus.Settling => $"INSERTION AT {at}",
            FleetDuty.Transfer => at.Length > 0 ? $"TO {at}{eta}" : $"TRANSFER{eta}",
            _ => "HOLDING / AWAITING ORDERS"
        };
    }

    private void DutyLine( FleetSimulation fleet, FleetSelection unit, FleetArrival arrival, float speed, float x, float y, float width ) {
        var duty = fleet.Duty( unit );
        var tint = duty is FleetDuty.Stranded ? HungryTint : duty is FleetDuty.Attack or FleetDuty.Return ? SpaceDraw.Amber
            : duty is FleetDuty.Holding ? Label : SpaceDraw.Cyan;
        _canvas.FitText( DutyCaption( fleet, unit, arrival, speed ), x, y, width, .8f, tint );
    }

    // Two upright gauges at a row's right edge: hull on the left, the limiting ship's propellant on the right.
    private void ReadinessGauges( FleetReadiness readiness, float x, float top ) {
        Gauge( x, top, readiness.Hull, readiness.Hull < .3f ? HungryTint : readiness.Hull < .6f ? SpaceDraw.Amber : SpaceDraw.Cyan );
        if ( readiness.Fuelled )
            Gauge( x + 5, top, readiness.Propellant, readiness.Propellant < .1f ? HungryTint
                : readiness.Propellant < FleetSimulation.LowPropellantFraction ? SpaceDraw.Amber : EnergyTint );
    }

    private void Gauge( float x, float top, float share, Vector4 tint ) {
        const float height = 17;
        _canvas.Rect( x, top, 3, height, Panel, 1 );
        float filled = MathF.Round( height * Math.Clamp( share, 0, 1 ) );
        if ( filled > 0 ) _canvas.Rect( x, top + height - filled, 3, filled, tint, 3 );
    }

    // HOME flies the fleet back to its yard, FUEL calls the nearest tanker, FIX books a repair, and the last button puts
    // civilian hulls on AUTO or cycles a warship's stance.
    private void QuickOrderStrip( FleetSimulation fleet, int squad, float top ) {
        float x = 32;
        Button( x, top, StripWidth, "HOME", fleet.YardCount > 0 || fleet.Established );
        Button( x + StripWidth + 1, top, StripWidth, "FUEL", fleet.TrueScale );
        Button( x + (StripWidth + 1) * 2, top, StripWidth, "FIX", fleet.YardCount > 0 );
        string duty = fleet.CanAutomate( squad ) ? "AUTO" : fleet.Stance( squad ) switch {
            FleetStance.Aggressive => "AGGR", FleetStance.Passive => "PASV", _ => "NORM"
        };
        Button( x + (StripWidth + 1) * 3, top, StripWidth, duty, true,
            fleet.CanAutomate( squad ) ? fleet.Automated( squad ) : fleet.Stance( squad ) == FleetStance.Aggressive );
    }

    internal static IEnumerable<(int Squad, int Ship)> OutlinerRowsForTest( FleetSimulation fleet, HudPanels panels ) =>
        OutlinerRows( fleet, panels );

    private static QuickOrder QuickOrderAt( float x ) =>
        (QuickOrder)Math.Clamp( (int)((x - 32) / (StripWidth + 1)), 0, (int)QuickOrder.Count - 1 );
}
