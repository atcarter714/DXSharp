namespace FleetBattler;

// Colony food on the campaign calendar: each colony other than Earth keeps a food store, eats from it once a week,
// grows only with housing and reliable food, and loses settlers after a run of hungry weeks. Freighters on a food route
// carry food between stores; every unit they carry is taken from one store at loading and credited to exactly one place
// later: the destination, the origin again, or the lost column if the freighter is destroyed.
internal sealed partial class FleetSimulation {
    private readonly FoodStore _food = new( CelestialSystem.BodyCount );
    internal static FoodTable Food => FoodCatalog.Table;

    // Food runs on the campaign calendar only: skirmish and sandbox colonies stay supplied as before.
    internal bool FoodActive => Frontier && FrontierProgression;
    // The food a colony ship lands with.
    internal static int FoundingProvisions => Food.FoundingProvisions;

    // Earth feeds itself off the ledger; only the surplus its farms set aside for export is tracked. A homeworld that is
    // not established (the Receiver World, settled by the expedition) is a colony like any other and eats from its store.
    internal bool HomeworldExports( int body ) => Established && body == Homeworld;

    // Whether body keeps a food account: a colony, a former colony still holding food, or Earth's export store.
    internal bool FoodAccount( int body ) => body > 0 && body < _bodyStore.Poses.Length &&
        (HomeworldExports( body ) || _population[body] > 0 || _food.Stock[body] > 0);

    internal int FoodStock( int body ) => _food.Stock[body];
    internal FoodLedger FoodWeek( int body ) => _food.Last[body];
    internal int FoodShortageWeeks( int body ) => _food.Shortage[body];
    internal bool Rationing( int body ) => _food.Rationing[body];
    internal int FoodLostInTransit => _food.Lost;
    internal int ColonistsDeparted { get; private set; }
    internal int LastDepartureBody { get; private set; }
    // Colonies that came under a food warning at a weekly settlement, for the player's notices.
    internal int FoodWarningsRaised { get; private set; }
    internal int LastFoodWarningBody { get; private set; }

    internal int FoodCapacity( int body ) {
        if ( HomeworldExports( body ) ) return Food.HomeworldStorage;
        int capacity = Food.BaseStorage;
        foreach ( var facility in Facilities )
            if ( Food.Storage[(int)facility] > 0 && SiteRemaining( body, facility ) == 0 ) capacity += Food.Storage[(int)facility];
        return capacity;
    }

    internal int FoodFreeSpace( int body ) => Math.Max( 0, FoodCapacity( body ) - _food.Stock[body] );

    // What body's colonists eat in a week, after rations.
    // Earth's own billions eat off the ledger; its export store feeds the crews it has sent up (see Crews).
    internal int FoodDemand( int body ) => HomeworldExports( body ) ? CrewRations : Rationed( body, _population[body] * Food.Consumption );
    private int Rationed( int body, int demand ) => _food.Rationing[body] ? (demand * Food.RationPercent + 50) / 100 : demand;

    internal static bool IsFoodFacility( PlanetFacility facility ) =>
        facility is PlanetFacility.Hydroponics or PlanetFacility.Greenhouse or PlanetFacility.Bioreactor;

    // Percent of Earth's sunlight at the body, capped at Earth's: the star's luminosity over the square of the body's
    // distance (a moon takes its planet's). Proxima b gets about two thirds. Board systems have no physical starlight
    // and count as fully lit.
    internal int Sunlight( int body ) {
        if ( !TrueScale || body <= 0 || body >= _bodyStore.Poses.Length ) return 100;
        float au = SolarCatalog.AuOf( Physical.HeliocentricAxis( body ) );
        float luminosity = Physical.LuminositySolar;
        return au * au <= luminosity ? 100 : (int)MathF.Round( 100 * luminosity / (au * au) );
    }

    // Greenhouses use sunlight. Powered farms run on reduced output during a brownout.
    internal int FarmOutput( int body, PlanetFacility facility ) {
        int output = SiteOutput( body, facility );
        if ( facility == PlanetFacility.Greenhouse ) return output * Sunlight( body ) / 100;
        return PowerShortage && Food.Energy[(int)facility] > 0 ? output / 2 : output;
    }

    // Weekly energy the online farms draw.
    private int FarmEnergy( ) {
        int draw = 0;
        foreach ( var facility in Facilities )
            if ( IsFoodFacility( facility ) ) draw += _sites.OnlineCount( facility, Tick ) * Food.Energy[(int)facility];
        return draw;
    }

