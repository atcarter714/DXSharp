using System.Text.Json;

namespace FleetBattler;

// One direction of a lane: what its haulers carry that way, and how much.
internal readonly record struct FreightLoad( Commodity Cargo, int Units );

// A commercial lane from Content/freight.json: its operator, the two Sol bodies it joins, what goes each way, how often a
// hauler leaves each end, and the most a launch may cost in departure plus arrival excess speed (km/s).
internal sealed record FreightLane( string Id, string Name, FactionId Operator, int From, int To, FreightLoad Out, FreightLoad Back,
    int EveryDays, double MaxDeltaV ) {
    internal FreightLoad Load( bool back ) => back ? Back : Out;
    internal int Origin( bool back ) => back ? To : From;
    internal int Destination( bool back ) => back ? From : To;
}

internal sealed record FreightTable( FreightLane[] Lanes, int MaxVoyages, int EscortFee, int EscortStanding, int WatchDays ) {
    // The operators a lane may name: the Free Merchants and the two belt organizations.
    internal static readonly FactionId[] Operators = [FactionId.Merchants, FactionId.Compact, FactionId.Consortium];

    // tuning holds the freight array and lanes the lanes array: a content pack overrides either by id.
    internal static FreightTable Parse( JsonElement tuning, JsonElement lanesRoot ) {
        var rows = new Dictionary<string, JsonElement>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in tuning.GetProperty( "freight" ).EnumerateArray( ) ) rows[row.GetProperty( "id" ).GetString( ) ?? ""] = row;
        int Value( string id, int min, int max ) {
            if ( !rows.TryGetValue( id, out var row ) ) throw new InvalidDataException( $"freight.json is missing the '{id}' row." );
            try { return CatalogJson.Int( row, "value", min, max ); }
            catch ( Exception error ) when ( error is KeyNotFoundException or InvalidDataException ) {
                throw new InvalidDataException( $"freight.json row '{id}' requires a 'value' from {min} to {max}." );
            }
        }
        var sol = SystemCatalog.Sol;
        var lanes = new List<FreightLane>( );
        var ids = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in lanesRoot.GetProperty( "lanes" ).EnumerateArray( ) ) {
            string id = row.TryGetProperty( "id", out var node ) ? node.GetString( ) ?? "" : "";
            if ( id.Length == 0 || !ids.Add( id ) ) throw new InvalidDataException( $"freight.json lane '{id}' needs an id of its own." );
            InvalidDataException Bad( string what ) => new( $"freight.json lane '{id}': {what}." );
            int Body( string key ) {
                string name = row.TryGetProperty( key, out var value ) ? value.GetString( ) ?? "" : "";
                int body = sol.Find( name );
                return body >= FleetSimulation.Homeworld ? body : throw Bad( $"{key} names unknown Sol body '{name}'" );
            }
            int Int( string key, int min, int max ) {
                try { return CatalogJson.Int( row, key, min, max ); }
                catch ( Exception error ) when ( error is KeyNotFoundException or InvalidDataException ) {
                    throw Bad( $"{key} requires an integer from {min} to {max}" );
                }
            }
            FreightLoad Load( string cargo, string units ) {
                string name = row.TryGetProperty( cargo, out var value ) ? value.GetString( ) ?? "" : "";
                return Enum.TryParse<Commodity>( name, ignoreCase: true, out var commodity ) && Enum.IsDefined( commodity )
                    ? new( commodity, Int( units, 0, 10_000 ) ) : throw Bad( $"{cargo} must be food or ore" );
            }
            string op = row.TryGetProperty( "operator", out var opNode ) ? opNode.GetString( ) ?? "" : "";
            if ( !Enum.TryParse<FactionId>( op, ignoreCase: false, out var faction ) || Array.IndexOf( Operators, faction ) < 0 )
                throw Bad( "operator must be Merchants, Compact or Consortium" );
            int from = Body( "from" ), to = Body( "to" );
            if ( from == to ) throw Bad( "from and to must be different bodies" );
            if ( !row.TryGetProperty( "maxDeltaV", out var dv ) || !dv.TryGetDouble( out double maxDeltaV ) || maxDeltaV is <= 0 or > 100 )
                throw Bad( "maxDeltaV requires a speed in km/s above 0 and at most 100" );
            lanes.Add( new( id, CatalogJson.Text( row, "name", 28 ), faction, from, to, Load( "out", "outUnits" ), Load( "back", "backUnits" ),
                Int( "everyDays", 1, 3650 ), maxDeltaV ) );
        }
        if ( lanes.Count > 32 ) throw new InvalidDataException( "freight.json may list at most 32 lanes." );
        return new( lanes.ToArray( ), Value( "voyages", 0, 4096 ), Value( "escort-fee", 0, 1000 ), Value( "escort-standing", 0, 100 ),
            Value( "watch-days", 0, 3650 ) );
    }
}

internal static class FreightCatalog {
    private static FreightTable? _table;
    internal static FreightTable Table => _table ??= Load( );

    private static FreightTable Load( ) {
        using var tuning = FleetContent.Read( "freight", "freight" );
        using var lanes = FleetContent.Read( "freight", "lanes" );
        return FreightTable.Parse( tuning.RootElement, lanes.RootElement );
    }
}
