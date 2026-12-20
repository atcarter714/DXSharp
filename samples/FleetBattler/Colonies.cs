using System.Numerics;

namespace FleetBattler;

internal readonly record struct ColonyStatus( int Population, int Housing, int WorkRemaining, FleetSelection? Ship );

internal sealed partial class FleetSimulation {
    internal const int ColonyDuration = 900, ColonyLandingPopulation = 3, YardPopulation = 6;
    private const int SkirmishGrowthInterval = 1350;
    private int ColonyGrowthInterval => FrontierProgression ? Pacing.Table.ColonyGrowthTicks : SkirmishGrowthInterval;
    internal int ColonyLandingTicks => FrontierProgression ? Pacing.Table.ColonyLandingTicks : ColonyDuration;
    private readonly int[] _population = new int[CelestialSystem.BodyCount], _nextGrowth = new int[CelestialSystem.BodyCount],
        _colonyWork = new int[CelestialSystem.BodyCount];
    private readonly FleetSelection?[] _colonyShips = new FleetSelection?[CelestialSystem.BodyCount];
    private readonly int[] _climateReady = new int[CelestialSystem.BodyCount];

    internal bool ColonySupplied( int body ) => body == Homeworld && Established ||
        SiteRemaining( body, PlanetFacility.Solar ) == 0 || DepotAt( body ) == 0;

    internal int ColoniesFounded { get; private set; }
    internal int LastFoundedBody { get; private set; }

    internal bool Colonizable( int body ) => body > 0 && body < _bodyStore.Poses.Length && body != 2 && body != CelestialSystem.OuterBelt &&
        (!TrueScale || body is not (8 or 9 or 10 or SolarCatalog.Halley));

    internal int NaturalHabitability( int body ) => TrueScale ? CatalogBody( body ).Habitability : body switch {
        1 when SystemIndex >= CelestialSystem.AuthoredCount => Exoplanets.Get( SystemIndex ).Habitability,
        1 => SystemIndex == Proxima ? 42 : 33,
        3 => 14,
        _ => 0
    };

    internal int Habitability( int body ) => NaturalHabitability( body ) + (ClimateRemaining( body ) == 0 ? 20 : 0);
    internal int ClimateRemaining( int body ) => Remaining( _climateReady[body] );
    private static readonly ResourceCost ClimateCost = new( 55, 100, 30 );

    internal string? ClimateBlock( int body ) {
        if ( !Frontier || !Colonizable( body ) || NaturalHabitability( body ) is < 20 or >= 70 || !Planet( body ).Surveyed )
            return "NO MARGINAL WORLD TO CONDITION";
        if ( ClimateRemaining( body ) >= 0 ) return "CLIMATE PROJECT ALREADY ORDERED";
        if ( !Researched( ResearchTopic.ClimateEngineering ) ) return "RESEARCH CLIMATE ENGINEERING";
        if ( SiteRemaining( body, PlanetFacility.Habitat ) != 0 || SiteRemaining( body, PlanetFacility.Solar ) != 0 )
            return "NEEDS LOCAL HABITAT AND SOLAR ARRAY";
        return Shortfall( ClimateCost ) is { } shortfall ? $"{shortfall} / COSTS {ClimateCost.Ore} ORE, {ClimateCost.Energy} ENERGY, {ClimateCost.Science} SCIENCE" : null;
    }

    internal bool BeginClimateProject( int body ) {
        if ( ClimateBlock( body ) is not null ) return false;
        Spend( ClimateCost );
        _climateReady[body] = Tick + (FrontierProgression ? Pacing.Table.ClimateTicks : 3600);
        return true;
    }

    internal ColonyStatus Colony( int body ) => new( _population[body], Slots( body ).Surface * 6, _colonyWork[body], _colonyShips[body] );
    internal int SurfaceWorkLimit( int body ) => Math.Min( Slots( body ).Surface, (_population[body] + 3) / 4 );

    internal int ActiveColonyShips( ) {
        int count = 0;
        for ( int squad = 0; squad < SquadCount; ++squad )
            if ( IsPlayerSquad( squad ) && Role( squad ) == HullRole.Colony ) count += ShipCount( squad );
        return count;
    }

    internal FleetSelection? FindColonyShip( int body, ReadOnlySpan<bool> selected ) {
        if ( !Colonizable( body ) ) return null;
        FleetSelection? nearby = null;
        float closest = float.PositiveInfinity;
        float range = OrbitRadius( body, 1 ) + 10;
        for ( int ship = 0; ship < Count; ++ship ) {
            var unit = new FleetSelection( SquadronOf( ship ), ship );
            if ( !ValidColonyShip( unit ) || !CanReach( unit, body ) ) continue;
            var order = EffectiveOrder( unit );
            if ( order.Settlement || order.Service != ServiceOrder.None || order.Enemy != 0 ) continue;
            if ( ship < selected.Length && selected[ship] ) return unit;
            float distance = WorldPoint.DistanceSquared( _ships.Positions[ship], _bodyStore.Poses[body].Center );
            if ( order.Body != body + 1 && distance > range * range || distance >= closest ) continue;
            closest = distance;
            nearby = unit;
        }
        return nearby;
    }

