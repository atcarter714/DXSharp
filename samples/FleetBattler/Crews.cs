namespace FleetBattler;

// Who works a structure in a campaign: a colony's own workers, a crew sent up from Earth, or nobody.
internal enum CrewSource : byte { None, Local, Homeworld }

// Crews in a campaign with Earth behind it. Every working structure needs hands (food.json's crew and staff rows). A
// colony staffs its own structures first, from its workers; everything else is crewed from Earth's spacefarers, whose
// number grows with Earth's population. Earth's crews away from Earth eat from its export store, so the food Earth
// ships out is what keeps stations manned: while that store runs dry, Earth's crews go hungry and their stations fall
// back to automation. A structure with no crew, or a hungry one, makes only food.json's uncrewed share of its output.
// Earth adds crews only while its export store can feed them, and farms on worlds without a colony feed that store.
internal sealed partial class FleetSimulation {
    private CrewSource[] _crewOf = [];
    private int _crewTick = -1, _crewKey, _crewHomeUsed, _crewHomeDeployed, _crewLocalUsed, _crewUncrewed;

    // Skirmishes, sandboxes and a system Earth does not back keep every structure fully crewed, as before.
    internal bool CrewsActive => FoodActive && Established;

    // Hands a structure needs: its crew row, or its colony staff row where it has no crew row.
    internal static int CrewNeed( PlanetFacility facility ) =>
        Food.Crew[(int)facility] > 0 ? Food.Crew[(int)facility] : Food.Staff[(int)facility];

    // Structures take crews in this order, so a short system keeps its rigs and labs running before its yards.
    private static ReadOnlySpan<PlanetFacility> CrewOrder => [
        PlanetFacility.Mine, PlanetFacility.Lab, PlanetFacility.Observatory, PlanetFacility.Datacenter,
        PlanetFacility.Solar, PlanetFacility.Soletta, PlanetFacility.Skimmer, PlanetFacility.MassDriver,
        PlanetFacility.Hydroponics, PlanetFacility.Greenhouse, PlanetFacility.Bioreactor, PlanetFacility.Depot,
        PlanetFacility.SurfaceStore, PlanetFacility.OrbitalStore, PlanetFacility.Habitat, PlanetFacility.Yard,
        PlanetFacility.Platform
    ];

    // Earth's spacefarers: food.json's crews per head of Earth's population.
    internal int HomeworldCrewPool => CrewsActive ? _population[Homeworld] * Food.HomeworldCrewPerPopulation : 0;
    // Earth's crews at work, and those of them away from Earth, who eat from the export store.
    internal int HomeworldCrewUsed { get { RefreshCrews( ); return _crewHomeUsed; } }
    internal int HomeworldCrewDeployed { get { RefreshCrews( ); return _crewHomeDeployed; } }
    // Every hand the system has for its structures, and how many are at work.
    internal int CrewAvailable {
        get {
            int sum = HomeworldCrewPool;
            if ( CrewsActive )
                for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
                    if ( body != Homeworld && _population[body] > 0 ) sum += Workers( body );
            return sum;
        }
    }
    internal int CrewWorking { get { RefreshCrews( ); return _crewHomeUsed + _crewLocalUsed; } }
    // Working structures that have no crew.
    internal int UncrewedStructures { get { RefreshCrews( ); return _crewUncrewed; } }
    // Earth's crews are going hungry: the export store could not feed them this week.
    internal bool CrewsHungry => CrewsActive && _food.Shortage[Homeworld] > 0;

    internal CrewSource CrewOf( int body, PlanetFacility facility ) {
        if ( !CrewsActive || body <= 0 || body >= _bodyStore.Poses.Length ) return CrewSource.None;
        RefreshCrews( );
        return _crewOf[SiteStore.Slot( body, facility )];
    }

    // Whether a working structure has the hands it needs, fed.
    // A structure not yet working reads as crewed, so its rating shows in full until it comes online.
    internal bool Crewed( int body, PlanetFacility facility ) {
        if ( !CrewsActive || CrewNeed( facility ) == 0 || body <= 0 || body >= _bodyStore.Poses.Length ||
             SiteRemaining( body, facility ) != 0 ) return true;
        return CrewOf( body, facility ) switch {
            CrewSource.Local => true,
            CrewSource.Homeworld => !CrewsHungry,
            _ => false
        };
    }

