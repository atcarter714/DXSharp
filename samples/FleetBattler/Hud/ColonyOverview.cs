using System.Numerics;

namespace FleetBattler;

// The Overview tab: a card per stockpile with its store, weekly net and half-year trend, the selected
// stockpile's books line by line (every world's output, every upkeep and draw, and the week's net), charts of the store
// and of its weekly change, and a worlds page listing what each world makes. On a wide screen the panel spreads out so
// the books and the charts sit side by side.
internal sealed partial class FleetHud {
    internal const int WorldsView = (int)Stockpile.Count;
    private const float OverviewCardsTop = 74, OverviewCardHeight = 56, OverviewBodyTop = 138, LedgerRow = 13, OverviewChartHeight = 114;

    private readonly LedgerLine[] _ledgerLines = new LedgerLine[FleetSimulation.LedgerLimit];
    private readonly bool[] _ledgerUsed = new bool[FleetSimulation.LedgerLimit];
    private readonly char[] _ledgerText = new char[64];

    private static float CommandWidth( Layout layout, CommandTab tab ) =>
        tab == CommandTab.Economy ? Math.Clamp( layout.Width - 24, OfficeWidth, 680 ) : OfficeWidth;

    private static bool OverviewWide( float width ) => width >= 560;

    // Where everything on the overview sits, shared by drawing, hit testing and the panel's height. On a wide screen the
    // books, warnings and dock button fill the left column and the charts and rival standings the right; on a narrow one,
    // and on the worlds page, everything stacks.
    private readonly record struct OverviewLayout( float Width, int Cards, float CardWidth, float LedgerWidth, float ChartX, float ChartTop,
        int IncomeRows, int ExpenseRows, float FooterTop, float FooterWidth, float DeskTop, float DockTop, float RivalX, float RivalTop, float RivalWidth, float Height );

    private const float DeskHeight = 42;

    // The commodity desk sits under the books of a stockpile it can buy, wherever the programme has a desk.
    private static bool ShowsDesk( FleetSimulation fleet, int view ) =>
        view < WorldsView && fleet.FrontierProgression && fleet.Established && FleetSimulation.DeskBuys( (Stockpile)view ) &&
        (view != (int)Stockpile.Food || fleet.FoodActive);

    // The stockpiles the desk takes in payment for view, in order.
    private static int DeskSellers( FleetSimulation fleet, int view, Span<Stockpile> sellers ) {
        int count = 0;
        for ( var kind = Stockpile.Ore; kind < Stockpile.Count; ++kind )
            if ( (int)kind != view && (kind != Stockpile.Food || fleet.FoodActive) ) sellers[count++] = kind;
        return count;
    }

