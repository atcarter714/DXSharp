using System.Numerics;
using DXSharp.Graphics;

namespace FleetBattler;

internal sealed class ResearchDesk {
    internal ResearchBranch Page;
    internal ResearchTopic Project = ResearchTopic.Industry;

    internal void Select( ResearchTopic topic ) {
        Project = topic;
        Page = ResearchCatalog.Current.PageOf( topic );
    }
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
        bool draw = commands is not null;
        bool Hit( float x, float y, float wide, float tall ) => click is { } p && Contains( p / _canvas.Scale, x, y, wide, tall );
        if ( draw ) {
            _canvas.Rect( 0, 0, w, h, Panel, 1 );
            _canvas.Text( fleet is null ? "TECHNOLOGY ARCHIVE" : "RESEARCH DIRECTORATE", left, 16, 2.2f, White );
            _canvas.FitText( fleet is null ? "CAMPAIGN REFERENCE / PROJECTS AND PREREQUISITES" :
                $"ORE {fleet.Ore}   /   ENERGY {fleet.Energy}   /   SCIENCE {fleet.Science}   /   LAB OUTPUT {fleet.ProductionRate( fleet.ScienceIncome ):0.##} PER CYCLE", left, 44, w - 120, 1, ScienceTint );
            Button( w - 93, 12, 76, fleet is null ? "BACK TO TITLE" : "BACK TO FLIGHT", true );
        }
        if ( Hit( w - 93, 12, 76, 21 ) ) return true;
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
                        locked ? "LOCKED" : fleet.ResearchBlock( topic ) ?? "READY TO START";
                    _canvas.FitText( state, left + 46, y + 24, split - left - 50, .95f,
                        locked ? Disabled : fleet.CanResearch( topic ) || fleet.ActiveResearch == topic || fleet.Researched( topic ) ? SpaceDraw.Cyan : EnergyTint );
                }
            }
            if ( Hit( left, y, split - left, rowHeight - 4 ) ) { desk.Select( topic ); return false; }
        }
        var tech = FleetSimulation.Tech( desk.Project );
        float artHeight = Math.Clamp( h * .17f, 42, 110 );
        float title = 100 + artHeight;
        float action = h - 45;
        if ( draw ) {
            Art( (Tile)tech.Artwork, right, 93, detail, artHeight, crop: true );
            _canvas.FitText( tech.Name, right, title, detail, 1.55f, White );
            _canvas.FitText( tech.Benefit, right, title + 18, detail, 1.05f, EnergyTint );
            _canvas.WrapText( tech.Description, right, title + 37, detail, Math.Min( 56, Math.Max( 12, action-title-98 ) ), 1, Label );
        }
        float linkY = title + Math.Min( 97, Math.Max( 55, action-title-53 ) );
        foreach ( var prerequisite in tech.Requires ) {
            if ( linkY + 21 >= action ) break;
            if ( draw ) Button( right, linkY, detail, $"{(fleet?.Researched( prerequisite ) == true ? "DONE" : "REQUIRES")} / {FleetSimulation.Tech( prerequisite ).Name}", true );
            if ( Hit( right, linkY, detail, 21 ) ) { desk.Select( prerequisite ); return false; }
            linkY += 23;
        }
        if ( draw ) {
            Cost( fleet is null ? tech.Cost : fleet.ResearchStartCost( tech ), left, action );
            if ( fleet is not null ) {
                bool active = fleet.ActiveResearch == desk.Project;
                if ( active ) {
                    Progress( new( right, action - 7 ), detail, fleet.ResearchProgress, ScienceTint );
                    if ( fleet.ResearchSuppliedByLabs )
                        _canvas.FitText( $"{fleet.ResearchScienceFunded}/{fleet.ResearchScienceRequired} LAB SCI", left, action - 13, split - left - 12, 1, ScienceTint );
                } else if ( fleet.ResearchSuppliedByLabs && fleet.ResearchScience( tech ) > 0 )
                    _canvas.FitText( $"{fleet.ResearchScience( tech )} SCI FROM LAB OUTPUT / RESERVES MATCH", left, action - 13, split - left - 12, 1, ScienceTint );
                Button( right, action, detail, active ? "CANCEL PROJECT" : fleet.ResearchBlock( desk.Project ) ?? "START PROJECT", active || fleet.CanResearch( desk.Project ) );
            }
            Submit( commands!, pipeline!, upload!, width, height );
        }
        if ( fleet is not null && Hit( right, action, detail, 21 ) ) {
            if ( fleet.ActiveResearch == desk.Project ) fleet.CancelResearch();
            else fleet.StartResearch( desk.Project );
        }
        return false;
    }
}
