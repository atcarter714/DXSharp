using System.Numerics;

namespace FleetBattler;

internal enum CommandTab { Hidden, Economy, Research, Fleet, Orders, Events }
internal enum CommandAction { Toggle, Economy, Research, Fleet, Orders, Events,
    CancelResearch, Earlier, Later, PauseResearch }

internal sealed partial class FleetHud {
    private const float OfficeWidth = 350;
    private static readonly string[] TabNames = ["OVERVIEW", "RESEARCH", "DESIGN", "ORDERS", "LOG"];
    // Each tab is as wide as its label needs at the coarsest glyph rounding (1600x900), so no label is cut.
    private static readonly float[] TabWidths = [76, 76, 62, 62, 42];
    private const float TabGap = 3, TabsWidth = 76 + 76 + 62 + 62 + 42 + 4 * TabGap;
    private static float TabOffset( int tab ) {
        float x = 0;
        for ( int i = 0; i < tab; ++i ) x += TabWidths[i] + TabGap;
        return x;
    }
    private static readonly HudIcon[] TabIcons = [HudIcon.Chart, HudIcon.Science, HudIcon.Design, HudIcon.Orders, HudIcon.Log];
    private static (float X, float Y) CommandOrigin( Layout layout, CommandTab tab ) => ((layout.Width - CommandWidth( layout, tab )) / 2, 61);
    private static float CommandHeight( Layout layout, CommandTab tab, FleetSimulation fleet, ResearchBranch researchBranch, int ledger ) => tab switch {
        CommandTab.Economy => Overview( layout, fleet, ledger ).Height,
        CommandTab.Research => 116 + ResearchCatalog.Current.Topics( researchBranch ).Length * 54, CommandTab.Fleet => 0, CommandTab.Events => 239,
        CommandTab.Orders => 82 + Math.Max( 1, YardRows( fleet ) ) * 21, _ => 162
    };

    private static int YardRows( FleetSimulation fleet ) {
        int count = 0;
        for ( int body = 1; body < fleet.Bodies.Length; ++body )
            if ( fleet.CanOpenYard( body ) ) ++count;
        return count;
    }