    private static OverviewLayout Overview( Layout layout, FleetSimulation fleet, int view ) {
        float width = CommandWidth( layout, CommandTab.Economy );
        bool books = view < WorldsView, columns = books && OverviewWide( width );
        int cards = (fleet.FoodActive ? 4 : 3) + 1;
        float cardWidth = (width - 22 - (cards - 1) * 6) / cards;
        float ledgerWidth = columns ? MathF.Floor( (width - 22) * .56f ) : width - 22;
        int notices = OverviewNotices( fleet, default );
        int rivals = fleet.RivalProjects.Length;
        float rivalHeight = rivals == 0 ? 0 : 17 + 23 * rivals;
        float dockHeight = fleet.Established ? 28 : 4;
        float deskHeight = ShowsDesk( fleet, view ) ? DeskHeight : 0;
        float headings = books ? 16 + 3 * LedgerRow + 4 : 16 + LedgerRow + 4;
        // Rows the screen has room for above the bottom bar, shared between income and expenses.
        float floor = layout.Bottom - 61 - 4;
        // On a short wide screen the standings move under the books when the charts leave them no room.
        bool rivalsLeft = columns && rivals > 0 && OverviewBodyTop + OverviewChartHeight + 6 + rivalHeight > floor;
        float room = floor - OverviewBodyTop - headings - 6 - 15 * notices - deskHeight - dockHeight;
        if ( !columns ) room -= (books ? OverviewChartHeight + 6 : 0) + (rivals > 0 ? rivalHeight + 6 : 0);
        else if ( rivalsLeft ) room -= rivalHeight + 6;
        int rowBudget = Math.Clamp( (int)(room / LedgerRow), 3, 18 );
        int incomeRows = 0, expenseRows = 0;
        if ( books ) {
            Span<LedgerLine> lines = stackalloc LedgerLine[FleetSimulation.LedgerLimit];
            int count = fleet.Ledger( (Stockpile)view, lines );
            for ( int i = 0; i < count; ++i )
                if ( Income( lines[i] ) ) ++incomeRows;
                else ++expenseRows;
            int incomeCap = Math.Max( 1, rowBudget / 2 ), expenseCap = Math.Max( 1, rowBudget - Math.Min( incomeRows, incomeCap ) );
            incomeCap = Math.Max( incomeCap, rowBudget - Math.Min( expenseRows, expenseCap ) );
            incomeRows = Math.Min( incomeRows, incomeCap );
            expenseRows = Math.Min( expenseRows, expenseCap );
        } else incomeRows = Math.Min( rowBudget, WorldCount( fleet ) );
        float ledgerHeight = headings + (books ? incomeRows + expenseRows : Math.Max( 1, incomeRows )) * LedgerRow;
        float ledgerBottom = OverviewBodyTop + ledgerHeight;
        float chartX = columns ? 11 + ledgerWidth + 12 : 11;
        float chartTop = columns ? OverviewBodyTop : ledgerBottom + 6;
        float chartBottom = books ? chartTop + OverviewChartHeight : ledgerBottom;
        bool rivalsRight = columns && !rivalsLeft;
        float rivalX = rivalsRight ? chartX : 11, rivalWidth = rivalsRight ? width - 11 - chartX : MathF.Min( OfficeWidth - 22, ledgerWidth );
        float rivalTop = (rivalsRight || !columns ? chartBottom : ledgerBottom) + 6, rivalBottom = rivals > 0 ? rivalTop + rivalHeight : rivalTop - 6;
        float footer = (rivalsRight ? ledgerBottom : rivalBottom) + 6;
        float desk = footer + 15 * notices, dock = desk + deskHeight;
        float height = MathF.Max( dock + dockHeight, (columns ? MathF.Max( chartBottom, rivalsRight ? rivalBottom : 0 ) : 0) + 4 );
        return new( width, cards, cardWidth, books ? ledgerWidth : width - 22, chartX, chartTop, incomeRows, expenseRows,
            footer, columns ? ledgerWidth : width - 22, desk, dock, rivalX, rivalTop, rivalWidth, height );
    }

    // The overview's height in HUD units on a width by height screen, for the qualification tests.
    internal static float OverviewHeight( int width, int height, FleetSimulation fleet, int view ) {
        float scale = HudCanvas.ScaleFor( width, height );
        return Overview( new( width / scale, height / scale ), fleet, view ).Height;
    }

    internal static bool Income( LedgerLine line ) => line.Amount > 0 && line.Source != LedgerSource.Savings;

    private static int WorldCount( FleetSimulation fleet ) {
        int count = 0;
        for ( int body = 1; body < fleet.Bodies.Length; ++body )
            if ( ListsWorld( fleet, body ) ) ++count;
        return count;
    }

    private static bool ListsWorld( FleetSimulation fleet, int body ) =>
        (fleet.Established && body == FleetSimulation.Homeworld) || fleet.SuppliesHome( body );

    private FleetSimulation? _eraGoalFleet;
    private int _eraGoalTick = -1;
    private string? _eraGoal;

    // "NEXT / BELT RESEARCH OPENS WITH 2 MORE SURVEYS" for the first era still shut, or null once every era is open or
    // the campaign does not gate research by era. Worked out again only when the clock has moved.
    internal string? NextEraGoal( FleetSimulation fleet ) {
        if ( !fleet.FrontierProgression ) return null;
        if ( fleet == _eraGoalFleet && fleet.Tick == _eraGoalTick ) return _eraGoal;
        _eraGoalFleet = fleet;
        _eraGoalTick = fleet.Tick;
        _eraGoal = null;
        for ( var era = ResearchEra.Cislunar; era < ResearchEra.Count; ++era ) {
            if ( fleet.EraLock( era ) is not { } lockText ) continue;
            _eraGoal = $"NEXT / {ResearchDesk.EraLabels[(int)era]} RESEARCH {lockText}";
            break;
        }
        return _eraGoal;
    }