    // What body grows in a week: its farms, and in Sol the homeworld's exportable surplus.
    internal int FoodProduction( int body ) {
        if ( body <= 0 || body >= _bodyStore.Poses.Length ) return 0;
        int food = HomeworldExports( body ) ? Food.HomeworldSurplus + UnclaimedHarvest( ) : 0;
        foreach ( var facility in Facilities )
            if ( IsFoodFacility( facility ) && SiteRemaining( body, facility ) == 0 ) food += FarmOutput( body, facility );
        return food;
    }

    // Weeks the stores last on the colony's own farms, ignoring shipments: 0 when already empty, int.MaxValue when
    // the farms keep up.
    internal int FoodRunway( int body ) {
        int net = FoodProduction( body ) - FoodDemand( body );
        return net >= 0 ? int.MaxValue : _food.Stock[body] / -net;
    }

    // Weeks of cover at the current demand, in tenths, or -1 when nothing is eaten.
    internal int FoodCoverTenths( int body ) {
        int demand = FoodDemand( body );
        return demand == 0 ? -1 : _food.Stock[body] * 10 / demand;
    }

    // Advance notice: a colony that is already short, or whose own farms would empty its stores within the warning
    // window while no route is feeding it.
    internal bool FoodWarning( int body ) => FoodActive && !HomeworldExports( body ) && _population[body] > 0 &&
        (_food.Shortage[body] > 0 || FoodRunway( body ) <= Food.WarningWeeks && FoodRouteTo( body ) < 0);

    internal int Workers( int body ) => Math.Max( 0, _population[body] - _food.DependantsAt( body ) );
    internal int Dependants( int body ) => _food.DependantsAt( body );

    // Staffed sites take workers in this order; a colony short of hands staffs the first it can.
    private static ReadOnlySpan<PlanetFacility> StaffedFacilities =>
        [PlanetFacility.Mine, PlanetFacility.Lab, PlanetFacility.Observatory, PlanetFacility.Datacenter];

    // Whether a colony's online rig, lab, observatory or datacenter has its crew.
    internal bool Staffed( int body, PlanetFacility facility ) {
        if ( CrewsActive ) return !HomeworldExports( body ) && Food.Staff[(int)facility] > 0 && CrewOf( body, facility ) == CrewSource.Local;
        if ( !FoodActive || HomeworldExports( body ) || _population[body] == 0 || Food.Staff[(int)facility] == 0 ) return false;
        int workers = Workers( body );
        foreach ( var site in StaffedFacilities ) {
            int need = Food.Staff[(int)site];
            if ( need == 0 || SiteRemaining( body, site ) != 0 ) continue;
            bool staffed = workers >= need;
            if ( staffed ) workers -= need;
            if ( site == facility ) return staffed;
        }
        return false;
    }

    // The extra weekly output a staffed, fed colony site earns: ore at a rig, science at a lab or observatory, compute at a
    // datacenter.
    internal int CrewBonus( int body, PlanetFacility facility ) =>
        Food.Staff[(int)facility] > 0 && _food.Shortage[body] == 0 && Staffed( body, facility ) ? Food.CrewBonus : 0;

    // A colony holding food.json's abundance weeks after its meals grows sooner.
    internal bool WellFed( int body ) => FoodActive && !HomeworldExports( body ) && _population[body] > 0 && _food.Shortage[body] == 0 &&
        !_food.Rationing[body] && _food.Stock[body] >= FoodDemand( body ) * Food.AbundanceWeeks;

    // ---- The system's food at a glance, for the top bar ----

    // Food held in every store in the system, Earth's export store included.
    internal int FoodHeld {
        get {
            int sum = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
                if ( FoodAccount( body ) ) sum += _food.Stock[body];
            return sum;
        }
    }

    // What the system's farms and Earth's surplus grow in a week, less what its colonists eat.
    internal int FoodNet {
        get {
            int net = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
                if ( FoodAccount( body ) ) net += FoodProduction( body ) - FoodDemand( body );
            return net;
        }
    }

    // Settlers in the system's colonies; Earth's billions are not counted.
    internal int Colonists {
        get {
            int sum = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
                if ( !HomeworldExports( body ) ) sum += _population[body];
            return sum;
        }
    }

    // Colonies going hungry this week, and colonies under a food warning (hungry ones included).
    internal int HungryColonies => CountColonies( body => _food.Shortage[body] > 0 );
    internal int WarnedColonies => CountColonies( FoodWarning );

