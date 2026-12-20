namespace FleetBattler;

// Watches the system on screen for things the player should hear about: shots, surveys, launches, finished sites,
// dispatches and raids. Each frame it compares the simulation's counters with the last values it reported and turns
// the difference into notices and sound cues. Entering a system starts its counters from that system's state.
internal sealed class SystemAlerts {
    private readonly PlayerState _player;
    private readonly IAudioCues _cues;
    private int _shotsHeard, _lossesHeard, _nextCue, _previousOwner = -1, _surveysHeard, _wingsHeard, _yardState = -1;
    private int _sitesHeard, _buildsHeard, _pausesHeard, _dispatchesSeen, _raidersSeen, _launchesSeen, _servicesSeen, _scansHeard;
    private int _piracySeen, _coloniesSeen, _foodWarningsSeen, _departuresSeen, _seizuresSeen, _haulsSeizedSeen, _haulsEscortedSeen;
    private int _claimsSentSeen, _foundedSeen, _rebuffedSeen, _outpostsTakenSeen;
    private readonly int[] _siegeSeen = new int[64];
    private int _awaitingRescue, _rescueCheck, _abandonedSeen;
    private string? _hostileAlert;
    private long _hostileAlertUntil;

    internal SystemAlerts( PlayerState player, IAudioCues cues ) {
        _player = player;
        _cues = cues;
        _dispatchesSeen = player.Home.DispatchCount;
    }

    // Dispatches already reported for the system on screen.
    internal int DispatchesSeen => _dispatchesSeen;

    // The hostile banner to show at this time, if one is still up.
    internal string? Banner( long now ) => now < _hostileAlertUntil ? _hostileAlert : null;

    private const int RescueCheckTicks = 30;

    internal void Reset( FleetSimulation fleet ) {
        _launchesSeen = fleet.ShipsLaunched;
        _raidersSeen = fleet.ActiveRaids;
        _servicesSeen = fleet.CompletedServices;
        _scansHeard = fleet.StartedScans;
        _piracySeen = fleet.PiracyCycles;
        _coloniesSeen = fleet.ColoniesFounded;
        _foodWarningsSeen = fleet.FoodWarningsRaised;
        _departuresSeen = fleet.ColonistsDeparted;
        _seizuresSeen = fleet.ClaimsSeized;
        _haulsSeizedSeen = fleet.HaulsSeized;
        _haulsEscortedSeen = fleet.HaulsEscorted;
        _claimsSentSeen = fleet.ClaimsSent;
        _foundedSeen = fleet.OutpostsFounded;
        _rebuffedSeen = fleet.ClaimsRebuffed;
        _outpostsTakenSeen = fleet.OutpostsTaken;
        Array.Clear( _siegeSeen );
        _awaitingRescue = fleet.AwaitingRescue;
        _rescueCheck = fleet.Tick;
        _abandonedSeen = fleet.AbandonedFuelDeliveries;
        _dispatchesSeen = fleet.DispatchCount;
        _hostileAlert = null;
        _shotsHeard = fleet.ShotsFired;
        _lossesHeard = fleet.ShipsLost;
        _nextCue = 0;
        _previousOwner = fleet.Owner;
        _surveysHeard = fleet.CompletedSurveys;
        _sitesHeard = fleet.CompletedSites;
        _buildsHeard = fleet.StartedConstruction;
        _pausesHeard = fleet.PausedConstruction;
        _wingsHeard = fleet.WingsBuilt;
        _yardState = fleet.YardRemaining;
    }

