using System.Text.Json;

namespace FleetBattler;

// One raider band from Content/raiders.json: its name as written (Title) and as hulls and alerts carry it (Name), where
// in the belt it hides, and the briefing's line on who its crews are.
internal sealed record RaiderBand( string Id, string Title, string Haunt, string Creed ) {
    internal string Name { get; } = Title.ToUpperInvariant( );
}

internal static class RaiderCatalog {
    private static readonly Lazy<RaiderBand[]> Loaded = new( Load );
    internal static RaiderBand[] Bands => Loaded.Value;

    private static RaiderBand[] Load( ) {
        using var document = FleetContent.Read( "raiders", "bands" );
        return Parse( document.RootElement );
    }

    internal static RaiderBand[] Parse( JsonElement root ) {
        var bands = new List<RaiderBand>( );
        var ids = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in root.GetProperty( "bands" ).EnumerateArray( ) ) {
            string id = row.GetProperty( "id" ).GetString( ) ?? "";
            if ( id.Length == 0 || !ids.Add( id ) ) throw new InvalidDataException( $"raiders.json has a missing or repeated band id '{id}'." );
            try {
                string Prose( string key, int limit ) => row.GetProperty( key ).GetString( )?.Trim( ) is { Length: > 0 } text && text.Length <= limit ? text
                    : throw new InvalidDataException( $"{key} requires 1 to {limit} characters." );
                bands.Add( new( id, Prose( "name", 26 ), Prose( "haunt", 32 ), Prose( "creed", 240 ) ) );
            } catch ( Exception error ) when ( error is InvalidDataException or KeyNotFoundException ) {
                throw new InvalidDataException( $"raiders.json band '{id}': {error.Message}", error );
            }
        }
        return bands.Count > 0 ? [.. bands] : throw new InvalidDataException( "raiders.json lists no bands." );
    }
}
