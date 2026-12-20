using System.Numerics;

namespace FleetBattler;

// One player's view of a campaign: the system they are looking at, what they have selected, which panels are open, the
// briefings waiting on them, recent notices and the game clock. Its methods turn player commands into simulation orders
// and the simulation's reports into notices and sound cues.
//
// It knows nothing of windows, input devices or the GPU. Menus, input and drawing read and call it, and tests drive it
// directly. Fields hold plain panel state that input and qualification set directly; properties change only through
// the methods here.
internal sealed class PlayerState {
    private readonly IAudioCues _cues;

    internal FleetSimulation Home { get; private set; }
    internal FleetCampaign Campaign { get; private set; }
    // The system on screen.
    internal FleetSimulation Fleet { get; private set; }
    internal readonly CommandSelection?[] Selections = new CommandSelection?[CelestialSystem.Systems.Length];
    internal CommandSelection Selection { get; private set; }
    internal readonly FleetClock Clock = new( );
    internal readonly SystemAlerts Alerts;
    internal bool Paused;
    internal float Speed;

    internal readonly MinorNotice[] Notices = new MinorNotice[4];
    internal readonly Queue<(Briefing Text, Action? Accept, Action? Dismiss)> Briefings = new( );
    // Choices waiting on the player, listed under the flight plan until made, lapsed or no longer valid.
    internal readonly List<Decision> Decisions = [];
    internal List<StoryEvent> PendingStories { get; private set; }
    internal string FactionName { get; set; }

    // System view panels.
    internal int Planet;
    internal readonly HudPanels Panels = new( );
    internal bool OreShort;
    internal ShipDesigner Designer { get; private set; } = new( );
    internal ResearchDesk ResearchDesk { get; private set; } = new( );

    // Galaxy chart.
    internal bool Galaxy, GalaxyRoster;
    internal int RosterPage, RouteTarget = FleetSimulation.Proxima;
    internal string? RouteNotice;
    internal GalaxyView GalaxyView = GalaxyView.Overview;
    internal readonly int[] GalaxyHulls = new int[CelestialSystem.Systems.Length];

    // Raised after Enter switches systems, so the presentation can reset its camera and gestures.
    internal event Action? SystemEntered;
    // Raised after ToggleGalaxy, so input can drop a drag that started in the other view.
    internal event Action? GalaxyToggled;

    // The scenario being played, or null for a skirmish.
    internal FleetScenario? Scenario { get; private set; }

    internal PlayerState( FleetSimulation home, FleetCampaign campaign, FleetScenario? scenario, IAudioCues cues, bool galaxy ) {
        Scenario = scenario;
        _cues = cues;
        Home = Fleet = home;
        Campaign = campaign;
        Selection = Selections[0] = new CommandSelection( home.Capacity );
        Selection.Squadron( home, home.FirstPlayerSquad( ), SelectionMode.Replace );
        Planet = home.Frontier ? FleetSimulation.Homeworld : -1;
        Speed = home.Frontier ? FleetClock.DefaultSpeed : 1;
        Galaxy = galaxy;
        PendingStories = scenario?.Events.ToList( ) ?? [];
        FactionName = home.PlayerFaction.Name;
        Alerts = new SystemAlerts( this, cues );
        EnterScenario( );
    }

    // A scenario that starts beyond Sol opens its system and puts the player there.
    private void EnterScenario( ) {
        if ( Home.Scenario is not { SystemIndex: > 0 } scenario ) return;
        Campaign.Open( scenario );
        Enter( scenario.SystemIndex );
    }

    internal Briefing? CurrentBriefing( ) => Briefings.TryPeek( out var next ) ? next.Text : null;

    // Starts a new campaign from the title menu.
    internal void Restart( FleetSimulation home, FleetCampaign campaign, FleetScenario? scenario ) {
        Scenario = scenario;
        Home = home;
        Campaign = campaign;
        Array.Clear( Selections );
        Array.Clear( Notices );
        Briefings.Clear( );
        Decisions.Clear( );
        _disputesOffered = 0;
        _outpostsOffered.Clear( );
        _contractsPaidSeen = 0;
        PendingStories = scenario?.Events.ToList( ) ?? [];
        Designer = new ShipDesigner( );
        ResearchDesk = new ResearchDesk( );
        Clock.Reset( );
        Paused = false;
        Speed = home.Frontier ? FleetClock.DefaultSpeed : 1;
        GalaxyView = GalaxyView.Overview;
        RouteTarget = FleetSimulation.Proxima;
        RouteNotice = null;
        RosterPage = Panels.YardPage = 0;
        Enter( 0 );
        EnterScenario( );
        Designer.Open( Fleet, HullBlueprint.Corvette );
    }

    internal void ToggleGalaxy( ) {
        Designer.Release( default );
        Galaxy = !Galaxy;
        GalaxyRoster = Galaxy && Fleet.CyanCount > 0;
        RouteNotice = null;
        Panels.Menu = null;
        GalaxyToggled?.Invoke( );
    }

    internal void ChangeSpeed( bool increase ) => Speed = FleetClock.Change( Speed, increase );

    internal void QueueWing( ) {
        if ( Fleet.QueueWing( ) ) {
            OreShort = false;
            Notify( $"CORVETTE WING QUEUED / {Fleet.QueuedWings} IN PRODUCTION" );
            _cues.Cue( SoundCue.Order );
            return;
        }
        OreShort = Fleet.Ore < Fleet.CurrentWingCost;
        Notify( Fleet.Lost ? "CYAN FLEET LOST" : Fleet.YardRemaining < 0 ? "BUILD AN ORBITAL SHIPYARD FIRST"
            : Fleet.YardRemaining > 0 ? "SHIPYARD UNDER CONSTRUCTION"
            : Fleet.WingsBuilt + Fleet.QueuedWings >= FleetSimulation.WingGoal ? "WING PRODUCTION LIMIT REACHED"
            : $"NEED {Fleet.CurrentWingCost} ORE TO QUEUE A WING" );
    }

    internal void UpdateGalaxyHulls( ) {
        for ( int i = 0; i < GalaxyHulls.Length; ++i ) GalaxyHulls[i] = Campaign.HullsAt( i );
    }

