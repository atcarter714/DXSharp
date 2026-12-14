using System.Numerics;
using DXSharp.Graphics;

namespace FleetBattler;

// One project's place in its era's column: its row, how deep it sits under projects of the same era, and the row of
// the same-era project it hangs from (-1 when every prerequisite is in an earlier era).
internal readonly record struct GraphNode( ResearchTopic Topic, int Row, int Depth, int Parent );

// Lays each era out as an indented tree: projects with no prerequisite in their own era start a branch, and each
// project follows the last of its same-era prerequisites, one step further in. Earlier-era links are drawn as wires.
internal static class ResearchGraphLayout {
    private static ResearchCatalog? _catalog;
    private static GraphNode[][] _eras = [];
    private static int _rows;

    internal static ReadOnlySpan<GraphNode> Era( ResearchEra era ) { Refresh( ); return _eras[(int)era]; }
    internal static int MaxRows { get { Refresh( ); return _rows; } }

    private static void Refresh( ) {
        var catalog = ResearchCatalog.Current;
        if ( ReferenceEquals( catalog, _catalog ) ) return;
        _eras = Enumerable.Range( 0, (int)ResearchEra.Count ).Select( i => Build( catalog, (ResearchEra)i ) ).ToArray( );
        _rows = Math.Max( 1, _eras.Max( era => era.Length ) );
        _catalog = catalog;
    }

    internal static GraphNode[] Build( ResearchCatalog catalog, ResearchEra era ) {
        var topics = catalog.Era( era ).ToArray( );
        var nodes = new List<GraphNode>( topics.Length );
        var rows = new Dictionary<ResearchTopic, int>( topics.Length );
        bool InEra( ResearchTopic topic ) => Array.IndexOf( topics, topic ) >= 0;
        bool Ready( ResearchTopic topic ) => catalog[topic].Requires.All( r => !InEra( r ) || rows.ContainsKey( r ) );

        void Emit( ResearchTopic topic, int parent ) {
            int row = nodes.Count;
            rows[topic] = row;
            nodes.Add( new( topic, row, parent < 0 ? 0 : nodes[parent].Depth + 1, parent ) );
            foreach ( var child in topics )
                if ( !rows.ContainsKey( child ) && catalog[child].Requires.Contains( topic ) && Ready( child ) ) Emit( child, row );
        }

        foreach ( var topic in topics )
            if ( !rows.ContainsKey( topic ) && !catalog[topic].Requires.Any( InEra ) ) Emit( topic, -1 );
        foreach ( var topic in topics ) // only a same-era cycle, which the catalog rejects, could leave one behind
            if ( !rows.ContainsKey( topic ) ) Emit( topic, -1 );
        return nodes.ToArray( );
    }
}

internal sealed partial class FleetHud {
    private static readonly Vector4 Wire = new( 0.2f, 0.32f, 0.42f, 1 );
    internal const int GraphColumns = 3;
    internal const float GraphTop = 120, GraphGutter = 8, GraphIndent = 6;

    // The eras the graph shows side by side: the desk's era with one on each side where there is room.
    internal static int GraphFirstEra( ResearchEra era ) => Math.Clamp( (int)era - 1, 0, (int)ResearchEra.Count - GraphColumns );

    // Where the graph draws a project in HUD units, or null when its era is outside the window. Drawing, clicks and
    // wires all place projects with NodeRect.
    internal static (float X, float Y, float Width, float Height)? GraphNodeRect( ResearchEra window, ResearchTopic topic, float w, float h ) {
        var (left, split, _, _) = GraphSplit( w );
        return GraphRect( window, topic, left, split, h );
    }

    private static (float X, float Y, float Width, float Height)? GraphRect( ResearchEra window, ResearchTopic topic, float left, float split, float h ) {
        int first = GraphFirstEra( window );
        int column = (int)ResearchCatalog.Current[topic].Era - first;
        if ( column is < 0 or >= GraphColumns ) return null;
        foreach ( var node in ResearchGraphLayout.Era( ResearchCatalog.Current[topic].Era ) )
            if ( node.Topic == topic ) return NodeRect( node, column, left, split, h );
        return null;
    }

