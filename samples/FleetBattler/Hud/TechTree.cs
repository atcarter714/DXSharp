using System.Numerics;
using DXSharp.Graphics;

namespace FleetBattler;

// One project's cell in the tech tree: its field's lane, its row counted from the top of the whole tree, its column
// counted across every era, and the project in its own field that leads straight into it (-1 when none does).
internal readonly record struct TreeCard( ResearchTopic Topic, int Lane, int Row, int Slot, int Parent );

// The tech tree as a fixed grid. Eras run left to right, and each era is as many columns wide as its longest chain of
// same-era prerequisites, so every project sits strictly right of everything it needs. Fields run top to bottom as
// lanes. Inside a lane, a project continues its parent's row where the row is clear, and a second child branches into
// the next clear row below, so a chain reads as one straight line and a branch as an elbow. The cells a straight link
// runs through are kept clear, so no card ever sits on a link.
internal static class TechTreeLayout {
    private static ResearchCatalog? _catalog;
    private static TreeCard[] _cards = [];
    private static int[] _eraStart = [], _laneTop = [];
    private static bool[][] _cells = [];
    private static int _slots, _rows;

    internal static ReadOnlySpan<TreeCard> Cards { get { Refresh( ); return _cards; } }
    internal static TreeCard Card( ResearchTopic topic ) { Refresh( ); return _cards[(int)topic]; }
    internal static int Slots { get { Refresh( ); return _slots; } }
    internal static int Rows { get { Refresh( ); return _rows; } }
    internal static int EraSlot( ResearchEra era ) { Refresh( ); return _eraStart[(int)era]; }
    internal static int EraWidth( ResearchEra era ) { Refresh( ); return _eraStart[(int)era + 1] - _eraStart[(int)era]; }
    internal static int LaneTop( int lane ) { Refresh( ); return _laneTop[lane]; }
    // Whether a row has a card or a straight link anywhere in columns [first, last).
    internal static bool RowUsed( int row, int first, int last ) {
        Refresh( );
        var cells = _cells[row];
        for ( int slot = Math.Max( 0, first ); slot < Math.Min( last, cells.Length ); ++slot ) if ( cells[slot] ) return true;
        return false;
    }

    private static void Refresh( ) {
        var catalog = ResearchCatalog.Current;
        if ( ReferenceEquals( catalog, _catalog ) ) return;
        Build( catalog );
        _catalog = catalog;
    }

