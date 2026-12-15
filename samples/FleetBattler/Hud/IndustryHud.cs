using System.Numerics;

namespace FleetBattler;

internal enum HudIcon { Ore, Energy, Science, Colony, Design, Orders, Log, Merge, Split, Yard, Build, Repair, Retreat, Health, Ship, Chart, Route, Signal, Rally, Launch, Crew, Play, Pause, Flyby, Target, Link, Food, Population }

internal sealed partial class FleetHud {
    private static readonly Vector4 OreTint = new( 0.92f, 0.68f, 0.44f, 1 );
    private static readonly Vector4 EnergyTint = new( 0.99f, 0.84f, 0.36f, 1 );
    private static readonly Vector4 ScienceTint = new( 0.48f, 0.85f, 1, 1 );
    private static readonly Vector4 FoodTint = new( 0.58f, 0.9f, 0.46f, 1 );
    private static readonly Vector4 PopulationTint = new( 0.86f, 0.8f, 0.98f, 1 );
    private static readonly Vector4 HungryTint = new( 1, 0.34f, 0.3f, 1 );
    private static readonly HudIcon[] BranchIcons = [HudIcon.Yard, HudIcon.Flyby, HudIcon.Signal, HudIcon.Ship, HudIcon.Build, HudIcon.Rally, HudIcon.Signal];

    private void Icon( HudIcon icon, float x, float y, float size, Vector4 tint ) =>
        _canvas.Sprite( HudSprites.For( icon ), x, y, size, tint );

    private void Icon( HudSprite sprite, float x, float y, float size, Vector4 tint ) => _canvas.Sprite( sprite, x, y, size, tint );

    // A structure's icon in the colour of what it does.
    private void SiteIcon( PlanetFacility facility, float x, float y, float size, bool lit = true ) =>
        _canvas.Sprite( HudSprites.For( facility ), x, y, size, lit ? RoleTint( HudSprites.Role( facility ) ) : Disabled );

    private static Vector4 RoleTint( SiteRole role ) => role switch {
        SiteRole.Ore => OreTint, SiteRole.Energy => EnergyTint, SiteRole.Science => ScienceTint, SiteRole.Food => FoodTint,
        SiteRole.People => PopulationTint, SiteRole.Defense => HostileTint, _ => SpaceDraw.Cyan
    };

    // compact draws a smaller icon so a longer label fits a narrow button.
    private void IconButton( float x, float y, float width, HudIcon icon, ReadOnlySpan<char> title, bool enabled, bool active = false, bool compact = false ) {
        _canvas.Rect( x, y, width, 21, active ? Active : Well );
        Vector4 tint = active ? White : enabled ? SpaceDraw.Cyan : Disabled;
        Icon( icon, x + 3, y + (compact ? 6 : 5), compact ? 9 : 11, tint );
        float text = compact ? 14 : 18;
        _canvas.FitText( title, x + text, y + 7, width - text - 2, 1, tint );
    }

    // Food and population sit at the top bar's end when colonies eat: food turns amber while a colony is under a food
    // warning and red while one goes hungry.
    private void Wallet( FleetSimulation fleet, float x, float y, bool income = false, bool food = false ) {
        // Campaign blockade assessments have a separate cadence from weekly production.
        int blockadeOre = fleet.FrontierProgression ? 0 : fleet.BlockadeOrePerCycle;
        int blockadeEnergy = fleet.FrontierProgression ? 0 : fleet.BlockadeEnergyPerCycle;
        Resource( HudIcon.Ore, fleet.Ore, fleet.ProductionRate( fleet.OreIncome - fleet.OreUpkeep - blockadeOre ), fleet.OreShortage ? SpaceDraw.Amber : OreTint, x );
        Resource( HudIcon.Energy, fleet.Energy, fleet.ProductionRate( fleet.EnergyIncome - fleet.EnergyUpkeep - blockadeEnergy ),
            fleet.PowerShortage ? SpaceDraw.Amber : EnergyTint, x + (income ? 98 : 55) );
        Resource( HudIcon.Science, fleet.Science, fleet.ProductionRate( fleet.ScienceIncome ), ScienceTint, x + (income ? 196 : 110) );
        if ( food && fleet.FoodActive ) {
            var foodTint = fleet.HungryColonies > 0 || fleet.CrewsHungry ? HungryTint : fleet.WarnedColonies > 0 ? SpaceDraw.Amber : FoodTint;
            Resource( HudIcon.Food, fleet.FoodHeld, fleet.FoodNet, foodTint, x + (income ? 294 : 165) );
            if ( fleet.CrewsActive ) {
                // Crews at work out of every hand the system has: amber while a structure runs uncrewed, red while
                // Earth's crews go hungry.
                float left = x + (income ? 392 : 220);
                var crewTint = fleet.CrewsHungry ? HungryTint : fleet.UncrewedStructures > 0 ? SpaceDraw.Amber : PopulationTint;
                Icon( HudIcon.Population, left, y, 10, crewTint );
                Span<char> crews = stackalloc char[24];
                int written;
                if ( income && fleet.UncrewedStructures > 0 )
                    crews.TryWrite( $"{fleet.CrewWorking}/{fleet.CrewAvailable}  {fleet.UncrewedStructures} IDLE", out written );
                else crews.TryWrite( $"{fleet.CrewWorking}/{fleet.CrewAvailable}", out written );
                _canvas.Text( crews[..written], left + 14, y + 1, 1, crewTint );
            } else Resource( HudIcon.Population, fleet.Colonists, 0, PopulationTint, x + (income ? 392 : 220) );
        }

        void Resource( HudIcon icon, int balance, decimal rate, Vector4 tint, float left ) {
            Icon( icon, left, y, 10, tint );
            Span<char> line = stackalloc char[18];
            int length;
            if ( income ) line.TryWrite( $"{balance}  {rate:+0.##;-0.##;0}", out length );
            else line.TryWrite( $"{balance}", out length );
            _canvas.Text( line[..length], left + 14, y + 1, 1, tint );
        }
    }

