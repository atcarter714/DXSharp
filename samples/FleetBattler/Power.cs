namespace FleetBattler;

// Power in a campaign: every online structure and every warship in service draws a weekly energy upkeep from
// economy.json, and datacenters are where the most of it goes. A powered datacenter adds its compute to the research rate
// and shortens shipyard builds, construction and upgrades. A grid with nothing stored and a weekly deficit cannot keep
// them running, so they stand idle until the arrays catch up. Skirmish and sandbox scenarios keep the old flat upkeep.
internal sealed partial class FleetSimulation {
    // The campaign's weekly draw before research reductions and farms: each online structure's economy.json upkeep, more
    // for each finished upgrade of a structure that draws power, the fleet's naval weight, the running research project,
    // the work in progress and each off-world colony's settlers.
    private int CampaignUpkeep( ) {
        var table = Economy;
        int draw = NavalUsed * table.FleetUpkeep + ResearchDraw + ConstructionDraw + ColonyPowerDraw;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            foreach ( var facility in Facilities ) {
                int upkeep = table.StructureUpkeep[(int)facility];
                if ( upkeep == 0 || !SiteActive( body, facility ) ) continue;
                draw += upkeep + (SiteUpgradeRemaining( body, facility ) == 0 ? table.UpgradeUpkeep : 0);
            }
        return draw;
    }

