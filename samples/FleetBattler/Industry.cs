using System.Numerics;

namespace FleetBattler;

internal readonly record struct ResourceCost( int Ore, int Energy, int Science = 0 );
// One world's yield per economy cycle.
internal readonly record struct BodyOutput( int Ore, int Energy, int Science ) {
    internal bool Any => Ore > 0 || Energy > 0 || Science > 0;
    public static BodyOutput operator +( BodyOutput left, BodyOutput right ) =>
        new( left.Ore + right.Ore, left.Energy + right.Energy, left.Science + right.Science );
}

internal enum ResearchTopic { Industry, Weapons, Drive, Habitation, Astrometry, Escorts, Fusion, FleetLogistics, HeavyIndustry,
    PrecisionSensors, WideSearch, HeavyFrames, CapitalFrames, GunneryDoctrine, ShieldDoctrine, SurfaceEngineering, OrbitalEngineering,
    ColdTraps, Radiators, AttitudeJets, Occultation, ParallelSlips, ThermalStores, ConvoyWindows, ClosedEcology, ClimateEngineering, Count }
internal readonly record struct HullPlan( string Name, HullRole Role, ResourceCost Cost, int Duration );
internal enum HullBlueprint { Scout, Miner, Corvette, Colony, Frigate, MiningShip, Destroyer, Cruiser, Battleship, Carrier, Titan, Tanker, Freighter, Count }
internal readonly record struct ShipyardOrder( HullBlueprint Hull, ShipDesign Design, ResourceCost Cost, int Duration );
internal readonly record struct YardLaunch( int Body, int Ship, HullBlueprint Hull );

internal sealed partial class FleetSimulation {
    internal const int YardQueueLimit = YardQueues.Limit;
    private const int EarthOutput = 3;

    private readonly YardQueues _yardQueues = new( CelestialSystem.BodyCount );
    private int _navalReserved, _minersReserved, _scoutsReserved, _colonyReserved;
    private int _researchWork, _researchScience;
    private int _oreCarry, _energyCarry, _scienceCarry;
    internal CampaignFaction PlayerFaction { get; private set; } = new();

    // A system joins the account of the faction that holds it. Anything it held on its own account before is added in.
    internal void AttachFaction( CampaignFaction faction ) {
        if ( faction == PlayerFaction ) return;
        var own = PlayerFaction;
        own.Leave( this );
        PlayerFaction = faction;
        faction.Join( this );
        faction.Ore += own.Ore;
        faction.Energy += own.Energy;
        faction.Science += own.Science;
    }
    internal string FactionName( FactionId faction ) => faction == FactionId.Sol ? PlayerFaction.Name
        : faction == FactionId.Raiders && Frontier ? RaidingBand.Name : Factions.Name( faction );

