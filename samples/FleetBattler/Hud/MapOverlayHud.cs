using System.Numerics;

namespace FleetBattler;

// The map's overlays on the flight HUD: the strip of toggles under the clock, the production readout under each world's
// name, and the markers on hostile contacts, with pointers at the edge of the screen for those out of view.
internal sealed partial class FleetHud {
    private static readonly Vector4 HostileTint = new( 1, 0.38f, 0.24f, 1 );
    // Wedges pointing right, down-right, down and so on round the clock in steps of 45 degrees, screen y down.
    private static readonly ulong[] Pointers = [
        0x1061c7870604, 0x3e78e182000, 0x41c7dfc000, 0xf8f0e0c08000, 0x40c1c3c70c10, 0x830e3cf80, 0x7f7c70400, 0x2060e1e3e
    ];
    private const float ToggleSize = 21, TogglePitch = 24, StripY = 59;

    // Where the strip sits: just under the top bar, centred below the clock, since the bar itself is full at the
    // smallest windows (name and stores on the left, the command tabs on the right). Map labels keep clear of it. A
    // window too narrow to fit it between the fleet list and the right-hand panels shows no strip, and all overlays stay
    // as they were.
    private static Vector4 OverlayStrip( Layout layout ) {
        int count = MapOverlays.All.Count;
        float width = count * TogglePitch - (TogglePitch - ToggleSize), x = layout.ClockX + 92 - width / 2;
        return x - 4 < 175 || x + width + 4 > layout.Right - 4 ? default : new( x, StripY, width, ToggleSize );
    }

    private static bool HasOverlays( FleetSimulation fleet ) => fleet.Frontier && !fleet.ChartOnly;

    private void DrawOverlayStrip( Layout layout, HudLayers layers ) {
        var strip = OverlayStrip( layout );
        if ( strip.Z <= 0 ) return;
        PanelAt( strip.X - 4, strip.Y - 4, strip.Z + 8, strip.W + 8, SpaceDraw.Cyan );
        for ( int i = 0; i < MapOverlays.All.Count; ++i ) {
            var overlay = MapOverlays.All[i];
            bool on = (layers & overlay.Layer) != 0;
            float left = strip.X + i * TogglePitch;
            _canvas.Rect( left, StripY, ToggleSize, ToggleSize, on ? Active : Well );
            Icon( overlay.Icon, left + 5, StripY + 5, 11, on ? SpaceDraw.Cyan : Disabled );
            if ( on ) _canvas.Rect( left + 3, StripY + 18, ToggleSize - 6, 1, SpaceDraw.Cyan, 3 );
        }
    }

    // The name and state of the toggle under the pointer, under the strip, drawn last so it sits over the map.
    private void DrawOverlayHint( Layout layout, HudLayers layers, Vector2? pointer ) {
        if ( pointer is not { } at || HitOverlays( layout, at / _canvas.Scale ) is not { Action: HudAction.ToggleLayer } hit ) return;
        var overlay = MapOverlays.All.First( o => (int)o.Layer == hit.Index );
        string text = $"{overlay.Label} / {overlay.Hint} / {((layers & overlay.Layer) != 0 ? "ON" : "OFF")}";
        float width = _canvas.TextWidth( text.Length, 0.9f ) + 12;
        float x = Math.Clamp( at.X / _canvas.Scale - width / 2, 14, layout.Width - 14 - width );
        _canvas.Overlay = 1;
        PanelAt( x, StripY + ToggleSize + 8, width, 17, SpaceDraw.Cyan );
        _canvas.Text( text, x + 6, StripY + ToggleSize + 13, 0.9f, White );
        _canvas.Overlay = 0;
    }

    private static HudHit HitOverlays( Layout layout, Vector2 p ) {
        var strip = OverlayStrip( layout );
        for ( int i = 0; i < MapOverlays.All.Count && strip.Z > 0; ++i )
            if ( Contains( p, strip.X + i * TogglePitch, StripY, ToggleSize, ToggleSize ) ) return new( HudAction.ToggleLayer, (int)MapOverlays.All[i].Layer );
        return default;
    }

    internal static void ResolveMapBodies( in FlightHudFrame frame, float scale, Span<int> owner, Span<bool> pinned ) {
        pinned.Clear( );
        if ( !frame.Fleet.TrueScale ) {
            for ( int i = 0; i < owner.Length; ++i ) owner[i] = i;
            return;
        }
        var fleet = frame.Fleet;
        var system = fleet.Physical.Ephemeris;
        float worldPerUiPixel = frame.WorldPerPixel * scale;
        for ( int i = 0; i < owner.Length; ++i ) {
            owner[i] = i;
            if ( i == frame.TrackedBody || fleet.CatalogBody( i ).Parent is not (> 0 and var host) ) continue;
            var orbit = system.Orbits[i];
            double extent = orbit.Apoapse;
            if ( i == frame.Planet || extent >= 42 * worldPerUiPixel ) {
                // Short-period moons keep their yield readouts on the side of the parent's orbit at map zoom; their names
                // and markers still go round with them.
                pinned[i] = extent <= 420 * worldPerUiPixel && system.Period( i ) < 3 * 86400;
                continue;
            }
            owner[i] = host;
        }
    }

