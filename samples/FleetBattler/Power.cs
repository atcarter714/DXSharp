namespace FleetBattler;

// Power in a campaign: every online structure and every warship in service draws a weekly energy upkeep from
// economy.json, and datacenters are where the most of it goes. A powered datacenter adds its compute to the research rate
// and shortens shipyard builds, construction and upgrades. A grid with nothing stored and a weekly deficit cannot keep
// them running, so they stand idle until the arrays catch up. Skirmish and sandbox scenarios keep the old flat upkeep.
internal sealed partial class FleetSimulation {
    // The campaign's weekly draw before research reductions and farms: each online structure's economy.json upkeep, one
    // more for each finished upgrade of a structure that draws power, and the fleet's naval weight.
    private int CampaignUpkeep( ) {
        var table = Economy;
        int draw = NavalUsed * table.FleetUpkeep;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            foreach ( var facility in Facilities ) {
                int upkeep = table.StructureUpkeep[(int)facility];
                if ( upkeep == 0 || SiteRemaining( body, facility ) != 0 ) continue;
                draw += upkeep + (SiteUpgradeRemaining( body, facility ) == 0 ? table.UpgradeUpkeep : 0);
            }
        return draw;
    }

    // An empty store and a weekly deficit: the grid browns out and the datacenters stop.
    internal bool PowerShortage => FrontierProgression && Energy == 0 && EnergyIncome < EnergyUpkeep;

    // One datacenter's compute: its rating and upgrade, plus what compute research adds to each.
    internal int DatacenterCompute( int body ) => SiteRemaining( body, PlanetFacility.Datacenter ) == 0
        ? SiteOutput( body, PlanetFacility.Datacenter ) + PlayerFaction.ComputeBonus : 0;

    // The compute the system's powered datacenters add to the research rate.
    internal int ComputeOutput {
        get {
            if ( !Frontier || PowerShortage ) return 0;
            int compute = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) compute += DatacenterCompute( body );
            return compute;
        }
    }

    internal int DatacentersOnline => Frontier ? _sites.OnlineCount( PlanetFacility.Datacenter, Tick ) : 0;

    // How much sooner shipyards, construction and upgrades finish: economy.json's share per powered datacenter, capped.
    internal int ManufacturingPercent => PowerShortage ? 0 : Math.Min( Economy.ManufacturingMax, DatacentersOnline * Economy.ManufacturingPercent );

    private int Manufactured( int ticks ) {
        int percent = ManufacturingPercent;
        return percent == 0 || ticks <= 0 ? ticks : Math.Max( 1, ticks * (100 - percent) / 100 );
    }
}