    private void ColonyOverview( Layout layout, float x, float y, FleetSimulation fleet, float speed, int view ) {
        var plan = Overview( layout, fleet, view );
        Span<char> text = stackalloc char[64];
        int length;
        _canvas.FitText( $"{fleet.SystemName} / OVERVIEW", x + 11, y + 42, plan.Width - 22, 1.25f, White );
        int cycle = Pacing.Table.ProductionCycleTicks;
        if ( fleet.FrontierProgression )
            text.TryWrite( $"WEEKLY FIGURES / NEXT SETTLEMENT IN {TimeLeft( cycle - fleet.Tick % cycle, speed )}", out length );
        else text.TryWrite( $"FIGURES PER INCOME CYCLE", out length );
        // The next era of research and what still stands before it sits at the right of the same line, so the
        // campaign's next goal is always one glance from the ledgers.
        float line = plan.Width - 22;
        // A panel too narrow to show it whole at three-quarter size leaves it out rather than cut it.
        if ( NextEraGoal( fleet ) is { } goal ) {
            float room = line - 12 - _canvas.TextWidth( length, 1 );
            float width = MathF.Min( room, _canvas.TextWidth( goal.Length, 1 ) );
            if ( width > 0 && _canvas.TextWidth( goal.Length, _canvas.Fitted( goal.Length, width, 1 ) ) <= width + .5f ) {
                _canvas.FitText( goal, x + 11 + line - width, y + 60, width, 1, White );
                line -= width + 12;
            }
        }
        _canvas.FitText( text[..length], x + 11, y + 60, line, 1, Label );

        for ( int card = 0; card < plan.Cards; ++card ) {
            int kind = card == plan.Cards - 1 ? WorldsView : card;
            OverviewCard( fleet, kind, x + 11 + card * (plan.CardWidth + 6), y + OverviewCardsTop, plan.CardWidth, kind == view );
        }

        if ( view == WorldsView ) WorldTable( fleet, x + 11, y + OverviewBodyTop, plan );
        else {
            var kind = (Stockpile)view;
            LedgerTable( fleet, kind, x + 11, y + OverviewBodyTop, plan );
            StockCharts( fleet, kind, x + plan.ChartX, y + plan.ChartTop, plan.Width - 11 - plan.ChartX, speed );
        }
        if ( !fleet.RivalProjects.IsEmpty ) DrawRivalStandings( fleet, x + plan.RivalX, y + plan.RivalTop, speed, plan.RivalWidth );

        OverviewNotices( fleet, (this, x + 11, y + plan.FooterTop, plan.FooterWidth, speed) );
        if ( ShowsDesk( fleet, view ) ) CommodityDesk( fleet, view, x + 11, y + plan.DeskTop, plan.FooterWidth );
        if ( fleet.Established ) IconButton( x + 10, y + plan.DockTop + 3, MathF.Min( 328, plan.FooterWidth + 1 ), HudIcon.Yard, "OPEN EARTH CIVILIAN DOCK", true );
    }

    // Earth's commodity desk under the books: what a lot of each other stockpile buys of this one, at a loss.
    private void CommodityDesk( FleetSimulation fleet, int view, float x, float y, float width ) {
        var buy = (Stockpile)view;
        int pressure = fleet.DeskPressure( buy );
        _canvas.FitText( pressure > 0 ? $"COMMODITY DESK / BUY {FleetSimulation.DeskName( buy )} / DEMAND +{pressure}%"
            : $"COMMODITY DESK / BUY {FleetSimulation.DeskName( buy )} / ROTATE WHAT YOU SELL", x, y + 2, width, .95f, Label );
        Span<Stockpile> sellers = stackalloc Stockpile[(int)Stockpile.Count];
        int count = DeskSellers( fleet, view, sellers );
        float button = (width + 4) / count - 4;
        int lot = FleetSimulation.Economy.Desk.Lot;
        for ( int i = 0; i < count; ++i ) {
            var sell = sellers[i];
            string text = $"{lot} {FleetSimulation.DeskName( sell )} > +{fleet.DeskYield( sell, buy )}";
            Button( x - 1 + i * (button + 4), y + 16, button, text, fleet.DeskBlock( sell, buy ) is null );
        }
    }

