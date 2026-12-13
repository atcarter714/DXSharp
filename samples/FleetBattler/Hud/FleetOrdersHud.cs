using System.Numerics;

namespace FleetBattler;

internal sealed partial class FleetHud {
    private void DrawFleetOrders( Layout layout, FleetSimulation fleet, ReadOnlySpan<bool> selection ) {
        float y = layout.FleetControls( fleet ) + 25;
        if ( y + 51 >= layout.Bottom ) return;
        var stance = fleet.SelectionStance( selection );
        string mode = stance switch { FleetStance.Passive => "PASSIVE", FleetStance.Aggressive => "AGGRESSIVE",
            FleetStance.Mixed => "MIXED", _ => "NORMAL" };
        Span<char> title = stackalloc char[24];
        title.TryWrite( $"STANCE / {mode}", out int count );
        IconButton( 14, y, 157, HudIcon.Orders, title[..count], true, stance == FleetStance.Aggressive );
        if ( fleet.TrueScale && y + 72 < layout.Bottom )
            IconButton( 14, y + 50, 157, HudIcon.Flyby, $"TRANSIT / {fleet.NavigationObjective.ToString().ToUpperInvariant()}", true );
        // RESCUE sends the nearest loaded tanker to a selected ship that is short of propellant, or sends selected
        // tankers to the nearest ships that are. AUTO puts selected prospectors, freighters and tankers to work by
        // themselves. Outside true scale the AUTO button takes the TRANSIT row.
        float row = fleet.TrueScale ? 75 : 50;
        if ( y + row + 22 < layout.Bottom ) {
            var auto = fleet.SelectionAutomation( selection );
            string label = auto switch { AutomationState.On => "AUTO / ON", AutomationState.Mixed => "AUTO / MIXED", _ => "AUTO / OFF" };
            if ( fleet.TrueScale ) {
                IconButton( 14, y + row, 76, HudIcon.Rally, "RESCUE", fleet.RescueBlock( selection ) is null );
                IconButton( 95, y + row, 76, HudIcon.Route, label, auto != AutomationState.None, auto == AutomationState.On );
            } else IconButton( 14, y + row, 157, HudIcon.Route, label, auto != AutomationState.None, auto == AutomationState.On );
        }
        IconButton( 14, y + 25, 51, HudIcon.Retreat, "FLEE", true );
        IconButton( 68, y + 25, 51, HudIcon.Health, "FIX", fleet.YardCount > 0 );
        // FIT lights up when a selected ship flies an older loadout than its saved blueprint.
        IconButton( 122, y + 25, 49, HudIcon.Design, "FIT", fleet.YardCount > 0 && fleet.Design.Valid, fleet.RefitWanted( selection ) );
    }

    private static HudHit HitFleetOrders( Layout layout, Vector2 p, FleetSimulation fleet ) {
        float y = layout.FleetControls( fleet ) + 25;
        if ( fleet.TrueScale && y + 72 < layout.Bottom && Contains( p, 14, y + 50, 157, 21 ) ) return new( HudAction.TransitObjective );
        if ( fleet.TrueScale && y + 97 < layout.Bottom && Contains( p, 14, y + 75, 157, 21 ) )
            return new( p.X < 92.5f ? HudAction.Rescue : HudAction.Automate );
        if ( !fleet.TrueScale && y + 72 < layout.Bottom && Contains( p, 14, y + 50, 157, 21 ) ) return new( HudAction.Automate );
        if ( y + 51 >= layout.Bottom || !Contains( p, 14, y, 157, 51 ) ) return default;
        if ( p.Y < y + 21 ) return new( HudAction.Stance );
        if ( p.Y < y + 25 || p.Y >= y + 46 ) return new( HudAction.Panel );
        return p.X < 66 ? new( HudAction.ShipService, (int)ServiceOrder.Retreat )
            : p.X < 121 ? new( HudAction.ShipService, (int)ServiceOrder.Repair )
            : new( HudAction.ShipService, (int)ServiceOrder.Refit );
    }
}