    internal void QueueCampaignBriefings( ) {
        for ( int i = 0; i < PendingStories.Count; ) {
            var story = PendingStories[i];
            var origin = Campaign.OccupiedSystem( story.SystemIndex );
            if ( origin is null || !origin.MeetsTrigger( story ) ) { ++i; continue; }
            PendingStories.RemoveAt( i );
            var text = origin.BriefingFor( story );
            Offer( new( $"story:{story.Id}", StoryIcon( text.Artwork ), text.Title.ToUpperInvariant( ), text,
                () => { origin.ClaimDispatch( story.Accept ); return true; }, () => { origin.ClaimDispatch( story.Decline ); return true; },
                // A chapter of the campaign's story waits for its answer; a side dispatch lapses like any offer.
                Expires: story.Era is null ? Home.Tick + Pacing.Table.OfferLapseTicks : int.MaxValue ) );
        }
        while ( Campaign.TryTakeEvent( out var entry ) ) {
            var system = entry.System;
            switch ( entry.Kind ) {
                case CampaignEventKind.ResearchComplete:
                    var tech = FleetSimulation.Tech( entry.Technology );
                    Briefings.Enqueue( (new( "RESEARCH COMPLETED", tech.Name, tech.Description, tech.Artwork,
                        "OPEN RESEARCH", "DISMISS", tech.Benefit ), () => {
                        if ( Fleet != system ) Enter( system.SystemIndex );
                        Galaxy = false;
                        Panels.ResearchBranch = ResearchCatalog.Current.PageOf( entry.Technology );
                        ResearchDesk.Select( entry.Technology );
                        Panels.YardInspector = -1;
                        Panels.CommandTab = CommandTab.Research;
                    }, null) );
                    _cues.Cue( SoundCue.Launch );
                    // A module unlock is only useful once a blueprint uses it and the fleet refits, so say so.
                    if ( ResearchUnlocks.Modules( entry.Technology ) is { } modules )
                        Notify( $"UNLOCKED {modules} / SAVE A FIT, THEN REFIT" );
                    break;
                case CampaignEventKind.EconomicCharter:
                    Offer( new( "charter", HudIcon.Chart, "FRONTIER CHARTER", new( "THE FRONTIER CHARTER", $"{system.PlayerFaction.Name} / FIRST SURVEY",
                        "The first confirmed deposit has unlocked public investment. Set a permanent priority for Sol: extraction grants for new operations or long-term power contracts.",
                        ContentArt.Mine, "FUND EXTRACTION", "FUND POWER",
                        "+1 ORE PER ACTIVE EXTRACTION SITE EACH CYCLE", "+1 ENERGY EACH CYCLE IN SOL",
                        EscapeDismisses: false ), () => {
                            if ( system.AdoptCharter( EconomicCharter.Extraction ) ) Notify( "SOL ADOPTED THE EXTRACTION CHARTER" );
                            return true;
                        }, () => {
                            if ( system.AdoptCharter( EconomicCharter.Power ) ) Notify( "SOL ADOPTED THE POWER CHARTER" );
                            return true;
                        }, () => system.CharterEconomy == EconomicCharter.Pending ) );
                    break;
                case CampaignEventKind.Distress:
                    OfferPatrol( system );
                    break;
                case CampaignEventKind.TravelArrival:
                    Notify( system.VoyagingShips > 0 ? $"FLEET CROSSED INTO {system.SystemName} / BRAKING TO ORBIT" : $"FLEET ARRIVED / {system.SystemName}" );
                    break;
                case CampaignEventKind.LeftSystem:
                    Notify( $"FLEET LEFT {(system.SystemIndex == 0 ? "SOL" : system.SystemName)} / DEEP SPACE CRUISE" );
                    break;
                case CampaignEventKind.Arrival:
                    Briefings.Enqueue( (new( "EXPEDITION ARRIVED", "PROXIMA / FLIGHT OPERATIONS",
                        (system.VoyagingShips > 0 ? "The expedition has crossed Proxima's edge and is braking toward Receiver World. " : "") +
                        "The first crossing is complete. Other star routes are open. Survey Receiver World and send a constructor to establish an orbital lab and restore the transmitter.",
                        ContentArt.Receiver, "FOCUS ARRIVAL", "KEEP CURRENT VIEW" ), () => Enter( system.SystemIndex ), null) );
                    _cues.Cue( SoundCue.Launch );
                    break;
                case CampaignEventKind.ReceiverDecision:
                    bool canClaim = system.CanClaimReceiver;
                    Offer( new( "receiver", HudIcon.Signal, "WHO HOLDS THE RECEIVER", new( "WHO CONTROLS THE RECEIVER?", "PROXIMA / SURVEY CONSORTIUM",
                        "The receiver is answering. The Consortium wants an open channel so independent crews can study the precursor data. " +
                        (canClaim ? "Rival Command is approaching and will challenge a sole claim." : "A sole claim requires an expedition escort."),
                        ContentArt.Receiver, "SHARE WITH CONSORTIUM", canClaim ? "CLAIM FOR SOL" : "SHARE AND CLOSE",
                        "OPEN ACCESS / +30 SCIENCE", canClaim ? "RIVAL COMMAND WILL INTERCEPT" : "OPEN ACCESS / +30 SCIENCE",
                        EscapeDismisses: false ), () => system.CommissionReceiver( ReceiverCharter.Shared ),
                        () => system.CommissionReceiver( canClaim ? ReceiverCharter.Independent : ReceiverCharter.Shared ),
                        () => system.Charter == ReceiverCharter.Pending ) );
                    break;
                case CampaignEventKind.CrossingComplete:
                    Briefings.Enqueue( (new( "THE FIRST CROSSING COMPLETE", "PROXIMA / EXPEDITION DISPATCH",
                        system.Charter == ReceiverCharter.Shared
                            ? "The Proxima receiver is transmitting. Sol and the Consortium share the link. Independent crews can now read the precursor record."
                            : "The Proxima receiver is transmitting. With Rival Command driven off, Sol holds the first working interstellar link.",
                        ContentArt.Receiver, "CONTINUE CAMPAIGN", "CLOSE" ), null, null) );
                    break;
            }
        }
        OfferMerchants( );
        OfferDispute( );
        OfferOutposts( );
        OfferContracts( );
        RefreshDecisions( );
    }

    // A flown trip's phase for the route panel: climbing out to the edge, cruising between the stars, and how long is
    // left of each. The braking at the far end is on the destination's chart.
    private string TransitPhase( in FleetTransit flight ) {
        string from = flight.Source == 0 ? "SOL" : CelestialSystem.Systems[flight.Source];
        string to = flight.Destination == 0 ? "SOL" : CelestialSystem.Systems[flight.Destination];
        return flight.Leaving
            ? $"LEAVING {from} / {flight.Ships} HULLS ACCELERATING TO THE EDGE / {new GameSpan( Math.Max( 0, flight.Exit - Home.Tick ), Speed, true )}"
            : $"DEEP SPACE / {flight.Ships} HULLS / {to} EDGE IN {new GameSpan( Math.Max( 0, flight.Arrival - Home.Tick ), Speed, true )} / THEN {new GameSpan( flight.Entry, Speed, true )} BRAKING";
    }

    internal GalaxyRoute RouteView( ) {
        int source = Fleet.SystemIndex;
        if ( source == 0 && RouteTarget == FleetSimulation.Proxima && Campaign.InTransit is { } expedition ) {
            float progress = (float)(Home.Tick - Campaign.FirstDepartureTick) / (expedition.ArrivalTick - Campaign.FirstDepartureTick);
            return new( 0, RouteTarget, $"FIRST CROSSING / {expedition.Hulls.Length} HULLS IN TRANSIT",
                null, 0, InTransit: true, Progress: progress );
        }
        foreach ( var flight in Campaign.Transfers ) {
            if ( flight.Source != source || flight.Destination != RouteTarget || Selection.Count != 0 ) continue;
            int remaining = Math.Max( 0, flight.Arrival - Home.Tick );
            float progress = (float)(Home.Tick - flight.Departure) / (flight.Arrival - flight.Departure);
            if ( flight.Entry == 0 )
                return new( source, RouteTarget, $"IN TRANSIT / {flight.Hulls.Length} HULLS / {Math.Ceiling( remaining * FleetSimulation.StepSeconds / Speed )} SEC",
                    null, 0, InTransit: true, Progress: progress );
            return new( source, RouteTarget, TransitPhase( flight ), null, 0, InTransit: true, Progress: progress );
        }
        var block = Campaign.TravelBlock( Fleet, RouteTarget, Selection.Ships, survey: false );
        bool firstCrossing = Fleet.FrontierProgression && !Campaign.Arrived && source == 0 && RouteTarget == FleetSimulation.Proxima;
        bool automaticCrew = firstCrossing && block is not null && SuggestedCrewBlock() is null;
        if ( automaticCrew ) block = null;
        bool canSurvey = block is null && Campaign.TravelBlock( Fleet, RouteTarget, Selection.Ships, survey: true ) is null;
        string status = RouteNotice ?? (Campaign.Arrived ? "SELECT A FLEET / RIGHT CLICK A DESTINATION TO MOVE"
            : Fleet.FrontierProgression ? "FIRST CROSSING / EQUIP A SCOUT AND CONSTRUCTOR FOR PROXIMA"
            : "FIRST CROSSING / SEND ONE IDLE SCOUT FROM SOL TO PROXIMA");
        string? quote = source == RouteTarget ? null : $"TRANSIT / {new GameSpan( Campaign.FlightTicks( source, RouteTarget ), Speed, Campaign.Calendar )}";
        var cost = Fleet.ExpeditionCost;
        var (scout, builder) = firstCrossing ? Fleet.ReadyExpeditionCrew() : (-1, -1);
        string? readiness = firstCrossing ? $"CREW {(scout >= 0 ? 1 : 0) + (builder >= 0 ? 1 : 0)}/2 / {Fleet.Ore}/{cost.Ore} ORE / {Fleet.Energy}/{cost.Energy} EN" : null;
        return new( source, RouteTarget, status, block, automaticCrew ? 2 : Selection.Count, CanSurvey: canSurvey, Quote: quote,
            RallyCrew: firstCrossing, FusionResearch: firstCrossing && (!Fleet.FusionUpgrade || Fleet.MissingCrossing is not null), Readiness: readiness );
    }

