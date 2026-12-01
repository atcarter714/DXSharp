using System.Globalization;
using System.Text.Json;

namespace FleetBattler.Orbits;

// The campaign's one clock, from Content/clock.json. Time is seconds since J2000 (2000-01-01 12:00), the epoch the
// orbital elements are given at, so every body stands where it really will on the start date. Warp levels say how many
// game seconds pass per real second; the simulation keeps its fixed tick and each tick covers more game time at a higher
// warp, so planets, moons and coasting ships, which follow exact conics, stay right at any warp.
internal sealed record CampaignCalendar( DateTime Start, double[] Warps, string[] WarpNames, int DefaultWarp ) {
    internal static readonly DateTime J2000 = new( 2000, 1, 1, 12, 0, 0, DateTimeKind.Utc );

    internal double StartSeconds => SecondsAt( Start );
    internal static double SecondsAt( DateTime date ) => (date.ToUniversalTime( ) - J2000).TotalSeconds;
    internal static DateTime DateAt( double seconds ) => J2000.AddSeconds( seconds );
    internal static string Format( double seconds ) => DateAt( seconds ).ToString( "yyyy.MM.dd HH:mm", CultureInfo.InvariantCulture );

    private static CampaignCalendar? _current;
    internal static CampaignCalendar Current => _current ??= Load( );
    private static CampaignCalendar Load( ) {
        using var document = FleetContent.Read( "clock", "clock" );
        return Parse( document.RootElement );
    }

    // Rows of the clock table: one with id start and a date, then warp rows (ids starting warp.) in rising order.
    internal static CampaignCalendar Parse( JsonElement root ) {
        DateTime? start = null;
        var warps = new List<double>( );
        var names = new List<string>( );
        int fallback = 0;
        foreach ( var row in root.GetProperty( "clock" ).EnumerateArray( ) ) {
            string id = row.GetProperty( "id" ).GetString( ) ?? "";
            if ( id == "start" ) {
                string text = row.GetProperty( "date" ).GetString( ) ?? "";
                if ( !DateTime.TryParseExact( text, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date ) )
                    throw new InvalidDataException( "clock.json start needs a date such as 2075-01-01." );
                start = DateTime.SpecifyKind( date, DateTimeKind.Utc );
            } else if ( id.StartsWith( "warp.", StringComparison.Ordinal ) ) {
                double warp = row.GetProperty( "gameSecondsPerSecond" ).GetDouble( );
                if ( !(warp > 0) || (warps.Count > 0 && warp <= warps[^1]) )
                    throw new InvalidDataException( "clock.json warp levels must be positive and rise in order." );
                if ( row.TryGetProperty( "default", out var mark ) && mark.GetBoolean( ) ) fallback = warps.Count;
                warps.Add( warp );
                names.Add( row.TryGetProperty( "label", out var label ) ? label.GetString( ) ?? id : id );
            }
        }
        if ( start is null || warps.Count == 0 ) throw new InvalidDataException( "clock.json needs a start row and at least one warp row." );
        return new( start.Value, warps.ToArray( ), names.ToArray( ), fallback );
    }
}