    internal string? ColonyBlock( int body, FleetSelection? selection ) {
        if ( !Frontier || !Colonizable( body ) ) return "NO SETTLEMENT SITE";
        if ( !Planet( body ).Surveyed ) return "SURVEY THE BODY FIRST";
        if ( _population[body] > 0 ) return "COLONY ALREADY ESTABLISHED";
        if ( !SharedOutpost( body ) && OutpostOwner( body ) is >= 0 and var holder ) return $"HELD BY THE {OrganizationName( holder ).ToUpperInvariant( )}";
        if ( FrontierProgression && Habitability( body ) < 70 ) {
            if ( !HabitationUpgrade ) return "RESEARCH HABITAT ENGINEERING";
            if ( Habitability( body ) < 38 && !Researched( ResearchTopic.ClosedEcology ) )
                return "RESEARCH CLOSED-LOOP ECOLOGY";
            if ( Habitability( body ) < 38 && SiteRemaining( body, PlanetFacility.Habitat ) != 0 )
                return "BUILD A LOCAL ORBITAL HABITAT";
        }
        if ( DepotAt( body ) != 0 ) return "BUILD A LANDING DEPOT FIRST";
        if ( _colonyShips[body] is not null ) return "COLONY SHIP ALREADY ASSIGNED";
        if ( selection is not { } unit || !ValidColonyShip( unit ) ) return ColonyShipHint( ) ?? "SELECT A COLONY SHIP";
        return CanReach( unit, body ) ? null : "OUTSIDE COLONY SHIP RANGE";
    }

    // What stands between the player and having a colony ship to pick, or null when one is in service. Settling waits on
    // a hull from an orbital shipyard, so a body that is otherwise ready says so instead of asking for a ship that is not there.
    internal string? ColonyShipHint( ) =>
        ActiveColonyShips( ) > 0 ? null : _colonyReserved > 0 ? "COLONY SHIP IN THE YARD QUEUE" : "BUILD A COLONY SHIP AT A SHIPYARD";

    internal bool BeginColony( int body, FleetSelection unit ) {
        if ( ColonyBlock( body, unit ) is not null ) return false;
        var order = OrbitalOrder( unit, body, survey: false );
        order.Construction = 0;
        order.Service = ServiceOrder.None;
        order.Settlement = true;
        SetOrder( unit, order );
        _colonyShips[body] = unit;
        _colonyWork[body] = ColonyLandingTicks;
        return true;
    }

    internal bool CancelColony( int body ) {
        if ( (uint)body >= (uint)_colonyShips.Length || _colonyShips[body] is not { } unit ) return false;
        if ( ValidColonyShip( unit ) ) {
            ref var order = ref (unit.IsShip ? ref _ships.Orders[unit.Ship] : ref _squads[unit.Squad].Order);
            if ( order.Body == body + 1 ) order.Settlement = false;
        }
        _colonyShips[body] = null;
        _colonyWork[body] = 0;
        return true;
    }

    internal bool Settling( int body ) => _colonyShips[body] is { } unit && InSurveyRange( unit, body );

    private bool ValidColonyShip( FleetSelection unit ) => (uint)unit.Squad < (uint)SquadCount &&
        IsPlayerSquad( unit.Squad ) && Role( unit.Squad ) == HullRole.Colony &&
        (unit.IsShip ? Alive( unit.Ship ) && SquadronOf( unit.Ship ) == unit.Squad : ShipCount( unit.Squad ) > 0);

    // Settlers come ashore with the ship's provisions. A scenario can also start with a colony already founded.
    private void FoundColony( int body, int population ) {
        _population[body] = population;
        _nextGrowth[body] = Tick + ColonyGrowthInterval;
        LandProvisions( body );
    }

    private void AdvanceColony( int body ) {
        if ( _colonyShips[body] is { } unit ) {
            var order = EffectiveOrder( unit );
            if ( !ValidColonyShip( unit ) || !order.Settlement || order.Body != body + 1 ) {
                // A different order can already be active on the same hull.
                _colonyShips[body] = null;
                _colonyWork[body] = 0;
            } else if ( InSurveyRange( unit, body ) && --_colonyWork[body] == 0 ) {
                _colonyShips[body] = null;
                int ship = unit.IsShip ? unit.Ship : _squads[unit.Squad].First;
                _ships.Hull[ship] = 0;
                _squads.LoseShip( unit.Squad );
                ReleaseFleetName( unit.Squad );
                FoundColony( body, ColonyLandingPopulation );
                ++ColoniesFounded;
                LastFoundedBody = body;
            }
        }
        if ( _population[body] > 0 && Tick >= _nextGrowth[body] && GrowthLimit( body ) is null ) {
            ++_population[body];
            AddDependant( body );
            _nextGrowth[body] = Tick + GrowthInterval( body );
        }
    }

    // Ticks between settlers: a well-fed colony waits food.json's abundance share of the usual interval.
    internal int GrowthInterval( int body ) =>
        WellFed( body ) ? Math.Max( 1, ColonyGrowthInterval * Food.AbundanceGrowthPercent / 100 ) : ColonyGrowthInterval;

    // Ticks until the colony on the body adds its next settler, once nothing limits its growth.
    internal int GrowthRemaining( int body ) => Math.Max( 0, _nextGrowth[body] - Tick );
}
