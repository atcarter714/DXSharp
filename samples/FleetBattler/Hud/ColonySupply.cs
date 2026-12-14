using System.Numerics;

namespace FleetBattler;

// The planet inspector's colony page: a colony's food store, last week's account, housing and workforce, what limits its
// growth, any shortage warning and the food route feeding it, with the two orders that fix a shortfall: rations and a
// freighter run from Earth. Earth's page shows its export store and the routes leaving it.
internal sealed partial class FleetHud {
    private const float SupplyLine = 14, SupplyButtons = SiteTop + 5;

    internal static bool ShowsColonyPage( FleetSimulation fleet, int body ) => fleet.FoodActive && fleet.FoodAccount( body );

    private static string LegName( RouteLeg leg ) => leg switch {
        RouteLeg.Loading => "LOADING", RouteLeg.Outbound => "OUTBOUND", RouteLeg.Inbound => "INBOUND",
        RouteLeg.Held => "HELD / OTHER ORDERS", RouteLeg.Returning => "BRINGING CARGO HOME", _ => "IDLE"
    };

    private void ColonySupply( Layout layout, FleetSimulation fleet, int body, FleetSelection? unit, float speed ) {
        float x = layout.InspectorX, y = InspectorTop, width = layout.InspectorWidth;
        bool exports = fleet.HomeworldExports( body );
        float top = y + SupplyButtons + (exports ? 0 : 39);
        Span<char> text = stackalloc char[72];
        int length;
        var week = fleet.FoodWeek( body );
        int stock = fleet.FoodStock( body ), capacity = fleet.FoodCapacity( body );
        if ( exports ) {
            text.TryWrite( $"EXPORT STORE {stock}/{capacity} FOOD", out length );
            Line( text[..length], 0, White );
            Line( "RESERVED FOR EXPORT / COLONIES HAVE LOCAL STORES", 1, Label );
            text.TryWrite( $"+{week.Produced} SURPLUS  -{week.Exported} SHIPPED  +{week.Returned} BACK", out length );
            Line( text[..length], 2, SpaceDraw.Cyan );
            if ( week.Overflow > 0 ) {
                text.TryWrite( $"-{week.Overflow} SOLD ON THE HOME MARKET", out length );
                Line( text[..length], 3, Label );
            }
            int row = 4;
            foreach ( var route in fleet.FoodRoutes ) {
                if ( !route.Active || route.Origin != body || row > 9 ) continue;
                text.TryWrite( $"TO {fleet.BodyName( route.Destination )} / {route.Aboard} ABOARD / {LegName( route.Leg )}", out length );
                Line( text[..length], row++, SpaceDraw.Cyan );
            }
            if ( row == 4 ) Line( "NO FOOD ROUTES / SET ONE FROM A COLONY", 4, Label );
            return;
        }

        int cover = fleet.FoodCoverTenths( body );
        if ( cover < 0 ) text.TryWrite( $"STORE {stock}/{capacity} FOOD", out length );
        else text.TryWrite( $"STORE {stock}/{capacity} FOOD / {cover / 10}.{cover % 10} WK COVER", out length );
        Line( text[..length], 0, White );
        Line( "LAST WEEK", 1, Label );
        text.TryWrite( $"+{week.Produced} GROWN  +{week.Delivered} IN  -{week.Consumed} EATEN", out length );
        Line( text[..length], 2, SpaceDraw.Cyan );
        int loss = week.Exported + week.Overflow;
        if ( loss > 0 || week.Returned > 0 || week.Shortfall > 0 ) {
            text.TryWrite( $"-{week.Exported} OUT  -{week.Overflow} SPOILED  {week.Shortfall} UNFED", out length );
            Line( text[..length], 3, week.Shortfall > 0 ? SpaceDraw.Amber : Label );
        }
        var colony = fleet.Colony( body );
        text.TryWrite( $"HOUSING {colony.Population}/{colony.Housing} / {fleet.Workers( body )} WORKERS / {fleet.Dependants( body )} YOUNG", out length );
        Line( text[..length], 4, White );
        if ( fleet.GrowthLimit( body ) is { } limit ) Line( limit, 5, Label, "GROWTH / " );
        else {
            if ( fleet.WellFed( body ) ) text.TryWrite( $"GROWTH / WELL FED / NEXT SETTLER IN {TimeLeft( fleet.GrowthRemaining( body ), speed )}", out length );
            else text.TryWrite( $"GROWTH / NEXT SETTLER IN {TimeLeft( fleet.GrowthRemaining( body ), speed )}", out length );
            Line( text[..length], 5, SpaceDraw.Cyan );
        }
        int shortage = fleet.FoodShortageWeeks( body );
        if ( shortage > 0 ) {
            text.TryWrite( $"SHORTAGE WEEK {shortage} / SETTLERS LEAVE AFTER {FleetSimulation.Food.GraceWeeks}", out length );
            Line( text[..length], 6, SpaceDraw.Amber );
        } else if ( fleet.FoodWarning( body ) ) {
            text.TryWrite( $"STORES RUN OUT IN {fleet.FoodRunway( body )} WK / SEND FOOD OR RATION", out length );
            Line( text[..length], 6, SpaceDraw.Amber );
        } else Line( fleet.Rationing( body ) ? "ON RATIONS / GROWTH PAUSED" : "SUPPLY STEADY", 6, fleet.Rationing( body ) ? SpaceDraw.Amber : Label );

        int index = fleet.FoodRouteTo( body );
        if ( index < 0 ) index = HeldRouteTo( fleet, body );
        if ( index >= 0 ) {
            var route = fleet.FoodRoutes[index];
            text.TryWrite( $"FROM {fleet.BodyName( route.Origin )} / {route.Aboard} ABOARD / {LegName( route.Leg )}", out length );
            Line( text[..length], 7, SpaceDraw.Cyan );
        } else Line( "NO FOOD ROUTE", 7, Label );

        text.TryWrite( $"NEXT WEEK / +{fleet.FoodProduction( body )} GROWN -{fleet.FoodDemand( body )} NEEDED", out length );
        Line( text[..length], 8, fleet.FoodProduction( body ) < fleet.FoodDemand( body ) ? EnergyTint : Label );
        text.TryWrite( $"{fleet.SurfaceWorkLimit( body )} STAFFED SURFACE SLOTS / YARD AT {FleetSimulation.YardPopulation} POP", out length );
        Line( text[..length], 9, Label );

        float buttons = y + SupplyButtons;
        if ( buttons + 21 > y + layout.InspectorHeight - 20 ) return;
        Button( x + 9, buttons, 96, fleet.Rationing( body ) ? "END RATIONS" : "RATION", true, fleet.Rationing( body ) );
        if ( index >= 0 ) Button( x + 109, buttons, 104, "END ROUTE", true );
        else {
            int squad = RouteFreighter( fleet, unit );
            string? block = squad < 0 ? "BUILD A FREIGHTER AT A YARD" : fleet.FoodRouteBlock( squad, FleetSimulation.Homeworld, body );
            Button( x + 109, buttons, 104, "FOOD ROUTE", block is null );
            if ( block is not null ) _canvas.FitText( block, x + 10, buttons + 26, width - 20, 1, Label );
        }

        void Line( ReadOnlySpan<char> line, int row, Vector4 tint, ReadOnlySpan<char> prefix = default ) {
            float lineY = top + row * SupplyLine;
            if ( lineY + 10 > y + layout.InspectorHeight - 5 ) return;
            if ( prefix.IsEmpty ) { _canvas.FitText( line, x + 10, lineY, width - 20, 1, tint ); return; }
            _canvas.Text( prefix, x + 10, lineY, 1, Label );
            float shift = _canvas.TextWidth( prefix.Length, 1 );
            _canvas.FitText( line, x + 10 + shift, lineY, width - 20 - shift, 1, tint );
        }
    }

