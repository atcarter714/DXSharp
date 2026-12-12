using System.Numerics;

namespace FleetBattler;

// The planet inspector's exchange page for the belt organizations. An organization's home shows its exchange: its
// stores, the player's standing, lot prices for food and ore, what it did last week and the state of the claim it
// presses, with buy, sell and pact orders. The contested claim shows the tension or the dispute over it, with mediation
// and the order to back either side.
internal sealed partial class FleetHud {
    private const float ExchangeColumn = 72;

    internal static bool ShowsExchangePage( FleetSimulation fleet, int body ) =>
        fleet.OrganizationsActive && (fleet.OrganizationOwning( body ) >= 0 || IsContestedClaim( fleet, body ));

    private static bool IsContestedClaim( FleetSimulation fleet, int body ) => fleet.OrganizationsActive && body == FleetSimulation.Belt.Charters[0].Claim;

    // The organization whose exchange body shows: the one at home there; -1 on the contested claim.
    private static int ExchangeOrganization( FleetSimulation fleet, int body ) {
        for ( int org = 0; org < FleetSimulation.OrganizationCount; ++org )
            if ( fleet.OrganizationCharterOf( org ).Home == body ) return org;
        return -1;
    }

    // The first word of an organization's name, for buttons: CERES, HELIX.
    private static ReadOnlySpan<char> ShortName( FleetSimulation fleet, int org ) {
        string name = fleet.OrganizationName( org );
        int space = name.IndexOf( ' ' );
        return space > 0 ? name.AsSpan( 0, space ) : name;
    }

    private static string DecisionName( OrganizationAction action ) => action switch {
        OrganizationAction.Trade => "TRADED", OrganizationAction.Press => "PRESSED CLAIM", OrganizationAction.Research => "RESEARCHED",
        OrganizationAction.Idle => "HELD", _ => ""
    };