    private string? SuggestedCrewBlock() {
        var (scout, builder) = Fleet.ReadyExpeditionCrew();
        if ( scout < 0 || builder < 0 ) return "RALLY A SCOUT AND CONSTRUCTOR TO EARTH";
        Span<bool> crew = stackalloc bool[Fleet.Count];
        crew.Clear();
        crew[scout] = crew[builder] = true;
        return Fleet.LaunchBlock( crew );
    }

    internal void GalaxyCommand( Vector2 pointer, int width, int height, bool rightClick, int clicks, SelectionMode modifiers ) {
        Selection.Prune( Fleet );
        UpdateGalaxyHulls( );
        var hit = FleetHud.HitGalaxy( pointer, width, height, Fleet.Frontier, GalaxyHulls, RouteView( ),
            GalaxyRoster ? Fleet : null, RosterPage, GalaxyView );
        if ( rightClick && hit.Action != GalaxyAction.Star ) return;
        switch ( hit.Action ) {
            case GalaxyAction.Return: ToggleGalaxy( ); break;
            case GalaxyAction.Pause: Paused = !Paused; break;
            case GalaxyAction.Slower: ChangeSpeed( increase: false ); break;
            case GalaxyAction.Faster: ChangeSpeed( increase: true ); break;
            case GalaxyAction.Star:
                if ( !rightClick && clicks >= 2 || !Fleet.Frontier ) { Enter( hit.System ); break; }
                RouteTarget = hit.System;
                RouteNotice = null;
                if ( rightClick && Selection.Count > 0 ) IssueTravel( survey: false );
                break;
            case GalaxyAction.Fleet:
                if ( clicks >= 2 ) { Enter( hit.System ); break; }
                if ( Fleet.SystemIndex != hit.System ) Enter( hit.System );
                Galaxy = GalaxyRoster = true;
                RosterPage = 0;
                RouteNotice = "SELECT A FLEET ROW / SHIFT ADD / CTRL TOGGLE";
                break;
            case GalaxyAction.RosterRow:
                Selection.Squadron( Fleet, hit.System, modifiers );
                RouteNotice = null;
                break;
            case GalaxyAction.RosterClose: GalaxyRoster = false; break;
            case GalaxyAction.RosterPrevious: --RosterPage; break;
            case GalaxyAction.RosterNext: ++RosterPage; break;
            case GalaxyAction.FindScout:
                if ( Fleet.FrontierProgression && !Campaign.Arrived && Fleet.SystemIndex == 0 ) {
                    RouteNotice = Fleet.SelectExpedition( Selection ) > 0 ? "EXPEDITION CREW SELECTED" :
                        Fleet.RallyExpedition() ? "CREW ORDERED TO EARTH ORBIT / TRY AGAIN AFTER ARRIVAL" :
                        "NEEDS AN IDLE SCOUT AND CONSTRUCTOR IN EARTH ORBIT";
                    break;
                }
                int scout = -1;
                for ( int i = 0; i < Fleet.Count; ++i )
                    if ( Fleet.TravelReady( i ) && Fleet.Role( Fleet.SquadronOf( i ) ) == HullRole.Scout ) { scout = i; break; }
                if ( scout >= 0 ) Selection.Click( Fleet, scout, false, SelectionMode.Replace );
                RouteNotice = scout < 0 ? "NO IDLE SCOUT IN THIS SYSTEM / FINISH OR CANCEL ITS ORDER" : "SCOUT SELECTED / CHOOSE MOVE OR SURVEY";
                break;
            case GalaxyAction.View: Enter( RouteTarget ); break;
            case GalaxyAction.FusionResearch:
                Galaxy = false;
                SelectTab( CommandTab.Research );
                var crossing = Fleet.FusionUpgrade ? Fleet.MissingCrossing ?? ResearchTopic.Fusion : ResearchTopic.Fusion;
                Panels.ResearchBranch = ResearchCatalog.Current.PageOf( crossing );
                ResearchDesk.Select( crossing );
                break;
            case GalaxyAction.Move: IssueTravel( survey: false ); break;
            case GalaxyAction.Survey: IssueTravel( survey: true ); break;
        }
    }

    private void IssueTravel( bool survey ) {
        RouteNotice = Campaign.TravelBlock( Fleet, RouteTarget, Selection.Ships, survey );
        if ( RouteNotice is not null && !survey && Fleet.FrontierProgression && Fleet.IsSol && !Campaign.Arrived &&
             RouteTarget == FleetSimulation.Proxima && SuggestedCrewBlock() is null ) {
            Fleet.SelectExpedition( Selection );
            RouteNotice = null;
        }
        if ( RouteNotice is not null || !Campaign.Travel( Fleet, RouteTarget, Selection.Ships, survey ) ) return;
        Selection.Prune( Fleet );
        _cues.Cue( SoundCue.Launch );
    }

    internal void Enter( int index ) {
        Fleet = Campaign.System( index );
        if ( Selections[index] is not { } activeSelection ) {
            Selections[index] = activeSelection = new CommandSelection( Fleet.Capacity );
            activeSelection.Squadron( Fleet, Fleet.FirstPlayerSquad( ), SelectionMode.Replace );
        }
        Selection = activeSelection;
        Selection.Prune( Fleet );
        GalaxyRoster = false;
        Planet = Fleet.Established ? FleetSimulation.Homeworld : -1;
        Alerts.Reset( Fleet );
        Panels.Reset( Math.Max( 0, Alerts.DispatchesSeen - 1 ) );
        OreShort = Galaxy = false;
        if ( !Home.Frontier ) Clock.Reset( );
        SystemEntered?.Invoke( );
    }

    // A new choice joins the list under the flight plan with a notice and a cue; the player opens it when ready.
    internal void Offer( Decision decision ) {
        if ( Decisions.Exists( waiting => waiting.Key == decision.Key ) ) return;
        Decisions.Add( decision );
        Notify( $"DECISION WAITING / {decision.Summary}" );
        _cues.Cue( SoundCue.Dispatch );
    }

