using System.Numerics;
using System.Runtime.InteropServices;

namespace FleetBattler;

// What a glyph is, which picks how HudRenderer's pixel shader fills it and how far forward it sits.
internal enum GlyphKind : uint {
    // A 5x7 bitmap cell, such as a letter: the set bits are drawn in the tint.
    Bitmap = 0,
    // Solid rectangles at three depths: a panel's backing, a fill on it, and an accent drawn over both.
    Backing = 1, Fill = 2, Accent = 3,
    // A tile of the 3x3 art atlas.
    AtlasTile = 4,
    // A planet sprite: its body index (which picks its surface style), spin and the Sun's direction packed into its bits.
    Body = 6,
    // A 7x7 bitmap icon.
    Icon = 7,
    // One half of a full-screen artwork texture.
    Artwork = 8,
    // A shaded disc, optionally with a ring, for map markers.
    Disc = 9,
    // An icon from the HUD icon sheet, tinted: its HudSprite in the low bits.
    Sprite = 10
}

// One instanced quad of the HUD, in screen pixels: 48 bytes, the layout HudRenderer's vertex shader reads.
[StructLayout( LayoutKind.Sequential )]
internal readonly record struct HudGlyph( Vector4 Rectangle, Vector4 Tint, uint Low, uint High, GlyphKind Kind, uint Overlay );

// The HUD's draw list for one frame. Callers draw in HUD units, a resolution-independent space about 660 by 500 units at
// any window size, and the canvas scales each glyph to whole screen pixels so text stays crisp. It knows nothing about the
// game, which FleetHud draws on it, or about the GPU, which HudRenderer feeds from Glyphs.
internal sealed class HudCanvas {
    internal const int Capacity = 4096;

    private readonly HudGlyph[] _glyphs = new HudGlyph[Capacity];
    private int _count;
    // Labels placed this frame; a later label that would overlap one of them is left out.
    private readonly Vector4[] _labels = new Vector4[96];
    private int _labelCount;

    // Screen pixels per HUD unit.
    internal float Scale { get; private set; } = 1;
    // Which stacked layer new glyphs belong to: 0 for the base HUD, and 1 to 3 for popups that must cover it, each drawn
    // in front of the one below.
    internal uint Overlay { get; set; }
    // Depth change per screen pixel of sphere bulge, so body sprites sit among the ships; zero draws them as flat HUD art.
    internal float DepthPerPixel { get; set; }
    // The camera's axes, so planet sprites lean with their real axes; default for canvases with no camera.
    internal ViewAxes View { get; set; }

    internal ReadOnlySpan<HudGlyph> Glyphs => _glyphs.AsSpan( 0, _count );
    // When set, every label FitText had to cut short, so tests can find text that doesn't fit its box.
    internal List<string>? Cuts { get; set; }

    // Starts a frame for a window of this size in pixels.
    internal void Begin( int width, int height ) {
        _count = 0;
        _labelCount = 0;
        Overlay = 0;
        DepthPerPixel = 0;
        View = default;
        Scale = ScaleFor( width, height );
    }

    internal static float ScaleFor( int width, int height ) => Math.Clamp( MathF.Min( height / 500f, width / 660f ), 0.8f, 2.5f );

    // A glyph whose rectangle is in HUD units; the canvas scales it and stamps the current overlay.
    internal void Add( Vector4 rectangle, Vector4 tint, uint low, uint high, GlyphKind kind ) =>
        AddPixels( rectangle * Scale, tint, low, high, kind, Overlay );

    // A glyph whose rectangle is already in screen pixels, such as a planet sprite placed by the camera.
    internal void AddPixels( Vector4 rectangle, Vector4 tint, uint low, uint high, GlyphKind kind, uint overlay = 0 ) {
        if ( _count < _glyphs.Length ) _glyphs[_count++] = new( rectangle, tint, low, high, kind, overlay );
    }

    // A solid rectangle at depth 1 (backing), 2 (fill) or 3 (accent).
    internal void Rect( float x, float y, float width, float height, Vector4 color, uint layer = 2 ) =>
        Add( new( x, y, width, height ), color, uint.MaxValue, 7, (GlyphKind)layer );

    // The size of one bitmap cell in whole screen pixels for text of this size.
    internal float GlyphPitch( float size ) => MathF.Max( 1, MathF.Round( size * Scale ) );
    internal float TextWidth( int count, float size ) => count * 6 * GlyphPitch( size ) / Scale;

    internal void Text( ReadOnlySpan<char> text, float x, float y, float size, Vector4 tint ) {
        // Align each bitmap cell to complete screen pixels, including at fractional HUD scales.
        float pitch = GlyphPitch( size );
        float pixelX = MathF.Round( x * Scale ), pixelY = MathF.Round( y * Scale );
        foreach ( char value in text ) {
            if ( HudFont.Glyph( value ) is { } bits )
                AddPixels( new( pixelX, pixelY, 5 * pitch, 7 * pitch ), tint, (uint)bits, (uint)(bits >> 32), GlyphKind.Bitmap, Overlay );
            pixelX += 6 * pitch;
        }
    }

    // Text that fits width: a size or two smaller when that is all it takes, kept on the same middle line, and cut to the
    // characters that fit only when even that is too wide. On a large screen a glyph cell is several pixels, so rounding
    // it up costs a label its last letters; one pixel less brings them back.
    internal void FitText( ReadOnlySpan<char> text, float x, float y, float width, float size, Vector4 tint ) {
        float fitted = Fitted( text.Length, width, size );
        float lift = 7 * (GlyphPitch( size ) - GlyphPitch( fitted )) / 2 / Scale;
        int cells = Math.Max( 0, (int)(width / TextWidth( 1, fitted )) );
        if ( cells < text.Length && Cuts is { } cuts ) cuts.Add( $"{text.ToString( )} [{cells}]" );
        Text( text[..Math.Min( cells, text.Length )], x, y + lift, fitted, tint );
    }

