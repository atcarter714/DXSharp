using System.Numerics;

namespace FleetBattler;

// The fleet outliner's order line, readiness gauges and the quick orders under the fleet last picked in it.
internal enum QuickOrder { Home, Fuel, Repair, Duty, Count }

internal sealed partial class FleetHud {
    internal const float StripWidth = 30;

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
            FleetDuty.Construct when fleet.AssignedSite( unit.Squad ) is { } site => fleet.SiteEnRoute( site.Body, site.Facility )
                ? $"BUILD {SiteName( site.Facility )} AT {fleet.BodyName( site.Body )}{eta}"
                : $"BUILDING {SiteName( site.Facility )} {TimeLeft( fleet.SiteRemaining( site.Body, site.Facility ), speed ):c}",
            FleetDuty.Survey => $"SURVEY {at}{eta}",
            FleetDuty.Repair => $"REPAIR AT {at}{eta}",
            FleetDuty.Refit => $"REFIT AT {at}{eta}",
            FleetDuty.Return => $"RETURN TO {at}{eta}",
            FleetDuty.FuelRun => "FUEL DELIVERY",
            FleetDuty.Orbiting when arrival.Status == ArrivalStatus.Parked && fleet.TrueScale && body > 0 &&
                fleet.Physical.Ephemeris.SphereOfInfluence[body] <= 0 && fleet.CatalogBody( body ).Parent == arrival.Body => $"AT {at}",
            FleetDuty.Orbiting when arrival.Status == ArrivalStatus.Parked => arrival.Body >= 0 ? $"ORBIT {fleet.BodyName( arrival.Body )}" : "PARKED",
            FleetDuty.Orbiting => ArrivalCaption( arrival, fleet, speed ),
            FleetDuty.Transfer when arrival.Status == ArrivalStatus.Settling => $"INSERTION AT {at}",
            FleetDuty.Transfer when arrival.Status == ArrivalStatus.Approach => $"APPROACH {at} {TimeLeft( arrival.Ticks, speed ):c}",
            FleetDuty.Transfer => at.Length > 0 ? $"TO {at}{eta}" : $"TRANSFER{eta}",
            _ => "HOLDING / AWAITING ORDERS"
        };
    }

    private void DutyLine( FleetSimulation fleet, FleetSelection unit, FleetArrival arrival, float speed, float x, float y, float width ) {
        var duty = fleet.Duty( unit );
        var tint = duty is FleetDuty.Stranded ? HungryTint : duty is FleetDuty.Attack or FleetDuty.Return ? SpaceDraw.Amber
            : duty is FleetDuty.Construct ? EnergyTint
            : duty is FleetDuty.Holding ? Label : SpaceDraw.Cyan;
        string caption = DutyCaption( fleet, unit, arrival, speed );
        if ( duty is FleetDuty.Construct && fleet.AssignedSite( unit.Squad ) is { } site ) {
            if ( fleet.SiteEnRoute( site.Body, site.Facility ) ) caption = $"TO {fleet.BodyName( site.Body )}";
            else {
                float progress = Math.Clamp( 1f - (float)fleet.SiteRemaining( site.Body, site.Facility ) / fleet.ConstructionDuration( site.Facility ), 0, 1 );
                caption = $"BUILD {progress:P0}";
                _canvas.Rect( x, y + 7, width, 1, Panel, 3 );
                if ( progress > 0 ) _canvas.Rect( x, y + 7, width * progress, 1, tint, 4 );
                y -= 2;
            }
        } else if ( !HudCanvas.Fits( caption.Length, width, .8f, _canvas.Scale ) && arrival.Body >= 0 &&
                    duty is FleetDuty.Transfer or FleetDuty.Voyage )
            caption = $"TO {fleet.BodyName( arrival.Body )}";
        _canvas.FitText( caption, x, y, width, .8f, tint );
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
        StripButton( x, top, "HOME", fleet.YardCount > 0 || fleet.Established, false );
        StripButton( x + StripWidth + 1, top, "FUEL", fleet.TrueScale, false );
        StripButton( x + (StripWidth + 1) * 2, top, "FIX", fleet.YardCount > 0, false );
        bool automates = fleet.CanAutomate( squad );
        string duty = automates ? "AUTO" : fleet.Stance( squad ) switch {
            FleetStance.Aggressive => "AGGR", FleetStance.Passive => "PASV", _ => "NORM"
        };
        StripButton( x + (StripWidth + 1) * 3, top, duty, true, automates ? fleet.Automated( squad ) : fleet.Stance( squad ) == FleetStance.Aggressive );
    }

    // A strip button is narrower than a panel button, so its word is set smaller and centred to fit whole.
    private void StripButton( float x, float top, string label, bool enabled, bool selected ) {
        _canvas.Rect( x, top, StripWidth, 21, selected ? Active : Well );
        if ( selected ) _canvas.Rect( x, top, 2, 21, SpaceDraw.Cyan, 3 );
        float size = _canvas.Fitted( label.Length, StripWidth - 4, .8f );
        float wide = _canvas.TextWidth( label.Length, size ) - _canvas.TextWidth( 1, size ) / 6;
        _canvas.FitText( label, x + MathF.Max( 2, (StripWidth - wide) / 2 ), top + 7, StripWidth - 4, size,
            selected ? White : enabled ? SpaceDraw.Cyan : Disabled );
    }

    internal static IEnumerable<(int Squad, int Ship)> OutlinerRowsForTest( FleetSimulation fleet, HudPanels panels ) =>
        OutlinerRows( fleet, panels );

    private static QuickOrder QuickOrderAt( float x ) =>
        (QuickOrder)Math.Clamp( (int)((x - 32) / (StripWidth + 1)), 0, (int)QuickOrder.Count - 1 );
}