    // The first raid warning names the band and the route it watches. The patrol comes from whoever Sol actually knows:
    // the Ceres Combine once a ship has met it in the belt, and the Free Merchants hauling near Earth until then.
    private void OfferPatrol( FleetSimulation system ) {
        var band = system.RaidingBand;
        int route = system.RaidedRoute;
        bool combine = system.CombinePatrol;
        string where = route > 0 ? $"out of {Title( system.BodyName( route ) )}" : "from our extraction sites";
        string sponsor = combine ? "The Ceres Combine offers a patrol to hold them off while our own escorts get ready."
            : "The Free Merchants who haul near Earth offer to run convoy escorts while our own escorts get ready.";
        Offer( new( "patrol", HudIcon.Retreat, combine ? "CERES PATROL OFFER" : "CONVOY ESCORT OFFER",
            new( $"{band.Name}", $"{system.PlayerFaction.Name} / EXTRACTION DISPATCH",
                $"Unregistered hulls are shadowing our ore shipments {where}. Their drive signatures match the {band.Title}, who hide in {band.Haunt}. " +
                $"{band.Creed} {sponsor}",
                ContentArt.Corvette, combine ? "FUND CERES PATROL" : "HIRE CONVOY ESCORTS", "PREPARE OUR OWN FLEET",
                "15 ENERGY / +60 SECONDS AT 1X / ONE FEWER RAIDER", "KEEP OUR ENERGY / PREPARE FOR THE FULL RAID",
                EscapeDismisses: false ), () => {
                    if ( system.FundPatrol( ) ) { Notify( combine ? "CERES PATROL FUNDED / RAID DELAYED" : "CONVOY ESCORTS HIRED / RAID DELAYED" ); return true; }
                    Notify( system.Energy < 15 ? "NEED 15 ENERGY FOR THE PATROL" : "PATROL UNAVAILABLE / PREPARE YOUR FLEET" );
                    return system.Energy >= 15;
                }, () => true, () => system.RaidWarningTicks > 0 && !system.PaidPatrol ) );

        static string Title( string name ) => name.Length == 0 ? name : name[0] + name[1..].ToLowerInvariant( );
    }

    // A belt dispute is a choice for the player only once Sol has met the belt, which is also when it can open. Each one is
    // offered once; staying out leaves it to run until one side takes the claim.
    private int _disputesOffered;
    private void OfferDispute( ) {
        var sol = Home;
        if ( !sol.OrganizationsActive || !sol.DisputeOpen || sol.DisputesOpened == _disputesOffered ) return;
        _disputesOffered = sol.DisputesOpened;
        var belt = FleetSimulation.Belt;
        string claim = sol.BodyName( belt.Charters[0].Claim ), combine = sol.OrganizationName( 0 ), helix = sol.OrganizationName( 1 );
        Offer( new( $"dispute:{_disputesOffered}", HudIcon.Signal, $"{claim} DISPUTE", new( $"WHO HOLDS {claim}?", $"{belt.Charters[0].Exchange} / BELT EXCHANGE",
            $"The {Proper( combine )} and the {Proper( helix )} both claim {Proper( claim )}, and the quarrel has turned into a dispute. Trade between them has stopped, " +
            $"and both think less of us each week it stays open. If nobody settles it within {belt.SettleWeeks} weeks, the side with the deeper accounts takes the claim. " +
            "We can pay for mediation and keep it shared, or stay out of it. Backing one side is done at the exchange.",
            ContentArt.Receiver, $"MEDIATE / {belt.MediateCost} ENERGY", "STAY OUT OF IT",
            $"{claim} STAYS SHARED / BOTH THINK BETTER OF US", $"-{belt.DisputeLoss} STANDING WITH BOTH EACH WEEK IT RUNS",
            EscapeDismisses: false ), () => {
                if ( sol.MediationBlock( ) is { } reason ) { Notify( reason ); return false; }
                Mediate( );
                return true;
            }, () => true, () => sol.DisputeOpen && sol.DisputesOpened == _disputesOffered ) );

        static string Proper( string name ) => string.Join( ' ', name.Split( ' ' ).Select( word => word.Length <= 1 ? word : word[0] + word[1..].ToLowerInvariant( ) ) );
    }

    // Each outpost a belt organization Sol has met founds is offered once: buy it out, or leave it, which still leaves
    // taking it with warships. An outpost that changes hands and comes back is offered again.
    private readonly HashSet<int> _outpostsOffered = new( );
    private void OfferOutposts( ) {
        var sol = Home;
        if ( !sol.ExpansionActive ) return;
        _outpostsOffered.RemoveWhere( key => sol.OutpostOwner( key >> 2 ) != (key & 3) );
        var table = FleetSimulation.Expansion;
        for ( int org = 0; org < FleetSimulation.OrganizationCount; ++org ) {
            ulong held = sol.OutpostsOf( org );
            if ( held == 0 || !sol.MetOrganization( org ) ) continue;
            while ( held != 0 ) {
                int body = System.Numerics.BitOperations.TrailingZeroCount( held );
                held &= held - 1;
                int key = body << 2 | org, owner = org;
                if ( !_outpostsOffered.Add( key ) ) continue;
                string name = sol.BodyName( body ), holder = sol.OrganizationName( org ), place = name[0] + name[1..].ToLowerInvariant( );
                var charter = sol.OrganizationCharterOf( org );
                string yields = string.Join( ", ", new[] {
                    charter.OutpostOutput[0] > 0 ? $"{charter.OutpostOutput[0]} food" : null, charter.OutpostOutput[1] > 0 ? $"{charter.OutpostOutput[1]} ore" : null,
                    charter.OutpostScience > 0 ? $"{charter.OutpostScience} science" : null }.Where( part => part is not null ) );
                Offer( new( $"outpost:{key}", HudIcon.Signal, $"{name} OUTPOST", new( $"THE {holder.ToUpperInvariant( )} HOLDS {name}", $"{charter.Exchange} / BELT EXCHANGE",
                    $"The {holder} has planted an outpost on {place}. Their engineers expect {yields} each week. Sol can buy the site outright or grant a shared charter. " +
                    $"They will sell it to us for {table.BuyoutCost} energy if they think well enough of us: {table.BuyoutStanding} standing or better, and ours is {sol.Standing( org )}. " +
                    $"Or our warships can hold {place}: more than {table.OutpostGuard} naval weight in its orbit for {table.SeizeWeeks} weeks running and the outpost is ours, " +
                    $"though the {holder} won't forget it.",
                    ContentArt.Receiver, $"BUY IT OUT / {table.BuyoutCost} ENERGY", "NEGOTIATE A CHARTER",
                    $"{name} OPENS TO SOL", "SHARED DEVELOPMENT / COMPANY KEEPS ITS OUTPOST", EscapeDismisses: false ), () => {
                        if ( sol.BuyoutBlock( body ) is { } reason ) { Notify( reason ); return false; }
                        sol.BuyOutpost( body );
                        Notify( $"{name} BOUGHT OUT / OPEN TO SOL" );
                        return true;
                    }, () => {
                        string account = owner == 0
                            ? "The Combine's miners need a guaranteed port for their ore. Their board wants its workers to answer to Ceres."
                            : "Helix's mission directors want a permanent observatory and a commercial partner to keep its experiments supplied.";
                        Offer( new( $"charter:{key}", HudIcon.Signal, $"{name} CHARTER", new( $"A SHARED CHARTER FOR {name}", charter.Exchange,
                            $"{account} Both sides can build and settle. They keep the outpost's output and can invest it elsewhere. " +
                            $"They pay up to {table.CharterIncome} energy per week from their own account. Sol gives up the option of seizing the site while the charter holds.",
                            ContentArt.Receiver, "SIGN THE CHARTER", "DECLINE", $"NEEDS {table.BuyoutStanding} STANDING",
                            "KEEP THE EXISTING CLAIM", EscapeDismisses: false ), () => {
                                if ( !sol.CharterOutpost( body ) ) { Notify( $"CHARTER REQUIRES {table.BuyoutStanding} STANDING" ); return false; }
                                Notify( $"{name} / SHARED CHARTER SIGNED" );
                                return true;
                            }, () => true, () => sol.OutpostOwner( body ) == owner && !sol.SharedOutpost( body ) ) );
                        return true;
                    }, () => sol.OutpostOwner( body ) == owner && !sol.SharedOutpost( body ) ) );
            }
        }
    }