    // full when it fits width at size, else the briefer wording.
    internal string Briefer( string full, string brief, float width, float size ) => Fits( full.Length, width, size, Scale ) ? full : brief;

    // The largest text size, down to three quarters of size and snapped to whole screen pixels, at which count characters
    // fit width; the smallest of those when none fits, so a cut label still shows as much as it can.
    internal float Fitted( int count, float width, float size ) => Fitted( count, width, size, Scale );

    internal static float Fitted( int count, float width, float size, float scale ) {
        float pitch = MathF.Max( 1, MathF.Round( size * scale ) );
        if ( count == 0 || count * 6 * pitch / scale <= width ) return size;
        float floor = MathF.Max( 1, MathF.Ceiling( size * .75f * scale ) );
        for ( float cell = pitch - 1; cell >= floor; --cell )
            if ( count * 6 * cell / scale <= width ) return cell / scale;
        return floor < pitch ? floor / scale : size;
    }

    // A lock or block reason worded shorter, a step at a time, until it fits width at size: "OPENS WITH 9 MORE INNER
    // PROJECTS, 3 MORE SURVEYS" becomes "NEEDS 9 INNER PROJ, 3 SURVEYS" on a narrow banner rather than losing its end.
    internal string ShortReason( string reason, float width, float size ) => ShortReason( reason, width, size, Scale );

    internal static string ShortReason( string reason, float width, float size, float scale ) {
        string text = reason;
        foreach ( var (from, to) in ShortSteps ) {
            if ( Fits( text.Length, width, size, scale ) ) return text;
            text = text.Replace( from, to );
        }
        // Still too long: keep the first needs that fit and count the rest, as "8 OUTER,13 SURV +3".
        string[] parts = text.Split( ',' );
        for ( int kept = parts.Length - 1; kept > 0 && !Fits( text.Length, width, size, scale ); --kept )
            text = $"{string.Join( ',', parts[..kept] )} +{parts.Length - kept}";
        return text;
    }

    private static readonly (string From, string To)[] ShortSteps = [
        (" MORE ", " "), ("OPENS WITH ", "NEEDS "), ("SETTLED WORLD", "WORLD"), (" PROJECTS", " PROJ"), (" PROJECT", " PROJ"),
        ("RESEARCH ACTIVE IN ", "ACTIVE IN "), ("ANOTHER PROJECT ACTIVE", "ONE ACTIVE"), ("SURVEYS", "SURV"), ("SURVEY", "SURV"), (" PROJ", ""), ("NEEDS ", ""),
        (" COMPUTE", " CPU"), (" COLONISTS", " POP"), (" COLONIST", " POP"), (", ", ","), ("WORLDS", "WLD"), ("WORLD", "WLD"),
    ];

    // Whether count characters at size fit width once fitted, at the HUD scale of a width by height screen.
    internal static bool Fits( int count, float width, float size, float scale ) =>
        count * 6 * MathF.Max( 1, MathF.Round( Fitted( count, width, size, scale ) * scale ) ) / scale <= width;

    // Text broken into lines at spaces and newlines to fit width, and cut at height; returns the height the lines took.
    internal float WrapText( ReadOnlySpan<char> text, float x, float y, float width, float height, float size, Vector4 tint ) {
        int cells = Math.Max( 1, (int)(width / TextWidth( 1, size )) );
        float line = 7 * GlyphPitch( size ) / Scale + 4, row = 0;
        for ( ; row + line <= height && !text.IsEmpty; row += line ) {
            int hardBreak = text.IndexOf( '\n' );
            if ( hardBreak < 0 ) hardBreak = text.Length;
            int count = Math.Min( cells, hardBreak );
            if ( hardBreak > cells && text[..count].LastIndexOf( ' ' ) is > 0 and var word ) count = word;
            Text( text[..count], x, y + row, size, tint );
            text = text[(count == hardBreak && count < text.Length ? count + 1 : count)..].TrimStart( ' ' );
        }
        return row;
    }

    // A single bitmap glyph from seven rows of five bits, the leftmost pixel in the low bit.
    internal void Bitmap( ReadOnlySpan<uint> rows, float x, float y, float size, Vector4 tint ) {
        float pitch = GlyphPitch( size );
        ulong bits = HudFont.Pack( rows );
        AddPixels( new( MathF.Round( x * Scale ), MathF.Round( y * Scale ), 5 * pitch, 7 * pitch ), tint, (uint)bits, (uint)(bits >> 32), GlyphKind.Bitmap, Overlay );
    }

    // A 7x7 icon, its 49 bits packed in reading order.
    internal void Icon( ulong bits, float x, float y, float size, Vector4 tint ) =>
        Add( new( x, y, size, size ), tint, (uint)bits, (uint)(bits >> 32), GlyphKind.Icon );

    // An icon from the HUD icon sheet, size HUD units square, tinted like text.
    internal void Sprite( HudSprite sprite, float x, float y, float size, Vector4 tint ) =>
        Add( new( x, y, size, size ), tint, (uint)sprite, 0, GlyphKind.Sprite );

    // Claims a label's box for this frame, or reports that an earlier label already covers part of it.
    internal bool PlaceLabel( Vector4 box ) {
        for ( int i = 0; i < _labelCount; ++i ) {
            var other = _labels[i];
            if ( box.X < other.X + other.Z && other.X < box.X + box.Z && box.Y < other.Y + other.W && other.Y < box.Y + box.W ) return false;
        }
        if ( _labelCount < _labels.Length ) _labels[_labelCount++] = box;
        return true;
    }
}