    private static void Build( ResearchCatalog catalog ) {
        int count = catalog.Count;
        // Depth inside the project's own era: how many same-era prerequisites stand in a line before it.
        var depth = new int[count];
        Array.Fill( depth, -1 );
        int Depth( int topic ) {
            if ( depth[topic] >= 0 ) return depth[topic];
            depth[topic] = 0; // a same-era cycle, which the catalog rejects, stops here
            int value = 0;
            foreach ( var required in catalog[(ResearchTopic)topic].Requires )
                if ( catalog[required].Era == catalog[(ResearchTopic)topic].Era ) value = Math.Max( value, Depth( (int)required ) + 1 );
            return depth[topic] = value;
        }
        int eras = (int)ResearchEra.Count;
        var width = new int[eras];
        for ( int topic = 0; topic < count; ++topic )
            width[(int)catalog[(ResearchTopic)topic].Era] = Math.Max( width[(int)catalog[(ResearchTopic)topic].Era], Depth( topic ) + 1 );
        _eraStart = new int[eras + 1];
        for ( int era = 0; era < eras; ++era ) _eraStart[era + 1] = _eraStart[era] + Math.Max( 1, width[era] );
        _slots = _eraStart[eras];
        var slot = new int[count];
        for ( int topic = 0; topic < count; ++topic ) slot[topic] = _eraStart[(int)catalog[(ResearchTopic)topic].Era] + depth[topic];

        // The parent a project hangs from: its rightmost prerequisite in the same field.
        var parent = new int[count];
        for ( int topic = 0; topic < count; ++topic ) {
            parent[topic] = -1;
            var branch = catalog[(ResearchTopic)topic].Branch;
            foreach ( var required in catalog[(ResearchTopic)topic].Requires )
                if ( catalog[required].Branch == branch && (parent[topic] < 0 || slot[(int)required] > slot[parent[topic]] ||
                     slot[(int)required] == slot[parent[topic]] && (int)required < parent[topic]) )
                    parent[topic] = (int)required;
        }
        var children = new List<int>[count];
        for ( int topic = 0; topic < count; ++topic ) children[topic] = [];
        for ( int topic = 0; topic < count; ++topic ) if ( parent[topic] >= 0 ) children[parent[topic]].Add( topic );
        foreach ( var list in children ) list.Sort( ( a, b ) => slot[a] != slot[b] ? slot[a].CompareTo( slot[b] ) : a.CompareTo( b ) );

        int lanes = (int)ResearchBranch.Count;
        var row = new int[count];
        var lane = new int[count];
        var cells = new List<bool[]>( );
        _laneTop = new int[lanes + 1];
        for ( int l = 0; l < lanes; ++l ) {
            _laneTop[l] = cells.Count;
            var laneCells = new List<bool[]>( );
            void Place( int topic, int minimum ) {
                int from = parent[topic] >= 0 ? slot[parent[topic]] + 1 : slot[topic];
                int r = minimum;
                for ( ; ; ++r ) {
                    while ( laneCells.Count <= r ) laneCells.Add( new bool[_slots] );
                    bool clear = true;
                    for ( int s = from; s <= slot[topic] && clear; ++s ) clear = !laneCells[r][s];
                    if ( clear ) break;
                }
                for ( int s = from; s <= slot[topic]; ++s ) laneCells[r][s] = true;
                row[topic] = r;
                lane[topic] = l;
                foreach ( int child in children[topic] ) Place( child, r );
            }
            var roots = new List<int>( );
            for ( int topic = 0; topic < count; ++topic )
                if ( (int)catalog[(ResearchTopic)topic].Branch == l && parent[topic] < 0 ) roots.Add( topic );
            roots.Sort( ( a, b ) => slot[a] != slot[b] ? slot[a].CompareTo( slot[b] ) : a.CompareTo( b ) );
            foreach ( int root in roots ) Place( root, 0 );
            foreach ( var r in laneCells ) cells.Add( r );
            for ( int topic = 0; topic < count; ++topic )
                if ( (int)catalog[(ResearchTopic)topic].Branch == l ) row[topic] += _laneTop[l];
        }
        _laneTop[lanes] = cells.Count;
        _rows = cells.Count;
        _cells = cells.ToArray( );
        _cards = new TreeCard[count];
        for ( int topic = 0; topic < count; ++topic )
            _cards[topic] = new( (ResearchTopic)topic, lane[topic], row[topic], slot[topic], parent[topic] );
    }
}

internal sealed class TechTreeView {
    // The first column on screen, and how many rows of the visible part of the tree are scrolled past.
    internal int Column;
    internal int Scroll;
    // Set when the desk selects a project from outside the tree, so the next frame brings it into view.
    internal bool Follow = true;
}

internal sealed partial class FleetHud {
    private static readonly Vector4 Wire = new( 0.2f, 0.32f, 0.42f, 1 );
    private static readonly Vector4 LaneRule = new( 0.13f, 0.2f, 0.27f, 1 );
    internal const float TreeTop = 122, TreePitch = 30, TreeCardHeight = 23, TreeLaneHeading = 13, TreeMinSlot = 183;

    private static (float Left, float Split, float Right, float Detail) TreeSplit( float w ) {
        float left = 16, detail = Math.Clamp( w * .27f, 170, 250 ), right = w - left - detail;
        return (left, right - 12, right, detail);
    }

    // How many columns fit beside the detail pane, and how wide each is.
    private static (int Columns, float Width) TreeColumns( float w ) {
        var (left, split, _, _) = TreeSplit( w );
        int columns = Math.Max( 2, (int)((split - left) / TreeMinSlot) );
        return (Math.Min( columns, TechTreeLayout.Slots ), (split - left) / Math.Min( columns, TechTreeLayout.Slots ));
    }

    // Puts the selected project's era at the left of the window, or its column in view when the era is wider than it.
    internal static void TreeShow( ResearchDesk desk, ResearchTopic topic, float w, float h, bool scrollRows = true ) {
        var (columns, _) = TreeColumns( w );
        var card = TechTreeLayout.Card( topic );
        int start = TechTreeLayout.EraSlot( ResearchCatalog.Current[topic].Era );
        if ( card.Slot >= start + columns ) start = card.Slot - columns + 1;
        desk.Tree.Column = Math.Clamp( start, 0, Math.Max( 0, TechTreeLayout.Slots - columns ) );
        if ( !scrollRows ) return;
        var lines = TreeLines( desk.Tree.Column, columns );
        int at = lines.FindIndex( line => line.Row == card.Row );
        int visible = TreeVisibleLines( h );
        if ( at >= 0 && (at < desk.Tree.Scroll || at >= desk.Tree.Scroll + visible) ) desk.Tree.Scroll = Math.Max( 0, at - visible / 3 );
        desk.Tree.Scroll = Math.Clamp( desk.Tree.Scroll, 0, Math.Max( 0, lines.Count - visible ) );
    }

