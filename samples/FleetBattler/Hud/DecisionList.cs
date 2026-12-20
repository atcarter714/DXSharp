using System.Numerics;

namespace FleetBattler;

// One choice waiting on the player, as the list under the flight plan shows it: an icon, a line saying what it is, how
// long until it lapses (-1 for never) and whether the player has opened it yet.
internal readonly record struct DecisionRow( HudIcon Icon, string Summary, int TicksLeft, bool Fresh );

// The decisions list: offers, charters and requests that wait on the player, stacked under the flight plan on the left.
// A row opens its full briefing with the choices; a row drops off when its choice is made, lapses or no longer applies.
internal sealed partial class FleetHud {
    internal const float DecisionHeader = 18, DecisionPitch = 32, DecisionRowHeight = 29, DecisionWidth = 157;
    internal const int DecisionMaxRows = 5;

    private void DrawDecisions( Layout layout, FleetSimulation fleet, IReadOnlyList<DecisionRow> rows ) {
        int shown = layout.DecisionRows( fleet, rows.Count );
        if ( shown == 0 ) return;
        float top = layout.DecisionTop( fleet );
        PanelAt( 14, top, DecisionWidth, DecisionHeader + shown * DecisionPitch + 3, EnergyTint );
        Span<char> text = stackalloc char[24];
        int length;
        if ( rows.Count > shown ) text.TryWrite( $"DECISIONS / {rows.Count - shown} MORE", out length );
        else length = CopyStatus( "DECISIONS", text );
        _canvas.Text( text[..length], 23, top + 6, 1, White );
        for ( int i = 0; i < shown; ++i ) {
            var row = rows[i];
            float y = top + DecisionHeader + i * DecisionPitch;
            _canvas.Rect( 18, y, DecisionWidth - 8, DecisionRowHeight, row.Fresh ? Active : Well );
            if ( row.Fresh ) _canvas.Rect( 18, y, 2, DecisionRowHeight, EnergyTint, 3 );
            Icon( row.Icon, 23, y + 8, 12, row.Fresh ? EnergyTint : Label );
            // The line wraps to a second row rather than losing its end; an offer that lapses drains a bar along the bottom.
            _canvas.WrapText( row.Summary, 40, y + 4, DecisionWidth - 30, DecisionRowHeight - 5, .9f, row.Fresh ? White : Label );
            if ( row.TicksLeft >= 0 ) {
                float left = Math.Clamp( (float)row.TicksLeft / Math.Max( 1, Pacing.Table.OfferLapseTicks ), 0, 1 );
                _canvas.Rect( 40, y + DecisionRowHeight - 3, (DecisionWidth - 30) * left, 2, left < .2f ? SpaceDraw.Amber : EnergyTint, 3 );
            }
        }
    }

    private static HudHit HitDecisions( Layout layout, Vector2 p, FleetSimulation fleet, int count ) {
        int shown = layout.DecisionRows( fleet, count );
        float top = layout.DecisionTop( fleet );
        if ( shown == 0 || !Contains( p, 14, top, DecisionWidth, DecisionHeader + shown * DecisionPitch + 3 ) ) return default;
        float row = p.Y - top - DecisionHeader;
        return row >= 0 && row % DecisionPitch < DecisionRowHeight ? new( HudAction.Decision, (int)(row / DecisionPitch) ) : new( HudAction.Panel );
    }

    private readonly partial record struct Layout {
        // Under the flight plan's place, whether or not a ship's plan shows there, so the rows stay where the player found them.
        internal float DecisionTop( FleetSimulation fleet ) => FlightCardTop( fleet ) + 80;
        internal int DecisionRows( FleetSimulation fleet, int count ) => !fleet.Frontier ? 0 :
            Math.Clamp( (int)((Bottom - DecisionTop( fleet ) - DecisionHeader - 3) / DecisionPitch), 0, Math.Min( count, DecisionMaxRows ) );
        internal float DecisionHeight( FleetSimulation fleet, int count ) =>
            DecisionRows( fleet, count ) is var rows and > 0 ? DecisionHeader + rows * DecisionPitch + 3 : 0;
    }
}
