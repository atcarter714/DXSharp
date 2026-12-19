using System.Numerics;
using DXSharp.Graphics;

namespace FleetBattler;

// The tech tree across every era, an era list, or the research fields.
internal enum ResearchView { Tree, Eras, Fields }

internal sealed class ResearchDesk {
    internal ResearchBranch Page;
    internal ResearchTopic Project = ResearchTopic.Industry;
    // The desk opens on the tech tree.
    internal ResearchView View;
    internal ResearchEra Era;
    internal int EraPage = -1; // -1: the page that holds Project
    internal readonly TechTreeView Tree = new( );

    internal void Select( ResearchTopic topic ) {
        Project = topic;
        Page = ResearchCatalog.Current.PageOf( topic );
        Era = ResearchCatalog.Current[topic].Era;
        EraPage = -1;
        Tree.Follow = true;
    }

    internal const float EraRowHeight = 31;
    internal static int EraRows( float hudHeight ) => Math.Max( 3, (int)((hudHeight - 180) / EraRowHeight) );

    internal static readonly string[] EraLabels = ["ORBIT", "CISLUNAR", "INNER", "BELT", "JOVIAN", "OUTER", "STARS"];
    internal static readonly string[] EraTitles = ["EARTH ORBIT", "EARTH AND MOON", "INNER SYSTEM", "ASTEROID BELT", "GIANT PLANETS", "OUTER SYSTEM", "TO THE STARS"];
}

internal sealed partial class FleetHud {
    internal static Vector2 ResearchBackPixel( int width, int height ) {
        float scale = HudCanvas.ScaleFor( width, height );
        return new( width - 55 * scale, 22 * scale );
    }

    // Render and hit-test the same rectangles, including projects reached through a prerequisite link.
    internal bool ResearchStation( ResearchDesk desk, FleetSimulation? fleet, int width, int height,
        GraphicsCommandList? commands = null, PipelineState? pipeline = null, GpuResource? upload = null, Vector2? click = null ) {
        _canvas.Begin( width, height );
        float w = width / _canvas.Scale, h = height / _canvas.Scale;
        float gap = 12, left = 16, split = Math.Clamp( w * .47f, 175, 400 ), right = split + gap;
        float detail = w - right - left;
        // A canvas collecting cut labels lays the desk out without a GPU, for the qualification tests.
        bool draw = commands is not null || _canvas.Cuts is not null;
        bool Hit( float x, float y, float wide, float tall ) => click is { } p && Contains( p / _canvas.Scale, x, y, wide, tall );
        if ( draw ) {
            _canvas.Rect( 0, 0, w, h, Panel, 1 );
            _canvas.FitText( fleet is null ? "TECHNOLOGY ARCHIVE" : "RESEARCH", left, 16, w - 339, 1.8f, White );
            _canvas.FitText( fleet is null ? "CAMPAIGN REFERENCE / PROJECTS AND PREREQUISITES" :
                $"ORE {fleet.Ore}   /   ENERGY {fleet.Energy}   /   SCIENCE {fleet.Science}   /   LAB OUTPUT {fleet.ProductionRate( fleet.ScienceIncome ):0.##}/WEEK", left, 44, w - 32, 1, ScienceTint );
            Button( w - 93, 12, 76, "BACK", true );
        }
        if ( Hit( w - 93, 12, 76, 21 ) ) return true;
        for ( int i = 0; i < ViewLabels.Length; ++i ) {
            float x = w - 340 + i * 82;
            if ( draw ) Button( x, 12, 79, ViewLabels[i], true, (int)desk.View == i );
            if ( Hit( x, 12, 79, 21 ) ) { desk.View = (ResearchView)i; desk.Select( desk.Project ); return false; }
        }
        int crossingDone = fleet?.CrossingResearched ?? 0;
        return desk.View switch {
            ResearchView.Fields => ResearchByField( desk, fleet, w, h, left, split, right, detail, draw, click, commands, pipeline, upload, width, height ),
            ResearchView.Eras => ResearchByEra( desk, fleet, w, h, left, split, right, detail, draw, click, commands, pipeline, upload, width, height, crossingDone ),
            _ => ResearchTechTree( desk, fleet, w, h, left, draw, click, commands, pipeline, upload, width, height, crossingDone )
        };
    }

    private static readonly string[] ViewLabels = ["TECH TREE", "LIST", "FIELDS"];