    internal void Update( ) {
        var fleet = _player.Fleet;
        if ( _previousOwner != fleet.Owner ) {
            if ( fleet.Owner == 0 ) _cues.Cue( SoundCue.Capture );
            _previousOwner = fleet.Owner;
        }

        if ( fleet.Tick >= _nextCue && _shotsHeard != fleet.ShotsFired ) {
            _cues.Cue( _lossesHeard != fleet.ShipsLost ? SoundCue.Burst : SoundCue.Laser );
            _shotsHeard = fleet.ShotsFired;
            _lossesHeard = fleet.ShipsLost;
            _nextCue = fleet.Tick + 20;
        }
        if ( _scansHeard != fleet.StartedScans ) {
            _scansHeard = fleet.StartedScans;
            _cues.Cue( SoundCue.Scan );
        }
        if ( _servicesSeen != fleet.CompletedServices ) {
            _servicesSeen = fleet.CompletedServices;
            _player.Notify( "SHIPYARD SERVICE COMPLETE" );
            _cues.Cue( SoundCue.Launch );
        }
        if ( _surveysHeard != fleet.CompletedSurveys ) {
            _surveysHeard = fleet.CompletedSurveys;
            _player.Notify( $"{_player.UnitName( fleet.LastSurveyUnit )} SURVEYED {fleet.BodyName( fleet.LastSurveyBody )}" );
            if ( fleet.Planet( fleet.LastSurveyBody ).Find is { } find ) _player.Notify( $"{find.Name} / {SurveyFind.Describe( fleet.Granted( find.Reward ) )}" );
            _cues.Cue( SoundCue.SurveyComplete );
        }
        if ( _wingsHeard != fleet.WingsBuilt ) {
            _wingsHeard = fleet.WingsBuilt;
            _player.Notify( $"SQUAD {fleet.SquadCount:D2} LAUNCHED FROM YARD" );
            _cues.Cue( SoundCue.Launch );
        } else if ( _yardState > 0 && fleet.YardRemaining == 0 ) {
            _player.Notify( "ORBITAL SHIPYARD ONLINE" );
            _cues.Cue( SoundCue.Launch );
        }
        _yardState = fleet.YardRemaining;
        if ( _pausesHeard != fleet.PausedConstruction ) {
            _pausesHeard = fleet.PausedConstruction;
            var site = fleet.LastPausedSite;
            _player.Notify( $"{FleetHud.SiteName( site.Facility )} AT {fleet.BodyName( site.Body )} PAUSED / PROGRESS KEPT" );
        }
        if ( _buildsHeard != fleet.StartedConstruction ) {
            _buildsHeard = fleet.StartedConstruction;
            _player.Notify( $"CONSTRUCTOR ON SITE / ASSEMBLING {FleetHud.SiteName( fleet.LastStartedSite.Facility )}" );
            _cues.Cue( SoundCue.Order );
        }
        if ( _sitesHeard != fleet.CompletedSites ) {
            _sitesHeard = fleet.CompletedSites;
            var site = fleet.LastCompletedSite;
            _player.Notify( $"{FleetHud.SiteName( site.Facility )} ONLINE / {fleet.BodyName( site.Body )}" );
            _cues.Cue( SoundCue.Launch );
        }
        if ( _launchesSeen != fleet.ShipsLaunched ) {
            _launchesSeen = fleet.ShipsLaunched;
            var launch = fleet.LastLaunch;
            _player.Notify( $"{fleet.Hull( launch.Hull ).Name} LAUNCHED / {fleet.BodyName( launch.Body )}" );
            _cues.Cue( SoundCue.Launch );
        }
        if ( _dispatchesSeen < fleet.DispatchCount ) {
            bool hostile = false;
            while ( _dispatchesSeen < fleet.DispatchCount ) {
                var received = fleet.Dispatch( _dispatchesSeen++ );
                if ( received is not (FrontierEvent.Raid or FrontierEvent.Counterattack or FrontierEvent.Interdiction) ) continue;
                hostile = true;
                _hostileAlert = FleetHud.IncidentTitle( received, fleet );
                _hostileAlertUntil = Environment.TickCount64 + 9_000;
            }
            _player.Panels.Dispatch = _dispatchesSeen - 1;
            var incident = fleet.Dispatch( _player.Panels.Dispatch );
            _player.Notify( FleetHud.IncidentTitle( incident, fleet ) );
            _cues.Cue( hostile ? SoundCue.Hostile : incident == FrontierEvent.MerchantOffer ? SoundCue.Dispatch : SoundCue.Order );
        }
        if ( fleet.ActiveRaids > _raidersSeen ) {
            _raidersSeen = fleet.ActiveRaids;
            if ( _raidersSeen > 3 ) {
                _hostileAlert = $"{fleet.RaidingBand.Name} RETURN";
                _hostileAlertUntil = Environment.TickCount64 + 9_000;
                _cues.Cue( SoundCue.Hostile );
            }
        }
        if ( _piracySeen != fleet.PiracyCycles ) {
            if ( _piracySeen == 0 || _piracySeen / 4 != fleet.PiracyCycles / 4 ) _cues.Cue( SoundCue.Piracy );
            _piracySeen = fleet.PiracyCycles;
            _player.Notify( $"PIRATES INTERCEPTED CARGO / {fleet.BodyName( fleet.LastPiracyBody )}" );
        }
        if ( _coloniesSeen != fleet.ColoniesFounded ) {
            _coloniesSeen = fleet.ColoniesFounded;
            _player.Notify( $"COLONY FOUNDED / {fleet.BodyName( fleet.LastFoundedBody )}" );
            _cues.Cue( SoundCue.Launch );
        }
        if ( _foodWarningsSeen != fleet.FoodWarningsRaised ) {
            _foodWarningsSeen = fleet.FoodWarningsRaised;
            int body = fleet.LastFoodWarningBody;
            _player.Notify( fleet.FoodShortageWeeks( body ) > 0 ? $"FOOD SHORTAGE / {fleet.BodyName( body )}"
                : $"FOOD RUNNING LOW / {fleet.BodyName( body )} / {fleet.FoodRunway( body )} WK LEFT" );
            _cues.Cue( SoundCue.Hostile );
        }
        if ( _departuresSeen != fleet.ColonistsDeparted ) {
            _departuresSeen = fleet.ColonistsDeparted;
            _player.Notify( $"HUNGRY SETTLERS LEAVING / {fleet.BodyName( fleet.LastDepartureBody )}" );
        }
        if ( _seizuresSeen != fleet.ClaimsSeized ) {
            _seizuresSeen = fleet.ClaimsSeized;
            _player.Notify( $"{fleet.BodyName( FleetSimulation.Belt.Charters[0].Claim )} TAKEN BY {fleet.OrganizationName( fleet.ClaimOwner )} / DISPUTE OVER" );
        }
        // A hauler taken is news only from an operator Sol knows: the Free Merchants near Earth, or a belt organization
        // Sol has met. Escort fees are always Sol's own business.
        if ( _haulsSeizedSeen != fleet.HaulsSeized ) {
            _haulsSeizedSeen = fleet.HaulsSeized;
            var lane = FleetSimulation.Freight.Lanes[fleet.LastSeizedLane];
            int org = FleetSimulation.LaneOrganization( lane );
            if ( org < 0 || fleet.MetOrganization( org ) ) {
                _player.Notify( $"{fleet.RaidingBand.Name} TOOK A {fleet.FactionName( lane.Operator ).ToUpperInvariant( )} HAULER / {fleet.BodyName( fleet.LastSeizedBody )}" );
                _cues.Cue( SoundCue.Piracy );
            }
        }
        if ( _haulsEscortedSeen != fleet.HaulsEscorted ) {
            _haulsEscortedSeen = fleet.HaulsEscorted;
            var lane = FleetSimulation.Freight.Lanes[fleet.LastEscortedLane];
            _player.Notify( $"ESCORT FEE +{fleet.LastEscortFee} ENERGY / {lane.Name.ToUpperInvariant( )} HAULER SAFE AT {fleet.BodyName( fleet.LastEscortedBody )}" );
        }
        ExpansionNotices( fleet );
        if ( _abandonedSeen != fleet.AbandonedFuelDeliveries ) {
            _abandonedSeen = fleet.AbandonedFuelDeliveries;
            int ship = fleet.LastAbandonedRecipient;
            string target = fleet.Alive( ship ) ? _player.UnitName( new( fleet.SquadronOf( ship ), ship ) ) : "ITS TARGET";
            _player.Notify( $"TANKER CAN'T REACH {target} / DELIVERY CANCELLED" );
            _cues.Cue( SoundCue.Hostile );
        }
        // Stranded ships are counted twice a day of game time rather than every frame: the count walks every ship.
        if ( fleet.TrueScale && fleet.Tick - _rescueCheck >= RescueCheckTicks ) {
            _rescueCheck = fleet.Tick;
            int awaiting = fleet.AwaitingRescue;
            if ( awaiting > _awaitingRescue )
                _player.Notify( awaiting == 1 ? "SHIP STRANDED / SELECT IT AND PRESS RESCUE" : $"{awaiting} SHIPS STRANDED / SELECT ONE AND PRESS RESCUE" );
            _awaitingRescue = awaiting;
        }
    }