    // Each contract a belt organization posts joins the decisions list once, keyed by its serial, and lapses with it.
    // A bounty Sol takes leaves the list; its payment is announced when the survey lands.
    private int _contractsPaidSeen;
    private void OfferContracts( ) {
        var sol = Home;
        if ( !sol.OrganizationsActive ) return;
        if ( sol.ContractsPaid > _contractsPaidSeen ) {
            _contractsPaidSeen = sol.ContractsPaid;
            Notify( "SURVEY CONTRACT PAID" );
        }
        for ( int org = 0; org < FleetSimulation.OrganizationCount; ++org ) {
            for ( var kind = ContractKind.Surplus; kind <= ContractKind.Bounty; ++kind ) {
                var deal = sol.Contract( org, kind );
                if ( deal.Kind == ContractKind.None || deal.Accepted ) continue;
                int owner = org, serial = deal.Serial;
                var contractKind = kind;
                string holder = sol.OrganizationName( org ), exchange = sol.OrganizationCharterOf( org ).Exchange;
                string goods = deal.Commodity == Commodity.Food ? "FOOD" : "ORE", lower = goods.ToLowerInvariant( );
                bool Valid( ) => sol.Contract( owner, contractKind ) is { Kind: not ContractKind.None, Accepted: false } live && live.Serial == serial;
                bool Take( ) {
                    if ( sol.ContractBlock( owner, contractKind ) is { } reason ) { Notify( reason ); return false; }
                    sol.TakeContract( owner, contractKind );
                    return true;
                }
                bool Decline( ) {
                    sol.DeclineContract( owner, contractKind );
                    return true;
                }
                Briefing text = kind switch {
                    ContractKind.Surplus => new( $"{deal.Units} {goods} AT A DISCOUNT", $"{exchange} / {holder.ToUpperInvariant( )}",
                        $"The {holder}'s {lower} stores are nearly full and the excess will spoil or go to waste. They offer {deal.Units} {lower} " +
                        $"for {deal.Energy} energy, well under the exchange's price. If Sol's stores can't hold it all, we take what fits at the same rate. " +
                        (deal.Commodity == Commodity.Food ? "It lands in Earth's export store, where colony ships and freighters load." : "It goes straight into Sol's ore stores."),
                        ContentArt.Receiver, $"BUY / {deal.Energy} ENERGY", "PASS", $"+{deal.Units} {goods}", "THEY KEEP THEIR STOCK", EscapeDismisses: false ),
                    ContractKind.Shortfall => new( $"THE {holder.ToUpperInvariant( )} NEEDS {goods}", $"{exchange} / {holder.ToUpperInvariant( )}",
                        (deal.Commodity == Commodity.Food && sol.OrganizationHungryWeeks( org ) > 0
                            ? $"The {holder}'s people are on short rations. "
                            : $"The {holder} is running out of {lower} and the other company has none to spare. ") +
                        $"They ask Sol for {deal.Units} {lower} and will pay {deal.Energy} energy, well over the exchange's price, and remember who helped.",
                        ContentArt.Receiver, $"SEND {deal.Units} {goods}", "DECLINE", $"+{deal.Energy} ENERGY / +{deal.Standing} STANDING", "THEY LOOK ELSEWHERE",
                        EscapeDismisses: false ),
                    _ => new( $"SURVEY {sol.BodyName( deal.Body )} FOR THE {holder.ToUpperInvariant( )}", $"{exchange} / {holder.ToUpperInvariant( )}",
                        $"The {holder} wants survey data on {Proper( sol.BodyName( deal.Body ) )} before it commits ships there, and will pay {deal.Energy} energy " +
                        $"for a full Sol survey. Take the contract and send a scout: it pays when the survey is done, if it is done before the offer runs out. " +
                        "Bear in mind that they want the data because they mean to claim the place.",
                        ContentArt.Receiver, "TAKE THE CONTRACT", "DECLINE", $"+{deal.Energy} ENERGY / +{deal.Standing} STANDING ON SURVEY", "THEY WAIT FOR THEIR OWN SHIPS",
                        EscapeDismisses: false )
                };
                HudIcon icon = kind == ContractKind.Bounty ? HudIcon.Chart : deal.Commodity == Commodity.Food ? HudIcon.Food : HudIcon.Ore;
                string summary = kind switch {
                    ContractKind.Surplus => $"{goods} LOT / {deal.Energy} E",
                    ContractKind.Shortfall => $"{goods} WANTED / +{deal.Energy} E",
                    _ => $"SURVEY {sol.BodyName( deal.Body )}"
                };
                Offer( new( $"contract:{serial}", icon, summary, text, Take, Decline, Valid, deal.Expires ) );
            }
        }

        static string Proper( string name ) => string.Join( ' ', name.Split( ' ' ).Select( word => word.Length <= 1 ? word : word[0] + word[1..].ToLowerInvariant( ) ) );
    }

    // Free merchants make their offer once a settlement has a surveyed prospect to supply.
    private void OfferMerchants( ) {
        var sol = Home;
        if ( !sol.HasMerchantOffer || sol.MerchantAgreement != MerchantDecision.Pending ) return;
        Offer( new( "merchants", HudIcon.Route, "MERCHANT OFFER", new( "MERCHANT OFFER", "FREE MERCHANTS / HAULERS' GUILD",
            "A free hauler offers to supply the new settlement. Fund a standing trade route and their freighter brings ore every economy cycle, " +
            "or buy the survey data they gathered on the way in.",
            ContentArt.Miner, "FUND A TRADE ROUTE", "BUY THEIR SURVEY DATA",
            "12 ENERGY / +25 ORE NOW, 12 ORE FOR 5 ENERGY EACH CYCLE", "15 ORE / +18 SCIENCE", EscapeDismisses: false ),
            () => Contract( MerchantDecision.Trade ), () => Contract( MerchantDecision.Research ),
            () => sol.HasMerchantOffer && sol.MerchantAgreement == MerchantDecision.Pending ) );

        bool Contract( MerchantDecision decision ) {
            if ( sol.AcceptContract( decision ) ) { Notify( "MERCHANT CONTRACT CONFIRMED" ); return true; }
            var cost = FleetSimulation.ContractCost( decision );
            Notify( $"NEED {(cost.Ore > 0 ? $"{cost.Ore} ORE" : $"{cost.Energy} ENERGY")} FOR THE MERCHANT CONTRACT" );
            return false;
        }
    }

    // Drops choices that lapsed or no longer apply, and hands the rest to the HUD.
    internal void RefreshDecisions( ) {
        for ( int i = Decisions.Count - 1; i >= 0; --i ) {
            var decision = Decisions[i];
            bool lapsed = Home.Tick >= decision.Expires;
            if ( !lapsed && decision.Valid?.Invoke( ) != false ) continue;
            Decisions.RemoveAt( i );
            if ( lapsed ) Notify( $"OFFER LAPSED / {decision.Summary}" );
        }
        Panels.Decisions.Clear( );
        foreach ( var decision in Decisions )
            Panels.Decisions.Add( new( decision.Icon, decision.Summary, decision.Expires == int.MaxValue ? -1 : decision.Expires - Home.Tick, !decision.Opened ) );
    }

    // Opens a listed choice as its full briefing. Either choice settles it unless it can't be carried out; LATER puts it back.
    internal void OpenDecision( int index ) {
        if ( (uint)index >= (uint)Decisions.Count || Briefings.Count > 0 ) return;
        var decision = Decisions[index];
        decision.Opened = true;
        Briefings.Enqueue( (decision.Text with { Later = true }, () => Settle( decision.Accept ), () => Settle( decision.Dismiss )) );

        void Settle( Func<bool>? choice ) {
            if ( choice?.Invoke( ) != false ) Decisions.Remove( decision );
            RefreshDecisions( );
        }
    }