    private static int TreeVisibleLines( float h ) => Math.Max( 4, (int)((h - 70 - TreeTop) / TreePitch) );

    // The rows the window shows: each lane that has something in the visible columns, its heading, then its used rows.
    // A heading is a line with Row = -1 - lane.
    private readonly record struct TreeLine( int Row, int Lane );
    private static List<TreeLine> TreeLines( int first, int columns ) {
        var lines = new List<TreeLine>( );
        int last = first + columns;
        for ( int lane = 0; lane < (int)ResearchBranch.Count; ++lane ) {
            bool headed = false;
            for ( int row = TechTreeLayout.LaneTop( lane ); row < TechTreeLayout.LaneTop( lane + 1 ); ++row ) {
                if ( !TechTreeLayout.RowUsed( row, first, last ) ) continue;
                if ( !headed ) { lines.Add( new( -1 - lane, lane ) ); headed = true; }
                lines.Add( new( row, lane ) );
            }
        }
        return lines;
    }

    // Where the tree draws a project in HUD units, or null when it is scrolled out of view. Drawing, clicks and links
    // all place projects with this.
    internal static (float X, float Y, float Width, float Height)? TreeCardRect( ResearchDesk desk, ResearchTopic topic, float w, float h ) {
        var (left, _, _, _) = TreeSplit( w );
        var (columns, slotWidth) = TreeColumns( w );
        var lines = TreeLines( desk.Tree.Column, columns );
        var rows = TreeRowTops( lines, desk.Tree.Scroll, h );
        return CardRect( TechTreeLayout.Card( topic ), desk.Tree.Column, columns, slotWidth, left, rows );
    }

    // The top of each visible tree row on screen, by row, with NaN for rows above or below the window.
    private static Dictionary<int, float> TreeRowTops( List<TreeLine> lines, int scroll, float h ) {
        var tops = new Dictionary<int, float>( );
        float y = TreeTop, bottom = h - 66;
        for ( int i = Math.Max( 0, scroll ); i < lines.Count; ++i ) {
            float tall = lines[i].Row < 0 ? TreeLaneHeading : TreePitch;
            if ( y + tall > bottom ) break;
            tops[lines[i].Row] = y;
            y += tall;
        }
        return tops;
    }

    private static (float X, float Y, float Width, float Height)? CardRect( TreeCard card, int first, int columns, float slotWidth, float left,
        Dictionary<int, float> rows ) {
        if ( card.Slot < first || card.Slot >= first + columns || !rows.TryGetValue( card.Row, out float top ) ) return null;
        return (left + (card.Slot - first) * slotWidth + 9, top + (TreePitch - TreeCardHeight) / 2, slotWidth - 18, TreeCardHeight);
    }