    private int CountColonies( Func<int, bool> test ) {
        int count = 0;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            if ( _population[body] > 0 && !HomeworldExports( body ) && test( body ) ) ++count;
        return count;
    }

    // A colony ship carries its founders' provisions, loaded from the yard's store when the hull is ordered.
    internal int ProvisionsShortfall( int yard ) => FoodActive ? Math.Max( 0, Food.FoundingProvisions - _food.Stock[yard] ) : 0;

    private void LoadProvisions( int yard ) {
        if ( FoodActive ) _food.Stock[yard] -= Food.FoundingProvisions;
    }

    private void UnloadProvisions( int yard ) {
        if ( FoodActive ) _food.Stock[yard] = Math.Min( Math.Max( _food.Stock[yard], FoodCapacity( yard ) ), _food.Stock[yard] + Food.FoundingProvisions );
    }

    // Earth's ports open a campaign with some export food on hand.
    private void StockHomeworld( ) {
        if ( FoodActive && HomeworldExports( Homeworld ) ) _food.Stock[Homeworld] = Math.Max( _food.Stock[Homeworld], Food.HomeworldOpeningStock );
    }

    // A colony yard stops building while its colonists go hungry.
    private bool YardHungry( int body ) => FoodActive && !HomeworldExports( body ) && _population[body] > 0 && _food.Shortage[body] > 0;

    // What keeps a colony from growing, or null when it will grow on its next growth date.
    internal string? GrowthLimit( int body ) {
        if ( _population[body] == 0 ) return "NO COLONY";
        if ( _population[body] >= Colony( body ).Housing ) return "HOUSING FULL";
        if ( !ColonySupplied( body ) ) return "NEEDS POWER OR DEPOT";
        if ( HomeworldExports( body ) ) return HomeworldGrowthLimit( );
        if ( !FoodActive ) return null;
        if ( _food.Shortage[body] > 0 ) return "FOOD SHORTAGE";
        if ( _food.Rationing[body] ) return "ON RATIONS";
        int next = (_population[body] + 1) * Food.Consumption;
        return FoodProduction( body ) >= next || _food.Stock[body] >= next * Food.ReliableCover ? null : "NEEDS RELIABLE FOOD";
    }

    // The recovery order: a colony on rations eats less and stops growing.
    internal bool SetRationing( int body, bool rationing ) {
        if ( !FoodActive || body <= 0 || body >= _bodyStore.Poses.Length || HomeworldExports( body ) || _population[body] == 0 ) return false;
        _food.Rationing[body] = rationing;
        return true;
    }

    private void LandProvisions( int body ) {
        if ( !FoodActive ) return;
        _food.Stock[body] += Food.FoundingProvisions;
        _food.Cohorts( body ).Clear( );
        _food.CohortWeeks[body] = 0;
        _food.Shortage[body] = 0;
        _food.Warned[body] = false;
    }

    private void AddDependant( int body ) {
        if ( FoodActive && !HomeworldExports( body ) ) ++_food.Cohorts( body )[0];
    }

    // The weekly settlement, on the production cycle.
    private void SettleFood( ) {
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            if ( FoodAccount( body ) ) SettleFood( body );
    }

    private void SettleFood( int body ) {
        ref var week = ref _food.Week[body];
        int demand = FoodDemand( body ), produced = FoodProduction( body );
        int stock = _food.Stock[body] + produced;
        int consumed = Math.Min( stock, demand );
        stock -= consumed;
        int overflow = Math.Max( 0, stock - FoodCapacity( body ) );
        stock -= overflow;
        week.Produced = produced;
        week.Consumed = consumed;
        week.Overflow = overflow;
        week.Shortfall = demand - consumed;
        week.Demand = demand;
        _food.Stock[body] = stock;
        _food.Last[body] = week;
        bool shortfall = week.Shortfall > 0;
        week = default;
        _food.Shortage[body] = shortfall ? _food.Shortage[body] + 1 : 0;
        if ( HomeworldExports( body ) ) return;
        if ( _food.Shortage[body] > Food.GraceWeeks && _population[body] > 0 ) Depart( body );
        AgeCohorts( body );
        bool warned = FoodWarning( body );
        if ( warned && !_food.Warned[body] ) {
            ++FoodWarningsRaised;
            LastFoodWarningBody = body;
        }
        _food.Warned[body] = warned;
    }