    internal static void CombineMapProduction( ReadOnlySpan<int> owner, Span<BodyOutput> totals, Span<bool> includesMoons ) {
        includesMoons.Clear( );
        for ( int body = 1; body < owner.Length; ++body ) {
            var output = totals[body];
            if ( !output.Any ) continue;
            int bucket = body;
            while ( owner[bucket] != bucket ) bucket = owner[bucket];
            if ( bucket == body ) continue;
            totals[bucket] += output;
            totals[body] = default;
            includesMoons[bucket] = true;
        }
    }

    // A world's yield per cycle as icons and numbers in a strip centred at x, from top y. Returns the strip's height, or
    // 0 when there was nothing to show or no room for it.
    // Four corner ticks round a small moon, so a body a few pixels across can be seen and clicked.
    private void MoonMarker( float x, float y, float r, Vector4 tint ) {
        const float tick = 3;
        for ( int corner = 0; corner < 4; ++corner ) {
            float sx = (corner & 1) == 0 ? -1 : 1, sy = corner < 2 ? -1 : 1;
            float cx = x + sx * r, cy = y + sy * r;
            _canvas.Rect( sx < 0 ? cx : cx - tick, cy, tick, 1, tint, 1 );
            _canvas.Rect( cx, sy < 0 ? cy : cy - tick, 1, tick, tint, 1 );
        }
    }

    private float ProductionReadout( float x, float y, BodyOutput output, bool includesMoons, Layout layout, FleetSimulation fleet, int planet,
        bool selected, bool details, bool flightPlan ) {
        if ( !output.Any ) return 0;
        Span<char> digits = stackalloc char[8];
        float width = 4;
        if ( includesMoons ) width += _canvas.TextWidth( 3, .85f ) + 5;
        if ( output.Ore > 0 ) width += Item( output.Ore, digits );
        if ( output.Energy > 0 ) width += Item( output.Energy, digits );
        if ( output.Science > 0 ) width += Item( output.Science, digits );
        var box = new Vector4( x - width / 2, y, width, 13 );
        if ( box.X < 0 || box.X + box.Z > layout.Width || layout.BlocksMapLabel( box, fleet, planet, selected, details, flightPlan ) ||
             !_canvas.PlaceLabel( box ) ) return 0;
        _canvas.Rect( box.X, box.Y, box.Z, box.W, Panel, 1 );
        float left = box.X + 4;
        if ( includesMoons ) {
            _canvas.Text( "SYS", left, y + 4, .85f, Label );
            left += _canvas.TextWidth( 3, .85f ) + 5;
        }
        if ( output.Ore > 0 ) left = Draw( left, HudIcon.Ore, output.Ore, OreTint, digits );
        if ( output.Energy > 0 ) left = Draw( left, HudIcon.Energy, output.Energy, EnergyTint, digits );
        if ( output.Science > 0 ) Draw( left, HudIcon.Science, output.Science, ScienceTint, digits );
        return box.W;

        float Item( int value, Span<char> digits ) {
            fleet.ProductionRate( value ).TryFormat( digits, out int length, "0.##", System.Globalization.CultureInfo.InvariantCulture );
            return 9 + _canvas.TextWidth( length, 0.85f ) + 4;
        }
        float Draw( float at, HudIcon icon, int value, Vector4 tint, Span<char> digits ) {
            Icon( icon, at, y + 3, 7, tint );
            fleet.ProductionRate( value ).TryFormat( digits, out int length, "0.##", System.Globalization.CultureInfo.InvariantCulture );
            _canvas.Text( digits[..length], at + 9, y + 4, 0.85f, tint );
            return at + 9 + _canvas.TextWidth( length, 0.85f ) + 4;
        }
    }

    private Vector2?[] _trafficCells = [];
    private HashSet<CivilianContact> _drawnTraffic = [], _previousTraffic = [];
    private FleetSimulation? _trafficSystem;