    // The warnings and standing arrangements under the books; with no canvas, only counts them.
    private static int OverviewNotices( FleetSimulation fleet, (FleetHud Hud, float X, float Y, float Width, float Speed) draw ) {
        int count = 0;
        if ( !fleet.Established && !fleet.ExpeditionArrived ) Note( "NO SOL PRESENCE IN THIS SYSTEM", Label );
        if ( fleet.PowerShortage ) {
            Note( "BROWNOUT / NAVAL BUILDS PAUSED / RESEARCH SLOWED", SpaceDraw.Amber );
            Note( fleet.BrownoutRemedy( ), SpaceDraw.Amber );
        }
        if ( fleet.OreShortage ) Note( "ORE STORES EMPTY / SPARE PARTS FOR THE FLEET AND OUTPOSTS RUN SHORT", SpaceDraw.Amber );
        if ( fleet.PiracyCycles > 0 ) Note( $"PIRACY TOTAL / -{fleet.PirateOreLost} ORE / -{fleet.PirateEnergyLost} ENERGY", OreTint );
        if ( fleet.MerchantAgreement == MerchantDecision.Trade && (fleet.Established || fleet.ExpeditionArrived) && draw.Hud is { } hud )
            Note( $"TRADE / 5 ENERGY FOR 12 ORE EVERY {hud.TimeLeft( Pacing.Table.EconomyCycleTicks * 5, draw.Speed )}", EnergyTint );
        else if ( fleet.MerchantAgreement == MerchantDecision.Trade && (fleet.Established || fleet.ExpeditionArrived) ) Note( "", EnergyTint );
        return count;

        void Note( string line, Vector4 tint ) {
            draw.Hud?._canvas.FitText( line, draw.X, draw.Y + 15 * count, draw.Width, .95f, tint );
            ++count;
        }
    }

    private static (HudIcon Icon, Vector4 Tint, string Name) StockStyle( int kind ) => kind switch {
        (int)Stockpile.Ore => (HudIcon.Ore, OreTint, "ORE"),
        (int)Stockpile.Energy => (HudIcon.Energy, EnergyTint, "ENERGY"),
        (int)Stockpile.Science => (HudIcon.Science, ScienceTint, "SCIENCE"),
        (int)Stockpile.Food => (HudIcon.Food, FoodTint, "FOOD"),
        _ => (HudIcon.Colony, SpaceDraw.Cyan, "WORLDS")
    };

    private static decimal LedgerNet( FleetSimulation fleet, Stockpile kind ) {
        Span<LedgerLine> lines = stackalloc LedgerLine[FleetSimulation.LedgerLimit];
        int count = fleet.Ledger( kind, lines );
        decimal net = 0;
        for ( int i = 0; i < count; ++i ) net += lines[i].Amount;
        return net;
    }