    private void CommandPanel( Layout layout, FleetSimulation fleet, CommandTab tab, int dispatch, float speed, ResearchBranch researchBranch, int ledger ) {
        if ( layout.Width >= 1110 ) {
            for ( int i = 0; i < TabNames.Length; ++i )
                IconButton( layout.Width - 94 - TabsWidth + TabOffset( i ), 19, TabWidths[i], TabIcons[i], TabNames[i], true, (int)tab == i + 1 );
        } else IconButton( layout.Width - 172, 19, 83, HudIcon.Colony, tab == CommandTab.Hidden ? "COMMAND" : "CLOSE", true, tab != CommandTab.Hidden );
        var research = fleet.PlayerFaction.ResearchSystem ?? fleet;
        if ( research.ActiveResearch is { } topic ) {
            float width = layout.Width >= 1110 ? TabsWidth : 146;
            float xResearch = MathF.Max( layout.ClockX + 188, layout.Width - 94 - width );
            width = MathF.Max( 0, layout.Width - 94 - xResearch );
            float progress = Math.Clamp( research.ResearchProgress, 0, 1 );
            string researchLabel = $"{FleetSimulation.Tech( topic ).Name} / {progress:P0}";
            if ( width > 32 ) {
                _canvas.FitText( researchLabel, xResearch, 42, width, .78f, ScienceTint );
                Progress( new( xResearch, 50 ), width, progress, ScienceTint );
            }
        }
        if ( tab is CommandTab.Hidden or CommandTab.Fleet ) return;

        var (x, y) = CommandOrigin( layout, tab );
        _canvas.Overlay = 1;
        PanelAt( x, y, CommandWidth( layout, tab ), CommandHeight( layout, tab, fleet, researchBranch, ledger ), SpaceDraw.Cyan );
        for ( int i = 0; i < TabNames.Length; ++i )
            IconButton( x + 7 + TabOffset( i ), y + 8, TabWidths[i], TabIcons[i], TabNames[i], true, (int)tab == i + 1 );
        Span<char> label = stackalloc char[56];
        int length;
        switch ( tab ) {
            case CommandTab.Economy:
                ColonyOverview( layout, x, y, fleet, speed, ledger );
                break;
            case CommandTab.Research:
                ResearchPanel( x, y, fleet, speed, researchBranch );
                break;
            case CommandTab.Orders:
                _canvas.Text( "PRODUCTION SITES", x + 11, y + 42, 1.25f, White );
                label.TryWrite( $"NAVAL {fleet.NavalUsed} ACTIVE  +{fleet.NavalReserved} QUEUED  /  {fleet.NavalCapacity}", out length );
                _canvas.Text( label[..length], x + 11, y + 61, 1, Label );
                int row = 0;
                for ( int body = 1; body < fleet.Bodies.Length; ++body ) {
                    if ( !fleet.CanOpenYard( body ) ) continue;
                    int jobs = fleet.YardQueue( body ).Length;
                    if ( jobs == 0 ) label.TryWrite( $"{fleet.BodyName( body )}  /  IDLE", out length );
                    else label.TryWrite( $"{fleet.BodyName( body )}  /  {jobs} QUEUED  /  {TimeLeft( fleet.ShipRemaining( body ), speed )}", out length );
                    IconButton( x + 10, y + 77 + row++ * 21, 328, HudIcon.Yard, label[..length], true );
                }
                if ( row == 0 ) _canvas.Text( "NO SOL PRODUCTION SITES", x + 11, y + 79, 1, Label );
                break;
            case CommandTab.Events:
                if ( fleet.DispatchCount == 0 ) {
                    _canvas.Text( "SYSTEM CONTACTS", x + 11, y + 43, 1.25f, White );
                    _canvas.Text( "NO SOL PRESENCE", x + 11, y + 64, 1, Label );
                    int contactRow = 0;
                    for ( int side = (int)FactionId.Raiders; side < (int)FactionId.Count; ++side ) {
                        var faction = (FactionId)side;
                        int vessels = fleet.FactionCount( faction );
                        if ( !fleet.CanSeeContacts || vessels == 0 ) continue;
                        label.TryWrite( $"{fleet.FactionName( faction )} / {vessels} HULL(S)", out int n );
                        IconButton( x + 10, y + 87 + 25 * contactRow++, 328, HudIcon.Log, label[..n], true );
                    }
                    break;
                }
                var incident = fleet.Dispatch( dispatch );
                var (title, first, second) = IncidentText( incident, fleet );
                Art( incident switch {
                    FrontierEvent.Arrival => Tile.Scout, FrontierEvent.Prospect => Tile.Mine,
                    FrontierEvent.Distress or FrontierEvent.Raid or FrontierEvent.Counterattack or FrontierEvent.Interdiction => Tile.Corvette,
                    FrontierEvent.Secured => Tile.Yard, _ => Tile.Miner
                }, x + 11, y + 42, 101, 66 );
                _canvas.FitText( title, x + 121, y + 46, OfficeWidth - 131, 1.23f, White );
                _canvas.FitText( incident == FrontierEvent.MerchantOffer ? "FREE MERCHANTS" : $"{fleet.PlayerFaction.Name} DISPATCH", x + 121, y + 68, OfficeWidth - 131, 1, Label );
                _canvas.Text( first, x + 11, y + 115, 1, Label );
                _canvas.Text( second, x + 11, y + 130, 1, Label );
                if ( incident == FrontierEvent.MerchantOffer ) MerchantChoice( x, y, fleet );
                Button( x + 10, y + 209, 74, "EARLIER", dispatch > 0 );
                Button( x + 265, y + 209, 74, "LATER", dispatch + 1 < fleet.DispatchCount );
                label.TryWrite( $"{dispatch + 1}/{fleet.DispatchCount}", out length );
                _canvas.Text( label[..length], x + 153, y + 216, 1, Label );
                break;
        }
        _canvas.Overlay = 0;
    }

