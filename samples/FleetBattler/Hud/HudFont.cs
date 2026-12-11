namespace FleetBattler;

// The HUD's 5x7 bitmap font. Each glyph is seven rows of five bits with the leftmost pixel in the low bit, packed into 35
// bits that HudRenderer's pixel shader unpacks per cell. Letters are drawn upper case.
internal static class HudFont {
    // The packed bits for a character, or null when the font has no glyph for it (a space, for instance).
    internal static ulong? Glyph( char value ) {
        char c = char.ToUpperInvariant( value );
        uint[]? rows = c switch {
            >= 'A' and <= 'Z' => Font[c - 'A'],
            >= '0' and <= '9' => Font[c - '0' + 26],
            '/' => Font[36], '-' => Font[37],
            '+' => Plus, '.' => Period, ':' => Colon, '\'' => Apostrophe, ',' => Comma, '?' => Question, '>' => Arrow, '%' => Percent,
            _ => null
        };
        return rows is null ? null : Pack( rows );
    }

    internal static ulong Pack( ReadOnlySpan<uint> rows ) {
        ulong bits = 0;
        for ( int row = 0; row < 7; ++row ) bits |= (ulong)rows[row] << (row * 5);
        return bits;
    }

    private static readonly uint[] Period = [0, 0, 0, 0, 0, 4, 4], Colon = [0, 4, 4, 0, 4, 4, 0],
        Apostrophe = [4, 4, 2, 0, 0, 0, 0], Comma = [0, 0, 0, 0, 4, 4, 2], Question = [14, 17, 16, 8, 4, 0, 4], Arrow = [1, 3, 7, 15, 7, 3, 1];
    private static readonly uint[] Plus = [0, 4, 4, 31, 4, 4, 0];
    private static readonly uint[] Percent = [3, 19, 8, 4, 2, 25, 24];

    // Rows are stored with the leftmost pixel in the low bit.
    private static readonly uint[][] Font = [
        [14,17,17,31,17,17,17], [15,17,17,15,17,17,15], [30,1,1,1,1,1,30],
        [15,17,17,17,17,17,15], [31,1,1,15,1,1,31], [31,1,1,15,1,1,1],
        [30,1,1,29,17,17,30], [17,17,17,31,17,17,17], [31,4,4,4,4,4,31],
        [28,8,8,8,9,9,6], [17,9,5,3,5,9,17], [1,1,1,1,1,1,31],
        [17,27,21,21,17,17,17], [17,19,21,25,17,17,17], [14,17,17,17,17,17,14],
        [15,17,17,15,1,1,1], [14,17,17,17,21,9,22], [15,17,17,15,5,9,17],
        [30,1,1,14,16,16,15], [31,4,4,4,4,4,4], [17,17,17,17,17,17,14],
        [17,17,17,17,17,10,4], [17,17,17,21,21,27,17], [17,17,10,4,10,17,17],
        [17,17,10,4,4,4,4], [31,16,8,4,2,1,31],
        [14,17,25,21,19,17,14], [4,6,4,4,4,4,14], [14,17,16,8,4,2,31],
        [31,16,8,12,16,17,14], [8,12,10,9,31,8,8], [31,1,1,15,16,16,15],
        [12,2,1,15,17,17,14], [31,16,8,4,2,2,2], [14,17,17,14,17,17,14],
        [14,17,17,30,16,8,6], [16,16,8,4,2,1,1], [0,0,0,31,0,0,0]
    ];
}