    internal int Energy { get => PlayerFaction.Energy; private set => PlayerFaction.Energy = value; }
    private bool _frontierProgression;
    // Campaign scenarios run on the campaign calendar and take their durations from Content/pacing.json.
    internal bool FrontierProgression {
        get => _frontierProgression;
        set {
            if ( _frontierProgression == value ) return;
            int survey = SurveyRequired;
            _frontierProgression = value;
            // Bodies surveyed before the switch (Sol's homeworld) stay surveyed; growth restarts on the new calendar.
            for ( int body = 1; body < _sites.Survey.Length; ++body ) {
                if ( _sites.Survey[body] >= survey ) _sites.Survey[body] = SurveyRequired;
                if ( _population[body] > 0 ) _nextGrowth[body] = Tick + ColonyGrowthInterval;
            }
            RematchOrbits( );
        }
    }
    // The tick the ephemeris and star date read: calendar minutes, 24 per campaign tick.
    // Minutes of calendar time since the start. Sol runs on the campaign calendar even without the campaign's pacing,
    // because at true scale a minute a tick would leave every ship most of a playing session from the Moon.
    internal int CalendarTick( int tick ) => Pacing.CalendarMinutes( tick, FrontierProgression || TrueScale );
    private int EconomyInterval => FrontierProgression ? Pacing.Table.EconomyCycleTicks : IncomeInterval;
    private int ProductionInterval => FrontierProgression ? Pacing.Table.ProductionCycleTicks : IncomeInterval;
    private int ProductionPercent => FrontierProgression ? Pacing.Table.ProductionPercent : 100;
    internal decimal ProductionRate( int units ) => units * (ProductionPercent / 100m);
    private int SettleProduction( int units, ref int carry ) {
        int payout = Math.DivRem( units * ProductionPercent + carry, 100, out carry );
        return payout;
    }
    internal bool Established => IsSol;
    internal ResearchTopic? ActiveResearch { get; private set; }
    // A browned-out grid does research at half speed (see Power).
    internal int ResearchRate => ScienceIncome == 0 ? 0 : Browned( ResearchBaseRate + PlayerFaction.ComputingThroughput + ComputeResearch );
    private int ResearchBaseRate => FrontierProgression ? Math.Clamp( ScienceIncome / Economy.RateDivisor, 1, Economy.RateMax ) : Math.Max( 1, (ScienceIncome + 5) / 6 );
    internal int ResearchRemaining => ResearchRate == 0 || ActiveResearch is null ? 0 : (_researchWork + ResearchRate - 1) / ResearchRate;
    internal int ResearchScienceRequired => FrontierProgression && ActiveResearch is { } topic ? ResearchScience( Tech( topic ) ) : 0;
    internal int ResearchScienceFunded => _researchScience;
    internal bool ResearchSuppliedByLabs => FrontierProgression;
    internal float ResearchProgress => ActiveResearch is { } topic
        ? Math.Min( 1 - (float)_researchWork / ResearchWork( Tech( topic ) ),
            ResearchScienceRequired == 0 ? 1 : (float)_researchScience / ResearchScienceRequired )
        : 0;
    internal bool HabitationUpgrade => Researched( ResearchTopic.Habitation );
    internal bool AstrometryUpgrade => Researched( ResearchTopic.Astrometry );
    internal int FireControlDamage => PlayerFaction.Damage + (WeaponUpgrade ? Tech( ResearchTopic.Weapons ).Damage : 0);
    internal int FireControlRange => PlayerFaction.Range + (WeaponUpgrade ? Tech( ResearchTopic.Weapons ).Range : 0) +
        (Researched( ResearchTopic.GunneryDoctrine ) ? Tech( ResearchTopic.GunneryDoctrine ).Range : 0);
    internal int ScoutScanRate => Math.Max( PlayerFaction.Scan, Researched( ResearchTopic.PrecisionSensors ) ? Tech( ResearchTopic.PrecisionSensors ).ScanRate
        : AstrometryUpgrade ? Tech( ResearchTopic.Astrometry ).ScanRate : 2 );
    internal bool EscortsUpgrade => Researched( ResearchTopic.Escorts );
    internal bool FusionUpgrade => Researched( ResearchTopic.Fusion );
    internal ResearchTopic LastTechnology { get; private set; }
    internal int CompletedResearch { get; private set; }
    internal YardLaunch LastLaunch { get; private set; }
    internal int ShipsLaunched { get; private set; }
    internal int CorvettesLaunched { get; private set; }
    // A campaign's homeworld grid and arrays deliver economy.json's share; a skirmish or sandbox keeps the catalogue figures.
    internal int EnergyIncome => (Established ? FrontierProgression ? HomeworldGrid : EarthOutput : 0) +
        SolarIncome + ReactorIncome + (CharterEconomy == EconomicCharter.Power ? 1 : 0);
    // Earth's share of its own grid this week: a starting bonus that tapers as the campaign goes on (economy.json).
    internal int HomeworldGrid => Economy.HomeworldEnergyOn( Pacing.DaysOf( Tick ) );
    internal int EnergyUpkeep => Math.Max( 0, -PlayerFaction.Upkeep + (FrontierProgression ? CampaignUpkeep( ) : (NavalUsed + 1) / 2 +
        (_sites.OnlineCount( PlanetFacility.Lab, Tick ) + _sites.OnlineCount( PlanetFacility.Yard, Tick ) + _sites.OnlineCount( PlanetFacility.Depot, Tick ) + _sites.OnlineCount( PlanetFacility.Observatory, Tick )) / 3) +
        // Grow lights and bioreactors run on power, at the weekly draw food.json gives each farm.
        FarmEnergy( ) -
        (Researched( ResearchTopic.FleetLogistics ) ? Tech( ResearchTopic.FleetLogistics ).UpkeepReduction : 0) -
        (Researched( ResearchTopic.ConvoyWindows ) ? Tech( ResearchTopic.ConvoyWindows ).UpkeepReduction : 0) );
    internal int ScienceIncome => StructureOutput( PlanetFacility.Lab ) + StructureOutput( PlanetFacility.Observatory );
    internal ResourceCost ResourceCapacity => Frontier ? PlayerFaction.Capacity : new( 999, 999, 999 );

    // What this system's stores add to its faction's account.
    internal ResourceCost StoreCapacity {
        get {
            if ( !Frontier ) return default;
            int ground = _sites.OnlineCount( PlanetFacility.SurfaceStore, Tick ), orbit = _sites.OnlineCount( PlanetFacility.OrbitalStore, Tick );
            return new( 250 * ground + 180 * orbit, 100 * ground + 250 * orbit, 50 * ground + 50 * orbit + ScienceStorage );
        }
    }

    internal int OreRoyalty { get; private set; }
    private int AfterRoyalty( int gross ) => gross - (gross * OreRoyalty + 99) / 100;