    private void OverviewCard( FleetSimulation fleet, int kind, float x, float y, float width, bool selected ) {
        var (icon, tint, name) = StockStyle( kind );
        _canvas.Rect( x, y, width, OverviewCardHeight, selected ? Active : Well );
        if ( selected ) _canvas.Rect( x, y, width, 2, tint, 3 );
        Icon( icon, x + 6, y + 7, 10, tint );
        _canvas.FitText( name, x + 20, y + 8, width - 26, 1, selected ? White : Label );
        Span<char> text = stackalloc char[32];
        int length;
        if ( kind == WorldsView ) {
            int worlds = WorldCount( fleet ), structures = 0, people = fleet.Colonists;
            for ( int body = 1; body < fleet.Bodies.Length; ++body )
                foreach ( var facility in FleetSimulation.Facilities )
                    if ( ListsWorld( fleet, body ) && fleet.SiteRemaining( body, facility ) == 0 ) ++structures;
            text.TryWrite( $"{worlds} WORLDS", out length );
            _canvas.FitText( text[..length], x + 6, y + 22, width - 12, 1, White );
            text.TryWrite( $"{structures} STRUCTURES", out length );
            _canvas.FitText( text[..length], x + 6, y + 34, width - 12, .9f, Label );
            text.TryWrite( $"{people} COLONISTS", out length );
            _canvas.FitText( text[..length], x + 6, y + 45, width - 12, .9f, PopulationTint );
            return;
        }
        var stock = (Stockpile)kind;
        int held = fleet.StockOf( stock ), cap = Math.Max( 1, fleet.CapacityOf( stock ) );
        text.TryWrite( $"{held}/{cap}", out length );
        _canvas.FitText( text[..length], x + 6, y + 21, width - 12, 1, White );
        _canvas.Rect( x + 6, y + 31, width - 12, 3, Panel );
        _canvas.Rect( x + 6, y + 31, (width - 12) * Math.Clamp( (float)held / cap, 0, 1 ), 3, tint, 3 );
        decimal net = LedgerNet( fleet, stock );
        float spark = MathF.Min( 64, width * .42f );
        text.TryWrite( $"{net:+0.#;-0.#;0}/WK", out length );
        _canvas.FitText( text[..length], x + 6, y + 41, width - 16 - spark, .95f, net > 0 ? SpaceDraw.Cyan : net < 0 ? SpaceDraw.Amber : Label );
        // The store over the recorded weeks, as a strip of bars against the cap.
        var history = fleet.History;
        float barWidth = spark / EconomyHistory.Weeks;
        for ( int week = 0; week < history.Count; ++week ) {
            float height = 12 * Math.Clamp( (float)history.Stock( stock, week ) / cap, 0, 1 );
            float left = x + width - 6 - spark + (EconomyHistory.Weeks - history.Count + week) * barWidth;
            _canvas.Rect( left, y + 50 - MathF.Max( 1, height ), MathF.Max( 1, barWidth - .5f ), MathF.Max( 1, height ), tint * new Vector4( 1, 1, 1, .8f ), 3 );
        }
    }

    // One line's caption: the world and structure, or what the draw is for.
    private static int LedgerCaption( FleetSimulation fleet, Stockpile kind, LedgerLine line, Span<char> text ) {
        int length;
        string body = line.Body > 0 ? fleet.BodyName( line.Body ) : "";
        switch ( line.Source ) {
            case LedgerSource.World when kind == Stockpile.Food: text.TryWrite( $"{body} / FARMS", out length ); break;
            case LedgerSource.World: text.TryWrite( $"{body} / {SiteName( line.Facility!.Value )}", out length ); break;
            case LedgerSource.HomeworldGrid: text.TryWrite( $"{body} GRID / STARTING SHARE", out length ); break;
            case LedgerSource.EarthSurplus: text.TryWrite( $"{body} SURPLUS EXPORTS", out length ); break;
            case LedgerSource.Charter: text.TryWrite( $"POWER CHARTER", out length ); break;
            case LedgerSource.BeltMining: text.TryWrite( $"BELT PROSPECTORS", out length ); break;
            case LedgerSource.Royalty: text.TryWrite( $"EXTRACTION ROYALTY", out length ); break;
            case LedgerSource.Structures when line.Facility is null: text.TryWrite( $"STRUCTURE UPKEEP", out length ); break;
            case LedgerSource.Structures: text.TryWrite( $"{SiteName( line.Facility!.Value )} x{line.Count}", out length ); break;
            case LedgerSource.Fleet: text.TryWrite( $"WARSHIPS / NAVAL WEIGHT {line.Count}", out length ); break;
            case LedgerSource.Research: text.TryWrite( $"RUNNING RESEARCH PROJECT", out length ); break;
            case LedgerSource.Construction: text.TryWrite( $"CONSTRUCTION AND HULLS IN WORK", out length ); break;
            case LedgerSource.Farms: text.TryWrite( $"GROW LIGHTS AND BIOREACTORS", out length ); break;
            case LedgerSource.Savings: text.TryWrite( $"LOGISTICS SAVINGS", out length ); break;
            case LedgerSource.FleetParts: text.TryWrite( $"FLEET SPARE PARTS / WEIGHT {line.Count}", out length ); break;
            case LedgerSource.SiteParts: text.TryWrite( $"OFF-WORLD SITE PARTS", out length ); break;
            case LedgerSource.Funding: text.TryWrite( $"PROJECT FUNDING", out length ); break;
            case LedgerSource.ReserveMatch: text.TryWrite( $"RESERVES MATCHED TO FUNDING", out length ); break;
            case LedgerSource.Burn: text.TryWrite( $"RESERVES BURNED INTO RESEARCH", out length ); break;
            case LedgerSource.Rations when line.Body == FleetSimulation.Homeworld && fleet.HomeworldExports( line.Body ):
                text.TryWrite( $"{body} CREW RATIONS", out length ); break;
            case LedgerSource.Rations: text.TryWrite( $"{body} / {line.Count} COLONISTS", out length ); break;
            case LedgerSource.Overflow: text.TryWrite( $"STORE FULL / LOST", out length ); break;
            case LedgerSource.Settlers: text.TryWrite( $"{body} / {line.Count} SETTLERS", out length ); break;
            default: length = 0; break;
        }
        return length;
    }