    private bool ResearchTechTree( ResearchDesk desk, FleetSimulation? fleet, float w, float h, float leftEdge, bool draw, Vector2? click,
        GraphicsCommandList? commands, PipelineState? pipeline, GpuResource? upload, int width, int height, int crossingDone ) {
        bool Hit( float x, float y, float wide, float tall ) => click is { } p && Contains( p / _canvas.Scale, x, y, wide, tall );
        if ( desk.Tree.Follow ) {
            TreeShow( desk, desk.Project, w, h );
            desk.Tree.Follow = false;
        }
        if ( EraTabs( desk, fleet, w, leftEdge, draw, click ) ) return false;
        var (left, split, right, detail) = TreeSplit( w );
        var (columns, slotWidth) = TreeColumns( w );
        var catalog = ResearchCatalog.Current;
        int first = desk.Tree.Column = Math.Clamp( desk.Tree.Column, 0, Math.Max( 0, TechTreeLayout.Slots - columns ) );
        var lines = TreeLines( first, columns );
        int visible = TreeVisibleLines( h );
        desk.Tree.Scroll = Math.Clamp( desk.Tree.Scroll, 0, Math.Max( 0, lines.Count - visible ) );
        var rows = TreeRowTops( lines, desk.Tree.Scroll, h );
        float bottom = h - 66;

        // Era headers across the top, as in a classic tech tree: one box per era over its columns, joined by arrows,
        // each with how much of it is done and what keeps it shut. Arrows at the ends page the window.
        float headTop = 92;
        for ( int era = 0; era < (int)ResearchEra.Count; ++era ) {
            int start = TechTreeLayout.EraSlot( (ResearchEra)era ), end = start + TechTreeLayout.EraWidth( (ResearchEra)era );
            int a = Math.Max( start, first ), b = Math.Min( end, first + columns );
            if ( a >= b ) continue;
            float x = left + (a - first) * slotWidth + 4, wide = (b - a) * slotWidth - 8;
            if ( draw ) {
                var topics = catalog.Era( (ResearchEra)era );
                int done = 0;
                if ( fleet is not null ) foreach ( var topic in topics ) if ( fleet.Researched( topic ) ) ++done;
                string? locked = fleet?.EraLock( (ResearchEra)era );
                bool current = era == (int)desk.Era;
                _canvas.Rect( x, headTop, wide, 24, current ? Active : Well );
                _canvas.Rect( x, headTop, 26, 24, locked is null ? ScienceTint * new Vector4( .45f, .45f, .45f, 1 ) : Disabled * new Vector4( .5f, .5f, .5f, 1 ), 3 );
                _canvas.FitText( RomanEra[era], x + 2, headTop + 8, 23, .9f, White );
                string heading = fleet is null ? ResearchDesk.EraTitles[era] : $"{ResearchDesk.EraTitles[era]}  {done}/{topics.Length}";
                if ( era == (int)ResearchEra.Interstellar && fleet is not null && locked is null && catalog.Crossing.Length > 0 )
                    heading = $"{ResearchDesk.EraTitles[era]}  CROSSING {crossingDone}/{catalog.Crossing.Length}";
                _canvas.FitText( heading, x + 31, headTop + 3, wide - 35, .9f, locked is null ? White : Disabled );
                _canvas.FitText( locked is not null ? _canvas.ShortReason( locked, wide - 35, .72f ) : (done == topics.Length && topics.Length > 0 ? "COMPLETE" : "OPEN"), x + 31, headTop + 14, wide - 35, .72f,
                    locked is null ? Label : EnergyTint );
                if ( fleet is not null && topics.Length > 0 ) _canvas.Rect( x + 26, headTop + 22, (wide - 26) * done / topics.Length, 2,
                    done == topics.Length ? SpaceDraw.Cyan : ScienceTint, 3 );
                // The arrow on to the next era.
                if ( end < first + columns && era + 1 < (int)ResearchEra.Count ) Arrow( x + wide + 1, headTop + 12, 7, ScienceTint );
            }
        }
        if ( first > 0 ) {
            if ( draw ) Button( left - 14, headTop + 2, 13, "<", true );
            if ( Hit( left - 14, headTop + 2, 13, 21 ) ) { desk.Tree.Column = Math.Max( 0, first - 1 ); return false; }
        }
        if ( first + columns < TechTreeLayout.Slots ) {
            if ( draw ) Button( split + 1, headTop + 2, 13, ">", true );
            if ( Hit( split + 1, headTop + 2, 13, 21 ) ) { desk.Tree.Column = first + 1; return false; }
        }

        // The selected project's unfinished prerequisites, so the way to it stands out wherever they sit.
        Span<ResearchTopic> path = stackalloc ResearchTopic[catalog.Count];
        int pathLength = fleet is null || fleet.Researched( desk.Project ) ? 0 : fleet.ResearchPath( desk.Project, path );
        var onPath = path[..pathLength];

        if ( draw ) {
            // Lane headings: the field's name and a rule across the tree.
            foreach ( var line in lines ) {
                if ( line.Row >= 0 || !rows.TryGetValue( line.Row, out float y ) ) continue;
                _canvas.Rect( left, y + TreeLaneHeading - 3, split - left, 1, LaneRule );
                _canvas.Text( ResearchLabels[line.Lane], left + 2, y + 1, .78f, Label );
            }
            // Links under the cards: dim ones first, then the selected project's and its path's on top.
            for ( int pass = 0; pass < 2; ++pass )
                foreach ( var card in TechTreeLayout.Cards )
                    foreach ( var required in catalog[card.Topic].Requires ) {
                        bool lit = card.Topic == desk.Project || required == desk.Project ||
                            onPath.Contains( card.Topic ) && onPath.Contains( required );
                        if ( (pass == 1) != lit ) continue;
                        var tint = card.Topic == desk.Project || onPath.Contains( card.Topic ) ? ScienceTint
                            : required == desk.Project ? Label : (int)required == card.Parent ? Wire * new Vector4( 1.35f, 1.35f, 1.35f, 1 ) : Wire;
                        TreeLink( TechTreeLayout.Card( required ), card, first, columns, slotWidth, left, rows, tint, pass == 1 ? 3u : 2u );
                    }
            foreach ( var card in TechTreeLayout.Cards ) {
                if ( CardRect( card, first, columns, slotWidth, left, rows ) is not var (x, y, wide, tall) ) continue;
                TreeNode( fleet, card.Topic, x, y, wide, tall, card.Topic == desk.Project, onPath.Contains( card.Topic ) );
            }
            // A scroll bar when the tree is taller than the window.
            if ( lines.Count > visible ) {
                float track = bottom - TreeTop, thumb = track * visible / lines.Count;
                _canvas.Rect( split + 4, TreeTop, 3, track, Well );
                _canvas.Rect( split + 4, TreeTop + (track - thumb) * desk.Tree.Scroll / Math.Max( 1, lines.Count - visible ), 3, thumb, SpaceDraw.Cyan );
            }
            _canvas.FitText( "CLICK A PROJECT FOR DETAILS / WHEEL SCROLLS / < > MOVE ACROSS ERAS", left, bottom + 6, split - left, .75f, Label );
        }
        foreach ( var card in TechTreeLayout.Cards ) {
            if ( CardRect( card, first, columns, slotWidth, left, rows ) is not var (x, y, wide, tall) ) continue;
            if ( Hit( x, y, wide, tall ) ) { desk.Project = card.Topic; desk.Era = catalog[card.Topic].Era; return false; }
        }
        return ResearchDetail( desk, fleet, w, h, left, split, right, detail, draw, click, commands, pipeline, upload, width, height, crossingDone );
    }