    private static (float Left, float Split, float Right, float Detail) GraphSplit( float w ) {
        float left = 16, detail = Math.Clamp( w * .3f, 170, 260 ), right = w - left - detail;
        return (left, right - 12, right, detail);
    }

    private static float GraphPitch( float h ) => Math.Min( 26, (h - 62 - GraphTop) / ResearchGraphLayout.MaxRows );

    private bool ResearchTree( ResearchDesk desk, FleetSimulation? fleet, float w, float h, float leftEdge, bool draw, Vector2? click,
        GraphicsCommandList? commands, PipelineState? pipeline, GpuResource? upload, int width, int height, int crossingDone ) {
        if ( EraTabs( desk, fleet, w, leftEdge, draw, click ) ) return false;
        var (left, split, right, detail) = GraphSplit( w );
        var catalog = ResearchCatalog.Current;
        var tech = catalog[desk.Project];
        float lane = (split - left) / 3, cardWidth = lane - 12, top = 145;
        const float pitch = 38;
        int rows = Math.Max( 1, (int)((h - 78 - top) / pitch) );
        Span<ResearchTopic> successors = stackalloc ResearchTopic[catalog.Count];
        int successorCount = 0;
        for ( int i = 0; i < catalog.Count; ++i ) {
            var candidate = (ResearchTopic)i;
            if ( catalog[candidate].Requires.Contains( desk.Project ) ) successors[successorCount++] = candidate;
        }
        int pages = Math.Max( 1, (Math.Max( tech.Requires.Length, successorCount ) + rows - 1) / rows );
        int page = Math.Clamp( desk.TreePage, 0, pages - 1 );
        int start = page * rows;
        float center = left + lane, after = center + lane;
        bool Hit( float x, float y, float wide, float tall ) => click is { } p && Contains( p / _canvas.Scale, x, y, wide, tall );

        if ( draw ) {
            string era = fleet?.EraLock( tech.Era ) ?? ResearchDesk.EraTitles[(int)tech.Era];
            _canvas.FitText( era, left, 94, split - left, 1, Label );
            _canvas.FitText( "REQUIRES", left, 126, cardWidth, .95f, Label );
            _canvas.FitText( "PROJECT", center, 126, cardWidth, .95f, White );
            _canvas.FitText( "NEXT TECH", after, 126, cardWidth, .95f, Label );
            if ( tech.Requires.Length == 0 ) _canvas.FitText( "NONE", left, top + 10, cardWidth, .85f, Label );
            if ( successorCount == 0 ) _canvas.FitText( "NONE", after, top + 10, cardWidth, .85f, Label );
        }

        if ( Cards( tech.Requires, left, incoming: true ) || Cards( successors[..successorCount], after, incoming: false ) ) return false;
        Card( desk.Project, center, top, selected: true );
        if ( fleet is not null && draw ) {
            if ( !fleet.Researched( desk.Project ) && fleet.ResearchBlock( desk.Project ) is { } reason )
                _canvas.WrapText( reason, center, top + pitch + 5, cardWidth, 39, .9f, EnergyTint );
            if ( fleet.ActiveResearch == desk.Project )
                Progress( new( center + 2, top + 29 ), cardWidth - 4, fleet.ResearchProgress, ScienceTint );
        }
        if ( pages > 1 ) {
            if ( draw ) Button( left, h - 72, 100, $"LINKS {page + 1}/{pages}", true );
            if ( Hit( left, h - 72, 100, 21 ) ) { desk.TreePage = (page + 1) % pages; return false; }
        }
        return ResearchDetail( desk, fleet, w, h, left, split, right, detail, draw, click, commands, pipeline, upload, width, height, crossingDone );

        bool Cards( ReadOnlySpan<ResearchTopic> topics, float x, bool incoming ) {
            for ( int i = start; i < Math.Min( start + rows, topics.Length ); ++i ) {
                float y = top + (i - start) * pitch;
                if ( draw ) {
                    float from = incoming ? x + cardWidth : center + cardWidth;
                    float to = incoming ? center : x;
                    float nodeY = y + 16, projectY = top + 16, bend = (from + to) / 2;
                    _canvas.Rect( from, incoming ? nodeY : projectY, bend - from, 1, Wire );
                    _canvas.Rect( bend, Math.Min( nodeY, projectY ), 1, Math.Abs( nodeY - projectY ) + 1, Wire );
                    _canvas.Rect( bend, incoming ? projectY : nodeY, to - bend, 1, Wire );
                }
                Card( topics[i], x, y );
                if ( Hit( x, y, cardWidth, pitch - 4 ) ) { desk.Select( topics[i] ); return true; }
            }
            return false;
        }

        void Card( ResearchTopic topic, float x, float y, bool selected = false ) {
            if ( !draw ) return;
            var (state, tint) = ResearchState( fleet, topic );
            _canvas.Rect( x, y, cardWidth, pitch - 4, selected ? Active : Well );
            _canvas.Rect( x, y, 2, pitch - 4, tint, 3 );
            _canvas.WrapText( catalog[topic].Name, x + 5, y + 4, cardWidth - 9, 21, .85f, White );
            _canvas.FitText( state ?? ResearchDesk.EraLabels[(int)catalog[topic].Era], x + 5, y + 24, cardWidth - 9, .7f, tint );
        }
    }