    private void LedgerTable( FleetSimulation fleet, Stockpile kind, float x, float y, OverviewLayout plan ) {
        var (_, tint, name) = StockStyle( (int)kind );
        float width = plan.LedgerWidth;
        var text = _ledgerText;
        int length;
        text.AsSpan( ).TryWrite( $"{name} / INCOME AND EXPENSES PER WEEK", out length );
        _canvas.FitText( text.AsSpan( 0, length ), x, y, width, 1.05f, White );
        var lines = _ledgerLines;
        int count = fleet.Ledger( kind, lines );
        decimal largest = 0.01m, net = 0;
        for ( int i = 0; i < count; ++i ) {
            largest = Math.Max( largest, Math.Abs( lines[i].Amount ) );
            net += lines[i].Amount;
        }
        float row = y + 16;
        Section( true, plan.IncomeRows, "INCOME" );
        Section( false, plan.ExpenseRows, "EXPENSES" );
        _canvas.Rect( x, row + 1, width, 1, Label * new Vector4( 1, 1, 1, .5f ) );
        _canvas.Text( "NET / WEEK", x + 4, row + 4, 1, White );
        Amount( net, row + 4, net > 0 ? SpaceDraw.Cyan : net < 0 ? SpaceDraw.Amber : Label, 1 );

        void Section( bool income, int shown, string title ) {
            int total = 0;
            for ( int i = 0; i < count; ++i ) if ( Income( lines[i] ) == income ) ++total;
            _canvas.Text( title, x, row, .9f, Label );
            row += LedgerRow;
            if ( total == 0 ) {
                _canvas.Text( "NONE", x + 4, row, .9f, Disabled );
                if ( shown == 0 ) return;
            }
            // Largest first, so the lines that matter stay when the rest fold into one.
            var used = _ledgerUsed;
            Array.Clear( used );
            for ( int n = 0; n < shown; ++n ) {
                int pick = -1;
                for ( int i = 0; i < count; ++i )
                    if ( !used[i] && Income( lines[i] ) == income && (pick < 0 || Math.Abs( lines[i].Amount ) > Math.Abs( lines[pick].Amount )) ) pick = i;
                if ( pick < 0 ) break;
                used[pick] = true;
                bool last = n == shown - 1 && total > shown;
                decimal amount = lines[pick].Amount;
                if ( last ) {
                    amount = 0;
                    for ( int i = 0; i < count; ++i ) if ( !used[i] && Income( lines[i] ) == income ) amount += lines[i].Amount;
                    amount += lines[pick].Amount;
                    text.AsSpan( ).TryWrite( $"{total - shown + 1} MORE", out length );
                } else length = LedgerCaption( fleet, kind, lines[pick], text );
                _canvas.FitText( text.AsSpan( 0, length ), x + 4, row, width - 64, .92f, Label );
                Amount( amount, row, amount > 0 ? tint : SpaceDraw.Amber, .92f );
                _canvas.Rect( x + 4, row + 9, (width - 68) * (float)Math.Min( 1, Math.Abs( amount ) / largest ), 2, (amount > 0 ? tint : SpaceDraw.Amber) * new Vector4( 1, 1, 1, .55f ), 3 );
                row += LedgerRow;
            }
        }

        void Amount( decimal amount, float top, Vector4 color, float size ) {
            Span<char> figure = stackalloc char[16];
            figure.TryWrite( $"{amount:+0.##;-0.##;0}", out int n );
            _canvas.Text( figure[..n], x + width - _canvas.TextWidth( n, size ), top, size, color );
        }
    }

