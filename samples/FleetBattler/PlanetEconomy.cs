using System.Numerics;

namespace FleetBattler;

internal enum PlanetFacility { Mine, Lab, Depot, Yard, Solar, Habitat, Observatory, Skimmer, SurfaceStore, OrbitalStore, Soletta }
internal readonly record struct WingOrder( int Body, ShipDesign Design, int Duration, int Cost );
internal readonly record struct SiteOrder( int Body, PlanetFacility Facility );

internal readonly record struct PlanetStatus( int Survey, int MineRemaining, int LabRemaining, FleetSelection? SurveyUnit, int SurveyRequired ) {
    internal bool Surveyed => Survey >= SurveyRequired;
    internal float SurveyProgress => (float)Survey / SurveyRequired;
}

internal sealed partial class FleetSimulation {
    internal const int SurveyDuration = 120, MineCost = 35, LabCost = 45, UpgradeCost = 30;
    internal const int FacilityDuration = 180, FrontierSurveyDuration = 480;
    internal const int YardCost = 55, YardDuration = 360, IndustryCost = 24, DepotCost = 40;
    internal const int YardNavalCapacity = 6, DepotNavalCapacity = 3, DriveCost = 36;
    internal const int StandardWingDuration = 480, ImprovedWingDuration = 300, ImprovedWingCost = 42;
    private readonly WingOrder[] _wingQueue = new WingOrder[WingGoal];
    private int _wingFinishTick;
    private readonly SiteStore _sites = new( CelestialSystem.BodyCount );