    private static (float X, float Y, float Width, float Height) NodeRect( GraphNode node, int column, float left, float split, float h ) {
        float columnWidth = (split - left) / GraphColumns, pitch = GraphPitch( h );
        float x = left + column * columnWidth + GraphGutter + Math.Min( node.Depth, 4 ) * GraphIndent;
        return (x, GraphTop + node.Row * pitch, left + (column + 1) * columnWidth - GraphGutter - x, pitch - 3);
    }

    private bool ResearchGraph( ResearchDesk desk, FleetSimulation? fleet, float w, float h, float leftEdge, bool draw, Vector2? click,
        GraphicsCommandList? commands, PipelineState? pipeline, GpuResource? upload, int width, int height, int crossingDone ) {
        bool Hit( float x, float y, float wide, float tall ) => click is { } p && Contains( p / _canvas.Scale, x, y, wide, tall );
        if ( EraTabs( desk, fleet, w, leftEdge, draw, click ) ) return false;
        var (left, split, right, detail) = GraphSplit( w );
        var catalog = ResearchCatalog.Current;
        int first = GraphFirstEra( desk.Era );
        float columnWidth = (split - left) / GraphColumns;

        // Column headings: the era, how much of it is done, and what still keeps it closed.
        for ( int c = 0; c < GraphColumns; ++c ) {
            var era = (ResearchEra)(first + c);
            float x = left + c * columnWidth + GraphGutter, wide = columnWidth - 2 * GraphGutter;
            if ( draw ) {
                var topics = catalog.Era( era );
                int done = 0;
                if ( fleet is not null ) foreach ( var topic in topics ) if ( fleet.Researched( topic ) ) ++done;
                string? locked = fleet?.EraLock( era );
                _canvas.FitText( fleet is null ? ResearchDesk.EraTitles[(int)era] : $"{ResearchDesk.EraTitles[(int)era]} {done}/{topics.Length}",
                    x, 94, wide, 1, locked is null ? White : Disabled );
                string status = fleet is null ? $"{topics.Length} PROJECTS" : locked ?? (done == topics.Length ? "COMPLETE" : "OPEN");
                if ( era == ResearchEra.Interstellar && fleet is not null && locked is null && catalog.Crossing.Length > 0 )
                    status = $"CROSSING {crossingDone} OF {catalog.Crossing.Length}";
                _canvas.FitText( status, x, 106, wide, .85f, locked is null ? Label : EnergyTint );
                // How far through the era the player is, as a bar under its heading.
                if ( fleet is not null && topics.Length > 0 ) {
                    _canvas.Rect( x, 115, wide, 2, Well );
                    _canvas.Rect( x, 115, wide * done / topics.Length, 2, done == topics.Length ? SpaceDraw.Cyan : ScienceTint, 3 );
                }
            }
            if ( Hit( x, 92, wide, 22 ) && catalog.Era( era ).Length > 0 ) { desk.Select( catalog.Era( era )[0] ); return false; }
        }

        // The path to the selected project, so its unfinished prerequisites stand out wherever they sit.
        Span<ResearchTopic> path = stackalloc ResearchTopic[catalog.Count];
        int pathLength = fleet is null || fleet.Researched( desk.Project ) ? 0 : fleet.ResearchPath( desk.Project, path );
        var onPath = path[..pathLength];

        if ( draw ) {
            // Dim wires first, then the selected project's links over them.
            for ( int pass = 0; pass < 2; ++pass )
                for ( int c = 0; c < GraphColumns; ++c )
                    foreach ( var node in ResearchGraphLayout.Era( (ResearchEra)(first + c) ) )
                        foreach ( var required in catalog[node.Topic].Requires ) {
                            bool incoming = node.Topic == desk.Project || onPath.Contains( node.Topic ) && onPath.Contains( required );
                            bool outgoing = required == desk.Project;
                            if ( (pass == 1) != (incoming || outgoing) ) continue;
                            WireLink( desk.Era, required, node, c, left, split, h, incoming ? ScienceTint : outgoing ? Label : Wire, pass == 1 ? 3u : 2u );
                        }
            for ( int c = 0; c < GraphColumns; ++c )
                foreach ( var node in ResearchGraphLayout.Era( (ResearchEra)(first + c) ) ) {
                    var (x, y, wide, tall) = NodeRect( node, c, left, split, h );
                    var (state, tint) = ResearchState( fleet, node.Topic );
                    bool selected = node.Topic == desk.Project;
                    _canvas.Rect( x, y, wide, tall, selected ? Active : Well );
                    _canvas.Rect( x, y, 2, tall, fleet is null ? ScienceTint : tint, 3 );
                    if ( !selected && onPath.Contains( node.Topic ) ) Outline( x, y, wide, tall, ScienceTint );
                    else if ( !selected && fleet is not null && fleet.ActiveResearch != node.Topic && fleet.CanResearch( node.Topic ) )
                        Outline( x, y, wide, tall, Label ); // ready to start now
                    // Progress along the bottom edge: the running project fills as it goes, finished ones stay full.
                    if ( fleet is not null && fleet.ActiveResearch == node.Topic )
                        _canvas.Rect( x + 2, y + tall - 2, (wide - 2) * Math.Clamp( fleet.ResearchProgress, 0, 1 ), 2, ScienceTint, 3 );
                    else if ( state == "COMPLETE" ) _canvas.Rect( x + 2, y + tall - 1, wide - 2, 1, SpaceDraw.Cyan, 3 );
                    // A tag at the right: the far-Sol survey a project still needs, else what it lets the player build.
                    string? survey = fleet?.MissingSurvey( node.Topic );
                    string? tag = survey is not null ? $"SURVEY {survey}" : ResearchUnlocks.Tag( node.Topic );
                    string name = FleetSimulation.Tech( node.Topic ).Name;
                    float size = _canvas.TextWidth( name.Length, 1 ) <= wide - 9 ? 1 : .85f;
                    float tagWidth = tag is null ? 0 : _canvas.TextWidth( tag.Length, .7f );
                    if ( tag is not null && _canvas.TextWidth( Math.Min( name.Length, 12 ), size ) + tagWidth + 15 > wide ) tag = null;
                    float textHeight = 7 * _canvas.GlyphPitch( size ) / _canvas.Scale;
                    float nameWide = tag is null ? wide - 9 : wide - tagWidth - 14;
                    _canvas.FitText( name, x + 6, y + MathF.Max( 0, (tall - textHeight) / 2 ), nameWide, size,
                        state == "LOCKED" ? Disabled : state == "COMPLETE" ? SpaceDraw.Cyan : White );
                    if ( tag is not null ) {
                        float tagHeight = 7 * _canvas.GlyphPitch( .7f ) / _canvas.Scale;
                        _canvas.Text( tag, x + wide - tagWidth - 4, y + MathF.Max( 0, (tall - tagHeight) / 2 ), .7f,
                            survey is not null ? EnergyTint : state == "LOCKED" ? Disabled : Label );
                    }
                }
        }
        for ( int c = 0; c < GraphColumns; ++c )
            foreach ( var node in ResearchGraphLayout.Era( (ResearchEra)(first + c) ) ) {
                var (x, y, wide, tall) = NodeRect( node, c, left, split, h );
                if ( Hit( x, y, wide, tall ) ) { desk.Project = node.Topic; return false; }
            }
        return ResearchDetail( desk, fleet, w, h, left, split, right, detail, draw, click, commands, pipeline, upload, width, height, crossingDone );
    }