    private void StockCharts( FleetSimulation fleet, Stockpile kind, float x, float y, float width, float speed ) {
        var (_, tint, _) = StockStyle( (int)kind );
        var history = fleet.History;
        int cap = Math.Max( 1, fleet.CapacityOf( kind ) );
        Span<char> text = stackalloc char[48];
        int length;
        text.TryWrite( $"STOCKPILE / LAST {EconomyHistory.Weeks} WEEKS", out length );
        _canvas.FitText( text[..length], x, y, width - 60, 1.05f, White );
        text.TryWrite( $"CAP {cap}", out length );
        _canvas.Text( text[..length], x + width - _canvas.TextWidth( length, .9f ), y + 1, .9f, Label );
        float top = y + 14, height = 44, slot = width / EconomyHistory.Weeks;
        _canvas.Rect( x, top, width, height, Well );
        _canvas.Rect( x, top, width, 1, Label * new Vector4( 1, 1, 1, .45f ), 3 );
        for ( int week = 0; week < history.Count; ++week ) {
            float bar = (height - 2) * Math.Clamp( (float)history.Stock( kind, week ) / cap, 0, 1 );
            float left = x + (EconomyHistory.Weeks - history.Count + week) * slot;
            _canvas.Rect( left + .5f, top + height - MathF.Max( 1, bar ), MathF.Max( 1, slot - 1 ), MathF.Max( 1, bar ), tint * new Vector4( 1, 1, 1, .85f ), 3 );
        }
        if ( history.Count == 0 ) {
            int cycle = Pacing.Table.ProductionCycleTicks;
            text.TryWrite( $"FIRST WEEK CLOSES IN {TimeLeft( cycle - fleet.Tick % cycle, speed )}", out length );
            _canvas.FitText( text[..length], x + 6, top + height / 2 - 3, width - 12, .9f, Label );
        }

        float netTop = top + height + 8;
        _canvas.Text( "NET CHANGE PER WEEK", x, netTop, 1.05f, White );
        float chart = netTop + 14, chartHeight = 34, middle = chart + chartHeight / 2;
        _canvas.Rect( x, chart, width, chartHeight, Well );
        _canvas.Rect( x, middle, width, 1, Label * new Vector4( 1, 1, 1, .45f ), 3 );
        int largest = 1;
        for ( int week = 0; week < history.Count; ++week ) largest = Math.Max( largest, Math.Abs( history.Net( kind, week ) ) );
        for ( int week = 0; week < history.Count; ++week ) {
            int change = history.Net( kind, week );
            if ( change == 0 ) continue;
            float bar = (chartHeight / 2 - 2) * Math.Abs( change ) / largest;
            float left = x + (EconomyHistory.Weeks - history.Count + week) * slot;
            _canvas.Rect( left + .5f, change > 0 ? middle - bar : middle + 1, MathF.Max( 1, slot - 1 ), MathF.Max( 1, bar ), change > 0 ? SpaceDraw.Cyan : SpaceDraw.Amber, 3 );
        }
        text.TryWrite( $"+{largest}", out length );
        _canvas.Text( text[..length], x + width - _canvas.TextWidth( length, .8f ) - 2, chart + 2, .8f, Label );
    }