    private static HudIcon StoryIcon( ContentArt art ) => art switch {
        ContentArt.Mine or ContentArt.Miner => HudIcon.Ore, ContentArt.Lab => HudIcon.Science, ContentArt.Burn => HudIcon.Energy,
        ContentArt.Receiver => HudIcon.Signal, ContentArt.Yard => HudIcon.Yard, ContentArt.Corvette => HudIcon.Ship, _ => HudIcon.Log
    };

    internal void ResolveBriefing( bool accept ) {
        if ( !Briefings.TryDequeue( out var next ) ) return;
        (accept ? next.Accept : next.Dismiss)?.Invoke( );
    }

    // Closes a briefing opened from the decisions list without choosing, so it waits there again.
    internal void DeferBriefing( ) {
        if ( Briefings.TryPeek( out var next ) && next.Text.Later ) Briefings.Dequeue( );
    }

    internal bool HasArmedSelection( ) {
        for ( int i = 0; i < Fleet.Count; ++i )
            if ( Selection.Ships[i] && Fleet.Alive( i ) && FleetSimulation.IsWarship( Fleet.Role( Fleet.SquadronOf( i ) ) ) ) return true;
        return false;
    }

    internal void Command( CommandAction action ) {
        switch ( action ) {
            case CommandAction.Toggle:
                SelectTab( Panels.CommandTab == CommandTab.Hidden ? CommandTab.Economy : Panels.CommandTab );
                break;
            case CommandAction.Economy: SelectTab( CommandTab.Economy ); break;
            case CommandAction.Fleet: SelectTab( CommandTab.Fleet ); break;
            case CommandAction.Orders: SelectTab( CommandTab.Orders ); break;
            case CommandAction.Events: SelectTab( CommandTab.Events ); break;
            case CommandAction.Research: SelectTab( CommandTab.Research ); break;
            case CommandAction.CancelResearch: CancelOrder( Fleet.CancelResearch( ) ); break;
            case CommandAction.PauseResearch:
                if ( Fleet.ActiveResearch is { } paused && Fleet.PauseResearch( ) ) {
                    Notify( $"{FleetSimulation.Tech( paused ).Name} PAUSED / PROGRESS KEPT" );
                    _cues.Cue( SoundCue.Order );
                }
                break;
            case CommandAction.Earlier: Panels.Dispatch = Math.Max( 0, Panels.Dispatch - 1 ); break;
            case CommandAction.Later: Panels.Dispatch = Math.Clamp( Panels.Dispatch + 1, 0, Math.Max( 0, Fleet.DispatchCount - 1 ) ); break;
        }
    }

    internal void SelectTab( CommandTab tab ) {
        Panels.YardInspector = -1;
        Panels.CommandTab = Panels.CommandTab == tab ? CommandTab.Hidden : tab;
        if ( Panels.CommandTab == CommandTab.Fleet ) Designer.Open( Fleet, Designer.Hull );
    }

    internal void OpenYard( int body ) {
        if ( !Fleet.CanOpenYard( body ) ) return;
        Panels.YardInspector = Planet = body;
        Panels.YardPage = 0;
        // A civilian dock builds no warships, so it opens on the civilian tab.
        if ( Fleet.YardAt( body ) != 0 && !(Fleet.Established && body == FleetSimulation.Homeworld) ) Panels.YardMilitary = false;
        Panels.BuildCatalog = false;
        Panels.CommandTab = CommandTab.Hidden;
    }

    internal void CycleStance( ) {
        if ( Selection.Count == 0 ) return;
        var next = Fleet.SelectionStance( Selection.Ships ) switch {
            FleetStance.Normal => FleetStance.Aggressive, FleetStance.Aggressive => FleetStance.Passive, _ => FleetStance.Normal
        };
        Fleet.SetStance( Selection.Ships, next );
        Notify( $"STANCE / {next.ToString().ToUpperInvariant()}" );
    }

    internal void Service( ServiceOrder order ) {
        int sent = 0;
        for ( int ship = 0; ship < Fleet.Count; ++ship )
            if ( Selection.Ships[ship] && Fleet.OrderService( ship, order ) ) ++sent;
        if ( sent == 0 ) {
            Notify( Fleet.YardCount == 0 && order != ServiceOrder.Retreat ? "SERVICE REQUIRES AN ORBITAL SHIPYARD"
                : order == ServiceOrder.Refit && !Fleet.Design.Valid ? "BLUEPRINT EXCEEDS REACTOR POWER" : "NO ELIGIBLE SHIPS SELECTED" );
            return;
        }
        Notify( $"{sent} SHIP(S) / {order.ToString().ToUpperInvariant()} ORDERED" );
        _cues.Cue( SoundCue.Order );
    }

    // An order from the outliner's quick-order strip: it picks the whole fleet, then sends it like the orders panel.
    internal void IssueQuickOrder( int squad, QuickOrder order ) {
        if ( (uint)squad >= (uint)Fleet.SquadCount || Fleet.ShipCount( squad ) == 0 ) return;
        Selection.Squadron( Fleet, squad, SelectionMode.Replace );
        Planet = Panels.YardInspector = -1;
        switch ( order ) {
            case QuickOrder.Home: Service( ServiceOrder.Retreat ); break;
            case QuickOrder.Fuel: Rescue( ); break;
            case QuickOrder.Repair: Service( ServiceOrder.Repair ); break;
            case QuickOrder.Duty when Fleet.CanAutomate( squad ): ToggleAutomation( ); break;
            case QuickOrder.Duty: CycleStance( ); break;
        }
    }

    internal void Rescue( ) {
        if ( Fleet.RescueBlock( Selection.Ships ) is { } reason ) { Notify( reason ); return; }
        int sent = Fleet.Rescue( Selection.Ships );
        Notify( sent > 0 ? $"TANKER RESCUE / {sent} FUEL DELIVERY(S) UNDER WAY" : "NO ELIGIBLE TANKER OR SHIP" );
        if ( sent > 0 ) _cues.Cue( SoundCue.Order );
    }

    internal void ToggleAutomation( ) {
        var state = Fleet.SelectionAutomation( Selection.Ships );
        if ( state == AutomationState.None ) { Notify( "SELECT A PROSPECTOR, FREIGHTER OR TANKER" ); return; }
        bool on = state != AutomationState.On;
        int changed = Fleet.SetAutomation( Selection.Ships, on );
        Notify( on ? $"AUTO WORK ON / {changed} SQUAD(S)" : $"AUTO WORK OFF / {changed} SQUAD(S) AWAIT ORDERS" );
        _cues.Cue( SoundCue.Order );
    }

    internal void Settle( int body ) {
        var unit = Fleet.FindColonyShip( body, Selection.Ships );
        if ( Fleet.ColonyBlock( body, unit ) is { } reason ) { Notify( reason ); return; }
        if ( unit is { } selected && Fleet.BeginColony( body, selected ) ) {
            Notify( $"COLONY SHIP DISPATCHED / {Fleet.BodyName( body )}" );
            _cues.Cue( SoundCue.Order );
        }
    }

    internal void OrganizeFleets( bool split ) {
        bool changed = split ? Fleet.SplitFleets( Selection.Ships ) : Fleet.MergeFleets( Selection.Ships );
        if ( changed && !split ) {
            for ( int squad = 0; squad < Fleet.SquadCount; ++squad ) {
                if ( !Fleet.IsPlayerSquad( squad ) || Fleet.FleetStrength( squad ) <= 1 ||
                     !Fleet.AnySelectedInSquad( squad, Selection.Ships ) ) continue;
                Panels.OutlinerCollapsed = false;
                if ( Panels.OutlinerFilter == FleetFilter.Civilian ) Panels.OutlinerFilter = FleetFilter.All;
                Panels.ExpandedFleets.Add( Fleet.FleetId( squad ) );
            }
        }
        Notify( split ? changed ? "FLEET SPLIT INTO INDEPENDENT UNITS" : "SELECT SHIPS IN A MERGED FLEET"
            : changed ? "COMBAT GROUPS MERGED" : "SELECT TWO OR MORE COMBAT GROUPS" );
        if ( changed ) _cues.Cue( SoundCue.Order );
    }