    private void Outline( float x, float y, float wide, float tall, Vector4 tint ) {
        _canvas.Rect( x, y, wide, 1, tint, 3 );
        _canvas.Rect( x, y + tall - 1, wide, 1, tint, 3 );
        _canvas.Rect( x + wide - 1, y, 1, tall, tint, 3 );
    }

    // A right-angled wire from a prerequisite to a project in column c. A same-era parent hangs its children off a
    // line down its own left edge; other links run through the column gutters and the gaps between rows.
    private void WireLink( ResearchEra window, ResearchTopic required, GraphNode node, int c, float left, float split, float h, Vector4 tint, uint layer ) {
        if ( GraphRect( window, required, left, split, h ) is not { } from ) return;
        var to = NodeRect( node, c, left, split, h );
        float columnWidth = (split - left) / GraphColumns, mid = to.Y + to.Height / 2;
        float columnLeft = left + c * columnWidth;
        if ( from.X >= columnLeft + columnWidth ) return; // the catalog keeps prerequisites in the same or earlier eras
        void HLine( float x0, float x1, float y ) => _canvas.Rect( MathF.Min( x0, x1 ), y, MathF.Abs( x1 - x0 ) + 1, 1, tint, layer );
        void VLine( float x, float y0, float y1 ) => _canvas.Rect( x, MathF.Min( y0, y1 ), 1, MathF.Abs( y1 - y0 ) + 1, tint, layer );
        float fromMid = from.Y + from.Height / 2;
        if ( from.X + from.Width <= columnLeft ) { // an earlier column
            float lane = columnLeft + 3;
            if ( from.X + from.Width >= columnLeft - columnWidth ) { // the next column over
                HLine( from.X + from.Width, lane, fromMid );
                VLine( lane, fromMid, mid );
            } else { // two columns back: along the gap above the project's row
                float gutter = from.X + from.Width + 4, gap = to.Y - 2;
                HLine( from.X + from.Width, gutter, fromMid );
                VLine( gutter, fromMid, gap );
                HLine( gutter, lane, gap );
                VLine( lane, gap, mid );
            }
            HLine( lane, to.X, mid );
        } else if ( node.Parent >= 0 && ResearchGraphLayout.Era( ResearchCatalog.Current[node.Topic].Era )[node.Parent].Topic == required ) {
            float spine = from.X + 3; // the tree line under the parent
            VLine( spine, from.Y + from.Height, mid );
            HLine( spine, to.X, mid );
        } else { // another same-era prerequisite, through the column's left gutter
            float lane = columnLeft + 3;
            HLine( lane, from.X, fromMid );
            VLine( lane, fromMid, mid );
            HLine( lane, to.X, mid );
        }
    }
}