    // The seven era tabs across the top of the graph and list views; a click moves the desk to that era.
    private bool EraTabs( ResearchDesk desk, FleetSimulation? fleet, float w, float left, bool draw, Vector2? click ) {
        bool Hit( float x, float y, float wide, float tall ) => click is { } p && Contains( p / _canvas.Scale, x, y, wide, tall );
        var catalog = ResearchCatalog.Current;
        int eraCount = (int)ResearchEra.Count;
        float button = (w - 2*left) / eraCount;
        for ( int i = 0; i < eraCount; ++i ) {
            float x = left + button * i;
            var era = catalog.Era( (ResearchEra)i );
            if ( draw ) {
                int done = 0;
                if ( fleet is not null ) foreach ( var topic in era ) if ( fleet.Researched( topic ) ) ++done;
                string label = ResearchDesk.EraLabels[i];
                string counted = $"{label} {done}/{era.Length}";
                Button( x, 65, button - 3, fleet is not null && _canvas.TextWidth( counted.Length, 1.04f ) <= button - 15 ? counted : label,
                    era.Length > 0, i == (int)desk.Era );
            }
            if ( era.Length > 0 && Hit( x, 65, button - 3, 21 ) ) { desk.Select( era[0] ); return true; }
        }
        return false;
    }

    private bool ResearchByEra( ResearchDesk desk, FleetSimulation? fleet, float w, float h, float left, float split, float right, float detail,
        bool draw, Vector2? click, GraphicsCommandList? commands, PipelineState? pipeline, GpuResource? upload, int width, int height, int crossingDone ) {
        bool Hit( float x, float y, float wide, float tall ) => click is { } p && Contains( p / _canvas.Scale, x, y, wide, tall );
        var catalog = ResearchCatalog.Current;
        if ( EraTabs( desk, fleet, w, left, draw, click ) ) return false;
        var all = catalog.Era( desk.Era );
        int rows = ResearchDesk.EraRows( h );
        int pages = Math.Max( 1, (all.Length + rows - 1) / rows );
        if ( desk.EraPage < 0 ) {
            int at = 0;
            for ( int i = 0; i < all.Length; ++i ) if ( all[i] == desk.Project ) at = i;
            desk.EraPage = at / rows;
        }
        int page = Math.Min( desk.EraPage, pages - 1 );
        var topics = all.Slice( page * rows, Math.Min( rows, all.Length - page * rows ) );
        if ( draw ) {
            string heading = ResearchDesk.EraTitles[(int)desk.Era];
            if ( desk.Era == ResearchEra.Interstellar && catalog.Crossing.Length > 0 && fleet is not null )
                heading += $" / CROSSING {crossingDone} OF {catalog.Crossing.Length}";
            _canvas.FitText( heading, left, 101, split - left - (pages > 1 ? 95 : 0), 1.35f, White );
            if ( pages > 1 ) Button( split - 89, 92, 89, $"PAGE {page + 1}/{pages}", true );
        }
        if ( pages > 1 && Hit( split - 89, 92, 89, 21 ) ) {
            desk.EraPage = (page + 1) % pages;
            desk.Project = all[desk.EraPage * rows];
            return false;
        }
        for ( int i = 0; i < topics.Length; ++i ) {
            var topic = topics[i];
            var project = FleetSimulation.Tech( topic );
            float y = 120 + i * ResearchDesk.EraRowHeight, tall = ResearchDesk.EraRowHeight - 3;
            if ( draw ) {
                var (state, tint) = ResearchState( fleet, topic );
                _canvas.Rect( left, y, split - left, tall, desk.Project == topic ? Active : Well );
                _canvas.Rect( left, y, 2, tall, tint, 3 );
                _canvas.FitText( project.Name, left + 8, y + 5, split - left - 14, 1, White );
                string field = ResearchLabels[(int)project.Branch];
                if ( project.Crossing ) field += " / CROSSING";
                _canvas.FitText( state is null ? field : $"{field} / {state}", left + 8, y + 18, split - left - 14, .85f, state is null ? Label : tint );
            }
            if ( Hit( left, y, split - left, tall ) ) { desk.Project = topic; return false; }
        }
        return ResearchDetail( desk, fleet, w, h, left, split, right, detail, draw, click, commands, pipeline, upload, width, height, crossingDone );
    }

