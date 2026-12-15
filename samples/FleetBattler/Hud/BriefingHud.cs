using System.Numerics;

namespace FleetBattler;

internal readonly record struct Briefing( string Title, string Source, string Body, ContentArt Artwork,
    string Accept, string Dismiss, string AcceptEffect = "", string DismissEffect = "", bool EscapeDismisses = true, bool Later = false );

internal sealed partial class FleetHud {
    private static Vector4 BriefingArea( Layout layout ) {
        float width = MathF.Min( 504, layout.Width - 28 );
        float height = MathF.Min( 370, layout.Height - 22 );
        return new( (layout.Width - width) / 2, (layout.Height - height) / 2, width, height );
    }

    private void DrawBriefing( Layout layout, Briefing briefing ) {
        var area = BriefingArea( layout );
        float x = area.X, y = area.Y, width = area.Z, height = area.W;
        bool compact = height < 300;
        float artHeight = compact ? 50 : 112;
        _canvas.Overlay = 3;
        PanelAt( x, y, width, height, EnergyTint );
        _canvas.Rect( x + 2, y + 1, width - 3, 45, Well );
        Icon( briefing.Artwork == ContentArt.Receiver ? HudIcon.Signal : HudIcon.Log, x + 13, y + 11, 15, EnergyTint );
        // A choice opened from the decisions list can be put back there undecided.
        float titleWidth = briefing.Later ? width - 48 - LaterWidth - 6 : width - 48;
        _canvas.FitText( briefing.Title, x + 36, y + 12, titleWidth, 1.6f, White );
        _canvas.FitText( briefing.Source, x + 36, y + 31, titleWidth, 1, Label );
        if ( briefing.Later ) Button( x + width - LaterWidth - 10, y + 12, LaterWidth, "LATER", true );
        Art( (Tile)briefing.Artwork, x + 12, y + 53, width - 24, artHeight, crop: true );
        float bodyY = y + 62 + artHeight, buttonY = y + height - 80;
        _canvas.WrapText( briefing.Body, x + 14, bodyY, width - 28, buttonY - bodyY - 5, 1, White );
        Choice( buttonY, briefing.Accept, briefing.AcceptEffect, EnergyTint );
        Choice( buttonY + 34, briefing.Dismiss, briefing.DismissEffect, SpaceDraw.Cyan );
        _canvas.Overlay = 0;

        void Choice( float top, string name, string effect, Vector4 tint ) {
            _canvas.Rect( x + 12, top, width - 24, 29, Well, 2 );
            _canvas.Rect( x + 12, top, 2, 29, tint, 3 );
            _canvas.FitText( name, x + 21, top + (effect.Length == 0 ? 10 : 5), width - 40, 1.05f, tint );
            if ( effect.Length > 0 ) _canvas.FitText( effect, x + 21, top + 17, width - 40, 0.9f, Label );
        }
    }

    private const float LaterWidth = 58;

    internal static HudHit HitBriefing( Vector2 pixel, int width, int height, bool later = false ) {
        if ( width < 350 || height < 240 ) return new( HudAction.Panel );
        float scale = HudCanvas.ScaleFor( width, height );
        return HitBriefing( new( width / scale, height / scale ), pixel / scale, later );
    }

    // Index 1 accepts, 0 takes the other choice and 2 puts a deferrable briefing back undecided.
    private static HudHit HitBriefing( Layout layout, Vector2 p, bool later ) {
        var area = BriefingArea( layout );
        if ( later && Contains( p, area.X + area.Z - LaterWidth - 10, area.Y + 12, LaterWidth, 21 ) ) return new( HudAction.Briefing, 2 );
        if ( Contains( p, area.X + 12, area.Y + area.W - 80, area.Z - 24, 29 ) ) return new( HudAction.Briefing, 1 );
        if ( Contains( p, area.X + 12, area.Y + area.W - 46, area.Z - 24, 29 ) ) return new( HudAction.Briefing, 0 );
        return new( HudAction.Panel );
    }
}