    private void DrawRivalStandings( FleetSimulation fleet, float x, float y, float speed, float width = OfficeWidth - 22 ) {
        _canvas.Text( "FRONTIER COMPETITION", x, y, 1.14f, White );
        if ( fleet.PlayerFaction.ComputingPartner is { } partner )
            _canvas.FitText( $"ALLIED WITH {Factions.Name( partner )}", x + width * .49f, y + 1, width * .5f, .95f, SpaceDraw.Cyan );
        var projects = fleet.RivalProjects;
        var standings = fleet.RivalStandings;
        for ( int i = 0; i < standings.Length; ++i ) {
            float top = y + 17 + 23 * i;
            var project = projects[i];
            var standing = standings[i];
            string rival = project.Organization == FactionId.Consortium ? "HELIX" : "CERES";
            _canvas.Rect( x, top, width, 20, Well );
            _canvas.FitText( project.Milestone, x + 5, top + 7, width * .55f, .91f, Label );
            string status = standing.Winner switch {
                null => $"{rival} ETA {TimeLeft( Math.Max( 1, standing.Deadline - fleet.Tick ), speed ):c}",
                FactionId.Sol => "WON / GRANT PAID",
                _ => standing.PlayerCompleted ? $"{rival} FIRST / DONE" : $"{rival} FIRST"
            };
            _canvas.FitText( status, x + width * .57f, top + 7, width * .42f, .9f, standing.Winner == FactionId.Sol ? SpaceDraw.Cyan : EnergyTint );
        }
    }

    private static readonly string[] ModuleLabels = ["WEAPON", "ARMOR", "SHIELD", "COMPUTER", "REACTOR", "DRIVE"];

    private void MerchantChoice( float x, float y, FleetSimulation fleet ) {
        if ( fleet.MerchantAgreement != MerchantDecision.Pending ) {
            _canvas.Text( fleet.MerchantAgreement == MerchantDecision.Trade ? "TRADE ROUTE ACTIVE / FREE MERCHANTS ALLIED"
                : "SURVEY DATA ACQUIRED / FREE MERCHANTS NEUTRAL", x + 11, y + 165, 1, SpaceDraw.Cyan );
            return;
        }
        // The choice itself waits in the decisions list under the flight plan, where it can be opened any time.
        _canvas.Text( "OPEN IT FROM DECISIONS, LEFT OF THE MAP", x + 11, y + 165, 1, EnergyTint );
    }

    internal static string IncidentTitle( FrontierEvent incident, FleetSimulation fleet ) => IncidentText( incident, fleet ).Title;
    private static (string Title, string First, string Second) IncidentText( FrontierEvent incident, FleetSimulation fleet ) => incident switch {
        FrontierEvent.Arrival => ("FRONTIER CHARTER", "SURVEY A MOON OR PLANET WITH YOUR SCOUT", "SEND A CONSTRUCTOR TO BUILD ON A DEPOSIT"),
        FrontierEvent.Prospect => ("ORE SIGNATURE CONFIRMED", "SELECT A CONSTRUCTOR AND INSPECT THE BODY", "PLACE AN EXTRACTION RIG"),
        FrontierEvent.Distress => ("THE FIRST PIRATES", "UNREGISTERED HULLS ARE TRACKING YOUR CARGO", "PROTECT EXTRACTION WITH ESCORTS OR PATROLS"),
        FrontierEvent.Raid => ($"{fleet.RaidingBand.Name} INBOUND", "RAIDERS ARE APPROACHING YOUR SITES", "OPEN A SHIPYARD TO ORDER ESCORTS"),
        FrontierEvent.Counterattack => ("RIVAL COMMAND CONTACT", "RAIL CORVETTES ARE APPROACHING", "RAIL SHOTS BYPASS SHIELDS"),
        FrontierEvent.MerchantOffer => ("MERCHANT OFFER", "A HAULER OFFERS TO SUPPLY THE NEW SETTLEMENT", "FUND A TRADE ROUTE OR BUY THEIR SURVEY DATA"),
        FrontierEvent.Secured => ("FIRST RAIDS REPELLED", "ANOTHER BAND WILL MOVE INTO THE EMPTY ROUTES", "BUILD A COLONY AND RESEARCH DEEP SKY ASTROMETRY"),
        FrontierEvent.Interdiction => ($"{fleet.RaidingBand.Name} RAIDING", "RAIDERS ARE BACK ON THE EXTRACTION ROUTE", "KEEP AN ESCORT AT YOUR HIGHEST YIELD SITE"),
        _ => throw new ArgumentOutOfRangeException( nameof(incident) )
    };