    // A project's state on the research desk, and the tint it is drawn in: complete, active, ready, or what blocks it.
    private static (string? State, Vector4 Tint) ResearchState( FleetSimulation? fleet, ResearchTopic topic ) {
        if ( fleet is null ) return (null, Label);
        if ( fleet.Researched( topic ) ) return ("COMPLETE", SpaceDraw.Cyan);
        if ( fleet.ActiveResearch == topic ) return ("IN PROGRESS", SpaceDraw.Cyan);
        if ( fleet.ResearchShelved( topic ) ) return ($"PAUSED / {fleet.ShelvedProgress( topic ):P0}", ScienceTint);
        if ( !fleet.ResearchUnlocked( topic ) ) return ("LOCKED", Disabled);
        return fleet.ResearchBlock( topic ) is { } block ? (block, EnergyTint) : ("READY TO START", SpaceDraw.Cyan);
    }

    private bool ResearchByField( ResearchDesk desk, FleetSimulation? fleet, float w, float h, float left, float split, float right, float detail,
        bool draw, Vector2? click, GraphicsCommandList? commands, PipelineState? pipeline, GpuResource? upload, int width, int height ) {
        bool Hit( float x, float y, float wide, float tall ) => click is { } p && Contains( p / _canvas.Scale, x, y, wide, tall );
        int branchCount = (int)ResearchBranch.Count;
        float button = (w - 2*left) / branchCount;
        for ( int i = 0; i < branchCount; ++i ) {
            float x = left + button * i;
            if ( draw ) IconButton( x, 65, button - 3, BranchIcons[i], ResearchLabels[i], true, i == (int)desk.Page % branchCount );
            if ( Hit( x, 65, button - 3, 21 ) ) { desk.Select( ResearchCatalog.Current.Topics( (ResearchBranch)i )[0] ); return false; }
        }
        var topics = ResearchCatalog.Current.Topics( desk.Page );
        int pages = ResearchCatalog.Current.PageCount( desk.Page );
        if ( draw ) {
            _canvas.Text( "PROJECTS", left, 101, 1.35f, White );
            if ( pages > 1 ) Button( split - 89, 92, 89, $"PAGE {(int)desk.Page / branchCount + 1}/{pages}", true );
        }
        if ( pages > 1 && Hit( split - 89, 92, 89, 21 ) ) {
            desk.Select( ResearchCatalog.Current.Topics( ResearchCatalog.Current.NextPage( desk.Page ) )[0] ); return false;
        }
        float rowHeight = Math.Min( 64, (h - 149) / 4 );
        for ( int i = 0; i < topics.Length; ++i ) {
            var topic = topics[i];
            var project = FleetSimulation.Tech( topic );
            float y = 120 + i * rowHeight;
            if ( draw ) {
                _canvas.Rect( left, y, split - left, rowHeight - 4, desk.Project == topic ? Active : Well );
                Art( (Tile)project.Artwork, left + 4, y + 4, 35, rowHeight - 12 );
                _canvas.FitText( project.Name, left + 46, y + 7, split - left - 50, 1.1f, White );
                if ( fleet is not null ) {
                    bool locked = !fleet.Researched( topic ) && !fleet.ResearchUnlocked( topic );
                    string state = fleet.Researched( topic ) ? "COMPLETE" : fleet.ActiveResearch == topic ? "IN PROGRESS" :
                        fleet.ResearchShelved( topic ) ? "PAUSED" :
                        locked ? "LOCKED" : fleet.ResearchBlock( topic ) ?? "READY TO START";
                    _canvas.FitText( state, left + 46, y + 24, split - left - 50, .95f,
                        locked ? Disabled : fleet.CanResearch( topic ) || fleet.ActiveResearch == topic || fleet.Researched( topic ) ? SpaceDraw.Cyan : EnergyTint );
                }
            }
            if ( Hit( left, y, split - left, rowHeight - 4 ) ) { desk.Select( topic ); return false; }
        }
        return ResearchDetail( desk, fleet, w, h, left, split, right, detail, draw, click, commands, pipeline, upload, width, height,
            fleet?.CrossingResearched ?? 0 );
    }

