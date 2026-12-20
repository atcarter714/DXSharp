using System.Numerics;

namespace FleetBattler;

internal enum HullRole : byte { Corvette, Scout, Miner, Freighter, Colony, Frigate, Prospector, Destroyer, Cruiser, Battleship, Carrier, Titan, Tanker }
internal enum EconomicCharter { Pending, Extraction, Power }
// A ship's main battery. Past None, each value is weapon module id + 1 in modules.json, in the order research opens them.
internal enum WeaponKind : byte { None, Pulse, Rail, Coilgun, Missile, Laser, MassDriver, Lance, Torpedo }
internal enum FrontierEvent : byte { Arrival, Prospect, Distress, Raid, Counterattack, Secured, MerchantOffer, Interdiction }
internal sealed partial class FleetSimulation {
    internal const int Homeworld = 1;
    // A one-survivor wing can retain three storage slots while consuming one naval slot.
    private const int FrontierCapacity = 320, MaxWorkers = 5;
    private readonly FrontierEvent[] _dispatches = new FrontierEvent[9];
    private int _raidTick, _raidsLaunched;
    private ulong _deposits;
    private int _surveyedProspects;
    private bool _secured;
    private int _nextPatrol;
    internal const int RaidPreparation = 2400, PatrolInterval = 4200;
    internal const int FirstRaidEarliest = 7_200;
    internal int FirstRaidTick => FrontierProgression ? Pacing.Table.FirstRaidTicks : FirstRaidEarliest;
    internal string Objective => !IsSol ? !ExpeditionArrived ? "NO SOL SENSOR COVERAGE" : ReceiverSecured ? "FIRST CROSSING COMPLETE"
        : ReceiverOnline ? "DEFEND THE PROXIMA RECEIVER" : "SURVEY RECEIVER WORLD / BUILD AN ORBITAL LAB"
        : RaidWarningTicks > 0 ? "PREPARE ESCORTS FOR THE INBOUND RAID"
        : AmberCount > 0 ? "PROTECT EXTRACTION AND INTERCEPT HOSTILES"
        : ColoniesFounded == 0 && _secured ? "SUPPLY AND SETTLE A WORLD"
        : FusionUpgrade && FrontierProgression && MissingCrossing is not null
            ? $"CROSSING RESEARCH {CrossingResearched} OF {ResearchCatalog.Current.Crossing.Length}"
        : FusionUpgrade ? "SELECT EARTH ORBIT FLEET / OPEN GALAXY MAP"
        : _secured ? "RESEARCH INTERSTELLAR PROPULSION"
        : !HasOperatingMine( ) ? "SURVEY A BODY / BUILD AN EXTRACTION SITE" : "BUILD A YARD AND EQUIP AN ESCORT";
    internal int RaidWarningTicks => _raidsLaunched == 0 ? Math.Max( 0, _raidTick - Tick ) : 0;
    internal EconomicCharter CharterEconomy { get; private set; }
    internal bool AdoptCharter( EconomicCharter charter ) {
        if ( !IsSol || _surveyedProspects == 0 || CharterEconomy != EconomicCharter.Pending ||
             charter is not (EconomicCharter.Extraction or EconomicCharter.Power) ) return false;
        CharterEconomy = charter;
        return true;
    }

    internal bool PaidPatrol { get; private set; }

    // The band raiding Sol: the campaign seed picks the first, and the next band in Content/raiders.json moves into the
    // routes once the first raids are beaten.
    internal RaiderBand RaidingBand {
        get {
            var bands = RaiderCatalog.Bands;
            uint first = (_campaignSeed * 2654435761u >> 16) % (uint)bands.Length;
            return bands[(first + (_secured ? 1u : 0u)) % (uint)bands.Length];
        }
    }
    // The extraction route the raiders are watching, or 0 before there is one.
    internal int RaidedRoute => FirstMineBody( beyondHome: FrontierProgression );
    // Who offers the patrol against the first raid: the Ceres Combine once Sol has met it in the belt, and until then
    // the Free Merchants already hauling near Earth.
    internal bool CombinePatrol => MetOrganization( 0 );