    private static readonly string[] RomanEra = ["I", "II", "III", "IV", "V", "VI", "VII"];

    // Wheel over the tree scrolls it a row at a time.
    internal static void ScrollTree( ResearchDesk desk, float w, float h, int steps ) {
        if ( desk.View != ResearchView.Tree ) return;
        var (columns, _) = TreeColumns( w );
        int count = TreeLines( desk.Tree.Column, columns ).Count;
        desk.Tree.Scroll = Math.Clamp( desk.Tree.Scroll + steps, 0, Math.Max( 0, count - TreeVisibleLines( h ) ) );
    }

    private void TreeNode( FleetSimulation? fleet, ResearchTopic topic, float x, float y, float wide, float tall, bool selected, bool path ) {
        var (state, tint) = ResearchState( fleet, topic );
        bool complete = state == "COMPLETE", locked = state == "LOCKED";
        bool ready = fleet is not null && !complete && fleet.ActiveResearch != topic && fleet.CanResearch( topic );
        _canvas.Rect( x, y, wide, tall, selected ? Active : complete ? new Vector4( 0.07f, 0.2f, 0.25f, 1 ) : Well );
        _canvas.Rect( x, y, 3, tall, fleet is null ? ScienceTint : tint, 3 );
        if ( selected ) Outline( x, y, wide, tall, White );
        else if ( path ) Outline( x, y, wide, tall, ScienceTint );
        else if ( ready ) Outline( x, y, wide, tall, Label );
        // What the project opens, as a small icon at the right: a hull, a ship part or a structure.
        string? survey = fleet?.MissingSurvey( topic );
        string? tag = survey is not null ? "SURVEY" : ResearchUnlocks.Tag( topic ) is { } unlock ? unlock.Split( ' ' )[0] : null;
        // The name has the card's whole width; the tag sits at the right of the status line below it.
        float tagWidth = tag is null ? 0 : _canvas.TextWidth( tag.Length, .6f ) + 4;
        _canvas.FitText( FleetSimulation.Tech( topic ).Name, x + 6, y + 4, wide - 9, .82f,
            locked ? Disabled : complete ? SpaceDraw.Cyan : White );
        if ( tag is not null ) _canvas.Text( tag, x + wide - tagWidth, y + 13, .6f, survey is not null ? EnergyTint : locked ? Disabled : Label );
        // Progress along the bottom: the running project fills as it goes, finished ones stay full, others show what
        // the faction has put in toward them.
        if ( fleet is not null ) {
            float done = complete ? 1 : fleet.ActiveResearch == topic ? Math.Clamp( fleet.ResearchProgress, 0, 1 ) : fleet.ShelvedProgress( topic );
            _canvas.Rect( x + 3, y + tall - 5, wide - 6, 2, LaneRule, 3 );
            if ( done > 0 ) _canvas.Rect( x + 3, y + tall - 5, (wide - 6) * done, 2, complete ? SpaceDraw.Cyan : ScienceTint, 3 );
            string line = complete ? "DONE" : fleet.ActiveResearch == topic ? $"{fleet.ResearchProgress:P0}" :
                fleet.ResearchShelved( topic ) ? $"PAUSED {fleet.ShelvedProgress( topic ):P0}" : ready ? "READY" : locked ? "LOCKED" : "BLOCKED";
            _canvas.FitText( line, x + 6, y + 13, wide - 14 - tagWidth, .6f, complete ? SpaceDraw.Cyan : ready || fleet.ActiveResearch == topic ? ScienceTint : locked ? Disabled : EnergyTint );
        }
    }