    // Each world the faction works, with its people, structures and what it makes in a week.
    private void WorldTable( FleetSimulation fleet, float x, float y, OverviewLayout plan ) {
        float width = plan.LedgerWidth;
        _canvas.Text( "WORLDS / OUTPUT PER WEEK", x, y, 1.05f, White );
        float row = y + 16;
        float[] columns = [width - 236, width - 190, width - 144, width - 98, width - 52];
        string[] heads = ["PEOPLE", "ORE", "POWER", "SCI", "FOOD"];
        _canvas.Text( "WORLD", x, row, .9f, Label );
        for ( int i = 0; i < heads.Length; ++i ) _canvas.Text( heads[i], x + columns[i], row, .85f, Label );
        row += LedgerRow;
        Span<char> text = stackalloc char[40];
        int length, shown = 0;
        for ( int body = 1; body < fleet.Bodies.Length && shown < plan.IncomeRows; ++body ) {
            if ( !ListsWorld( fleet, body ) ) continue;
            int structures = 0;
            foreach ( var facility in FleetSimulation.Facilities )
                if ( fleet.SiteRemaining( body, facility ) == 0 ) ++structures;
            if ( shown % 2 == 0 ) _canvas.Rect( x, row - 2, width, LedgerRow, Well );
            text.TryWrite( $"{fleet.BodyName( body )} / {structures} SITES", out length );
            _canvas.FitText( text[..length], x + 3, row, columns[0] - 8, .92f, White );
            var output = fleet.OutputAt( body );
            bool home = fleet.HomeworldExports( body );
            Cell( 0, home ? "EARTH" : fleet.Colony( body ).Population.ToString( ), PopulationTint );
            Cell( 1, Rate( fleet.ProductionRate( output.Ore ) ), OreTint );
            Cell( 2, Rate( fleet.ProductionRate( output.Energy ) ), EnergyTint );
            Cell( 3, Rate( fleet.ProductionRate( output.Science ) ), ScienceTint );
            int food = fleet.FoodActive && fleet.FoodAccount( body ) ? fleet.FoodProduction( body ) - fleet.FoodDemand( body ) : 0;
            Cell( 4, food == 0 ? "-" : food.ToString( "+0;-0" ), food < 0 ? SpaceDraw.Amber : FoodTint );
            row += LedgerRow;
            ++shown;
        }
        if ( shown == 0 ) _canvas.Text( "NO WORLDS WORKED YET", x + 3, row, .92f, Disabled );

        void Cell( int column, string value, Vector4 tint ) =>
            _canvas.FitText( value, x + columns[column], row, 44, .92f, value == "-" ? Disabled : tint );

        static string Rate( decimal rate ) => rate == 0 ? "-" : rate.ToString( "0.#" );
    }

    private static HudHit HitOverview( Layout layout, Vector2 relative, FleetSimulation fleet, int view ) {
        var plan = Overview( layout, fleet, view );
        for ( int card = 0; card < plan.Cards; ++card )
            if ( Contains( relative, 11 + card * (plan.CardWidth + 6), OverviewCardsTop, plan.CardWidth, OverviewCardHeight ) )
                return new( HudAction.LedgerView, card == plan.Cards - 1 ? WorldsView : card );
        if ( ShowsDesk( fleet, view ) && relative.Y >= plan.DeskTop + 16 && relative.Y < plan.DeskTop + 37 &&
             relative.X >= 10 && relative.X < 10 + plan.FooterWidth + 4 ) {
            Span<Stockpile> sellers = stackalloc Stockpile[(int)Stockpile.Count];
            int count = DeskSellers( fleet, view, sellers );
            int slot = Math.Clamp( (int)((relative.X - 10) / ((plan.FooterWidth + 4) / count)), 0, count - 1 );
            return new( HudAction.DeskTrade, (int)sellers[slot] * (int)Stockpile.Count + view );
        }
        if ( fleet.Established && Contains( relative, 10, plan.DockTop + 3, MathF.Min( 328, plan.FooterWidth + 1 ), 21 ) )
            return new( HudAction.OpenYard, FleetSimulation.Homeworld );
        return new( HudAction.Panel );
    }
}