    // What all off-world settlers draw each week.
    internal int ColonyPowerDraw {
        get {
            int draw = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) draw += ColonyPower( body );
            return draw;
        }
    }

    // The weekly power an off-world colony's settlers draw: one unit for every economy.json colony-power settlers,
    // rounded up, so even a new landing needs a little. Earth's people are on its own grid.
    internal int ColonyPower( int body ) {
        int per = Economy.SettlersPerPower, settlers = _population[body];
        return per <= 0 || body == Homeworld || settlers <= 0 || !FrontierProgression ? 0 : (settlers + per - 1) / per;
    }

    // Weekly ore the campaign consumes in spare parts: economy.json's share per point of naval weight in service and per
    // finished structure away from the homeworld, which Earth's own industry keeps up.
    internal int OreUpkeep {
        get {
            if ( !FrontierProgression ) return 0;
            var table = Economy;
            int draw = NavalUsed * table.OreFleetUpkeep;
            if ( table.OreSiteUpkeep == 0 ) return draw;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
                if ( body == Homeworld ) continue;
                foreach ( var facility in Facilities )
                    if ( SiteActive( body, facility ) ) draw += table.OreSiteUpkeep;
            }
            return draw;
        }
    }
    // Stores are empty and the week's extraction can't cover the parts the fleet and outposts use.
    internal bool OreShortage => FrontierProgression && Ore == 0 && OreIncome < OreUpkeep;
    internal decimal WeeklyOreBalance => ProductionRate( OreIncome - OreUpkeep );

    // Weekly energy the running research project draws in a campaign: economy.json's share of its starting energy.
    internal int ResearchDraw => FrontierProgression && ActiveResearch is { } topic
        ? EconomyTable.Percent( Tech( topic ).Cost.Energy, Economy.ResearchDrawPercent ) : 0;

    // Weekly energy work in progress draws in a campaign: each structure and upgrade under construction, and each
    // shipyard while it builds a hull.
    internal int ConstructionDraw {
        get {
            if ( !FrontierProgression ) return 0;
            var table = Economy;
            int draw = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
                foreach ( var facility in Facilities ) {
                    if ( SiteRemaining( body, facility ) > 0 ) draw += table.SiteDraw;
                    if ( SiteUpgradeRemaining( body, facility ) > 0 ) draw += table.SiteDraw;
                }
                if ( _yardQueues.Size( body ) > 0 && !YardSwitchedOff( body ) ) draw += table.HullDraw;
            }
            return draw;
        }
    }

    // ---- Powering structures down ----

    // A built structure that is powered and working; a powered-down one is built but draws and makes nothing.
    internal bool SiteActive( int body, PlanetFacility facility ) =>
        SiteRemaining( body, facility ) == 0 && !_sites.Idle[SiteStore.Slot( body, facility )];
    internal bool SitePoweredDown( int body, PlanetFacility facility ) =>
        SiteRemaining( body, facility ) == 0 && _sites.Idle[SiteStore.Slot( body, facility )];
    internal int PoweredDownCount { get; private set; }

    // The weekly energy powering a structure down would save: its upkeep, its finished upgrade's, and a farm's own draw.
    internal int PowerSaving( int body, PlanetFacility facility ) {
        if ( !FrontierProgression || SiteRemaining( body, facility ) != 0 ) return 0;
        var table = Economy;
        int upkeep = table.StructureUpkeep[(int)facility];
        int saving = upkeep == 0 ? 0 : upkeep + (SiteUpgradeRemaining( body, facility ) == 0 ? table.UpgradeUpkeep : 0);
        return saving + (IsFoodFacility( facility ) ? Food.Energy[(int)facility] : 0);
    }

    // Why a structure can't be switched off or on, or null when it can.
    internal string? PowerBlock( int body, PlanetFacility facility ) {
        if ( !FrontierProgression || body <= 0 || body >= _bodyStore.Poses.Length || SiteRemaining( body, facility ) != 0 ) return "NOT ONLINE";
        if ( PowerSaving( body, facility ) == 0 ) return "DRAWS NO POWER";
        if ( SiteUpgradeRemaining( body, facility ) > 0 ) return "UPGRADE IN PROGRESS";
        return null;
    }

    // Switches a built structure off, so it stops drawing power and making anything, or back on. Nothing is lost either way.
    internal bool SetSitePower( int body, PlanetFacility facility, bool powered ) {
        if ( PowerBlock( body, facility ) is not null ) return false;
        ref bool idle = ref _sites.Idle[SiteStore.Slot( body, facility )];
        if ( idle == !powered ) return false;
        idle = !powered;
        if ( !powered ) ++PoweredDownCount;
        RefreshCrews( );
        return true;
    }

    // The way out of a brownout, in a line: the structure whose power-down saves the most, then the other remedies.
    internal string BrownoutRemedy( ) {
        int bestBody = 0, best = 0;
        var bestSite = PlanetFacility.Mine;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            foreach ( var facility in Facilities ) {
                if ( !SiteActive( body, facility ) || PowerBlock( body, facility ) is not null ) continue;
                int saving = PowerSaving( body, facility );
                if ( saving > best ) (bestBody, best, bestSite) = (body, saving, facility);
            }
        string desk = Established ? " / OR BUY ENERGY AT THE DESK BELOW" : "";
        return best > 0
            ? $"FIX / POWER DOWN {Facility( bestSite ).Name.ToUpperInvariant( )} AT {BodyName( bestBody )} (+{ProductionRate( best ):0.#} EN/WK) IN ITS PLANET PANEL / OR BUILD SOLAR{desk}"
            : $"FIX / BUILD AN EMERGENCY SOLAR ARRAY (ORE ONLY){desk}";
    }

    // An empty store and a weekly deficit: the grid browns out, the datacenters stop and research runs at half speed.
    internal bool PowerShortage => FrontierProgression && Energy == 0 && EnergyIncome < EnergyUpkeep;
    internal decimal WeeklyPowerBalance => ProductionRate( EnergyIncome - EnergyUpkeep );

    internal string? YardPauseReason( int body ) {
        var orders = YardQueue( body );
        if ( orders.IsEmpty ) return null;
        if ( YardSwitchedOff( body ) ) return "YARD POWERED DOWN";
        if ( SiteIntegrity( body, PlanetFacility.Yard ) < 50 ) return "YARD DAMAGED";
        if ( YardHungry( body ) ) return "CREW NEEDS FOOD";
        return PowerShortage && IsWarship( Hull( orders[0].Hull ).Role ) ? "NAVAL BUILD / NO POWER" : null;
    }
    // A powered-down yard stops the warship at the head of its queue; the civilian dock doesn't need it.
    private bool YardSwitchedOff( int body ) {
        var orders = YardQueue( body );
        return !orders.IsEmpty && SitePoweredDown( body, PlanetFacility.Yard ) && IsWarship( Hull( orders[0].Hull ).Role );
    }
    private int Browned( int rate ) => PowerShortage ? Math.Max( 1, rate / 2 ) : rate;

    // Percent of Earth's sunlight that reaches a body's arrays in a true-scale system, up to economy.json's maxSunlight: the
    // star's luminosity over the square of the distance, a moon taking its planet's. Board systems count as Earth-lit.
    internal int ArraySunlight( int body ) {
        if ( !TrueScale || body <= 0 || body >= _bodyStore.Poses.Length ) return 100;
        return (int)MathF.Min( Economy.SunlightMaxPercent, MathF.Round( 100 * Physical.Insolation( body ) ) );
    }

    // What a body's rated array output delivers: in a campaign, economy.json's share of it, raised or lowered by its sunlight.
    internal int SolarYield( int rated, int body ) =>
        FrontierProgression ? rated * Economy.SolarYieldPercent * ArraySunlight( body ) / 10_000 : rated;

    // Every online array's and soletta's delivered output.
    internal int SolarIncome {
        get {
            int sum = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
                int rated = (SiteRemaining( body, PlanetFacility.Solar ) == 0 ? SiteOutput( body, PlanetFacility.Solar ) : 0) +
                    (SiteRemaining( body, PlanetFacility.Soletta ) == 0 ? SiteOutput( body, PlanetFacility.Soletta ) : 0);
                if ( rated > 0 ) sum += SolarYield( rated, body );
            }
            return sum;
        }
    }

    // One datacenter's compute: its rating and upgrade, plus what compute research adds to each.
    internal int DatacenterCompute( int body ) => SiteActive( body, PlanetFacility.Datacenter )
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