    // After the grace weeks run out, one settler a week leaves on the next transport, dependants' families first.
    private void Depart( int body ) {
        var cohorts = _food.Cohorts( body );
        int family = cohorts.IndexOfAnyExcept( 0 );
        if ( family >= 0 ) --cohorts[family];
        --_population[body];
        ++ColonistsDeparted;
        LastDepartureBody = body;
    }

    private void AgeCohorts( int body ) {
        int span = Math.Max( 1, Food.MaturityWeeks / FoodStore.CohortBuckets );
        if ( ++_food.CohortWeeks[body] < span ) return;
        _food.CohortWeeks[body] = 0;
        // The oldest cohort joins the workforce, which counts everyone who is not a dependant.
        var cohorts = _food.Cohorts( body );
        for ( int i = cohorts.Length - 1; i > 0; --i ) cohorts[i] = cohorts[i - 1];
        cohorts[0] = 0;
    }

    // ---- Food routes ----

    internal ReadOnlySpan<FoodRoute> FoodRoutes => _food.Routes;

    internal int FoodRouteOf( int squad ) {
        for ( int i = 0; i < _food.Routes.Length; ++i )
            if ( _food.Routes[i].Active && _food.Routes[i].Squad == squad ) return i;
        return -1;
    }

    internal int FoodRouteTo( int body ) {
        for ( int i = 0; i < _food.Routes.Length; ++i )
            if ( _food.Routes[i] is { Active: true, Leg: not (RouteLeg.Held or RouteLeg.Returning) } route && route.Destination == body ) return i;
        return -1;
    }

    // Food in freighters' holds, taken from one store and not yet credited to another.
    internal int FoodInTransit {
        get {
            int sum = 0;
            foreach ( var route in _food.Routes ) sum += route.Active ? route.Aboard : 0;
            return sum;
        }
    }

    internal int FoodCargo( int squad ) => Food.FreighterCargo * ShipCount( squad ) * CargoPercent( squad ) / 100;

    private bool ValidFreighter( int squad ) => (uint)squad < (uint)SquadCount && IsPlayerSquad( squad ) &&
        Role( squad ) == HullRole.Freighter && ShipCount( squad ) > 0;

    // The first freighter squad with no route, for the inspector's one-click food route.
    internal int IdleFreighter( ) {
        for ( int squad = 0; squad < SquadCount; ++squad )
            if ( ValidFreighter( squad ) && FoodRouteOf( squad ) < 0 ) return squad;
        return -1;
    }

    internal string? FoodRouteBlock( int squad, int origin, int destination ) {
        if ( !FoodActive ) return "FOOD ROUTES NEED THE CAMPAIGN";
        if ( !ValidFreighter( squad ) ) return "NEEDS A FREIGHTER";
        if ( (uint)origin >= (uint)_bodyStore.Poses.Length || (uint)destination >= (uint)_bodyStore.Poses.Length ) return "UNKNOWN WORLD";
        if ( origin == destination ) return "PICK ANOTHER DESTINATION";
        if ( !FoodAccount( origin ) ) return "ORIGIN HAS NO FOOD STORE";
        if ( HomeworldExports( destination ) || _population[destination] == 0 ) return "DESTINATION NEEDS A COLONY";
        var unit = new FleetSelection( squad );
        if ( !CanReach( unit, origin ) || !CanReach( unit, destination ) ) return "OUTSIDE FREIGHTER RANGE";
        if ( FoodRouteOf( squad ) < 0 && Array.FindIndex( _food.Routes, route => !route.Active ) < 0 ) return "ROUTE LIMIT REACHED";
        return null;
    }

    // Starts a food route, or reroutes the freighter's existing one. Food already aboard stays aboard and goes to the
    // new destination.
    internal bool SetFoodRoute( int squad, int origin, int destination ) {
        if ( FoodRouteBlock( squad, origin, destination ) is not null ) return false;
        int index = FoodRouteOf( squad );
        if ( index < 0 ) {
            index = Array.FindIndex( _food.Routes, route => !route.Active );
            _food.Routes[index] = new( squad, origin, destination, 0, ShipCount( squad ), RouteLeg.Loading, 0, 0 );
        }
        ref var route = ref _food.Routes[index];
        route.Origin = origin;
        route.Destination = destination;
        Dispatch( ref route, route.Aboard > 0 ? RouteLeg.Outbound : RouteLeg.Loading );
        return true;
    }