    internal int Science { get; private set; }
    internal bool WeaponUpgrade => Researched( ResearchTopic.Weapons );
    internal bool IndustryUpgrade => Researched( ResearchTopic.Industry );
    internal bool DriveUpgrade => Researched( ResearchTopic.Drive );
    internal int YardBody {
        get {
            int pending = -1;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
                int remaining = YardAt( body );
                if ( remaining == 0 ) return body;
                if ( remaining > 0 && pending < 0 ) pending = body;
            }
            return pending;
        }
    }
    internal int YardRemaining => YardBody is >= 0 and var body ? YardAt( body ) : -1;
    internal WorldPoint Shipyard => YardBody is >= 0 and var body ? YardPosition( body, Tick ) : default;
    internal int YardAt( int body ) => Remaining( _sites[PlanetFacility.Yard][body] );
    internal int DepotAt( int body ) => Remaining( _sites[PlanetFacility.Depot][body] );
    internal WorldPoint YardAtPosition( int body ) => YardPosition( body, Tick );
    internal int YardCount => _sites.OnlineCount( PlanetFacility.Yard, Tick );
    internal int DepotCount => _sites.OnlineCount( PlanetFacility.Depot, Tick );
    internal const int HabitatNavalCapacity = 4;
    internal int NavalCapacity => Frontier ? StructureOutput( PlanetFacility.Yard ) + StructureOutput( PlanetFacility.Depot ) +
        StructureOutput( PlanetFacility.Habitat ) : YardCount * YardNavalCapacity;
    internal int NavalUsed {
        get {
            int used = 0;
            for ( int squad = 0; squad < SquadCount; ++squad )
                if ( IsPlayerSquad( squad ) ) used += ShipCount( squad ) * NavalWeight( Role( squad ) );
            return used;
        }
    }
    internal int NavalReserved => Frontier ? _navalReserved : QueuedWings * WingSize;

    private WorldPoint YardPosition( int body, int tick ) =>
        SitePositionAt( body, PlanetFacility.Yard, tick, _bodyStore.Poses[body].Center );
    internal int QueuedWings { get; private set; }
    internal int WingRemaining => Remaining( _wingFinishTick );
    internal int CurrentWingCost => IndustryUpgrade ? ImprovedWingCost : WingCost;
    internal int CurrentWingDuration => IndustryUpgrade ? ImprovedWingDuration : StandardWingDuration;
    internal int ActiveWingDuration => QueuedWings == 0 ? 0 : _wingQueue[0].Duration;
    internal bool CanBuildWing => !Frontier && YardRemaining == 0 && Ore >= CurrentWingCost &&
        WingsBuilt + QueuedWings < WingGoal && !Lost;
    internal int CompletedSites { get; private set; }
    internal SiteOrder LastCompletedSite { get; private set; }
    internal int StartedConstruction { get; private set; }
    internal int CompletedSurveys { get; private set; }
    internal int StartedScans { get; private set; }
    internal int LastSurveyBody { get; private set; }
    internal FleetSelection LastSurveyUnit { get; private set; }

    internal PlanetStatus Planet( int body ) =>
        new( _sites.Survey[body], ExtractionRemaining( body ), Remaining( _sites[PlanetFacility.Lab][body] ), _sites.SurveyUnits[body], SurveyRequired );

    private int SurveyRequired => !Frontier ? SurveyDuration : FrontierProgression ? Pacing.Table.SurveyTicks : FrontierSurveyDuration;

    private int Remaining( int deadline ) => deadline == 0 ? -1 : Math.Max( 0, deadline - Tick );

    internal bool SurveyWorking( int body ) => _sites.SurveyUnits[body] is { } unit && InSurveyRange( unit, body );

    internal bool CanSurvey( FleetSelection unit, int body ) =>
        body > 0 && body < _bodyStore.Poses.Length && _sites.Survey[body] < SurveyRequired && _sites.SurveyUnits[body] is null &&
        (uint)unit.Squad < (uint)SquadCount && IsPlayerSquad( unit.Squad ) && (!Frontier || IsScoutSquad( unit.Squad )) &&
        (unit.IsShip ? Alive( unit.Ship ) && SquadronOf( unit.Ship ) == unit.Squad : ShipCount( unit.Squad ) > 0) && (!Frontier || CanReach( unit, body ));

    internal bool BeginSurvey( FleetSelection unit, int body ) {
        if ( !CanSurvey( unit, body ) ) return false;
        var order = OrbitalOrder( unit, body, survey: true );
        order.Construction = 0;
        order.Service = ServiceOrder.None;
        order.Settlement = false;
        SetOrder( unit, order );
        _sites.SurveyUnits[body] = unit;
        return true;
    }

    internal bool CancelSurvey( int body ) {
        if ( body <= 0 || body >= _bodyStore.Poses.Length || _sites.SurveyUnits[body] is not { } unit ) return false;
        ref var order = ref (unit.IsShip ? ref _ships.Orders[unit.Ship] : ref _squads[unit.Squad].Order);
        order.Survey = false;
        _sites.SurveyUnits[body] = null;
        return true;
    }

    private void RefreshSurveys( ) {
        for ( int body = 1; body < _sites.SurveyUnits.Length; ++body ) {
            if ( _sites.SurveyUnits[body] is not { } unit ) continue;
            var order = unit.IsShip ? _ships.Orders[unit.Ship] : _squads[unit.Squad].Order;
            if ( !order.Survey || order.Body != body + 1 ) _sites.SurveyUnits[body] = null;
            else if ( unit.IsShip ? !Alive( unit.Ship ) : !SquadCanSurvey( unit.Squad ) ) CancelSurvey( body );
        }
    }

    private bool SquadCanSurvey( int squad ) {
        ref readonly var group = ref _squads[squad];
        for ( int ship = group.First; ship < group.First + group.Count; ++ship )
            if ( Alive( ship ) && !_ships.Orders[ship].Detached ) return true;
        return false;
    }

    internal bool BuildYard( int body, FleetSelection? worker = null ) {
        if ( Frontier ) return StartConstruction( body, PlanetFacility.Yard, worker );
        if ( body <= 0 || body >= _bodyStore.Poses.Length || _sites[PlanetFacility.Yard][body] != 0 || YardBody >= 0 || !Planet( body ).Surveyed || Lost || Ore < YardCost ) return false;
        Ore -= YardCost;
        _sites[PlanetFacility.Yard][body] = Tick + YardDuration;
        return true;
    }

    internal bool ResearchIndustry( ) {
        if ( Frontier ) return StartResearch( ResearchTopic.Industry );
        if ( IndustryUpgrade || Science < IndustryCost || Lost ) return false;
        Science -= IndustryCost;
        PlayerFaction.Unlock( ResearchTopic.Industry );
        return true;
    }

    internal bool QueueWing( ) {
        if ( !CanBuildWing ) return false;
        int cost = CurrentWingCost;
        _wingQueue[QueuedWings++] = new( YardBody, Design, CurrentWingDuration, cost );
        Ore -= cost;
        if ( QueuedWings == 1 ) _wingFinishTick = Tick + _wingQueue[0].Duration;
        return true;
    }

    private void AdvanceProduction( ) {
        if ( QueuedWings == 0 ) return;
        if ( Lost ) {
            QueuedWings = 0;
            _wingFinishTick = 0;
            return;
        }
        if ( Tick + 1 < _wingFinishTick ) return;
        int body = _wingQueue[0].Body;
        var arrival = YardPosition( body, Tick + 1 ) + new Vector2( 4 + WingsBuilt * 4, 0 );
        AddSquad( WingSize, 0, arrival );
        ++WingsBuilt;
        --QueuedWings;
        _wingQueue.AsSpan( 1, QueuedWings ).CopyTo( _wingQueue );
        _wingFinishTick = QueuedWings == 0 ? 0 : Tick + 1 + _wingQueue[0].Duration;
    }

    internal bool BuildFacility( int body, PlanetFacility facility, FleetSelection? worker = null ) {
        if ( Frontier ) return StartConstruction( body, facility, worker );
        if ( facility == PlanetFacility.Yard ) return BuildYard( body );
        if ( body <= 0 || body >= _bodyStore.Poses.Length || !Planet( body ).Surveyed || Lost ||
             facility is not (PlanetFacility.Mine or PlanetFacility.Lab) ) return false;
        var projects = _sites[facility];
        int cost = Facility( facility ).Cost.Ore;
        if ( projects[body] != 0 || Ore < cost ) return false;
        Ore -= cost;
        projects[body] = Tick + FacilityDuration;
        return true;
    }

    internal int SiteRemaining( int body, PlanetFacility facility ) => Remaining( _sites[facility][body] );

    internal bool CancelSite( int body, PlanetFacility facility ) {
        if ( !Frontier || body <= 0 || body >= _bodyStore.Poses.Length ) return false;
        var projects = _sites[facility];
        if ( projects[body] <= Tick ) return false;
        projects[body] = 0;
        ref var site = ref Construction( body, facility );
        if ( site.Worker is { } worker ) ReleaseConstructor( body, facility, worker );
        site = default;
        Refund( Facility( facility ).Cost );
        return true;
    }

    internal bool ResearchWeapons( ) {
        if ( Frontier ) return StartResearch( ResearchTopic.Weapons );
        if ( Science < UpgradeCost || WeaponUpgrade || Lost ) return false;
        Science -= UpgradeCost;
        PlayerFaction.Unlock( ResearchTopic.Weapons );
        return true;
    }

    private void AdvancePlanets( ) {
        RefreshSurveys( );
        int extraction = 0;
        bool production = (Tick + 1) % EconomyInterval == 0;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            if ( _sites.SurveyUnits[body] is { } unit && InSurveyRange( unit, body ) ) {
                int rate = IsScoutSquad( unit.Squad ) ? ScoutScanRate : 1;
                if ( _sites.Survey[body] == 0 ) ++StartedScans;
                _sites.Survey[body] = Math.Min( SurveyRequired, _sites.Survey[body] + rate );
                if ( _sites.Survey[body] == SurveyRequired ) {
                    Ore = Math.Min( ResourceCapacity.Ore, Ore + (Frontier ? 10 + PlayerFaction.Survey + (Researched( ResearchTopic.WideSearch ) ? Tech( ResearchTopic.WideSearch ).SurveyBonus : 0) +
                        (Researched( ResearchTopic.Occultation ) ? Tech( ResearchTopic.Occultation ).SurveyBonus : 0) : 40) );
                    if ( Frontier ) RevealProspect( body );
                    ++CompletedSurveys;
                    LastSurveyBody = body;
                    LastSurveyUnit = unit;
                    CancelSurvey( body );
                }
            }
            if ( Frontier ) {
                AdvanceColony( body );
                foreach ( var facility in Facilities ) {
                    AdvanceConstruction( body, facility );
                    MarkSite( body, facility, _sites[facility][body] );
                }
            }
            if ( production ) extraction += ExtractionIncome( body, Tick + 1 );
            if ( (Tick + 1) % ScienceInterval != 0 ) continue;
            if ( _sites.Online( PlanetFacility.Lab, body, Tick + 1 ) ) Science = Math.Min( ResourceCapacity.Science,
                Science + SiteOutput( body, PlanetFacility.Lab ) );
            if ( _sites.Online( PlanetFacility.Observatory, body, Tick + 1 ) ) Science = Math.Min( ResourceCapacity.Science,
                Science + SiteOutput( body, PlanetFacility.Observatory ) );
        }
        if ( extraction > 0 ) Ore = Math.Min( ResourceCapacity.Ore, Ore + AfterRoyalty( extraction ) );
    }

    private void MarkSite( int body, PlanetFacility facility, int deadline ) {
        if ( deadline != Tick + 1 ) return;
        ++CompletedSites;
        LastCompletedSite = new( body, facility );
    }

    private bool InSurveyRange( FleetSelection unit, int body ) {
        ref readonly var group = ref _squads[unit.Squad];
        int first = unit.IsShip ? unit.Ship : group.First;
        int end = unit.IsShip ? first + 1 : first + group.Count;
        if ( Frontier && (EffectiveOrder( unit ) is not { Body: var host, Transfer.End: 0 } || host != body + 1) )
            return false;
        float radius = OrbitRadius( body, unit.IsShip ? 1 : Math.Max( 1, group.Alive ) ) + 8;
        var center = _bodyStore.Poses[body].Center;
        for ( int ship = first; ship < end; ++ship )
            if ( Alive( ship ) && (unit.IsShip || (!_ships.Orders[ship].Detached && !_ships.Orders[ship].Rejoining)) &&
                 WorldPoint.DistanceSquared( _ships.Positions[ship], center ) <= radius * radius ) return true;
        return false;
    }
}