    private const float YardWidth = 422, YardTop = 61, YardHeight = 333;
    private const int YardPageSize = 5;
    private static int YardPages( int hulls ) => Math.Max( 1, (hulls + YardPageSize - 1) / YardPageSize );
    private static float YardLeft( Layout layout ) => (layout.Width - YardWidth) / 2;

    private void DrawShipyard( Layout layout, FleetSimulation fleet, int body, float speed, int page, bool military ) {
        float x = YardLeft( layout ), y = YardTop;
        _canvas.Overlay = 2;
        PanelAt( x, y, YardWidth, YardHeight, EnergyTint );
        Icon( HudIcon.Yard, x + 11, y + 10, 16, EnergyTint );
        _canvas.Text( fleet.YardAt( body ) == 0 ? "ORBITAL SHIPYARD" : "CIVILIAN DOCK", x + 35, y + 10, 1.45f, White );
        _canvas.Text( fleet.BodyName( body ), x + 35, y + 32, 1, Label );
        Button( x + 390, y + 8, 22, "X", true );
        Wallet( fleet, x + 216, y + 31 );
        _canvas.Rect( x + 220, y + 59, 1, 163, Well );
        // Civilian and military hulls sit on separate tabs; a civilian dock can still show the warships it cannot build.
        Button( x + 10, y + 55, 99, "CIVILIAN", true, !military );
        Button( x + 113, y + 55, 99, "MILITARY", true, military );
        _canvas.Text( "BUILD QUEUE", x + 233, y + 60, 1.15f, White );

        Span<char> label = stackalloc char[44];
        int length;
        Span<HullBlueprint> hulls = stackalloc HullBlueprint[(int)HullBlueprint.Count];
        int hullCount = FleetSimulation.YardHulls( military, hulls );
        int pages = YardPages( hullCount );
        page = Math.Clamp( page, 0, pages - 1 );
        int start = page * YardPageSize;
        for ( int i = 0; i < YardPageSize && start + i < hullCount; ++i ) {
            var blueprint = hulls[start + i];
            var hull = fleet.Hull( blueprint );
            float row = y + 80 + i * 45;
            _canvas.Rect( x + 10, row, 202, 41, Well );
            Art( HullArt( hull.Role ), x + 11, row + 2, 34, 33 );
            _canvas.Text( hull.Name, x + 50, row + 5, 1, White );
            string? block = fleet.ShipOrderBlock( body, blueprint );
            Cost( hull.Cost, x + 50, row + 17 );
            if ( block is null ) label.TryWrite( $"{TimeLeft( hull.Duration, speed )}", out length );
            else length = CopyStatus( block, label );
            _canvas.Text( label[..length], x + 50, row + 29, 1, block is null ? Label : Disabled );
            if ( block is null ) Button( x + 170, row + 13, 37, "ADD", true );
        }

        var orders = fleet.YardQueue( body );
        for ( int i = 0; i < FleetSimulation.YardQueueLimit; ++i ) {
            float row = y + 80 + i * 33;
            _canvas.Rect( x + 232, row, 179, 30, i == 0 && !orders.IsEmpty ? Active : Well );
            if ( i >= orders.Length ) {
                _canvas.Text( i == 0 ? "IDLE" : "OPEN", x + 240, row + 8, 1, Label );
                continue;
            }
            var order = orders[i];
            _canvas.FitText( fleet.Hull( order.Hull ).Name, x + 239, row + 4, 139, 1, White );
            int remaining = fleet.ShipRemaining( body );
            string? pause = i == 0 ? fleet.YardPauseReason( body ) : null;
            if ( pause is not null ) length = CopyStatus( pause, label );
            else if ( i == 0 ) label.TryWrite( $"BUILDING / {TimeLeft( remaining, speed )}", out length );
            else length = CopyStatus( "WAITING", label );
            _canvas.FitText( label[..length], x + 239, row + 15, 139, .95f, pause is null ? Label : EnergyTint );
            if ( i == 0 ) Progress( new( x + 239, row + 25 ), 128, 1f - (float)remaining / order.Duration, EnergyTint );
            Button( x + 386, row + 4, 20, "X", true );
        }
        Button( x + 10, y + 304, 24, "-", page > 0 );
        Button( x + 186, y + 304, 24, "+", page + 1 < pages );
        _canvas.Text( military ? $"WARSHIPS {page + 1}/{pages}" : $"CIVILIAN HULLS {page + 1}/{pages}", x + 42, y + 311, 1, Label );
        _canvas.Overlay = 0;
    }

