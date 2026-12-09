using System.Globalization;
using System.Text.Json;

namespace FleetBattler.Orbits;

// The campaign's one clock, from Content/clock.json. Time is seconds since J2000 (2000-01-01 12:00), the epoch the
// orbital elements are given at, so every body stands where it really will on the start date. Warp levels say how many
// game seconds pass per real second; the simulation keeps its fixed tick and each tick covers more game time at a higher
// warp, so planets, moons and coasting ships, which follow exact conics, stay right at any warp.
//
// Warp drops by itself so the player sees what matters (see FlightSystem.WarpCap): a watched ship's burn plays over
// at least BurnFrames frames, and hostile ships within ContactKm of each other hold the clock at ContactWarp.
internal sealed record CampaignCalendar( DateTime Start, double[] Warps, string[] WarpNames, int DefaultWarp,
    int BurnFrames = 120, double ContactKm = 5000, int ContactWarp = 0 ) {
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

    // Rows of the clock table: one with id start and a date, then warp rows (ids starting warp.) in rising order, and
    // the drop rows. Warps are whole game seconds per second, so a tick is a whole number of sixtieths of a second and
    // the clock can count frames exactly (see CampaignClock).
    internal static CampaignCalendar Parse( JsonElement root ) {
        DateTime? start = null;
        var warps = new List<double>( );
        var names = new List<string>( );
        int fallback = 0, burnFrames = 120;
        double contactKm = 5000;
        string contactWarp = "warp.1x";
        var ids = new List<string>( );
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
                if ( !(warp >= 1) || warp != Math.Floor( warp ) || warp > 1e9 || (warps.Count > 0 && warp <= warps[^1]) )
                    throw new InvalidDataException( "clock.json warp levels must be whole game seconds per second and rise in order." );
                if ( row.TryGetProperty( "default", out var mark ) && mark.GetBoolean( ) ) fallback = warps.Count;
                warps.Add( warp );
                names.Add( row.TryGetProperty( "label", out var label ) ? label.GetString( ) ?? id : id );
                ids.Add( id );
            } else if ( id == "drop.burn" ) {
                burnFrames = row.GetProperty( "frames" ).GetInt32( );
                if ( burnFrames is < 1 or > 100_000 ) throw new InvalidDataException( "clock.json drop.burn needs frames from 1 to 100000." );
            } else if ( id == "drop.contact" ) {
                contactKm = row.GetProperty( "km" ).GetDouble( );
                if ( !(contactKm >= 0) ) throw new InvalidDataException( "clock.json drop.contact needs a distance in km." );
                contactWarp = row.TryGetProperty( "warp", out var level ) ? level.GetString( ) ?? contactWarp : contactWarp;
            }
        }
        if ( start is null || warps.Count == 0 ) throw new InvalidDataException( "clock.json needs a start row and at least one warp row." );
        int contact = ids.IndexOf( contactWarp );
        if ( contact < 0 ) throw new InvalidDataException( $"clock.json drop.contact names an unknown warp '{contactWarp}'." );
        return new( start.Value, warps.ToArray( ), names.ToArray( ), fallback, burnFrames, contactKm, contact );
    }
}