    // A route to body that the player has held with other orders, so the page can still show it and end it.
    private static int HeldRouteTo( FleetSimulation fleet, int body ) {
        var routes = fleet.FoodRoutes;
        for ( int i = 0; i < routes.Length; ++i )
            if ( routes[i].Active && routes[i].Destination == body ) return i;
        return -1;
    }

    // The freighter a food route order would use: the selected one, or the first freighter with no route.
    internal static int RouteFreighter( FleetSimulation fleet, FleetSelection? unit ) =>
        unit is { } selected && fleet.Role( selected.Squad ) == HullRole.Freighter && fleet.FoodRouteOf( selected.Squad ) < 0
            ? selected.Squad : fleet.IdleFreighter( );

    private static HudHit HitColonySupply( Layout layout, Vector2 point, FleetSimulation fleet, int body ) {
        float x = layout.InspectorX, y = InspectorTop + SupplyButtons;
        if ( fleet.HomeworldExports( body ) || y + 21 > InspectorTop + layout.InspectorHeight - 20 ) return default;
        if ( Contains( point, x + 9, y, 96, 21 ) ) return new( HudAction.Rations, body );
        if ( Contains( point, x + 109, y, 104, 21 ) )
            return new( fleet.FoodRouteTo( body ) >= 0 || HeldRouteTo( fleet, body ) >= 0 ? HudAction.EndFoodRoute : HudAction.FoodRoute, body );
        return default;
    }
}