    internal int OreIncome {
        get {
            int sum = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) sum += ExtractionIncome( body, Tick );
            return AfterRoyalty( sum );
        }
    }

    internal int ExtractionIncome( int body, int tick ) {
        int sum = _sites.Online( PlanetFacility.Mine, body, tick ) ? Frontier ? DepositYield( body ) : 8 : 0;
        if ( _sites.Online( PlanetFacility.Mine, body, tick ) && Frontier )
            sum = Crewed( body, PlanetFacility.Mine, Math.Max( 1, sum * Facility( PlanetFacility.Mine ).Output / 2 ) * SiteIntegrity( body, PlanetFacility.Mine ) / 100 +
                SiteUpgradeBonus( body, PlanetFacility.Mine ) * SiteIntegrity( body, PlanetFacility.Mine ) / 100 );
        // A mass driver beside a working rig launches its ore to orbit instead of lifting it on rockets, so more of it arrives.
        if ( sum > 0 && _sites.Online( PlanetFacility.Mine, body, tick ) && _sites.Online( PlanetFacility.MassDriver, body, tick ) )
            sum += SiteOutput( body, PlanetFacility.MassDriver );
        // A colony rig with its crew aboard and fed works harder than an automated one.
        if ( sum > 0 && _sites.Online( PlanetFacility.Mine, body, tick ) ) sum += CrewBonus( body, PlanetFacility.Mine );
        if ( _sites.Online( PlanetFacility.Skimmer, body, tick ) )
            sum += Crewed( body, PlanetFacility.Skimmer, (Math.Max( 1, OrbitalExtractionYield( body ) * Facility( PlanetFacility.Skimmer ).Output / 2 ) +
                SiteUpgradeBonus( body, PlanetFacility.Skimmer )) * SiteIntegrity( body, PlanetFacility.Skimmer ) / 100 );
        if ( sum > 0 && CharterEconomy == EconomicCharter.Extraction ) ++sum;
        if ( sum > 0 && Researched( ResearchTopic.HeavyIndustry ) ) sum += Tech( ResearchTopic.HeavyIndustry ).ExtractionBonus;
        if ( sum > 0 && Researched( ResearchTopic.ColdTraps ) ) sum += Tech( ResearchTopic.ColdTraps ).ExtractionBonus;
        return sum > 0 ? sum + PlayerFaction.Extraction : 0;
    }

    // What one world adds to the faction's stores each economy cycle, for the map's production readout: its extraction
    // (before any levy, which is taken from the total), the energy of its arrays, and the science of its labs and
    // observatories. Only a frontier campaign has an economy; elsewhere every world reads zero.
    internal BodyOutput OutputAt( int body ) {
        if ( !Frontier || body <= 0 || body >= _bodyStore.Poses.Length ) return default;
        int energy = (Established && body == Homeworld ? FrontierProgression ? HomeworldGrid : EarthOutput : 0) +
            SolarYield( Online( PlanetFacility.Solar ) + Online( PlanetFacility.Soletta ), body ) + ReactorOutput( body );
        return new( ExtractionIncome( body, Tick ), energy, Online( PlanetFacility.Lab ) + Online( PlanetFacility.Observatory ) );

        int Online( PlanetFacility facility ) => SiteActive( body, facility ) ? SiteOutput( body, facility ) : 0;
    }

    // Whether a world is tied into the faction's supply chain: a settlement, or any structure of the faction's standing
    // there. The homeworld is the hub every link runs to, so it is never linked to itself.
    internal bool SuppliesHome( int body ) {
        if ( !Frontier || body <= 0 || body == Homeworld || body >= _bodyStore.Poses.Length ) return false;
        if ( Colony( body ).Population > 0 ) return true;
        foreach ( var facility in Facilities )
            if ( SiteRemaining( body, facility ) == 0 ) return true;
        return false;
    }

    internal int OrbitalExtractionYield( int body ) => Colonizable( body ) ? DepositYield( body ) / 2 : DepositYield( body );

    internal static Technology Tech( ResearchTopic topic ) => ResearchCatalog.Current[topic];

    internal bool Researched( ResearchTopic topic ) => PlayerFaction.Knows( topic );

    // Why a project can't be started yet, or null. A lock (unavailable, a missing prerequisite or a rival
    // specialization) comes first; then waits that pass on their own: another project, no lab, short stores.
    internal string? ResearchBlock( ResearchTopic topic ) {
        if ( ResearchLock( topic ) is { } locked ) return locked;
        if ( Researched( topic ) ) return "COMPLETE";
        if ( ActiveResearch == topic ) return "IN PROGRESS";
        // Another project in this system is set aside when this one starts; one in another system has to finish there.
        if ( PlayerFaction.ResearchSystem is { } researchSystem && researchSystem != this )
            return $"RESEARCH ACTIVE IN {researchSystem.SystemName}";
        if ( ScienceIncome == 0 ) return "BUILD A LAB";
        return ResearchShelved( topic ) ? null : Shortfall( ResearchStartCost( Tech( topic ) ) );
    }

    // The research still between the player and a project: its unfinished prerequisites, however deep, prerequisites
    // first, then the project itself. Empty when the project is done.
    internal int ResearchPath( ResearchTopic target, Span<ResearchTopic> path ) {
        int count = 0;
        Span<bool> seen = stackalloc bool[ResearchCatalog.Current.Count];
        Visit( target, path, seen );
        return count;

        void Visit( ResearchTopic topic, Span<ResearchTopic> path, Span<bool> seen ) {
            if ( Researched( topic ) || seen[(int)topic] ) return;
            seen[(int)topic] = true;
            foreach ( var required in Tech( topic ).Requires ) Visit( required, path, seen );
            if ( count < path.Length ) path[count++] = topic;
        }
    }

    // The first project on the path to a target that the player could start now, prerequisites already done, or null
    // when the path is finished or blocked by a rival specialization.
    internal ResearchTopic? NextResearchStep( ResearchTopic target ) {
        Span<ResearchTopic> path = stackalloc ResearchTopic[ResearchCatalog.Current.Count];
        foreach ( var step in path[..ResearchPath( target, path )] )
            if ( ResearchLock( step ) is null ) return step;
        return null;
    }

    // What still keeps an era's projects closed in a frontier campaign, such as "OPENS WITH 2 MORE SURVEYS", or null.
    internal string? EraLock( ResearchEra era ) => FrontierProgression ? PlayerFaction.EraLock( era ) : null;

    // The first Sol body a campaign project still needs surveyed, by name, or null: shown on the graph ahead of the lock.
    internal string? MissingSurvey( ResearchTopic topic ) =>
        FrontierProgression && !Researched( topic ) ? PlayerFaction.MissingSurvey( Tech( topic ) ) : null;

    internal bool ResearchUnlocked( ResearchTopic topic ) => !Researched( topic ) && ResearchLock( topic ) is null;

    private string? ResearchLock( ResearchTopic topic ) {
        if ( !Frontier || (uint)topic >= (uint)ResearchCatalog.Current.Count ) return "PROJECT UNAVAILABLE";
        var tech = Tech( topic );
        if ( tech.Exclusive is { } group ) {
            for ( int i = 0; i < ResearchCatalog.Current.Count; ++i ) {
                var other = (ResearchTopic)i;
                if ( other != topic && Researched( other ) && Tech( other ).Exclusive == group )
                    return $"SPECIALIZED IN {Tech( other ).Name}";
            }
        }
        foreach ( var prerequisite in tech.Requires )
            if ( !Researched( prerequisite ) ) return Tech( prerequisite ).Name;
        if ( FrontierProgression && tech.Fieldwork is { } fieldwork && !PlayerFaction.HasFieldwork( fieldwork ) )
            return fieldwork switch {
                ResearchFieldwork.FrontierSurvey => "SURVEY BEYOND EARTH AND LUNA",
                ResearchFieldwork.OffworldExtraction => "OPERATE EXTRACTION AWAY FROM EARTH",
                _ => "NEEDS FIELDWORK"
            };
        if ( EraLock( tech.Era ) is { } era ) return era;
        if ( FrontierProgression && PlayerFaction.MissingSurvey( tech ) is { } body ) return $"SURVEY {body}";
        return null;
    }

    // Names every resource the stores lack, such as "NEED 2 ENERGY", or null when the cost is covered.
    internal string? Shortfall( ResourceCost cost ) {
        int ore = cost.Ore - Ore, energy = cost.Energy - Energy, science = cost.Science - Science;
        if ( ore <= 0 && energy <= 0 && science <= 0 ) return null;
        var parts = new List<string>( 3 );
        if ( ore > 0 ) parts.Add( $"{ore} ORE" );
        if ( energy > 0 ) parts.Add( $"{energy} ENERGY" );
        if ( science > 0 ) parts.Add( $"{science} SCIENCE" );
        return $"NEED {string.Join( ", ", parts )}";
    }

    internal bool CanResearch( ResearchTopic topic ) => ResearchBlock( topic ) is null;

    // Starts a project, or resumes a shelved one where it stopped at no new cost. A project already running here is set
    // aside with its progress, so switching focus loses nothing.
    internal bool StartResearch( ResearchTopic topic ) {
        if ( !CanResearch( topic ) ) return false;
        var tech = Tech( topic );
        PauseResearch( );
        PlayerFaction.ResearchSystem = this;
        ActiveResearch = topic;
        if ( PlayerFaction.ShelvedResearch.Remove( topic, out var kept ) ) {
            (_researchWork, _researchScience) = kept;
            ++ResumedResearch;
            return true;
        }
        Spend( ResearchStartCost( tech ) );
        _researchWork = ResearchWork( tech );
        _researchScience = 0;
        return true;
    }

    // Sets the running project aside with its work and funded science; it resumes from there, free, when started again.
    internal bool PauseResearch( ) {
        if ( ActiveResearch is not { } topic ) return false;
        PlayerFaction.ShelvedResearch[topic] = (_researchWork, _researchScience);
        ClearResearch( );
        ++PausedResearch;
        return true;
    }

    internal bool ResearchShelved( ResearchTopic topic ) => PlayerFaction.ShelvedResearch.ContainsKey( topic );
    internal int PausedResearch { get; private set; }
    internal int ResumedResearch { get; private set; }

    // How far a shelved project had got, by the lesser of its work and its funding, as the running project's is measured.
    internal float ShelvedProgress( ResearchTopic topic ) {
        if ( !PlayerFaction.ShelvedResearch.TryGetValue( topic, out var kept ) ) return 0;
        var tech = Tech( topic );
        int science = FrontierProgression ? ResearchScience( tech ) : 0;
        return Math.Clamp( Math.Min( 1 - (float)kept.Work / Math.Max( 1, ResearchWork( tech ) ), science == 0 ? 1 : (float)kept.Science / science ), 0, 1 );
    }

    internal ResourceCost ResearchStartCost( Technology tech ) => FrontierProgression ? tech.Cost with { Science = 0 } : tech.Cost;

    private int ResearchWork( Technology tech ) => FrontierProgression ? Pacing.Scale( tech.Duration, Pacing.Table.ResearchScale ) : tech.Duration;
    // Remaining research ticks for a project at the current lab throughput.
    internal int ResearchTicks( Technology tech ) {
        int rate = Math.Max( 1, ResearchRate );
        return (ResearchWork( tech ) + rate - 1) / rate;
    }

    // Abandons the running project, or a shelved one: its start cost comes back and its progress is lost.
    internal bool CancelResearch( ) {
        if ( ActiveResearch is not { } topic ) return false;
        Refund( ResearchStartCost( Tech( topic ) ) );
        ClearResearch( );
        return true;
    }

    internal bool CancelResearch( ResearchTopic topic ) {
        if ( ActiveResearch == topic ) return CancelResearch( );
        if ( !PlayerFaction.ShelvedResearch.Remove( topic ) ) return false;
        Refund( ResearchStartCost( Tech( topic ) ) );
        return true;
    }

    private void ClearResearch( ) {
        PlayerFaction.ResearchSystem = null;
        ActiveResearch = null;
        _researchWork = _researchScience = 0;
    }

    private void SettleScience( int output ) {
        int science = SettleProduction( output, ref _scienceCarry );
        if ( PlayerFaction.ResearchSystem is { ResearchSuppliedByLabs: true } lab ) {
            // Stored science the project's funding no longer needs is burned to shorten the work, a share each week, so a
            // full store speeds research up instead of overflowing. Reserves can match new work, so survey grants help
            // without replacing live lab output.
            var use = SplitScience( science, Science, lab.ResearchScienceRequired - lab._researchScience, lab._researchWork );
            lab._researchScience += use.Applied + use.Matched;
            science -= use.Applied + use.BurnFromIncome;
            Science -= use.Matched + use.Burn - use.BurnFromIncome;
            lab._researchWork -= use.Burn * Economy.BurnWork;
            lab.ScienceBurned = use.Burn;
        }
        Science = Math.Min( ResourceCapacity.Science, Science + science );
    }

    // Science burned into research work at the last weekly settlement, for the research desk.
    internal int ScienceBurned { get; private set; }
    // Weekly work the burn would add now, as a share of the labs' own weekly work.
    internal int BurnSpeedPercent {
        get {
            if ( ActiveResearch is null || ResearchRate == 0 ) return 0;
            int spare = Math.Max( 0, Science - (ResearchScienceRequired - _researchScience) );
            long weekly = (long)ResearchRate * Pacing.Table.ProductionCycleTicks;
            return (int)Math.Min( 999, spare * Economy.BurnPercent / 100 * (long)Economy.BurnWork * 100 / Math.Max( 1, weekly ) );
        }
    }

    private void AdvanceIndustry( ) {
        if ( !Frontier ) return;
        if ( (Tick + 1) % ProductionInterval == 0 ) {
            Energy = Math.Clamp( Energy + SettleProduction( EnergyIncome - EnergyUpkeep, ref _energyCarry ), 0, ResourceCapacity.Energy );
            SettleDesk( );
            RecordHistory( );
        }
        if ( (Tick + 1) % EconomyInterval == 0 ) RestoreSites( );
        AdvanceFood( );
        AdvanceOrganizations( );
        AdvanceFreight( );
        AdvanceContracts( );
        if ( ActiveResearch is { } topic ) {
            _researchWork = Math.Max( 0, _researchWork - ResearchRate );
            if ( _researchWork == 0 && _researchScience >= ResearchScienceRequired ) {
                PlayerFaction.Discover( topic );
                ClearResearch( );
                LastTechnology = topic;
                ++CompletedResearch;
            }
        }
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            if ( _yardQueues.Size( body ) == 0 ) continue;
            if ( YardPauseReason( body ) is not null ) {
                ++_yardQueues.ReadyTick[body];
                continue;
            }
            if ( _yardQueues.ReadyTick[body] > Tick + 1 ) continue;
            var order = YardQueue( body )[0];
            var position = YardPosition( body, Tick + 1 );
            var radial = Vector2.Normalize( position - _bodyStore.Poses[body].Center );
            var arrival = position + radial * (3.5f + ShipsLaunched % 3 * 2.5f);
            int squad = AddSquad( 1, (int)FactionId.Sol, arrival, Hull( order.Hull ).Role, order.Design );
            Park( squad, body, Tick + 1 );
            LastLaunch = new( body, _squads[squad].First, order.Hull );
            _squads[squad].Automated = Automatable( _squads[squad].Role );
            if ( order.Hull == HullBlueprint.MiningShip ) AssignBeltMiner( squad );
            ++ShipsLaunched;
            if ( order.Hull == HullBlueprint.Corvette ) ++CorvettesLaunched;
            RemoveShipOrder( body, 0, Tick + 1 );
        }
    }

    private static readonly ShipDesign HeavyTemplate = new( WeaponKind.Rail, true, Reactor: ReactorModule.HighOutput );
    internal ShipDesign FrigateDesign { get; private set; } = HeavyTemplate;
    private readonly ShipDesign?[] _heavyDesigns = new ShipDesign?[(int)HullBlueprint.Count];
    // Civilian hulls only carry fittings, so their saved designs hold a fit and the default combat modules.
    private readonly HullFit[] _civilFits = new HullFit[(int)HullBlueprint.Count];
    internal static ReadOnlySpan<HullBlueprint> WarshipBlueprints =>
        [HullBlueprint.Corvette, HullBlueprint.Frigate, HullBlueprint.Destroyer, HullBlueprint.Cruiser, HullBlueprint.Battleship, HullBlueprint.Carrier, HullBlueprint.Titan];

    internal ShipDesign Blueprint( HullBlueprint hull ) => hull switch {
        HullBlueprint.Corvette => Design,
        HullBlueprint.Frigate => FrigateDesign,
         >= HullBlueprint.Destroyer and <= HullBlueprint.Titan => _heavyDesigns[(int)hull] ?? HeavyTemplate,
        _ when (uint)hull < (uint)HullBlueprint.Count => new ShipDesign( WeaponKind.Pulse, false ) with { Fit = _civilFits[(int)hull] },
        _ => default
    };

    // Why a design can't be saved for a hull, or null when it can: a reactor overload, a module or fitting the faction
    // hasn't researched, or a fitting the hull has no slot for.
    internal string? DesignBlock( HullBlueprint hull, ShipDesign design ) {
        if ( (uint)hull >= (uint)HullBlueprint.Count ) return "UNKNOWN HULL";
        var role = BlueprintRole( hull );
        bool warship = WarshipBlueprints.Contains( hull );
        if ( warship && !PowerFits( hull, design ) ) return "REACTOR OVERLOAD / CHANGE MODULES";
        if ( !design.Fit.FitsHull( role ) ) return "A FITTING DOES NOT SUIT THIS HULL";
        for ( int i = 0; warship && i < (int)ModuleSlot.Count; ++i ) {
            var slot = (ModuleSlot)i;
            if ( GameCatalog.Module( slot, design.Variant( slot ) ).Requirement is { } requirement && !Researched( requirement ) )
                return "A FITTED MODULE REQUIRES RESEARCH";
        }
        for ( var slot = (FitSlot)0; slot < FitSlot.Count; ++slot )
            if ( design.Fit.Fitted( slot ).Requirement is { } requirement && !Researched( requirement ) ) return "A FITTING REQUIRES RESEARCH";
        return design.Mounts == 0 ? null : MountBlock( GameCatalog.Hull( role ).Hardpoints, design, warship );
    }

    // Every filled hardpoint must exist on the hull, take its kind of module (a weapon in a weapon mount, armor or a
    // shield in a defense slot), be opened by research, and hold a module that is itself researched.
    private string? MountBlock( Hardpoint[] hardpoints, ShipDesign design, bool warship ) {
        for ( int i = 0; i < ShipDesign.MaxMounts; ++i ) {
            byte code = design.Mount( i );
            if ( code == 0 ) continue;
            if ( !warship || i >= hardpoints.Length || ShipDesign.MountStats( code ) is not { } stats ) return "NO SUCH HARDPOINT ON THIS HULL";
            var kind = ShipDesign.MountKindOf( code );
            if ( (hardpoints[i].Kind == MountKind.Weapon) != (kind == MountModule.Weapon) ) return "WRONG MODULE FOR A HARDPOINT";
            if ( hardpoints[i].Requirement is { } opened && !Researched( opened ) ) return "A HARDPOINT REQUIRES RESEARCH";
            if ( stats.Requirement is { } requirement && !Researched( requirement ) ) return "A FITTED MODULE REQUIRES RESEARCH";
        }
        return null;
    }

    // A hull's frame adds power on top of its reactor (hulls.json "power"), so a large warship can feed its hardpoints.
    internal static int PowerAvailable( HullBlueprint hull, ShipDesign design ) =>
        design.PowerAvailable + GameCatalog.Hull( BlueprintRole( hull ) ).Power;
    internal static bool PowerFits( HullBlueprint hull, ShipDesign design ) => design.PowerUsed <= PowerAvailable( hull, design );

    internal bool SaveDesign( HullBlueprint hull, ShipDesign design ) {
        if ( DesignBlock( hull, design ) is not null ) return false;
        switch ( hull ) {
            case HullBlueprint.Corvette: Design = design; break;
            case HullBlueprint.Frigate: FrigateDesign = design; break;
            case >= HullBlueprint.Destroyer and <= HullBlueprint.Titan: _heavyDesigns[(int)hull] = design; break;
            default: _civilFits[(int)hull] = design.Fit; break;
        }
        return true;
    }

    // Saved civilian fits that differ from the hull as built, for the state hash.
    private void AppendCivilFits( Action<uint> append ) {
        for ( int hull = 0; hull < _civilFits.Length; ++hull ) {
            var fit = _civilFits[hull];
            if ( fit.IsStandard ) continue;
            append( (uint)hull );
            append( fit.Tanks | (uint)fit.Engine << 8 | (uint)fit.Hold << 16 | (uint)fit.Gear << 24 );
        }
        if ( _beltOreCarry != 0 ) append( 0x42454C54u ^ (uint)_beltOreCarry );
    }

    internal static int NavalWeight( HullRole role ) => GameCatalog.Hull( role ).Naval;
    internal static bool IsWarship( HullRole role ) => NavalWeight( role ) > 0;
    // Warships take naval capacity (hulls.json naval above zero); everything else is a civilian hull.
    internal static bool IsMilitary( HullBlueprint blueprint ) => GameCatalog.Hull( BlueprintRole( blueprint ) ).Naval > 0;

    // The hulls one shipyard tab lists, in catalogue order; returns how many it wrote.
    internal static int YardHulls( bool military, Span<HullBlueprint> hulls ) {
        int count = 0;
        for ( var blueprint = (HullBlueprint)0; blueprint < HullBlueprint.Count; ++blueprint )
            if ( IsMilitary( blueprint ) == military ) hulls[count++] = blueprint;
        return count;
    }

    internal static HullRole BlueprintRole( HullBlueprint blueprint ) => blueprint switch {
        HullBlueprint.Colony => HullRole.Colony, HullBlueprint.Scout => HullRole.Scout, HullBlueprint.Miner => HullRole.Miner,
        HullBlueprint.Corvette => HullRole.Corvette, HullBlueprint.Frigate => HullRole.Frigate, HullBlueprint.MiningShip => HullRole.Prospector,
        HullBlueprint.Destroyer => HullRole.Destroyer, HullBlueprint.Cruiser => HullRole.Cruiser, HullBlueprint.Battleship => HullRole.Battleship,
        HullBlueprint.Carrier => HullRole.Carrier, HullBlueprint.Titan => HullRole.Titan,
        HullBlueprint.Tanker => HullRole.Tanker, HullBlueprint.Freighter => HullRole.Freighter,
        _ => throw new ArgumentOutOfRangeException( nameof(blueprint) )
    };

    internal HullPlan Hull( HullBlueprint blueprint ) => Hull( blueprint, Blueprint( blueprint ) );

    internal HullPlan Hull( HullBlueprint blueprint, ShipDesign design ) {
        var role = BlueprintRole( blueprint );
        var definition = GameCatalog.Hull( role );
        if ( definition.Naval == 0 ) return new( definition.Name, role,
            Priced( new( definition.Cost.Ore + design.Fit.Ore, definition.Cost.Energy + design.Fit.Energy, definition.Cost.Science ) ),
            BuildTicks( definition.Ticks + design.Fit.Ticks ) );
        int ticks = Math.Max( 30, definition.Ticks - (IndustryUpgrade ? definition.ImprovedTicks : 0) ) + design.ExtraTicks;
        if ( Researched( ResearchTopic.ParallelSlips ) ) ticks = (ticks * 4 + 4) / 5;
        return new( definition.Name, role, Priced( new( Math.Max( 0, definition.Cost.Ore - (IndustryUpgrade ? definition.ImprovedOre : 0) ) + design.ExtraOre,
            definition.Cost.Energy + design.ExtraEnergy, definition.Cost.Science ) ),
            BuildTicks( ticks ) );
    }

    private int BuildTicks( int ticks ) => FrontierProgression ? Pacing.Scale( ticks, Pacing.Table.HullScale ) : ticks;

    private static bool MiningBelt( int system, int body ) => system == 0
        ? body is SolarCatalog.Ceres or SolarCatalog.Vesta or SolarCatalog.Pluto or CelestialSystem.OuterBelt
        : body == CelestialSystem.OuterBelt;

    private void AssignBeltMiner( int squad ) {
        var unit = new FleetSelection( squad );
        int closest = -1;
        float distance = float.MaxValue;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            if ( !MiningBelt( SystemIndex, body ) || !CanReach( unit, body ) ) continue;
            float candidate = WorldPoint.DistanceSquared( Center( unit ), _bodyStore.Poses[body].Center );
            if ( candidate < distance ) { distance = candidate; closest = body; }
        }
        if ( closest >= 0 ) Orbit( unit, closest );
    }

    // Belt ore in hundredths of a unit, so mining gear's fractions add up over payouts; what doesn't make a whole
    // unit carries to the next one.
    private int _beltOreCarry;

    private int BeltOreIncome( ) {
        int income = _beltOreCarry;
        for ( int squad = 0; squad < SquadCount; ++squad ) {
            if ( Role( squad ) != HullRole.Prospector || !IsPlayerSquad( squad ) ) continue;
            var order = _squads[squad].Order;
            if ( MiningBelt( SystemIndex, order.Body - 1 ) && order.Transfer.End <= Tick ) income += ShipCount( squad ) * WorkPercent( squad );
        }
        _beltOreCarry = income % 100;
        return income / 100;
    }

    // Worlds here surveyed in full, the homeworld aside, and worlds here with settlers, the homeworld aside: the
    // milestones that open the later research eras.
    internal int SurveyedWorlds {
        get {
            int count = 0;
            for ( int body = 1; body < _sites.Survey.Length; ++body )
                if ( body != Homeworld && _sites.Survey[body] >= SurveyRequired ) ++count;
            return count;
        }
    }

    // Whether this is Sol and the body research.json names by id has been surveyed in full here.
    internal bool SurveyedSolBody( string id ) =>
        IsSol && SolarCatalog.Find( id ) is var body and > 0 && body < _sites.Survey.Length && _sites.Survey[body] >= SurveyRequired;

    internal int SettledWorlds {
        get {
            int count = 0;
            for ( int body = 1; body < _population.Length; ++body )
                if ( body != Homeworld && _population[body] > 0 ) ++count;
            return count;
        }
    }

    internal bool HasFieldwork( ResearchFieldwork fieldwork ) {
        for ( int body = 1; body < _sites.Survey.Length; ++body ) {
            if ( IsSol && body == Homeworld ) continue;
            if ( fieldwork == ResearchFieldwork.FrontierSurvey && (!IsSol || CatalogBody( body ).Parent != Homeworld) &&
                 _sites.Survey[body] >= SurveyRequired ) return true;
            if ( fieldwork == ResearchFieldwork.OffworldExtraction && ExtractionIncome( body, Tick ) > 0 ) return true;
        }
        return false;
    }

    internal bool CanOpenYard( int body ) => Frontier && (uint)body < (uint)_bodyStore.Poses.Length && body > 0 &&
        (YardAt( body ) == 0 || Established && body == Homeworld);
    internal ReadOnlySpan<ShipyardOrder> YardQueue( int body ) => _yardQueues[body];
    internal int ShipRemaining( int body ) => Remaining( _yardQueues.ReadyTick[body] );

    internal string? ShipOrderBlock( int body, HullBlueprint blueprint ) {
        if ( !CanOpenYard( body ) ) return "REQUIRES AN ONLINE SHIPYARD";
        if ( _yardQueues.Full( body ) ) return "QUEUE FULL";
        if ( TravelBerths <= 0 ) return "NO FREE BERTHS";
        if ( (uint)blueprint >= (uint)HullBlueprint.Count ) return "UNKNOWN HULL";
        int weight = NavalWeight( Hull( blueprint ).Role );
        if ( weight > 0 ) {
            if ( YardAt( body ) != 0 ) return "REQUIRES AN ORBITAL SHIPYARD";
            if ( GameCatalog.Hull( BlueprintRole( blueprint ) ).Requirement is { } tech && !Researched( tech ) ) return $"REQUIRES {Tech( tech ).Name}";
            if ( !PowerFits( blueprint, Blueprint( blueprint ) ) ) return "BLUEPRINT EXCEEDS REACTOR POWER";
            if ( NavalUsed + _navalReserved + weight > NavalCapacity ) return "NAVAL CAPACITY FULL";
        }
        if ( blueprint == HullBlueprint.Colony ) {
            if ( YardAt( body ) != 0 ) return "REQUIRES AN ORBITAL SHIPYARD";
            if ( ActiveColonyShips( ) + _colonyReserved >= 2 ) return "COLONY SHIP LIMIT REACHED";
            if ( ProvisionsShortfall( body ) is > 0 and int food ) return $"NEED {food} FOOD FOR PROVISIONS";
        }
        if ( blueprint == HullBlueprint.Scout && ActiveScouts( ) + _scoutsReserved >= 2 ) return "SCOUT LIMIT REACHED";
        if ( blueprint == HullBlueprint.Miner && ActiveMiners( ) + _minersReserved >= MaxWorkers ) return "CONSTRUCTOR LIMIT REACHED";
        return Shortfall( Hull( blueprint ).Cost );
    }

    internal bool QueueShip( int body, HullBlueprint blueprint ) {
        if ( ShipOrderBlock( body, blueprint ) is not null ) return false;
        var hull = Hull( blueprint );
        // Powered datacenters shorten the build (see Power).
        int duration = Manufactured( hull.Duration );
        int index = _yardQueues.Add( body, new( blueprint, Blueprint( blueprint ), hull.Cost, duration ) );
        Spend( hull.Cost );
        if ( blueprint == HullBlueprint.Colony ) LoadProvisions( body );
        ReserveShip( blueprint, 1 );
        if ( index == 0 ) _yardQueues.ReadyTick[body] = Tick + duration;
        return true;
    }

    internal bool CancelShip( int body, int index ) {
        if ( !CanOpenYard( body ) || (uint)index >= (uint)_yardQueues.Size( body ) ) return false;
        Refund( YardQueue( body )[index].Cost );
        if ( YardQueue( body )[index].Hull == HullBlueprint.Colony ) UnloadProvisions( body );
        RemoveShipOrder( body, index, Tick );
        return true;
    }

    private void RemoveShipOrder( int body, int index, int start ) {
        ReserveShip( _yardQueues.Remove( body, index, start ).Hull, -1 );
    }

    private void ReserveShip( HullBlueprint hull, int delta ) {
        switch ( hull ) {
            case HullBlueprint.Scout: _scoutsReserved += delta; break;
            case HullBlueprint.Miner: _minersReserved += delta; break;
            case HullBlueprint.Colony: _colonyReserved += delta; break;
            default: _navalReserved += NavalWeight( BlueprintRole( hull ) ) * delta; break;
        }
    }

    internal bool CanAfford( ResourceCost cost ) => Ore >= cost.Ore && Energy >= cost.Energy && Science >= cost.Science;
    private void Spend( ResourceCost cost ) {
        Ore -= cost.Ore;
        Energy -= cost.Energy;
        Science -= cost.Science;
    }

    private void Refund( ResourceCost cost ) {
        var cap = ResourceCapacity;
        Ore = Math.Min( cap.Ore, Ore + cost.Ore );
        Energy = Math.Min( cap.Energy, Energy + cost.Energy );
        Science = Math.Min( cap.Science, Science + cost.Science );
    }
}
