using System.Text.Json;

namespace FleetBattler.Orbits;

// A hull's propulsion in real units, from the drive columns of Content/hulls.json: empty mass and propellant in tonnes,
// thrust in kilonewtons, exhaust speed in km/s. 2075 hulls fly nuclear-thermal drives (about 9 km/s exhaust), so a
// ship carries roughly 6 to 11 km/s of delta-v: enough for Mars and the Belt, a stretch for Jupiter, and short of the
// outer planets until better drives are researched. That is what makes the system big.
internal readonly record struct Drive( double DryTons, double PropellantTons, double ThrustKn, double ExhaustKmS, double CargoCapacity = 0 ) {
    internal double FullTons => DryTons + PropellantTons;

    // Rocket arithmetic. Thrust over mass: a kilonewton on a tonne is one metre per second squared, so km/s² is that
    // over a thousand. Propellant flow: F = ṁ·v, so a kilonewton at one km/s burns a kilogram a second.
    internal static double Acceleration( double thrustKn, double tons ) => thrustKn / tons / 1000;
    internal static double Flow( double thrustKn, double exhaustKmS ) => thrustKn / exhaustKmS / 1000;

    // Tsiolkovsky: the delta-v left in a tank, and the time a burn of dv takes from mass, with mass falling as it goes.
    internal static double DeltaV( double tons, double dryTons, double exhaustKmS ) => exhaustKmS * Math.Log( tons / dryTons );
    internal static double BurnSeconds( double tons, double dv, double thrustKn, double exhaustKmS ) =>
        tons * (1 - Math.Exp( -dv / exhaustKmS )) / Flow( thrustKn, exhaustKmS );

    internal double LoadedTons => FullTons + CargoCapacity;
    internal double FullDeltaV => DeltaV( LoadedTons, DryTons + CargoCapacity, ExhaustKmS );
    internal double FullAcceleration => Acceleration( ThrustKn, LoadedTons );

    private static Dictionary<string, Drive>? _hulls;

    // Drives by hull id, read once.
    internal static IReadOnlyDictionary<string, Drive> Hulls => _hulls ??= Load( );

    private static Dictionary<string, Drive> Load( ) {
        using var document = FleetContent.Read( "hulls", "hulls" );
        return Parse( document.RootElement );
    }

    internal static Dictionary<string, Drive> Parse( JsonElement root ) {
        var drives = new Dictionary<string, Drive>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in root.GetProperty( "hulls" ).EnumerateArray( ) ) {
            string id = row.GetProperty( "id" ).GetString( ) ?? "";
            double Value( string key, double min, double max ) {
                if ( !row.TryGetProperty( key, out var value ) ) throw new InvalidDataException( $"hulls.json hull '{id}' requires '{key}'." );
                double number = value.GetDouble( );
                return number >= min && number <= max ? number : throw new InvalidDataException( $"hulls.json hull '{id}' has '{key}' outside {min} to {max}." );
            }
            drives[id] = new( Value( "dryTons", 1, 1e7 ), Value( "propellantTons", 0, 1e7 ), Value( "thrustKn", 0.001, 1e8 ), Value( "exhaustKmS", .1, 10_000 ), row.TryGetProperty( "cargoTons", out _ ) ? Value( "cargoTons", 0, 1e7 ) : 0 );
        }
        return drives;
    }
}