    // Output scaled for the structure's crew: whole when crewed, food.json's uncrewed share otherwise.
    internal int Crewed( int body, PlanetFacility facility, int output ) =>
        output <= 0 || Crewed( body, facility ) ? output : output * Food.UncrewedPercent / 100;

    // Why a working structure runs short, for the inspector, or null when it is fully crewed.
    internal string? CrewShortfall( int body, PlanetFacility facility ) {
        if ( !CrewsActive || CrewNeed( facility ) == 0 || SiteRemaining( body, facility ) != 0 ) return null;
        return CrewOf( body, facility ) switch {
            CrewSource.None => $"NO CREW / {Food.UncrewedPercent}% OUTPUT",
            CrewSource.Homeworld when CrewsHungry => $"CREW HUNGRY / {Food.UncrewedPercent}% OUTPUT",
            _ => null
        };
    }

    private void RefreshCrews( ) {
        int bodies = _bodyStore.Poses.Length;
        int key = _food.Shortage[Homeworld];
        for ( int body = 1; body < bodies; ++body ) key = key * 31 + _population[body];
        if ( _crewTick == Tick && _crewKey == key && _crewOf.Length == bodies * SiteStore.FacilityCount ) return;
        _crewTick = Tick;
        _crewKey = key;
        if ( _crewOf.Length != bodies * SiteStore.FacilityCount ) _crewOf = new CrewSource[bodies * SiteStore.FacilityCount];
        else Array.Clear( _crewOf );
        _crewHomeUsed = _crewHomeDeployed = _crewLocalUsed = _crewUncrewed = 0;
        if ( !CrewsActive ) return;
        int pool = HomeworldCrewPool;
        // Earth's own structures first, then outward in catalog order.
        for ( int step = 0; step < bodies; ++step ) {
            int body = step == 0 ? Homeworld : step;
            if ( body <= 0 || step > 0 && body == Homeworld ) continue;
            int local = body != Homeworld && _population[body] > 0 ? Workers( body ) : 0;
            foreach ( var facility in CrewOrder ) {
                int need = CrewNeed( facility );
                if ( need == 0 || SiteRemaining( body, facility ) != 0 ) continue;
                ref var crew = ref _crewOf[SiteStore.Slot( body, facility )];
                if ( local >= need ) {
                    local -= need;
                    _crewLocalUsed += need;
                    crew = CrewSource.Local;
                } else if ( pool >= need ) {
                    pool -= need;
                    _crewHomeUsed += need;
                    if ( body != Homeworld ) _crewHomeDeployed += need;
                    crew = CrewSource.Homeworld;
                } else ++_crewUncrewed;
            }
        }
    }

    // For qualification: set a world's population directly, as a scenario would.
    internal void SetPopulationForTest( int body, int population ) => _population[body] = population;

    // Food Earth's crews away from Earth eat in a week, from its export store.
    private int CrewRations => CrewsActive ? HomeworldCrewDeployed * Food.Consumption : 0;

    // Farms on worlds that keep no food account of their own ship their harvest to Earth's export store.
    private int UnclaimedHarvest( ) {
        if ( !CrewsActive ) return 0;
        int food = 0;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            if ( body == Homeworld || FoodAccount( body ) ) continue;
            foreach ( var facility in Facilities )
                if ( IsFoodFacility( facility ) && SiteRemaining( body, facility ) == 0 ) food += FarmOutput( body, facility );
        }
        return food;
    }

    // Earth sends up another crew only while its export store could feed the crews already away for food.json's
    // reliable cover with the new ones aboard.
    private string? HomeworldGrowthLimit( ) {
        if ( !CrewsActive ) return null;
        if ( CrewsHungry ) return "CREWS HUNGRY";
        int rations = (HomeworldCrewDeployed + Food.HomeworldCrewPerPopulation) * Food.Consumption;
        int net = FoodProduction( Homeworld ) - CrewRations;
        return net >= Food.HomeworldCrewPerPopulation * Food.Consumption || _food.StockAt( Homeworld ) >= rations * Food.ReliableCover
            ? null : "NEEDS FOOD FOR NEW CREWS";
    }
}
