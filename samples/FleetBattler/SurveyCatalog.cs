using System.Text.Json;

namespace FleetBattler;

// Something an orbital survey turns up, and what it adds to stores.
internal sealed record SurveyFind( string Name, ResourceCost Reward, int Weight ) {
    // The reward as the notice reports it, such as "+30 ORE +15 SCIENCE".
    internal string RewardText => Describe( Reward );

    // A reward as received, which in a campaign is the share economy.json grants (see FleetSimulation.Granted).
    internal static string Describe( ResourceCost reward ) {
        var parts = new List<string>( 3 );
        if ( reward.Ore > 0 ) parts.Add( $"+{reward.Ore} ORE" );
        if ( reward.Energy > 0 ) parts.Add( $"+{reward.Energy} ENERGY" );
        if ( reward.Science > 0 ) parts.Add( $"+{reward.Science} SCIENCE" );
        return parts.Count == 0 ? "NOTHING TO RECOVER" : string.Join( ' ', parts );
    }
}

// How a class of body is surveyed: the orbits a scan rate of 1 needs, and the finds a completed survey draws from.
internal sealed record SurveyProfile( BodyClass Class, int Orbits, SurveyFind[] Finds ) {
    // Orbits a scanner of this rate needs: faster scanners map more per pass, but every body needs one full pass.
    internal int OrbitsAt( int scanRate ) => Math.Max( 1, (Orbits + Math.Max( 1, scanRate ) - 1) / Math.Max( 1, scanRate ) );

    // The find for a roll in [0, 1), drawn by weight.
    internal int Draw( double roll ) {
        int total = 0;
        foreach ( var find in Finds ) total += find.Weight;
        int pick = (int)(roll * total);
        for ( int i = 0; i < Finds.Length; ++i ) {
            pick -= Finds[i].Weight;
            if ( pick < 0 ) return i;
        }
        return Finds.Length - 1;
    }
}

// Content/surveys.json: one survey profile per class of body except the star.
internal sealed class SurveyCatalog {
    private static readonly Lazy<SurveyCatalog> Default = new( ( ) => {
        using var document = FleetContent.Read( "surveys", "surveys" );
        return Parse( document.RootElement );
    } );

    private readonly SurveyProfile?[] _profiles;
    private SurveyCatalog( SurveyProfile?[] profiles ) => _profiles = profiles;

    internal static SurveyCatalog Current => Default.Value;

    internal SurveyProfile this[BodyClass bodyClass] => _profiles[(int)bodyClass]
        ?? throw new InvalidDataException( $"surveys.json has no row for {bodyClass}." );

    internal static SurveyCatalog Parse( JsonElement root ) {
        var profiles = new SurveyProfile?[(int)BodyClass.SmallBody + 1];
        foreach ( var row in root.GetProperty( "surveys" ).EnumerateArray( ) ) {
            var bodyClass = CatalogJson.EnumId<BodyClass>( row.GetProperty( "id" ) );
            if ( bodyClass == BodyClass.Star ) throw new InvalidDataException( "surveys.json cannot survey a star." );
            var finds = new List<SurveyFind>( );
            foreach ( var find in row.GetProperty( "finds" ).EnumerateArray( ) )
                finds.Add( new( CatalogJson.Text( find, "name", 24 ),
                    new( CatalogJson.Int( find, "ore", 0, 200, 0 ), CatalogJson.Int( find, "energy", 0, 200, 0 ), CatalogJson.Int( find, "science", 0, 200, 0 ) ),
                    CatalogJson.Int( find, "weight", 1, 100 ) ) );
            if ( finds.Count is 0 or > 250 ) throw new InvalidDataException( $"surveys.json {bodyClass} needs 1 to 250 finds." );
            profiles[(int)bodyClass] = new( bodyClass, CatalogJson.Int( row, "orbits", 1, 12 ), finds.ToArray( ) );
        }
        for ( int i = (int)BodyClass.Terrestrial; i < profiles.Length; ++i )
            if ( profiles[i] is null ) throw new InvalidDataException( $"surveys.json is missing the '{(BodyClass)i}' row." );
        return new( profiles );
    }
}