    // Small neutral marks keep civilian traffic readable without competing with names or hostile alerts.
    // One mark per screen cell, with the inspected contact taking priority over other traffic.
    private void DrawHauls( Layout layout, in FlightHudFrame frame, HudPanels panels ) {
        var fleet = frame.Fleet;
        if ( fleet != _trafficSystem ) {
            _trafficSystem = fleet;
            _drawnTraffic.Clear( );
        }
        (_drawnTraffic, _previousTraffic) = (_previousTraffic, _drawnTraffic);
        _drawnTraffic.Clear( );
        if ( frame.Hauls.IsEmpty ) return;
        int planet = frame.Planet;
        bool selected = frame.SelectionCount != 0, flightPlan = frame.SurveyUnit is not null, details = panels.ShipDetails;
        const float cellSize = 12;
        int columns = (int)MathF.Ceiling( layout.Width / cellSize );
        int cells = columns * (int)MathF.Ceiling( layout.Bottom / cellSize );
        if ( cells > _trafficCells.Length ) _trafficCells = new Vector2?[cells];
        _trafficCells.AsSpan( 0, cells ).Clear( );
        int inspected = -1;
        for ( int i = 0; i < frame.Hauls.Length; ++i )
            if ( frame.Hauls[i].Contact == panels.InspectedTraffic ) { inspected = i; break; }
        for ( int order = -1; order < frame.Hauls.Length * 2; ++order ) {
            int i = order < 0 ? inspected : order % frame.Hauls.Length;
            if ( i < 0 || order >= 0 && i == inspected ) continue;
            var haul = frame.Hauls[i];
            bool alreadyVisible = _previousTraffic.Contains( haul.Contact );
            if ( order >= 0 && (order < frame.Hauls.Length) != alreadyVisible ) continue;
            var at = haul.Pixel / _canvas.Scale;
            if ( Blocked( new( at.X - 4, at.Y - 4, 8, 8 ) ) ) continue;
            int cell = (int)(at.Y / cellSize) * columns + (int)(at.X / cellSize);
            if ( !ReserveMark( at, cell, alreadyVisible ? 9 : 12 ) ) continue;
            frame.HaulHits[i] = true;
            _drawnTraffic.Add( haul.Contact );
            bool focused = i == inspected;
            Vector4 tint = focused ? SpaceDraw.Cyan : new( .55f, .68f, .72f, .75f );
            float radius = focused ? 3 : 2;
            _canvas.Rect( at.X - radius, at.Y - .5f, 2 * radius, 1, tint );
            _canvas.Rect( at.X - .5f, at.Y - radius, 1, 2 * radius, tint );
            if ( focused && haul.Heading != Vector2.Zero ) {
                var arrow = at + haul.Heading * 11;
                if ( Blocked( new( arrow.X - 4, arrow.Y - 4, 8, 8 ) ) ) continue;
                int wedge = ((int)MathF.Round( MathF.Atan2( haul.Heading.Y, haul.Heading.X ) / (MathF.PI / 4) ) + 8) % 8;
                _canvas.Icon( Pointers[wedge], arrow.X - 4, arrow.Y - 4, 8, tint );
            }
        }

        bool ReserveMark( Vector2 at, int cell, float gap ) {
            int row = cell / columns, column = cell % columns;
            for ( int y = Math.Max( 0, row - 1 ); y <= row + 1 && y * columns < cells; ++y )
                for ( int x = Math.Max( 0, column - 1 ); x <= Math.Min( columns - 1, column + 1 ); ++x ) {
                    int slot = y * columns + x;
                    if ( slot >= cells || _trafficCells[slot] is not { } mark ) continue;
                    if ( slot == cell || Vector2.DistanceSquared( at, mark ) < gap * gap ) return false;
                }
            _trafficCells[cell] = at;
            return true;
        }

        bool Blocked( Vector4 box ) => box.X < 0 || box.Y < 57 || box.X + box.Z > layout.Width || box.Y + box.W > layout.Bottom ||
            layout.BlocksMapLabel( box, fleet, planet, selected, details, flightPlan );
    }