    // The race for the solar system, as Sol hears of it: a claim ship sent or an outpost founded is news only from an
    // organization Sol has met; a ship Sol turned back and an outpost Sol took are always Sol's own business.
    private void ExpansionNotices( FleetSimulation fleet ) {
        if ( _claimsSentSeen != fleet.ClaimsSent ) {
            _claimsSentSeen = fleet.ClaimsSent;
            var (org, body) = fleet.LastClaimSent;
            if ( org >= 0 && fleet.MetOrganization( org ) ) {
                int days = 0;
                foreach ( var voyage in fleet.ClaimVoyages )
                    if ( voyage.Org == org && voyage.Body == body ) days = (int)Math.Ceiling( (voyage.Arrive - fleet.SolNow ) / Orbits.Ephemeris.Day );
                _player.Notify( $"{Upper( fleet, org )} CLAIM SHIP BOUND FOR {fleet.BodyName( body )} / ARRIVES IN {days} DAYS" );
                _cues.Cue( SoundCue.Dispatch );
            }
        }
        if ( _foundedSeen != fleet.OutpostsFounded ) {
            _foundedSeen = fleet.OutpostsFounded;
            var (org, body) = fleet.LastFounded;
            if ( org >= 0 && fleet.MetOrganization( org ) ) _player.Notify( $"{Upper( fleet, org )} OUTPOST ON {fleet.BodyName( body )} / SOL CAN'T BUILD THERE" );
        }
        if ( _rebuffedSeen != fleet.ClaimsRebuffed ) {
            _rebuffedSeen = fleet.ClaimsRebuffed;
            var (org, body) = fleet.LastRebuffed;
            if ( org >= 0 ) _player.Notify( $"{fleet.BodyName( body )} IS OURS / {Upper( fleet, org )} CLAIM SHIP TURNED BACK" );
        }
        if ( _outpostsTakenSeen != fleet.OutpostsTaken ) {
            _outpostsTakenSeen = fleet.OutpostsTaken;
            var (org, body) = fleet.LastTaken;
            if ( org >= 0 ) {
                _player.Notify( $"{fleet.BodyName( body )} OUTPOST TAKEN / {Upper( fleet, org )} STANDING -{FleetSimulation.Expansion.SeizeLoss}" );
                _cues.Cue( SoundCue.Hostile );
            }
        }

        // Each week Sol's warships hold an outpost body counts down to taking it.
        if ( fleet.ExpansionActive )
            for ( int org = 0; org < FleetSimulation.OrganizationCount; ++org )
                for ( ulong held = fleet.OutpostsOf( org ); held != 0; held &= held - 1 ) {
                    int body = System.Numerics.BitOperations.TrailingZeroCount( held ), weeks = fleet.SiegeWeeks( body );
                    if ( weeks > _siegeSeen[body] )
                        _player.Notify( $"HOLDING {fleet.BodyName( body )} / OUTPOST FALLS IN {FleetSimulation.Expansion.SeizeWeeks - weeks} WEEKS" );
                    _siegeSeen[body] = weeks;
                }

        static string Upper( FleetSimulation fleet, int org ) => fleet.OrganizationName( org ).ToUpperInvariant( );
    }
}
