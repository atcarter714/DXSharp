using System.Numerics;
using DXSharp.Graphics;

namespace FleetBattler;

internal sealed partial class FleetHud {
    internal static SampledTexture2D LoadMenuArtwork( GraphicsDevice device, GraphicsCommandList commands ) {
        using var input = File.OpenRead( Path.Combine( AppContext.BaseDirectory, "Art", "FlightDeck.jpg" ) );
        var image = StbImageSharp.ImageResult.FromStream( input, StbImageSharp.ColorComponents.RedGreenBlueAlpha );
        return device.CreateSampledTexture2D( commands, (uint)image.Width, (uint)image.Height, image.Data, srgb: true );
    }

    private static (float X, float Y, float Width) MenuLayout( int width, int height ) {
        float scale = HudCanvas.ScaleFor( width, height );
        float w = width / scale, h = height / scale;
        return (w * 0.075f, Math.Max( 12, (h - 385) / 2 ), Math.Min( 310, w * 0.54f ));
    }

    internal static int MenuVolumeStep( int width, int height, int pixelX ) {
        var (x, _, w) = MenuLayout( width, height );
        float local = pixelX / HudCanvas.ScaleFor( width, height ) - x;
        return local < 36 ? -5 : local >= w - 36 ? 5 : 0;
    }

    internal static int MenuHit( int width, int height, Vector2 pixel, int count ) {
        var p = pixel / HudCanvas.ScaleFor( width, height );
        var (x, y, w) = MenuLayout( width, height );
        float row = p.Y - y - 64;
        return p.X >= x && p.X < x + w && row >= 0 && row % 35 < 30 && row / 35 < count ? (int)(row / 35) : -1;
    }

    internal void DrawMenu( GraphicsCommandList commands, PipelineState pipeline, GpuResource upload, SampledTexture2D artwork, int width, int height,
        GameScreen screen, string scenario, string description, ReadOnlySpan<string> actions, int focus, string quote ) {
        _canvas.Begin( width, height );
        var (x, y, w) = MenuLayout( width, height );
        float right = x + w + 22, available = width / _canvas.Scale - right - x;
        bool loading = screen == GameScreen.Loading;
        _canvas.Text( screen == GameScreen.PauseMenu ? "FLIGHT PAUSED" : "FLEET BATTLER", x, y, 3.1f, White );
        _canvas.FitText( scenario, x, y + 38, w, 1.3f, SpaceDraw.Cyan );
        float side = Math.Min( available, 236 );
        _canvas.AddPixels( new Vector4( right, y, side, side ) * _canvas.Scale, White, screen == GameScreen.PauseMenu ? 1u : 0u, 0, GlyphKind.Artwork );
        _canvas.WrapText( loading ? quote : description, right, y + side + 13, available, 110, 1.15f, Label );
        if ( loading ) _canvas.Text( "PREPARING FLIGHT", x, y + 78, 1.6f, White );
        else for ( int i = 0; i < actions.Length; ++i ) {
            float top = y + 64 + 35 * i;
            _canvas.Rect( x, top, w, 30, i == focus ? Active : Well );
            if ( i == focus ) _canvas.Rect( x, top, 3, 30, SpaceDraw.Cyan, 3 );
            if ( actions[i].StartsWith( "MUSIC ", StringComparison.Ordinal ) ) {
                _canvas.Rect( x + 4, top + 4, 28, 22, Well );
                _canvas.Rect( x + w - 32, top + 4, 28, 22, Well );
                _canvas.Text( "-", x + 14, top + 10, 1.3f, White );
                _canvas.Text( "+", x + w - 22, top + 10, 1.3f, White );
                _canvas.FitText( actions[i], x + 42, top + 10, w - 84, 1.3f, i == focus ? White : Label );
            } else _canvas.FitText( actions[i], x + 12, top + 10, w - 23, 1.3f, i == focus ? White : Label );
        }
        if ( screen == GameScreen.MainMenu ) _canvas.WrapText( quote, x, y + 76 + 35 * actions.Length, width / _canvas.Scale - 2*x, 45, 1, Label );
        Submit( commands, pipeline, upload, width, height, artwork );
    }
}