    // Hostile squads: a reticle on each one in view, tagged with its faction and strength, and a wedge at the edge of the
    // map pointing the way to each one out of view. Markers and tags stay off the panels.
    private void DrawContacts( Layout layout, in FlightHudFrame frame, HudPanels panels ) {
        var fleet = frame.Fleet;
        int planet = frame.Planet;
        bool selected = frame.SelectionCount != 0, flightPlan = frame.SurveyUnit is not null, details = panels.ShipDetails;
        float top = 57, bottom = layout.Bottom - 4, left = 14, right = layout.Width - 14;
        var middle = new Vector2( layout.Width / 2, (top + bottom) / 2 );
        Span<char> tag = stackalloc char[16];
        for ( int i = 0; i < frame.Contacts.Length; ++i ) {
            var contact = frame.Contacts[i];
            bool hostile = fleet.IsHostile( (int)FactionId.Sol, (int)contact.Faction );
            bool inspected = frame.InspectedForeign is { } seen && fleet.SquadronOf( seen.Ship ) == contact.Squad;
            var tint = hostile ? HostileTint : Label;
            if ( inspected ) tint = SpaceDraw.Cyan;
            if ( !contact.OnScreen && !hostile ) continue;
            var at = contact.Pixel / _canvas.Scale;
            int length = Tag( fleet.FactionName( contact.Faction ), contact, tag );
            if ( contact.OnScreen ) {
                if ( Blocked( new( at.X - 6, at.Y - 6, 12, 12 ) ) ) continue;
                if ( i < frame.ContactHits.Length ) frame.ContactHits[i] = true;
                Icon( HudIcon.Target, at.X - 6, at.Y - 6, 12, tint );
                var box = new Vector4( at.X + 9, at.Y - 7, _canvas.TextWidth( length, 0.85f ) + 6, 12 );
                if ( box.X + box.Z <= layout.Width && !Blocked( box ) && _canvas.PlaceLabel( box ) ) {
                    _canvas.Rect( box.X, box.Y, box.Z, box.W, Panel, 1 );
                    _canvas.Text( tag[..length], box.X + 3, box.Y + 3, 0.85f, tint );
                }
                continue;
            }
            var way = at - middle;
            if ( way.LengthSquared( ) < 1e-6f ) continue;
            float reach = MathF.Min( way.X > 0 ? (right - 8 - middle.X) / way.X : way.X < 0 ? (left + 8 - middle.X) / way.X : float.MaxValue,
                way.Y > 0 ? (bottom - 8 - middle.Y) / way.Y : way.Y < 0 ? (top + 8 - middle.Y) / way.Y : float.MaxValue );
            var edge = middle + way * MathF.Min( reach, 1 );
            var inward = -Vector2.Normalize( way );
            int step = 0;
            while ( step++ < 40 && Blocked( new( edge.X - 6, edge.Y - 6, 12, 12 ) ) ) edge += inward * 10;
            if ( step > 40 ) continue;
            int wedge = ((int)MathF.Round( MathF.Atan2( way.Y, way.X ) / (MathF.PI / 4) ) + 8) % 8;
            _canvas.Rect( edge.X - 7, edge.Y - 7, 14, 14, Panel, 1 );
            _canvas.Icon( Pointers[wedge], edge.X - 5, edge.Y - 5, 10, HostileTint );
            float width = _canvas.TextWidth( length, 0.85f ) + 6;
            var label = new Vector4( way.X > 0 ? edge.X - 9 - width : edge.X + 9, edge.Y - 6, width, 12 );
            if ( !Blocked( label ) && _canvas.PlaceLabel( label ) ) {
                _canvas.Rect( label.X, label.Y, label.Z, label.W, Panel, 1 );
                _canvas.Text( tag[..length], label.X + 3, label.Y + 3, 0.85f, HostileTint );
            }
        }

        bool Blocked( Vector4 box ) => box.X < 0 || box.Y < 0 || box.X + box.Z > layout.Width ||
            layout.BlocksMapLabel( box, fleet, planet, selected, details, flightPlan );
    }

    private void DrawContactPath( Layout layout, in FlightHudFrame frame ) {
        var fleet = frame.Fleet;
        bool filed = frame.InspectedHaul is { } haul && MapContacts.FilesFlightPlan( fleet, haul );
        var tint = filed ? new Vector4( .44f, .78f, .86f, .75f ) : new( .92f, .67f, .42f, .7f );
        for ( int i = 1; i < frame.ContactPath.Length; ++i ) {
            var start = frame.ContactPath[i - 1] / _canvas.Scale;
            var end = frame.ContactPath[i] / _canvas.Scale;
            float distance = Vector2.Distance( start, end );
            if ( !float.IsFinite( distance ) || distance > layout.Width ) continue;
            int steps = Math.Clamp( (int)(distance / (filed ? 3 : 8)), 1, 100 );
            for ( int step = 0; step < steps; ++step ) {
                var at = Vector2.Lerp( start, end, (float)step / steps );
                var mark = new Vector4( at.X, at.Y, filed ? 1.4f : 2, filed ? 1.4f : 2 );
                if ( at.X < 0 || at.X > layout.Width || at.Y < 57 || at.Y > layout.Bottom - 3 ||
                     layout.BlocksMapLabel( mark, fleet, frame.Planet, false, false, false ) ) continue;
                _canvas.Rect( mark.X, mark.Y, mark.Z, mark.W, tint, 1 );
            }
        }
    }

    // A contact's tag: the first word of its faction's name and how many ships it has.
    private static int Tag( string faction, in MapContact contact, Span<char> output ) {
        var name = faction.AsSpan( );
        int space = name.IndexOf( ' ' );
        if ( space > 0 ) name = name[..space];
        name = name[..Math.Min( name.Length, 10 )];
        name.CopyTo( output );
        output[name.Length] = ' ';
        contact.Ships.TryFormat( output[(name.Length + 1)..], out int digits );
        return name.Length + 1 + digits;
    }
}
