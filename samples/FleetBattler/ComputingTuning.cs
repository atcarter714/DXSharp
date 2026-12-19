using System.Text.Json;

namespace FleetBattler;

// How compute turns into research and how a site's temperature changes a datacenter, from Content/computing.json.
// SerialPercent is Amdahl's serial share of research work; the kelvin rows set where hot, cold and deep-cold sites
// begin; SiteKelvin overrides a body's equilibrium temperature where its surface differs (Venus's greenhouse, Titan's haze).
internal sealed record ComputingTuning( int SerialPercent, int SerialFloor, int HotKelvin, int HotPenalty, int ColdKelvin,
    int DeepColdKelvin, int UpkeepFloor, IReadOnlyDictionary<string, int> SiteKelvin ) {
    private static ComputingTuning? _current;
    internal static ComputingTuning Current => _current ??= Load( );

    private static ComputingTuning Load( ) {
        using var document = FleetContent.Read( "computing", "computing" );
        return Parse( document.RootElement );
    }

    internal static ComputingTuning Parse( JsonElement root ) {
        var rows = new Dictionary<string, JsonElement>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in root.GetProperty( "computing" ).EnumerateArray( ) ) rows[row.GetProperty( "id" ).GetString( ) ?? ""] = row;
        JsonElement Row( string id ) => rows.TryGetValue( id, out var row ) ? row
            : throw new InvalidDataException( $"computing.json is missing the '{id}' row." );
        int Value( string id, int min, int max ) {
            try { return CatalogJson.Int( Row( id ), "value", min, max ); }
            catch ( Exception error ) when ( error is KeyNotFoundException or InvalidDataException && rows.ContainsKey( id ) ) {
                throw new InvalidDataException( $"computing.json row '{id}' requires a 'value' from {min} to {max}." );
            }
        }
        var kelvin = new Dictionary<string, int>( StringComparer.OrdinalIgnoreCase );
        foreach ( var property in Row( "site-kelvin" ).EnumerateObject( ) ) {
            if ( property.Name is "id" or "note" ) continue;
            if ( property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32( out int value ) || value is < 1 or > 2000 )
                throw new InvalidDataException( $"computing.json site-kelvin '{property.Name}' requires a whole number of kelvin from 1 to 2000." );
            kelvin[property.Name] = value;
        }
        int serial = Value( "serial-percent", 0, 100 ), floor = Value( "serial-floor", 0, 100 );
        if ( floor > serial ) throw new InvalidDataException( "computing.json serial-floor may not be above serial-percent." );
        int hot = Value( "hot-kelvin", 1, 2000 ), cold = Value( "cold-kelvin", 1, 2000 ), deep = Value( "deep-cold-kelvin", 1, 2000 );
        if ( deep >= cold || cold >= hot ) throw new InvalidDataException( "computing.json needs deep-cold-kelvin < cold-kelvin < hot-kelvin." );
        return new( serial, floor, hot, Value( "hot-penalty", 0, 8 ), cold, deep, Value( "compute-upkeep-floor", 0, 100 ), kelvin );
    }
}