    private bool ResearchDetail( ResearchDesk desk, FleetSimulation? fleet, float w, float h, float left, float split, float right, float detail,
        bool draw, Vector2? click, GraphicsCommandList? commands, PipelineState? pipeline, GpuResource? upload, int width, int height, int crossingDone ) {
        bool Hit( float x, float y, float wide, float tall ) => click is { } p && Contains( p / _canvas.Scale, x, y, wide, tall );
        var tech = FleetSimulation.Tech( desk.Project );
        float artHeight = Math.Clamp( h * .17f, 42, 110 );
        float title = 100 + artHeight;
        float action = h - 45;
        float linksEnd = action - (fleet?.ResearchSuppliedByLabs == true ? 40 : 10);
        if ( draw ) {
            Art( (Tile)tech.Artwork, right, 93, detail, artHeight, crop: true );
            // The title steps down a size where whole pixels leave a long name no room at the large one.
            _canvas.FitText( tech.Name, right, title, detail, HudCanvas.Fits( tech.Name.Length, detail, 1.55f, _canvas.Scale ) ? 1.55f : 1.2f, White );
            // The benefit wraps to a second line on a narrow pane rather than losing its end; the description moves down.
            float benefit = _canvas.WrapText( tech.Benefit, right, title + 18, detail, 26, 1.05f, EnergyTint );
            float below = Math.Max( 19, benefit + 7 );
            _canvas.WrapText( tech.Description, right, title + 18 + below, detail,
                Math.Max( 0, Math.Min( 56, Math.Max( 12, action - title - 98 ) ) - (below - 19) ), 1, Label );
        }
        float linkY = title + Math.Min( 97, Math.Max( 55, linksEnd - title - 24 ) );
        foreach ( var prerequisite in tech.Requires ) {
            if ( linkY + 21 >= linksEnd ) break;
            if ( draw ) {
                // A long name drops the DONE or REQUIRES word; a done prerequisite then shows dimmed.
                bool had = fleet?.Researched( prerequisite ) == true;
                string name = FleetSimulation.Tech( prerequisite ).Name;
                string full = $"{(had ? "DONE" : "REQUIRES")} / {name}", shown = _canvas.Briefer( full, name, detail - 12, 1.04f );
                Button( right, linkY, detail, shown, !had || shown == full );
            }
            if ( Hit( right, linkY, detail, 21 ) ) { desk.Select( prerequisite ); return false; }
            linkY += 23;
        }
        // Field data the project needs from a far corner of Sol: the survey, and whether it is done.
        foreach ( string id in tech.Surveys ) {
            if ( linkY + 12 >= linksEnd ) break;
            bool surveyed = fleet?.PlayerFaction.Surveyed( id ) == true;
            if ( draw ) _canvas.FitText( surveyed ? $"FIELDWORK / {CampaignFaction.SurveyName( id )} SURVEYED" : $"FIELDWORK / SURVEY {CampaignFaction.SurveyName( id )}",
                right, linkY + 2, detail, .9f, surveyed ? SpaceDraw.Cyan : EnergyTint );
            linkY += 14;
        }
        // What the project opens up, and how far the player still is from it.
        if ( draw && linkY + 12 <= linksEnd ) {
            var unlocks = ResearchUnlocks.Of( desk.Project );
            // Wrapped rather than cut, so every project it opens is named.
            float used = _canvas.WrapText( unlocks.Count == 0 ? "UNLOCKS / NO FURTHER PROJECTS" : $"UNLOCKS / {string.Join( ", ", unlocks )}",
                right, linkY + 2, detail, linksEnd - linkY - 2, .9f, Label );
            linkY += Math.Max( 14, used + 2 );
        }
        int pathLength = 0;
        ResearchTopic? next = null;
        if ( fleet is not null && !fleet.Researched( desk.Project ) ) {
            Span<ResearchTopic> path = stackalloc ResearchTopic[ResearchCatalog.Current.Count];
            pathLength = fleet.ResearchPath( desk.Project, path );
            next = fleet.NextResearchStep( desk.Project );
        }
        if ( draw && linkY + 12 <= linksEnd && (pathLength > 1 || tech.Crossing) ) {
            string path = pathLength > 2 ? $"{pathLength - 1} PROJECTS FIRST" : pathLength == 2 ? "1 PROJECT FIRST" : "NO PREREQUISITES LEFT";
            if ( tech.Crossing ) path += $" / CROSSING {crossingDone} OF {ResearchCatalog.Current.Crossing.Length}";
            _canvas.FitText( path, right, linkY + 2, detail, .9f, ScienceTint );
        }
        // A locked project offers to start the first step on its path instead.
        bool active = fleet is not null && fleet.ActiveResearch == desk.Project;
        bool shelved = fleet is not null && fleet.ResearchShelved( desk.Project );
        float half = (detail - 4) / 2;
        bool stepOffer = fleet is not null && !active && !shelved && !fleet.CanResearch( desk.Project ) &&
            next is { } step && step != desk.Project && fleet.CanResearch( step );
        if ( draw ) {
            var cost = fleet is null ? tech.Cost : fleet.ResearchStartCost( tech );
            Cost( cost, left, action );
            // The lab-science line shares the cost row, clear of the tree's footer hint above it.
            float labLeft = left + 37 * ((cost.Ore > 0 ? 1 : 0) + (cost.Energy > 0 ? 1 : 0) + (cost.Science > 0 ? 1 : 0)) + 6;
            float labWidth = split - labLeft - 12;
            if ( fleet is not null ) {
                // A block reason too long for the button is worded shorter there and given whole above it.
                string? block = active || stepOffer ? null : fleet.ResearchBlock( desk.Project );
                string? label = block is null ? null : _canvas.ShortReason( block, detail - 12, 1.04f );
                if ( block is not null && label != block )
                    _canvas.WrapText( block, right, action - 35, detail, 25, .9f, EnergyTint );
                else if ( fleet.ResearchSuppliedByLabs && !fleet.Researched( desk.Project ) ) {
                    decimal output = fleet.ProductionRate( fleet.ScienceIncome );
                    int funded = active ? fleet.ResearchScienceFunded : 0, required = fleet.ResearchScience( tech );
                    string funding = output > 0 ? $"{funded}/{required} SCI FUNDED / {output:0.##} LAB SCI/WEEK" : "NO LAB OUTPUT / BUILD A RESEARCH LAB";
                    _canvas.WrapText( funding, right, action - 35, detail, 25, .9f, output > 0 ? ScienceTint : EnergyTint );
                }
                if ( active ) {
                    Progress( new( right, action - 7 ), detail, fleet.ResearchProgress, ScienceTint );
                    if ( fleet.ResearchSuppliedByLabs )
                        _canvas.FitText( fleet.BurnSpeedPercent > 0
                            ? $"{fleet.ResearchScienceFunded}/{fleet.ResearchScienceRequired} LAB SCI / RESERVE BURN +{fleet.BurnSpeedPercent}% SPEED"
                            : $"{fleet.ResearchScienceFunded}/{fleet.ResearchScienceRequired} LAB SCI", labLeft, action + 1, labWidth, .9f, ScienceTint );
                } else if ( fleet.ResearchSuppliedByLabs && fleet.ResearchScience( tech ) > 0 )
                    _canvas.FitText( fleet.ResearchEscalation > 100
                        ? $"{fleet.ResearchScience( tech )} SCI / +{fleet.ResearchEscalation - 100}% FOR {fleet.PlayerFaction.Discoveries} FINISHED"
                        : $"{fleet.ResearchScience( tech )} SCI FROM LAB OUTPUT / RESERVES MATCH", labLeft, action + 1, labWidth, .9f, ScienceTint );
                if ( active || shelved ) {
                    // A running project pauses with its progress kept or is abandoned for a refund; a paused one resumes.
                    if ( shelved ) Progress( new( right, action - 7 ), detail, fleet.ShelvedProgress( desk.Project ), Disabled );
                    Button( right, action, half, active ? $"PAUSE AT {fleet.ResearchProgress:P0}" : $"RESUME {fleet.ShelvedProgress( desk.Project ):P0}",
                        active || fleet.CanResearch( desk.Project ) );
                    Button( right + half + 4, action, half, _canvas.Briefer( "CANCEL / REFUND", "REFUND", half - 12, 1.04f ), true );
                } else
                    Button( right, action, detail, stepOffer ? _canvas.Briefer( $"START NEXT STEP / {FleetSimulation.Tech( next!.Value ).Name}", $"START {FleetSimulation.Tech( next!.Value ).Name}", detail - 12, 1.04f )
                        : label ?? (fleet.ActiveResearch is { } running ? _canvas.Briefer( $"SWITCH / PAUSE {FleetSimulation.Tech( running ).Name}", "SWITCH / PAUSE CURRENT", detail - 12, 1.04f ) : "START PROJECT"),
                        stepOffer || fleet.CanResearch( desk.Project ) );
            }
            if ( commands is not null ) Submit( commands, pipeline!, upload!, width, height );
        }
        if ( fleet is not null && (active || shelved) ) {
            if ( Hit( right, action, half, 21 ) ) {
                if ( active ) fleet.PauseResearch( );
                else fleet.StartResearch( desk.Project );
            } else if ( Hit( right + half + 4, action, half, 21 ) ) fleet.CancelResearch( desk.Project );
        } else if ( fleet is not null && Hit( right, action, detail, 21 ) ) {
            if ( stepOffer && fleet.StartResearch( next!.Value ) ) desk.Select( next.Value );
            else fleet.StartResearch( desk.Project );
        }
        return false;
    }
}