    private static HudHit HitShipyard( Layout layout, Vector2 p, FleetSimulation fleet, int body, int page, bool military ) {
        float x = YardLeft( layout ), y = YardTop;
        if ( !Contains( p, x, y, YardWidth, YardHeight ) ) return default;
        if ( Contains( p, x + 390, y + 8, 22, 21 ) ) return new( HudAction.CloseYard );
        if ( Contains( p, x + 10, y + 55, 99, 21 ) ) return new( HudAction.YardTab, 0 );
        if ( Contains( p, x + 113, y + 55, 99, 21 ) ) return new( HudAction.YardTab, 1 );
        Span<HullBlueprint> hulls = stackalloc HullBlueprint[(int)HullBlueprint.Count];
        int hullCount = FleetSimulation.YardHulls( military, hulls );
        int pages = YardPages( hullCount );
        page = Math.Clamp( page, 0, pages - 1 );
        if ( page > 0 && Contains( p, x + 10, y + 304, 24, 21 ) ) return new( HudAction.YardPage, page - 1 );
        if ( page + 1 < pages && Contains( p, x + 186, y + 304, 24, 21 ) ) return new( HudAction.YardPage, page + 1 );
        int start = page * YardPageSize;
        for ( int i = 0; i < YardPageSize && start + i < hullCount; ++i )
            if ( Contains( p, x + 170, y + 93 + i * 45, 37, 21 ) && fleet.ShipOrderBlock( body, hulls[start + i] ) is null )
                return new( HudAction.BuildShip, (int)hulls[start + i] );
        for ( int i = 0; i < fleet.YardQueue( body ).Length; ++i )
            if ( Contains( p, x + 386, y + 84 + i * 33, 20, 21 ) ) return new( HudAction.CancelShip, i );
        return new( HudAction.Panel );
    }

    private void Cost( ResourceCost cost, float x, float y ) {
        if ( cost.Ore > 0 ) { Value( HudIcon.Ore, cost.Ore, OreTint ); x += 37; }
        if ( cost.Energy > 0 ) { Value( HudIcon.Energy, cost.Energy, EnergyTint ); x += 37; }
        if ( cost.Science > 0 ) Value( HudIcon.Science, cost.Science, ScienceTint );

        void Value( HudIcon icon, int amount, Vector4 tint ) {
            Icon( icon, x, y, 9, tint );
            Span<char> text = stackalloc char[10];
            text.TryWrite( $"{amount}", out int length );
            _canvas.Text( text[..length], x + 12, y + 1, 1, tint );
        }
    }

    private static readonly string[] ResearchLabels = ["INDUSTRY", "DRIVES", "SENSORS", "HULLS", "STRUCTURE", "DOCTRINE", "COMPUTING"];