    // Ends a route. Food aboard rides home and is credited back to the origin; the route closes once it is unloaded.
    internal bool CancelFoodRoute( int squad ) {
        int index = FoodRouteOf( squad );
        if ( index < 0 ) return false;
        ref var route = ref _food.Routes[index];
        if ( route.Aboard == 0 ) route = default;
        else Dispatch( ref route, RouteLeg.Returning );
        return true;
    }

    private void Dispatch( ref FoodRoute route, RouteLeg leg ) {
        int body = leg == RouteLeg.Outbound ? route.Destination : route.Origin;
        var unit = new FleetSelection( route.Squad );
        bool there = _squads[route.Squad].Order.Body == body + 1 || Orbit( unit, body );
        route.Leg = there ? leg : RouteLeg.Held;
    }

    private void AdvanceFoodRoutes( ) {
        for ( int i = 0; i < _food.Routes.Length; ++i ) {
            ref var route = ref _food.Routes[i];
            if ( !route.Active ) continue;
            if ( !ValidFreighter( route.Squad ) ) {
                _food.Lost += route.Aboard;
                route = default;
                continue;
            }
            int ships = ShipCount( route.Squad );
            if ( ships < route.Ships ) {
                int kept = route.Aboard * ships / route.Ships;
                _food.Lost += route.Aboard - kept;
                route.Aboard = kept;
            }
            route.Ships = ships;
            if ( route.Leg == RouteLeg.Held ) continue;
            int target = route.Leg == RouteLeg.Outbound ? route.Destination : route.Origin;
            if ( _squads[route.Squad].Order.Body != target + 1 ) {
                // The player sent the freighter elsewhere: it keeps its cargo until the route is set again.
                route.Leg = RouteLeg.Held;
                continue;
            }
            var unit = new FleetSelection( route.Squad );
            if ( !InSurveyRange( unit, target ) ) continue;
            if ( route.Leg == RouteLeg.Outbound ) {
                int delivered = Math.Min( route.Aboard, FoodFreeSpace( route.Destination ) );
                _food.Stock[route.Destination] += delivered;
                _food.Week[route.Destination].Delivered += delivered;
                route.Aboard -= delivered;
                route.Delivered += delivered;
                ++route.Trips;
                // What did not fit rides home and goes back into the origin's store.
                Dispatch( ref route, RouteLeg.Inbound );
                continue;
            }
            int returned = Math.Min( route.Aboard, FoodFreeSpace( route.Origin ) );
            _food.Stock[route.Origin] += returned;
            _food.Week[route.Origin].Returned += returned;
            route.Aboard -= returned;
            if ( route.Leg == RouteLeg.Returning ) {
                if ( route.Aboard == 0 ) route = default;
                continue;
            }
            int loaded = Math.Min( FoodCargo( route.Squad ) - route.Aboard, Exportable( route.Origin ) );
            if ( loaded > 0 ) {
                _food.Stock[route.Origin] -= loaded;
                _food.Week[route.Origin].Exported += loaded;
                route.Aboard += loaded;
            }
            if ( route.Aboard > 0 ) Dispatch( ref route, RouteLeg.Outbound );
            else route.Leg = RouteLeg.Loading;
        }
    }

    // What an origin can spare: all of Earth's export store, or a colony's stock above its own reserve.
    private int Exportable( int origin ) => HomeworldExports( origin ) ? _food.Stock[origin]
        : Math.Max( 0, _food.Stock[origin] - FoodDemand( origin ) * Food.ExportReserve );

    private void AdvanceFood( ) {
        if ( !FoodActive ) return;
        AdvanceFoodRoutes( );
        if ( (Tick + 1) % ProductionInterval == 0 ) SettleFood( );
    }

    private void AppendFood( Action<uint> append ) {
        for ( int body = 0; body < _bodyStore.Poses.Length; ++body ) {
            append( (uint)_food.Stock[body] ); append( (uint)_food.Shortage[body] ); append( (uint)_food.CohortWeeks[body] );
            append( (_food.Rationing[body] ? 1u : 0u) | (_food.Warned[body] ? 2u : 0u) );
            foreach ( int count in _food.Cohorts( body ) ) append( (uint)count );
        }
        foreach ( var route in _food.Routes ) {
            append( (uint)route.Squad ); append( (uint)route.Origin ); append( (uint)route.Destination ); append( (uint)route.Aboard );
            append( (uint)route.Ships ); append( (uint)route.Leg ); append( (uint)route.Delivered ); append( (uint)route.Trips );
        }
        append( (uint)_food.Lost ); append( (uint)ColonistsDeparted );
    }
}
