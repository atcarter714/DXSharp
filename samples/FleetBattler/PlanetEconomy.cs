using System.Numerics;

namespace FleetBattler;

internal enum PlanetFacility { Mine, Lab, Depot, Yard, Solar, Habitat, Observatory, Skimmer, SurfaceStore, OrbitalStore, Soletta, Platform, MassDriver, Hydroponics, Greenhouse, Bioreactor, Datacenter, ComputeStation, SurfaceReactor }
internal readonly record struct WingOrder( int Body, ShipDesign Design, int Duration, int Cost );
internal readonly record struct SiteOrder( int Body, PlanetFacility Facility );

// SurveyOrbits is how many orbits the survey needs on the frontier (0 where surveys are timed instead), and Find what
// the completed survey turned up, if anything.
internal readonly record struct PlanetStatus( int Survey, int MineRemaining, int LabRemaining, FleetSelection? SurveyUnit, int SurveyRequired,
    int SurveyOrbits = 0, SurveyFind? Find = null ) {
    internal bool Surveyed => Survey >= SurveyRequired;
    internal float SurveyProgress => (float)Survey / SurveyRequired;
    // The orbit the survey is on, counting from 1, or 0 for a timed survey.
    internal int SurveyOrbit => SurveyOrbits == 0 ? 0 : Math.Min( SurveyOrbits, 1 + (int)(SurveyProgress * SurveyOrbits) );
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

    internal int Science { get => PlayerFaction.Science; private set => PlayerFaction.Science = value; }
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
        new( _sites.Survey[body], ExtractionRemaining( body ), Remaining( _sites[PlanetFacility.Lab][body] ), _sites.SurveyUnits[body], SurveyRequired,
            SurveyOrbits( body ), Found( body ) );

    // Marks body as fully surveyed, as if a scout had finished mapping it, for tests that need the result and not the flight.
    internal void CompleteSurveyForTest( int body ) => _sites.Survey[body] = SurveyRequired;

    // The find a completed survey of body turned up.
    private SurveyFind? Found( int body ) => _sites.Finds[body] == 0 ? null : SurveyProfile( body ).Finds[_sites.Finds[body] - 1];

    private SurveyProfile SurveyProfile( int body ) => SurveyCatalog.Current[BodyClassOf( body )];

    // On the campaign calendar a survey maps the body over whole orbits, so it takes as long as the orbits do: a scout
    // with a faster scanner needs fewer of them. Skirmish and sandbox scenarios keep their timed surveys, as they keep
    // every other tactical timing. Returns 0 where surveys are timed or the body is the star.
    internal int SurveyOrbits( int body ) {
        if ( !FrontierProgression || body <= 0 || body >= _bodyStore.Poses.Length ) return 0;
        int rate = _sites.SurveyUnits[body] is { } unit ? ScanRate( unit ) : ScoutScanRate;
        return SurveyProfile( body ).OrbitsAt( rate );
    }

    private int ScanRate( FleetSelection unit ) => IsScoutSquad( unit.Squad ) ? Math.Max( 1, ScoutScanRate * WorkPercent( unit.Squad ) / 100 ) : 1;

    // How many more ticks an orbital survey of body needs once its unit is in its survey orbit, or the timed survey's
    // remaining ticks at a scan rate of 1.
    internal int SurveyTicksLeft( int body ) {
        if ( SurveyOrbits( body ) is not ( > 0 and var orbits ) ) return Math.Max( 0, SurveyRequired - _sites.Survey[body] );
        float left = MathF.Max( 0, orbits * MathF.Tau - _sites.SurveySweep[body] );
        return (int)MathF.Ceiling( left / SurveyStep( body, _sites.SurveyUnits[body] ) );
    }

    // How far an orbital survey of body moves in one tick, in radians of the sweep it needs. Off Sol that is the angle
    // its orbit turns. In Sol the mapper also has to wait for the body to turn its whole surface under the orbit, which
    // takes half a turn of the body (a Moon month, a Venus year) shared across the scanners, so the survey moves at
    // whichever of the two is slower.
    private float SurveyStep( int body, FleetSelection? unit ) {
        if ( TrueScale && SolSystem.SphereOfInfluence[body] <= 0 )
            return (float)(Math.Tau * (SolSeconds( WorldTick + 1 ) - SolNow) / SolSystem.Period( body ));
        float radius = unit is { } surveyor ? SurveyRadius( body, surveyor ) : TrueScale ? SolParking( body, 0 ) : OrbitRadius( body, 1 );
        float sweep = OrbitRate( body, radius );
        if ( !TrueScale || CatalogBody( body ).RotationHours is 0 ) return sweep;
        double coverage = Math.Abs( CatalogBody( body ).RotationHours ) * 1800 / (unit is { } scanner ? ScanRate( scanner ) : ScoutScanRate);
        double tick = SolSeconds( WorldTick + 1 ) - SolSeconds( WorldTick );
        return MathF.Min( sweep, (float)(SurveyOrbits( body ) * Math.Tau * tick / coverage) );
    }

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
        Refund( site.Paid ?? SitePlan( facility ).Cost );
        site = default;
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
        int extraction = 0, science = 0;
        bool production = (Tick + 1) % ProductionInterval == 0;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            if ( _sites.SurveyUnits[body] is { } unit && InSurveyRange( unit, body ) ) {
                if ( _sites.Survey[body] == 0 ) ++StartedScans;
                if ( FrontierProgression ) AdvanceOrbitalSurvey( body, unit );
                else _sites.Survey[body] = Math.Min( SurveyRequired, _sites.Survey[body] + ScanRate( unit ) );
                if ( _sites.Survey[body] == SurveyRequired ) {
                    Ore = Math.Min( ResourceCapacity.Ore, Ore + (Frontier ? 10 + PlayerFaction.Survey + (Researched( ResearchTopic.WideSearch ) ? Tech( ResearchTopic.WideSearch ).SurveyBonus : 0) +
                        (Researched( ResearchTopic.Occultation ) ? Tech( ResearchTopic.Occultation ).SurveyBonus : 0) : 40) );
                    if ( Frontier ) {
                        RecordFind( body );
                        RevealProspect( body );
                    }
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
            if ( !production ) continue;
            extraction += ExtractionIncome( body, Tick + 1 );
            if ( _sites.Online( PlanetFacility.Lab, body, Tick + 1 ) ) science += SiteOutput( body, PlanetFacility.Lab );
            if ( _sites.Online( PlanetFacility.Observatory, body, Tick + 1 ) ) science += SiteOutput( body, PlanetFacility.Observatory );
        }
        if ( !production ) return;
        // Belt harvests are exempt from extraction royalties.
        _lastBeltOre = Frontier ? BeltOreIncome() : 0;
        int ore = AfterRoyalty( extraction ) + _lastBeltOre;
        // Spare parts for the fleet and the off-world sites come out of the same settlement, so a lean week can draw stores down.
        Ore = Math.Clamp( Ore + SettleProduction( ore - OreUpkeep, ref _oreCarry ), 0, ResourceCapacity.Ore );
        SettleScience( science );
    }

    // One tick of an orbital survey: the unit sweeps the angle its berth turns through this tick, and progress is the
    // share of the needed orbits swept so far. It reads full only when the last orbit closes.
    private void AdvanceOrbitalSurvey( int body, FleetSelection unit ) {
        float needed = SurveyOrbits( body ) * MathF.Tau;
        float sweep = _sites.SurveySweep[body] += SurveyStep( body, unit );
        _sites.Survey[body] = sweep >= needed ? SurveyRequired
            : Math.Clamp( (int)MathF.Ceiling( SurveyRequired * (sweep / needed) ), 1, SurveyRequired - 1 );
    }

    // Draws what the completed survey of body found and adds its reward to stores. The draw depends only on the system,
    // the body and the tick, so a replay finds the same things and no other random sequence moves.
    private void RecordFind( int body ) {
        var profile = SurveyProfile( body );
        ulong bits = (ulong)(uint)SystemIndex << 40 ^ (ulong)(uint)body << 32 ^ (uint)Tick;
        bits = (bits ^ (bits >> 30)) * 0xBF58476D1CE4E5B9ul;
        bits = (bits ^ (bits >> 27)) * 0x94D049BB133111EBul;
        bits ^= bits >> 31;
        int find = profile.Draw( (bits >> 11) * (1.0 / (1ul << 53)) );
        _sites.Finds[body] = (byte)(find + 1);
        Refund( Granted( profile.Finds[find].Reward ) );
        LastSurveyFind = profile.Finds[find];
    }

    // What the latest completed survey found, for the notice that reports it.
    internal SurveyFind? LastSurveyFind { get; private set; }

    private void MarkSite( int body, PlanetFacility facility, int deadline ) {
        if ( deadline != Tick + 1 ) return;
        ++CompletedSites;
        LastCompletedSite = new( body, facility );
    }

    // The radius of the orbit a unit surveys body from: its order's, or in Sol, where a parking order names no radius,
    // the lead ship's parking orbit.
    private float SurveyRadius( int body, FleetSelection unit ) =>
        EffectiveOrder( unit ) is { Body: var host } order && host == body + 1 && order.Radius > 0 ? order.Radius
            : TrueScale ? SolParking( body, 0 ) : OrbitRadius( body, 1 );

    private bool InSurveyRange( FleetSelection unit, int body ) {
        if ( TrueScale ) return SolSettledAt( unit, body );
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