    // A right-angled link from a prerequisite's right edge to a project's left edge, with an arrowhead. A straight
    // link inside a field runs along the row the layout kept clear; any other runs down the column gap after the
    // prerequisite, along the gap above the project's row, and down the column gap before it, so it never crosses a card.
    private void TreeLink( TreeCard from, TreeCard to, int first, int columns, float slotWidth, float left, Dictionary<int, float> rows,
        Vector4 tint, uint layer ) {
        if ( to.Slot < first || to.Slot >= first + columns || !rows.TryGetValue( to.Row, out float toTop ) ) return;
        void HLine( float x0, float x1, float y ) => _canvas.Rect( MathF.Min( x0, x1 ), y, MathF.Abs( x1 - x0 ) + 1, 1, tint, layer );
        void VLine( float x, float y0, float y1 ) => _canvas.Rect( x, MathF.Min( y0, y1 ), 1, MathF.Abs( y1 - y0 ) + 1, tint, layer );
        float targetX = left + (to.Slot - first) * slotWidth + 9, targetMid = toTop + TreePitch / 2;
        float before = targetX - 5; // the column gap just left of the project
        bool sourceShown = from.Slot >= first && rows.TryGetValue( from.Row, out _ );
        if ( !sourceShown ) {
            // The prerequisite is off screen: a short stub in from the left of the project's column.
            HLine( before - 4, targetX - 4, targetMid );
            Arrow( targetX - 4, targetMid, 4, tint, layer );
            return;
        }
        float fromTop = rows[from.Row];
        float sourceRight = left + (from.Slot - first + 1) * slotWidth - 9, sourceMid = fromTop + TreePitch / 2;
        float after = sourceRight + 5; // the column gap just right of the prerequisite
        if ( from.Row == to.Row ) HLine( sourceRight, targetX - 4, sourceMid );
        else if ( (int)from.Topic == to.Parent ) {
            HLine( sourceRight, after, sourceMid );
            VLine( after, sourceMid, targetMid );
            HLine( after, targetX - 4, targetMid );
        } else {
            float gap = toTop + (to.Row > from.Row ? 1 : TreePitch - 2);
            HLine( sourceRight, after, sourceMid );
            VLine( after, sourceMid, gap );
            HLine( after, before, gap );
            VLine( before, gap, targetMid );
            HLine( before, targetX - 4, targetMid );
        }
        Arrow( targetX - 4, targetMid, 4, tint, layer );
    }

    // A small arrowhead pointing right, its tip at (x, y).
    private void Arrow( float x, float y, float size, Vector4 tint, uint layer = 3 ) {
        for ( int i = 0; i < (int)size; ++i ) {
            float half = size - 1 - i;
            _canvas.Rect( x - size + i, y - half, 1, 2 * half + 1, tint, layer );
        }
    }

    private void Outline( float x, float y, float wide, float tall, Vector4 tint ) {
        _canvas.Rect( x, y, wide, 1, tint, 3 );
        _canvas.Rect( x, y + tall - 1, wide, 1, tint, 3 );
        _canvas.Rect( x, y, 1, tall, tint, 3 );
        _canvas.Rect( x + wide - 1, y, 1, tall, tint, 3 );
    }
}