    private void ResearchPanel( float x, float y, FleetSimulation fleet, float speed, ResearchBranch branch ) {
        for ( int i = 0; i < ResearchLabels.Length; ++i )
            IconButton( x + 10 + i % 4 * 82, y + 39 + i / 4 * 23, 79, BranchIcons[i], ResearchLabels[i], true, i == (int)branch % (int)ResearchBranch.Count, compact: true );
        Span<char> line = stackalloc char[64];
        if ( fleet.ResearchRate == 0 ) _canvas.Text( "BUILD A LAB OR OBSERVATORY TO START", x + 11, y + 94, 1, Label );
        else if ( (int)branch % (int)ResearchBranch.Count == (int)ResearchBranch.Computing && fleet.Frontier ) {
            // The computing page says what the datacenters' compute is worth to research once Amdahl's law has its share.
            int compute = fleet.ComputeOutput, n;
            if ( compute == 0 ) line.TryWrite( $"NO COMPUTE RUNNING / {fleet.SerialPercent}% SERIAL", out n );
            else line.TryWrite( $"COMPUTE {compute} > +{fleet.ComputeResearch}X RESEARCH / {fleet.SerialPercent}% SERIAL", out n );
            _canvas.FitText( line[..n], x + 11, y + 94, 238, 1, Label );
        } else {
            line.TryWrite( $"LAB {fleet.ResearchRate}X / {fleet.ProductionRate( fleet.ScienceIncome ):0.##} SCI PER CYCLE", out int n );
            _canvas.FitText( line[..n], x + 11, y + 94, 238, 1, Label );
        }
        int pages = ResearchCatalog.Current.PageCount( branch );
        if ( pages > 1 ) Button( x + 254, y + 87, 85, $"PAGE {(int)branch / (int)ResearchBranch.Count + 1}/{pages} >", true );
        var topics = ResearchCatalog.Current.Topics( branch );
        for ( int i = 0; i < topics.Length; ++i ) {
            var topic = topics[i];
            var tech = FleetSimulation.Tech( topic );
            float row = y + 112 + i * 54;
            float inset = tech.Requires.Length == 0 ? 0 : 14;
            if ( inset > 0 ) {
                _canvas.Rect( x + 11 + inset - 7, row - 5, 1, 19, Label );
                _canvas.Rect( x + 11 + inset - 7, row + 14, 7, 1, Label );
            }
            _canvas.Rect( x + 10 + inset, row, 330 - inset, 49, fleet.ActiveResearch == topic ? Active : Well );
            Art( (Tile)tech.Artwork, x + 14 + inset, row + 4, 28, 27 );
            _canvas.FitText( tech.Name, x + 47 + inset, row + 6, 278 - inset, 1.1f, White );
            _canvas.FitText( tech.Benefit, x + 47 + inset, row + 20, 288 - inset, 1, tech.Exclusive is null ? Label : EnergyTint );
            if ( fleet.Researched( topic ) ) {
                _canvas.Text( "COMPLETE", x + 17 + inset, row + 34, 1, SpaceDraw.Cyan );
                continue;
            }
            if ( fleet.ActiveResearch == topic ) {
                var status = ResearchStatus( fleet, speed );
                _canvas.FitText( status, x + 17 + inset, row + 33, 175 - inset, 1, ScienceTint );
                Progress( new( x + 197, row + 36 ), 60, fleet.ResearchProgress, ScienceTint );
                Button( x + 270, row + 25, 64, "PAUSE", true );
            } else if ( fleet.ResearchShelved( topic ) ) {
                line.TryWrite( $"PAUSED / {fleet.ShelvedProgress( topic ):P0} DONE / RESUMES FREE", out int kept );
                _canvas.FitText( line[..kept], x + 17 + inset, row + 34, 175 - inset, 1, ScienceTint );
                Progress( new( x + 197, row + 36 ), 60, fleet.ShelvedProgress( topic ), Disabled );
                Button( x + 270, row + 25, 64, "RESUME", fleet.CanResearch( topic ) );
            } else if ( !fleet.ResearchUnlocked( topic ) ) {
                var block = fleet.ResearchBlock( topic );
                line.TryWrite( $"{(block is not null && block.StartsWith( "SPECIALIZED" ) ? "" : "REQUIRES / ")}{block}", out int length );
                _canvas.FitText( _canvas.ShortReason( line[..length].ToString( ), 318 - inset, 1 ), x + 17 + inset, row + 34, 318 - inset, 1, Disabled );
            } else {
                Cost( fleet.ResearchStartCost( tech ), x + 17 + inset, row + 33 );
                if ( fleet.ResearchBlock( topic ) is { } wait ) _canvas.FitText( wait, x + 139 + inset, row + 34, 128 - inset, 1, EnergyTint );
                else {
                    int length;
                    if ( fleet.ResearchSuppliedByLabs && fleet.ResearchScience( tech ) > 0 )
                        line.TryWrite( $"{fleet.ResearchScience( tech )} LAB SCI", out length );
                    else line.TryWrite( $"{TimeLeft( fleet.ResearchTicks( tech ), speed )}", out length );
                    _canvas.Text( line[..length], x + 139 + inset, row + 34, 1, Label );
                }
                Button( x + 270, row + 25, 64, fleet.ResearchShelved( topic ) ? "RESUME" : fleet.ActiveResearch is null ? "START" : "SWITCH",
                    fleet.CanResearch( topic ) );
            }
        }
    }

    private string ResearchStatus( FleetSimulation fleet, float speed ) {
        if ( fleet.ResearchScienceFunded < fleet.ResearchScienceRequired )
            return $"{fleet.ResearchScienceFunded}/{fleet.ResearchScienceRequired} SCI / {(fleet.ResearchRemaining == 0 ? "AWAITING OUTPUT" : "FUNDING")}";
        return fleet.ResearchRate == 0 ? "LAB OFFLINE" : $"{TimeLeft( fleet.ResearchRemaining, speed )} LAB WORK";
    }
}