    internal bool FundPatrol( ) {
        if ( RaidWarningTicks == 0 || PaidPatrol || Energy < 15 ) return false;
        Spend( new( 0, 15 ) );
        PaidPatrol = true;
        _raidTick += 900;
        return true;
    }
    internal bool Frontier { get; }
    // Whether this campaign keeps generated star systems on the compact board instead of at true scale.
    internal bool ClassicBoard { get; }
    internal int DispatchCount { get; private set; }
    internal int ActiveRaids => _raidsLaunched;
    internal bool Recovering => Established && CyanCount == 0 && !Won;
    private int ActiveScouts( ) {
        int count = 0;
        for ( int i = 0; i < SquadCount; ++i )
            if ( IsScoutSquad( i ) ) count += ShipCount( i );
        return count;
    }
    internal ShipDesign Design { get; private set; } = new( WeaponKind.Pulse, false );
    internal HullRole Role( int squad ) => _squads[squad].Role;
    internal ShipDesign Loadout( int ship ) => _squads[_ships.SquadOf[ship]].Design;
    internal FrontierEvent Dispatch( int index ) => _dispatches[index];
    internal bool HasDeposit( int body ) => Frontier && (_deposits & (1ul << body)) != 0;
    internal int DepositYield( int body ) => HasDeposit( body ) ? ProspectYield( body ) : 0;
    private int ProspectYield( int body ) => body == CelestialSystem.OuterBelt ? 20 : (body + SystemIndex) % 2 == 0 ? 12 : 8;

    internal void SetWeapon( WeaponKind weapon ) => Design = Design with { Weapon = weapon };
    internal void SetPlating( bool plating ) => Design = Design with { Plating = plating };

    private void OpenFrontier( ) {
        _sites.Survey[Homeworld] = SurveyRequired;
        _population[Homeworld] = 8;
        _nextGrowth[Homeworld] = ColonyGrowthInterval;
        Ore = 50;
        Energy = 25;
        WorldPoint home = _bodyStore.Poses[Homeworld].Center + new Vector2( -OrbitRadius( Homeworld, 1 ), 0 );
        Park( AddSquad( 1, 0, home, HullRole.Scout ), Homeworld );
        Park( AddSquad( 1, 0, home + new Vector2( -5, 5 ), HullRole.Miner ), Homeworld );
        Park( AddSquad( 1, 0, home + new Vector2( -5, -5 ), HullRole.Miner ), Homeworld );
        SendDispatch( FrontierEvent.Arrival );
    }

    private void RevealProspect( int body ) {
        ++_surveyedProspects;
        _deposits |= 1ul << body;
        if ( _surveyedProspects == 1 ) {
            SendDispatch( FrontierEvent.Prospect );
            SendDispatch( FrontierEvent.MerchantOffer );
        }
    }

    private void AdvanceFrontier( ) {
        if ( !Established ) return;
        AdvanceCompetition();
        if ( Tick % IncomeInterval == 0 && ShipsLost > 0 && Ore < MineCost && !HasOperatingMine( ) )
            Ore = Math.Min( MineCost, Ore + 2 );
        AdvancePiracy( );
        if ( !_battle ) return;
        bool raidReady = !FrontierProgression || Tick >= FirstRaidTick && _surveyedProspects >= 3;
        if ( _raidsLaunched == 0 && _raidTick == 0 && raidReady && FirstMineBody( beyondHome: FrontierProgression ) != 0 ) {
            _raidTick = Tick + (FrontierProgression ? RaidDelay() : RaidPreparation);
            if ( Array.IndexOf( _dispatches, FrontierEvent.Distress, 0, DispatchCount ) < 0 ) SendDispatch( FrontierEvent.Distress );
        }
        if ( _raidsLaunched == 0 && _raidTick != 0 && Tick >= _raidTick ) {
            if ( FirstMineBody( beyondHome: FrontierProgression ) != 0 ) LaunchRaid( PaidPatrol ? 1 : 2, FrontierEvent.Raid );
            _raidTick = 0;
        }
        if ( _raidsLaunched == 1 && AmberCount == 0 && CorvettesLaunched > 0 ) {
            if ( _raidTick == 0 ) _raidTick = Tick + (FrontierProgression ? RaidDelay() : 0);
            if ( Tick >= _raidTick ) LaunchRaid( 3, FrontierEvent.Counterattack );
        }
        if ( !_secured && _raidsLaunched == 2 && AmberCount == 0 ) {
            _secured = true;
            _nextPatrol = Tick + (FrontierProgression ? RaidDelay() : PatrolInterval);
            SendDispatch( FrontierEvent.Secured );
        }
        if ( _secured && AmberCount == 0 && Tick >= _nextPatrol && FirstMineBody( beyondHome: FrontierProgression ) != 0 ) {
            LaunchRaid( 2, FrontierEvent.Interdiction );
            _nextPatrol = Tick + (FrontierProgression ? RaidDelay() : PatrolInterval);
        }
        if ( AmberCount == 0 || Tick % 90 != 0 ) return;

        // Military squads strike the player's most worn ship within 24 units, nearest first among equals, so their fire
        // finishes ships instead of spreading damage. A badly damaged squad that is outmatched falls back to where it came in.
        var picture = Tactics( );
        for ( int i = 0; i < SquadCount; ++i ) {
            if ( !IsHostile( (int)FactionId.Sol, _squads[i].Faction ) || ShipCount( i ) == 0 ) continue;
            if ( _squads[i].Faction == (int)FactionId.Raiders ) { PlotPirateRaid( i ); continue; }
            if ( Outmatched( picture, i ) ) {
                if ( _squads[i].Order.Enemy != 0 || WorldPoint.DistanceSquared( _squads[i].Order.Target, _squads[i].Home ) > 100 ) {
                    Move( i, _squads[i].Home );
                    ++Withdrawals;
                }
                continue;
            }
            var destination = YardBody < 0 ? FirstMinePosition( ) : Shipyard;
            int target = -1, least = int.MaxValue;
            float distance = 24 * 24;
            for ( int ship = 0; ship < Count; ++ship ) {
                if ( !Alive( ship ) || SideOf( ship ) != 0 ) continue;
                float d = WorldPoint.DistanceSquared( _ships.Positions[ship], Center( i ) );
                if ( d >= 24 * 24 ) continue;
                int left = _ships.Hull[ship] + _ships.Shield[ship] + _ships.Armor[ship];
                if ( left > least || left == least && d >= distance ) continue;
                least = left;
                distance = d;
                target = ship;
            }
            if ( target >= 0 ) { if ( _squads[i].Order.Enemy != target + 1 ) Attack( new( i ), target ); }
            else if ( _squads[i].Order.Enemy != 0 || WorldPoint.DistanceSquared( _squads[i].Order.Target, destination ) > 100 ) Move( i, destination );
        }
    }