    internal void BuildProject( int body, PlanetFacility facility ) {
        var builder = Selection.SurveyUnit( Fleet );
        if ( Fleet.ConstructionBlock( body, facility, builder ) is { } reason ) { Notify( reason ); return; }
        bool resuming = Fleet.SitePaused( body, facility );
        if ( Fleet.BuildFacility( body, facility, builder ) ) {
            Panels.BuildCatalog = false;
            if ( resuming ) {
                Notify( $"{UnitName( builder!.Value )} RESUMING / {FleetHud.SiteName( facility )}" );
                _cues.Cue( SoundCue.Order );
                return;
            }
            string crew = FleetSimulation.Facility( facility ).Layer == SiteLayer.Surface ? "LOCAL CREW WORKING"
                : $"{UnitName( builder!.Value )} DISPATCHED";
            Notify( $"{crew} / {FleetHud.SiteName( facility )}" );
            _cues.Cue( SoundCue.Order );
        }
    }
    // The colony page's recovery orders: rations, and a freighter running Earth's surplus out to the colony.
    internal void ToggleRations( int body ) {
        bool rationing = !Fleet.Rationing( body );
        if ( !Fleet.SetRationing( body, rationing ) ) return;
        Notify( rationing ? $"RATIONS ORDERED / {Fleet.BodyName( body )}" : $"RATIONS LIFTED / {Fleet.BodyName( body )}" );
        _cues.Cue( SoundCue.Order );
    }

    internal void StartFoodRoute( int body ) {
        int squad = FleetHud.RouteFreighter( Fleet, Selection.SurveyUnit( Fleet ) );
        if ( squad < 0 ) { Notify( "BUILD A FREIGHTER AT A YARD" ); return; }
        if ( Fleet.FoodRouteBlock( squad, FleetSimulation.Homeworld, body ) is { } reason ) { Notify( reason ); return; }
        if ( !Fleet.SetFoodRoute( squad, FleetSimulation.Homeworld, body ) ) return;
        Notify( $"FOOD ROUTE / {Fleet.BodyName( FleetSimulation.Homeworld )} TO {Fleet.BodyName( body )} / {UnitName( new( squad ) )}" );
        _cues.Cue( SoundCue.Order );
    }

    // Order 0 buys food, 1 sells food, 2 buys ore and 3 sells ore, one lot with org at the belt exchange.
    // Sells a lot at Earth's commodity desk.
    internal void DeskTrade( Stockpile sell, Stockpile buy ) {
        if ( Fleet.DeskBlock( sell, buy ) is { } reason ) { Notify( reason ); return; }
        int yield = Fleet.DeskYield( sell, buy );
        if ( !Fleet.DeskTrade( sell, buy ) ) return;
        Notify( $"SOLD {FleetSimulation.Economy.Desk.Lot} {FleetSimulation.DeskName( sell )} / BOUGHT {yield} {FleetSimulation.DeskName( buy )}" );
        _cues.Cue( SoundCue.Order );
    }

    // Powers a structure down, or back up.
    internal void ToggleSitePower( int body, PlanetFacility facility ) {
        if ( Fleet.PowerBlock( body, facility ) is { } reason ) { Notify( reason ); return; }
        bool off = Fleet.SitePoweredDown( body, facility );
        int saving = Fleet.PowerSaving( body, facility );
        if ( !Fleet.SetSitePower( body, facility, off ) ) return;
        Notify( off ? $"{FleetHud.SiteName( facility )} POWERED UP / -{Fleet.ProductionRate( saving ):0.#} EN/WK"
            : $"{FleetHud.SiteName( facility )} POWERED DOWN / +{Fleet.ProductionRate( saving ):0.#} EN/WK" );
        _cues.Cue( SoundCue.Order );
    }

    // Starts or resumes a project, naming any project it sets aside.
    internal void StartResearch( ResearchTopic project ) {
        var running = Fleet.ActiveResearch;
        bool resume = Fleet.ResearchShelved( project );
        if ( !Fleet.StartResearch( project ) ) return;
        string name = FleetSimulation.Tech( project ).Name;
        Notify( running is { } set ? $"{name} {(resume ? "RESUMED" : "STARTED")} / {FleetSimulation.Tech( set ).Name} PAUSED"
            : $"{name} RESEARCH {(resume ? "RESUMED" : "STARTED")}" );
    }

    internal void Exchange( int org, int order ) {
        var commodity = order < 2 ? Commodity.Food : Commodity.Ore;
        bool buy = order % 2 == 0;
        if ( Fleet.TradeBlock( commodity, org, buy ) is { } reason ) { Notify( reason ); return; }
        int price = buy ? Fleet.LotAsk( commodity, org ) : Fleet.LotBid( commodity, org );
        int units = buy ? Fleet.BuyLot( commodity, org ) : Fleet.SellLot( commodity, org );
        if ( units == 0 ) return;
        string goods = commodity == Commodity.Food ? "FOOD" : "ORE";
        Notify( buy ? $"BOUGHT {units} {goods} / {Fleet.OrganizationName( org )} / {price} ENERGY A LOT"
            : $"SOLD {units} {goods} / {Fleet.OrganizationName( org )} / {price} ENERGY A LOT" );
        _cues.Cue( SoundCue.Order );
    }

    internal void SignPact( int org ) {
        if ( Fleet.PactBlock( org ) is { } reason ) { Notify( reason ); return; }
        if ( !Fleet.ProposePact( org ) ) return;
        Notify( $"TRADE PACT SIGNED / {Fleet.OrganizationName( org )}" );
        _cues.Cue( SoundCue.Order );
    }

    internal void Mediate( ) {
        if ( Fleet.MediationBlock( ) is { } reason ) { Notify( reason ); return; }
        if ( !Fleet.Mediate( ) ) return;
        Notify( $"DISPUTE MEDIATED / {Fleet.BodyName( FleetSimulation.Belt.Charters[0].Claim )} STAYS SHARED" );
        _cues.Cue( SoundCue.Order );
    }

    internal void BackClaim( int org ) {
        if ( !Fleet.BackClaim( org ) ) { Notify( "NO DISPUTE" ); return; }
        Notify( $"{Fleet.BodyName( FleetSimulation.Belt.Charters[0].Claim )} AWARDED / {Fleet.OrganizationName( org )}" );
        _cues.Cue( SoundCue.Order );
    }

    internal void EndFoodRoute( int body ) {
        var routes = Fleet.FoodRoutes;
        for ( int i = 0; i < routes.Length; ++i ) {
            if ( !routes[i].Active || routes[i].Destination != body ) continue;
            if ( Fleet.CancelFoodRoute( routes[i].Squad ) )
                Notify( routes[i].Aboard > 0 ? "FOOD ROUTE ENDED / CARGO RETURNING" : "FOOD ROUTE ENDED" );
            _cues.Cue( SoundCue.Order );
            return;
        }
    }

    internal void CancelOrder( bool canceled ) {
        if ( !canceled ) return;
        Notify( "ORDER CANCELED / COST RETURNED" );
        _cues.Cue( SoundCue.Order );
    }