    private void ExchangePage( Layout layout, FleetSimulation fleet, int body ) {
        float x = layout.InspectorX, y = InspectorTop, width = layout.InspectorWidth;
        float top = y + SiteTop + 5;
        Span<char> text = stackalloc char[96];
        int length;
        var table = FleetSimulation.Belt;
        int org = ExchangeOrganization( fleet, body );
        float buttons = y + SupplyButtons;
        bool room = buttons + 21 <= y + layout.InspectorHeight - 20;
        if ( org < 0 ) {
            Line( "CONTESTED CLAIM", 0, White );
            for ( int side = 0; side < FleetSimulation.OrganizationCount; ++side ) {
                text.TryWrite( $"{fleet.OrganizationName( side )} / {fleet.OrganizationCharterOf( side ).ClaimName}", out length );
                Line( text[..length], 1 + side, Label );
            }
            ClaimLine( 3 );
            if ( fleet.DisputeOpen ) Line( "TRADE BETWEEN THEM HALTED", 4, SpaceDraw.Amber );
            if ( !room ) return;
            string? block = fleet.MediationBlock( );
            text.TryWrite( $"MEDIATE {table.MediateCost}E", out length );
            Button( x + 9, buttons, 68, text[..length], block is null );
            for ( int side = 0; side < FleetSimulation.OrganizationCount; ++side ) {
                text.TryWrite( $"BACK {ShortName( fleet, side )}", out length );
                Button( x + 9 + (side + 1) * ExchangeColumn, buttons, 68, text[..length], fleet.DisputeOpen );
            }
            if ( block is not null && block != "NO DISPUTE" ) _canvas.FitText( block, x + 10, buttons + 26, width - 20, 1, Label );
            return;
        }

        var charter = fleet.OrganizationCharterOf( org );
        text.TryWrite( $"{charter.Exchange} / {fleet.OrganizationName( org )}", out length );
        Line( text[..length], 0, White );
        if ( fleet.HasPact( org ) ) text.TryWrite( $"STANDING {fleet.Standing( org )}/100 / TRADE PACT", out length );
        else text.TryWrite( $"STANDING {fleet.Standing( org )}/100 / PACT AT {table.PactStanding}", out length );
        Line( text[..length], 1, fleet.HasPact( org ) ? SpaceDraw.Cyan : Label );
        text.TryWrite( $"HOLDS {fleet.OrganizationStock( org, Commodity.Food )} FOOD / {fleet.OrganizationStock( org, Commodity.Ore )} ORE / R{fleet.OrganizationLevel( org )}", out length );
        Line( text[..length], 2, White );
        text.TryWrite( $"LOT {table.Lot} / FOOD {fleet.LotAsk( Commodity.Food, org )}E BUY {fleet.LotBid( Commodity.Food, org )}E SELL", out length );
        Line( text[..length], 3, EnergyTint );
        text.TryWrite( $"ORE {fleet.LotAsk( Commodity.Ore, org )}E BUY {fleet.LotBid( Commodity.Ore, org )}E SELL", out length );
        Line( text[..length], 4, EnergyTint );
        var first = fleet.OrganizationDecision( org, 0 );
        if ( first == OrganizationAction.None ) Line( "NO DECISIONS YET THIS CAMPAIGN", 5, Label );
        else {
            var second = fleet.OrganizationDecision( org, 1 );
            if ( second == OrganizationAction.None ) text.TryWrite( $"LAST WEEK / {DecisionName( first )}", out length );
            else text.TryWrite( $"LAST WEEK / {DecisionName( first )}, {DecisionName( second )}", out length );
            Line( text[..length], 5, Label );
        }
        if ( fleet.OrganizationHungryWeeks( org ) > 0 ) {
            text.TryWrite( $"SHORT OF FOOD FOR {fleet.OrganizationHungryWeeks( org )} WK", out length );
            Line( text[..length], 6, SpaceDraw.Amber );
        } else ClaimLine( 6 );
        if ( !room ) return;
        string? buyFood = fleet.TradeBlock( Commodity.Food, org, buy: true ), sellFood = fleet.TradeBlock( Commodity.Food, org, buy: false );
        string? buyOre = fleet.TradeBlock( Commodity.Ore, org, buy: true ), sellOre = fleet.TradeBlock( Commodity.Ore, org, buy: false );
        Button( x + 9, buttons, 68, "BUY FOOD", buyFood is null );
        Button( x + 9 + ExchangeColumn, buttons, 68, "SELL FOOD", sellFood is null );
        Button( x + 9 + 2 * ExchangeColumn, buttons, 68, fleet.HasPact( org ) ? "PACT" : "SIGN PACT", fleet.PactBlock( org ) is null, fleet.HasPact( org ) );
        if ( buttons + 46 > y + layout.InspectorHeight - 20 ) return;
        Button( x + 9, buttons + 25, 68, "BUY ORE", buyOre is null );
        Button( x + 9 + ExchangeColumn, buttons + 25, 68, "SELL ORE", sellOre is null );

        void ClaimLine( int row ) {
            int owner = fleet.ClaimOwner;
            string claim = fleet.BodyName( table.Charters[0].Claim );
            Span<char> line = stackalloc char[96];
            int written;
            if ( fleet.DisputeOpen ) line.TryWrite( $"{claim} / DISPUTE WEEK {fleet.DisputeWeeks}", out written );
            else if ( owner >= 0 ) line.TryWrite( $"{claim} / AWARDED TO {ShortName( fleet, owner )} / TENSION {fleet.ClaimTension}", out written );
            else line.TryWrite( $"{claim} / TENSION {fleet.ClaimTension}/{table.TensionLimit}", out written );
            Line( line[..written], row, fleet.DisputeOpen ? SpaceDraw.Amber : Label );
        }

        void Line( ReadOnlySpan<char> line, int row, Vector4 tint ) => _canvas.FitText( line, x + 10, top + row * SupplyLine, width - 20, 1, tint );
    }

    private static HudHit HitExchange( Layout layout, Vector2 point, FleetSimulation fleet, int body ) {
        float x = layout.InspectorX, y = InspectorTop + SupplyButtons;
        if ( y + 21 > InspectorTop + layout.InspectorHeight - 20 ) return default;
        int org = ExchangeOrganization( fleet, body );
        for ( int column = 0; column < 3; ++column ) {
            float left = x + 9 + column * ExchangeColumn;
            if ( Contains( point, left, y, 68, 21 ) )
                return org < 0 ? column == 0 ? new( HudAction.Mediate ) : new( HudAction.BackClaim, column - 1 )
                    : column == 2 ? new( HudAction.TradePact, org ) : new( HudAction.Exchange, org * 4 + column );
            if ( org >= 0 && column < 2 && y + 46 <= InspectorTop + layout.InspectorHeight - 20 && Contains( point, left, y + 25, 68, 21 ) )
                return new( HudAction.Exchange, org * 4 + 2 + column );
        }
        return default;
    }
}
