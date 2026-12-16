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
                int upkeep = StructureUpkeep( facility );
                if ( upkeep == 0 || !SiteActive( body, facility ) ) continue;
                draw += upkeep + SiteUpgradeLevel( body, facility ) * table.UpgradeUpkeep;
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
        int upkeep = StructureUpkeep( facility );
        int saving = upkeep == 0 ? 0 : upkeep + SiteUpgradeLevel( body, facility ) * table.UpgradeUpkeep;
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
    internal int SolarYield( int rated, int body ) {
        if ( !FrontierProgression || rated <= 0 ) return rated;
        int efficiency = Economy.SolarYieldPercent;
        if ( ResearchCatalog.Current.TryResolve( "solar.foils", out var foils ) && Researched( foils ) ) efficiency += 15;
        if ( ResearchCatalog.Current.TryResolve( "sol.superconducting-logic", out var logic ) && Researched( logic ) ) efficiency += 10;
        return rated * efficiency * ArraySunlight( body ) / 10_000;
    }

    internal int ReactorOutput( int body ) => SiteActive( body, PlanetFacility.SurfaceReactor )
        ? SiteOutput( body, PlanetFacility.SurfaceReactor ) : 0;
    internal int ReactorIncome {
        get {
            int sum = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
                if ( _sites.Online( PlanetFacility.SurfaceReactor, body, Tick ) ) sum += ReactorOutput( body );
            return sum;
        }
    }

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

    // A structure's weekly economy.json upkeep, less what efficiency research takes off a datacenter's draw, down to
    // computing.json's floor.
    internal int StructureUpkeep( PlanetFacility facility ) {
        int upkeep = Economy.StructureUpkeep[(int)facility];
        if ( facility is not (PlanetFacility.Datacenter or PlanetFacility.ComputeStation) || upkeep == 0 ) return upkeep;
        return Math.Max( Math.Min( upkeep, Computing.UpkeepFloor ), upkeep - PlayerFaction.ComputeUpkeepCut );
    }

    internal static ComputingTuning Computing => ComputingTuning.Current;

    // A site's temperature in kelvin: on the surface, computing.json's figure where it gives one; otherwise, and always in
    // orbit, the bare equilibrium temperature, 278 K over the square root of the distance from the Sun in AU (a moon takes
    // its planet's distance). Away from true scale every site is Earth-like.
    internal int SiteKelvin( int body, SiteLayer layer = SiteLayer.Surface ) {
        if ( !TrueScale || body <= 0 || body >= _bodyStore.Poses.Length ) return 288;
        if ( layer == SiteLayer.Surface && Computing.SiteKelvin.TryGetValue( CatalogBody( body ).Id, out int surface ) ) return surface;
        float au = MathF.Max( .05f, SolarCatalog.AuOf( Physical.HeliocentricAxis( body ) ) );
        return (int)MathF.Round( 278 * MathF.Pow( Physical.LuminositySolar, .25f ) / MathF.Sqrt( au ) );
    }

    internal enum SiteClimate { Hot, Temperate, Cold, DeepCold }
    internal SiteClimate Climate( int body, SiteLayer layer = SiteLayer.Surface ) {
        int kelvin = SiteKelvin( body, layer );
        var table = Computing;
        return kelvin >= table.HotKelvin ? SiteClimate.Hot : kelvin <= table.DeepColdKelvin ? SiteClimate.DeepCold
            : kelvin <= table.ColdKelvin ? SiteClimate.Cold : SiteClimate.Temperate;
    }

    // What a site's temperature does to a datacenter: a hot site loses compute to cooling overhead, and once cold-logic
    // research is in, cold sites gain what it adds and deep-cold sites gain the superconducting research on top.
    internal int ThermalCompute( int body, SiteLayer layer = SiteLayer.Surface ) => Climate( body, layer ) switch {
        SiteClimate.Hot => -Computing.HotPenalty,
        SiteClimate.Cold => PlayerFaction.ColdCompute,
        SiteClimate.DeepCold => PlayerFaction.ColdCompute + PlayerFaction.DeepColdCompute,
        _ => 0
    };

    // One datacenter's or compute station's compute: its rating and refits, plus what compute research adds to each and
    // its site's climate. A station's radiators sit in orbit, so it goes by the body's bare temperature.
    internal int SiteCompute( int body, PlanetFacility facility ) => SiteActive( body, facility )
        ? Math.Max( 0, SiteOutput( body, facility ) + PlayerFaction.ComputeBonus + ThermalCompute( body, Facility( facility ).Layer ) ) : 0;
    internal int DatacenterCompute( int body ) => SiteCompute( body, PlanetFacility.Datacenter );

    // Amdahl's serial share of research work, in percent: computing.json's figure less what parallelism research cuts.
    internal int SerialPercent => Math.Max( Computing.SerialFloor, Computing.SerialPercent - PlayerFaction.SerialCut );

    // What the system's compute adds to the research rate under Amdahl's law: N compute speeds the parallel share of the
    // work N times but leaves the serial share as it was, so N adds N / (1 + s(N - 1)). Rounded down.
    internal int ComputeResearch => AmdahlCompute( ComputeOutput, SerialPercent );
    internal static int AmdahlCompute( int compute, int serialPercent ) =>
        compute <= 0 ? 0 : (int)(100L * compute / (100 + (long)serialPercent * (compute - 1)));

    // The compute the system's powered datacenters and compute stations run.
    internal int ComputeOutput {
        get {
            if ( !Frontier || PowerShortage ) return 0;
            int compute = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
                compute += DatacenterCompute( body ) + SiteCompute( body, PlanetFacility.ComputeStation );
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