    private static HudHit HitCommand( Layout layout, Vector2 p, FleetSimulation fleet, CommandTab tab, int dispatch, ResearchBranch researchBranch, int ledger ) {
        if ( layout.Width >= 1110 ) {
            for ( int i = 0; i < TabNames.Length; ++i )
                if ( Contains( p, layout.Width - 94 - TabsWidth + TabOffset( i ), 19, TabWidths[i], 21 ) )
                    return Action( (CommandAction)((int)CommandAction.Economy + i) );
        } else if ( Contains( p, layout.Width - 172, 19, 83, 21 ) ) return Action( CommandAction.Toggle );
        if ( tab is CommandTab.Hidden or CommandTab.Fleet ) return default;
        var (x, y) = CommandOrigin( layout, tab );
        if ( !Contains( p, x, y, CommandWidth( layout, tab ), CommandHeight( layout, tab, fleet, researchBranch, ledger ) ) ) return default;
        for ( int i = 0; i < TabNames.Length; ++i )
            if ( Contains( p, x + 7 + TabOffset( i ), y + 8, TabWidths[i], 21 ) )
                return Action( (CommandAction)((int)CommandAction.Economy + i) );
        var relative = p - new Vector2( x, y );
        if ( tab == CommandTab.Economy ) return HitOverview( layout, relative, fleet, ledger );
        if ( tab == CommandTab.Research ) {
            for ( int i = 0; i < (int)ResearchBranch.Count; ++i )
                if ( Contains( relative, 10 + i % 4 * 82, 39 + i / 4 * 23, 79, 21 ) )
                    return new( HudAction.ResearchPage, i );
            if ( ResearchCatalog.Current.PageCount( researchBranch ) > 1 && Contains( relative, 254, 87, 85, 21 ) )
                return new( HudAction.ResearchPage, (int)ResearchCatalog.Current.NextPage( researchBranch ) );
            var topics = ResearchCatalog.Current.Topics( researchBranch );
            for ( int i = 0; i < topics.Length; ++i ) {
                var topic = topics[i];
                if ( Contains( relative, 270, 137 + i * 54, 64, 21 ) ) {
                    if ( fleet.ActiveResearch == topic ) return Action( CommandAction.PauseResearch );
                    if ( fleet.CanResearch( topic ) ) return new( HudAction.ResearchStart, (int)topic );
                }
                if ( Contains( relative, 10, 112 + i * 54, 330, 49 ) ) return new( HudAction.ResearchDetails, (int)topic );
            }
        }
        if ( tab == CommandTab.Orders ) {
            int row = 0;
            for ( int body = 1; body < fleet.Bodies.Length; ++body )
                if ( fleet.CanOpenYard( body ) && Contains( relative, 10, 77 + row++ * 21, 328, 21 ) ) return new( HudAction.OpenYard, body );
        }
        return tab switch {
            CommandTab.Events when Contains( relative, 10, 209, 74, 21 ) => Action( CommandAction.Earlier ),
            CommandTab.Events when Contains( relative, 265, 209, 74, 21 ) => Action( CommandAction.Later ),
            _ => new( HudAction.Panel )
        };

        static HudHit Action( CommandAction action ) => new( HudAction.Command, (int)action );
    }
}