    internal void Notify( string text ) {
        // The same notice again starts its timer over, so a repeated refusal still shows rather than doing nothing.
        if ( string.Equals( Notices[0].Text, text, StringComparison.Ordinal ) ) { Notices[0] = new( text, Environment.TickCount64 ); return; }
        Notices.AsSpan( 0, Notices.Length - 1 ).CopyTo( Notices.AsSpan( 1 ) );
        Notices[0] = new( text, Environment.TickCount64 );
    }

    internal string UnitName( FleetSelection unit ) => unit.IsShip ? Fleet.ShipName( unit.Ship ) ?? FleetSimulation.RoleName( Fleet.Role( unit.Squad ) )
        : Fleet.FleetName( unit.Squad ) ?? Fleet.FirstShipName( unit.Squad ) ?? FleetSimulation.RoleName( Fleet.Role( unit.Squad ) );
    internal string SelectionName( ) => Selection.SurveyUnit( Fleet ) is { } unit ? UnitName( unit ) : $"{Selection.Count} SHIPS";

    internal void PlanetOrder( PlanetAction action, int body ) {
        if ( action is PlanetAction.Inspect or PlanetAction.Construction ) {
            Planet = body;
            Panels.YardInspector = -1;
            Panels.BuildCatalog = action == PlanetAction.Construction;
            Panels.CatalogLayer = SiteLayer.Orbit;
            return;
        }
        if ( action == PlanetAction.Close ) { Planet = -1; Panels.YardInspector = -1; Panels.BuildCatalog = false; return; }
        if ( Fleet.Frontier && action is PlanetAction.Research or PlanetAction.Industry or PlanetAction.Drive ) {
            SelectTab( CommandTab.Research );
            return;
        }
        if ( Fleet.Frontier && action is PlanetAction.Yard or PlanetAction.Mine or PlanetAction.Lab or PlanetAction.Depot ) {
            BuildProject( body, action switch {
                PlanetAction.Yard => PlanetFacility.Yard,
                PlanetAction.Mine => body > 0 && Fleet.Colony( body ).Population > 0 ? PlanetFacility.Mine : PlanetFacility.Skimmer,
                PlanetAction.Lab => PlanetFacility.Lab, _ => PlanetFacility.Depot
            } );
            return;
        }
        if ( action == PlanetAction.Flyby ) {
            if ( Selection.Count == 0 ) { Notify( "SELECT SHIPS FOR A FLYBY" ); return; }
            if ( !Selection.Issue( Fleet, default, flyby: body ) ) { Notify( "NO FLYBY SOLUTION WITH CURRENT DRIVE" ); return; }
            Notify( $"VIA {Fleet.BodyName( body )} TO {Fleet.BodyName( Fleet.FlybyDestination( body ) )}" );
            _cues.Cue( SoundCue.Order );
            return;
        }
        if ( action == PlanetAction.Orbit ) {
            if ( Selection.Count == 0 ) { Notify( "SELECT SHIPS TO ORBIT" ); return; }
            // Ask why first: once Issue has taken some of the selection, the rest's reason no longer matters.
            string? block = Selection.OrbitBlock( Fleet, body );
            if ( !Selection.Issue( Fleet, default, orbit: body ) ) {
                Notify( block ?? $"{Fleet.BodyName( body )} ORBIT UNAVAILABLE NOW" );
                return;
            }
            Notify( Selection.RouteNotice( Fleet, body ) ?? $"{SelectionName( )} TRANSFER TO {Fleet.BodyName( body )}" );
            _cues.Cue( SoundCue.Order );
            return;
        }
        if ( action == PlanetAction.Research ) {
            Notify( Fleet.ResearchWeapons( ) ? "WEAPONS UPGRADE ACTIVE" : "WEAPONS RESEARCH NEEDS 30 SCIENCE" );
            return;
        }
        if ( action == PlanetAction.Industry ) {
            if ( Fleet.IndustryUpgrade ) { Notify( "INDUSTRY UPGRADE ACTIVE" ); return; }
            if ( !Fleet.ResearchIndustry( ) ) { Notify( "INDUSTRY RESEARCH NEEDS 24 SCIENCE" ); return; }
            Notify( "INDUSTRY UPGRADED / NEW WINGS 42 ORE" );
            _cues.Cue( SoundCue.Launch );
            return;
        }
        if ( body <= 0 ) { Notify( "SELECT A PLANET OR MOON" ); return; }
        Planet = body;
        var status = Fleet.Planet( body );
        if ( action == PlanetAction.CancelSurvey ) {
            if ( Fleet.CancelSurvey( body ) ) {
                Notify( "SURVEY CANCELED / ORBIT RETAINED" );
                _cues.Cue( SoundCue.Order );
            }
            return;
        }
        if ( action == PlanetAction.Survey ) {
            if ( status.Surveyed ) { Notify( "SURVEY ALREADY COMPLETE" ); return; }
            if ( Fleet.RequiresDrive( body ) && !Fleet.DriveUpgrade ) { Notify( $"{Fleet.BodyName( body )} REQUIRES LONG BURN DRIVE" ); return; }
            if ( status.SurveyUnit is { } assigned ) { Notify( $"{UnitName( assigned )} ALREADY ASSIGNED" ); return; }
            if ( Selection.SurveyUnit( Fleet ) is not { } unit || !Fleet.BeginSurvey( unit, body ) ) {
                Notify( Fleet.Frontier ? "SELECT YOUR SCIENCE SCOUT" : "SELECT ONE SHIP OR ONE SQUAD" );
                return;
            }
            Notify( Fleet.RouteNotice( unit, body ) ?? $"{UnitName( unit )} SURVEYING {Fleet.BodyName( body )}" );
            _cues.Cue( SoundCue.SurveyAssign );
            return;
        }
        if ( action == PlanetAction.Yard ) {
            if ( Fleet.BuildYard( body ) ) {
                Notify( "ORBITAL SHIPYARD UNDER CONSTRUCTION" );
                _cues.Cue( SoundCue.Order );
            } else Notify( (Fleet.Frontier ? Fleet.YardAt( body ) >= 0 : Fleet.YardBody >= 0) ? "SHIPYARD ALREADY ASSIGNED" : "SHIPYARD NEEDS A SURVEY AND 55 ORE" );
            return;
        }
        var (facility, cost, name) = action switch {
            PlanetAction.Mine => (PlanetFacility.Mine, FleetSimulation.MineCost, "MINE"),
            PlanetAction.Depot => (PlanetFacility.Depot, FleetSimulation.DepotCost, "DEPOT"),
            _ => (PlanetFacility.Lab, FleetSimulation.LabCost, "LAB")
        };
        var builder = Selection.SurveyUnit( Fleet );
        bool started = Fleet.BuildFacility( body, facility, builder );
        Notify( started ? facility == PlanetFacility.Mine && Fleet.Frontier ? "MINER DISPATCHED TO BUILD" : $"{name} CONSTRUCTION STARTED"
            : !status.Surveyed ? "SURVEY THIS BODY BEFORE BUILDING"
            : Fleet.Ore < cost ? $"NEED {cost - Fleet.Ore} ORE / COSTS {cost} ORE"
            : facility == PlanetFacility.Mine && Fleet.Frontier ? "SELECT AN AVAILABLE MINER AT A DEPOSIT" : "CONSTRUCTION SLOT UNAVAILABLE" );
        if ( started ) _cues.Cue( SoundCue.Launch );
    }
}

// A choice waiting on the player: an icon and a line for the list, the full briefing it opens, what each choice does
// (false when it can't be carried out now, which keeps it listed), whether it still applies, and the home tick it lapses at.
internal sealed record Decision( string Key, HudIcon Icon, string Summary, Briefing Text, Func<bool>? Accept, Func<bool>? Dismiss,
    Func<bool>? Valid = null, int Expires = int.MaxValue ) {
    internal bool Opened { get; set; }
}