    private bool HasOperatingMine( ) => FirstMineBody( ) != 0;

    private int RaidDelay() {
        var table = Pacing.Table;
        uint span = (uint)(table.RaidDelayMaxTicks - table.RaidDelayMinTicks) + 1;
        return table.RaidDelayMinTicks + (int)((_seed ^ (uint)Tick * 2654435761u) % span);
    }

    private int FirstMineBody( bool beyondHome = false ) {
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            if ( (!beyondHome || PirateRaidBody( body )) && ExtractionIncome( body, Tick ) > 0 ) return body;
        return 0;
    }

    private WorldPoint FirstMinePosition( ) {
        int body = FirstMineBody( beyondHome: FrontierProgression );
        if ( body == 0 ) return _bodyStore.Poses[Homeworld].Center;
        var facility = Remaining( _sites[PlanetFacility.Mine][body] ) == 0 ? PlanetFacility.Mine : PlanetFacility.Skimmer;
        return SitePositionAt( body, facility, Tick, _bodyStore.Poses[body].Center );
    }

    private void LaunchRaid( int count, FrontierEvent incident ) {
        bool counterattack = incident == FrontierEvent.Counterattack;
        var target = counterattack && YardBody >= 0 ? Shipyard :
            FrontierProgression ? RaidApproach() : FirstMinePosition();
        var (sin, cos) = MathF.SinCos( RaidFraction( (uint)incident ) * MathF.Tau );
        var origin = target + (FrontierProgression ? new Vector2( cos, sin ) * 60 :
            new Vector2( target.X < 0 ? 48 : -48, target.Y < 0 ? 35 : -35 ));
        var design = new ShipDesign( incident == FrontierEvent.Counterattack ? WeaponKind.Rail : WeaponKind.Pulse, false );
        int faction = (int)(incident == FrontierEvent.Counterattack ? FactionId.Rival : FactionId.Raiders);
        int squad = AddSquad( count, faction, origin.Clamp( NavigationRadius - 5 ), design: design );
        if ( faction == (int)FactionId.Raiders ) PlotPirateRaid( squad );
        else Move( squad, target );
        ++_raidsLaunched;
        if ( incident != FrontierEvent.Interdiction || _raidsLaunched == 3 ) SendDispatch( incident );
    }

    private WorldPoint RaidApproach() {
        int body = 0;
        float best = 0;
        for ( int candidate = 1; candidate < _bodyStore.Poses.Length; ++candidate ) {
            if ( !PirateRaidBody( candidate ) || ExtractionIncome( candidate, Tick ) is not (> 0 and var output) ) continue;
            float score = output * (.65f + RaidFraction( (uint)candidate )) / (1 + PlatformGuard( candidate ));
            if ( score <= best ) continue;
            (body, best) = (candidate, score);
        }
        if ( body == 0 ) return FirstMinePosition();
        var site = SiteRemaining( body, PlanetFacility.Mine ) == 0 ? PlanetFacility.Mine : PlanetFacility.Skimmer;
        return SitePositionAt( body, site, Tick, _bodyStore.Poses[body].Center );
    }

    private float RaidFraction( uint salt ) {
        uint bits = unchecked(_seed ^ (uint)Tick * 2654435761u ^ salt * 2246822519u);
        bits = unchecked((bits ^ (bits >> 16)) * 2246822519u);
        return (bits >> 8) * (1f / 16777216);
    }

    private void SendDispatch( FrontierEvent incident ) => _dispatches[DispatchCount++] = incident;
}
