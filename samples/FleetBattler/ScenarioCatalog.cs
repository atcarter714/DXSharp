using System.Numerics;
using System.Text.Json;

namespace FleetBattler;

internal readonly record struct StoryReward( ResourceCost Stores, ResearchTopic? Unlock = null, int OreRoyalty = 0 );
internal sealed record StoryEvent( string Id, int SystemIndex, int Tick, int Surveys, ResearchTopic? Requires, Briefing Briefing,
    StoryReward Accept, StoryReward Decline, int Body ) {
    // A chapter of the campaign's story waits for an era of research to open, and only campaigns that gate research
    // by era tell it; elsewhere the chapter never comes.
    internal ResearchEra? Era { get; init; }
}
// A colony a scenario starts with: a body of the scenario's system, its founders, the food in its store and the sites
// already built there. Without a food figure it holds what its colony ship would have landed.
internal readonly record struct ScenarioColony( int Body, int Population, int? Food, PlanetFacility[] Sites );
internal sealed record FleetScenario( string Name, ResourceCost Stores, bool Raids, StoryEvent[] Events, PlanetFacility[] StartingSites, bool FrontierProgression ) {
    internal ScenarioColony[] Colonies { get; init; } = [];
    internal ResearchTopic[] Research { get; init; } = [];
    internal HullRole[] Hulls { get; init; } = [];
    // The system the scenario's colonies, starting sites and hulls are in: Sol by default, or a true-scale system the
    // player starts in as if the expedition had already arrived (Proxima's Receiver World colony).
    internal int SystemIndex { get; init; }
    // Whether Sol starts already dealing with the belt organizations, as at the Belt Exchange, instead of meeting them
    // when its first ship reaches their worlds.
    internal bool BeltContact { get; init; }
}

internal static class ScenarioCatalog {
    internal static FleetScenario Load( string scenario ) {
        using var stories = FleetContent.Read( "lore", "fragments" );
        var fragments = stories.RootElement.GetProperty( "fragments" ).EnumerateArray( ).ToDictionary(
            row => row.GetProperty( "id" ).GetString( )!, row => CatalogJson.Text( row, "text", 640 ), StringComparer.OrdinalIgnoreCase );
        using var events = FleetContent.Read( "events", "events" );
        var dispatches = new Dictionary<string, StoryEvent>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in events.RootElement.GetProperty( "events" ).EnumerateArray( ) ) {
            string id = row.GetProperty( "id" ).GetString( )!;
            string fragment = row.GetProperty( "fragment" ).GetString( )!;
            if ( !fragments.TryGetValue( fragment, out var prose ) ) throw new InvalidDataException( $"Event {id} references unknown lore {fragment}." );
            string systemName = row.TryGetProperty( "system", out var system ) ? CatalogJson.Text( row, "system", 40 ).ToUpperInvariant() : "SOL";
            int systemIndex = systemName == "SOL" ? 0 : CelestialSystem.Systems.IndexOf( systemName );
            if ( systemIndex < 0 ) throw new InvalidDataException( $"Event {id} references unknown system {systemName}." );
            int body = -1;
            if ( row.TryGetProperty( "body", out _ ) ) {
                string bodyId = CatalogJson.Text( row, "body", 80 );
                body = systemIndex == 0 ? SolarCatalog.Find( bodyId ) : Enumerable.Range( 1, CelestialSystem.FrontierBodyCount - 1 )
                    .FirstOrDefault( index => string.Equals( CelestialSystem.Name( systemIndex, index ), bodyId, StringComparison.OrdinalIgnoreCase ), -1 );
                if ( body <= 0 ) throw new InvalidDataException( $"Event {id} references unknown survey target {bodyId}." );
            }
            var accept = ReadReward( row );
            bool choice = row.TryGetProperty( "declineReward", out var other );
            var decline = choice ? ReadReward( other ) : default;
            var briefing = new Briefing( CatalogJson.Text( row, "title", 60 ), CatalogJson.Text( row, "source", 70 ), prose,
                CatalogJson.EnumId<ContentArt>( row.GetProperty( "artwork" ) ), CatalogJson.Text( row, "accept", 40 ),
                choice ? CatalogJson.Text( other, "label", 40 ) : "DECLINE", Describe( accept ),
                choice ? Describe( decline ) : "KEEP CURRENT STORES" );
            dispatches.Add( id, new( id, systemIndex, CatalogJson.Int( row, "tick", 0, 10_000_000, 0 ),
                CatalogJson.Int( row, "surveys", 0, (systemIndex == 0 ? CelestialSystem.BodyCount : CelestialSystem.FrontierBodyCount) - 1, 0 ),
                CatalogJson.Requirement( row ), briefing, accept, decline, body ) {
                Era = row.TryGetProperty( "era", out var era ) ? CatalogJson.EnumId<ResearchEra>( era ) : null
            } );
        }
        using var scenarios = FleetContent.Read( "scenarios", "scenarios" );
        FleetScenario? chosen = null;
        foreach ( var row in scenarios.RootElement.GetProperty( "scenarios" ).EnumerateArray( ) ) {
            var sequence = row.GetProperty( "events" ).EnumerateArray( ).Select( node => dispatches.TryGetValue( node.GetString( )!, out var entry )
                ? entry : throw new InvalidDataException( $"Unknown scenario event '{node}'." ) ).ToArray( );
            if ( sequence.Distinct( ).Count( ) != sequence.Length ) throw new InvalidDataException( "Duplicate scenario event." );
            int home = ScenarioSystem( row );
            var stores = new ResourceCost( CatalogJson.Int( row, "ore", 0, 400 ), CatalogJson.Int( row, "energy", 0, 400 ), CatalogJson.Int( row, "science", 0, 400 ) );
            var definition = new FleetScenario( CatalogJson.Text( row, "name", 60 ), stores, row.GetProperty( "raids" ).GetBoolean( ), sequence,
                row.TryGetProperty( "startingSites", out var sites ) ? sites.EnumerateArray().Select( CatalogJson.EnumId<PlanetFacility> ).Distinct().ToArray() : [],
                row.TryGetProperty( "frontierProgression", out var progression ) && progression.GetBoolean() ) {
                SystemIndex = home,
                BeltContact = row.TryGetProperty( "beltContact", out var contact ) && contact.GetBoolean( ),
                Colonies = row.TryGetProperty( "colonies", out var colonies ) ? colonies.EnumerateArray( ).Select( colony => ReadColony( colony, home ) ).ToArray( ) : [],
                Research = row.TryGetProperty( "research", out var research )
                    ? research.EnumerateArray( ).Select( node => ResearchCatalog.Current.Resolve( node.GetString( ) ?? "" ) ).Distinct( ).ToArray( ) : [],
                Hulls = row.TryGetProperty( "hulls", out var hulls ) ? hulls.EnumerateArray( ).Select( CatalogJson.EnumId<HullRole> ).ToArray( ) : []
            };
            if ( string.Equals( row.GetProperty( "id" ).GetString( ), scenario, StringComparison.OrdinalIgnoreCase ) ) chosen = definition;
        }
        return chosen ?? throw new InvalidDataException( $"Unknown scenario '{scenario}'." );
    }

    // A scenario names its system as the galaxy chart does; it must be one the campaign flies at true scale.
    private static int ScenarioSystem( JsonElement row ) {
        if ( !row.TryGetProperty( "system", out _ ) ) return 0;
        string name = CatalogJson.Text( row, "system", 40 ).ToUpperInvariant( );
        int system = name == "SOL" ? 0 : CelestialSystem.Systems.IndexOf( name );
        if ( system < 0 || SystemCatalog.For( system ) is null )
            throw new InvalidDataException( $"Scenario system '{name}' is not one the campaign flies at true scale." );
        return system;
    }

    // Earth feeds itself and cannot be a scenario colony; any other system's homeworld (the Receiver World) can.
    private static ScenarioColony ReadColony( JsonElement row, int system ) {
        string id = CatalogJson.Text( row, "body", 40 );
        int body = SystemCatalog.For( system )!.Find( id );
        if ( body < (system == 0 ? 2 : 1) ) throw new InvalidDataException( $"Scenario colony names unknown or home body '{id}'." );
        return new( body, CatalogJson.Int( row, "population", 1, 36 ), row.TryGetProperty( "food", out _ ) ? CatalogJson.Int( row, "food", 0, 10_000 ) : null,
            row.TryGetProperty( "sites", out var sites ) ? sites.EnumerateArray( ).Select( CatalogJson.EnumId<PlanetFacility> ).Distinct( ).ToArray( ) : [] );
    }

    private static StoryReward ReadReward( JsonElement row ) => new( CatalogJson.Cost( row ),
        CatalogJson.Requirement( row, "unlock" ), CatalogJson.Int( row, "oreRoyalty", 0, 50, 0 ) );

    internal static string Describe( StoryReward reward ) {
        var terms = new List<string>( 5 );
        if ( reward.Stores.Ore != 0 ) terms.Add( $"+{reward.Stores.Ore} ORE" );
        if ( reward.Stores.Energy != 0 ) terms.Add( $"+{reward.Stores.Energy} ENERGY" );
        if ( reward.Stores.Science != 0 ) terms.Add( $"+{reward.Stores.Science} SCIENCE" );
        if ( reward.OreRoyalty != 0 ) terms.Add( $"{reward.OreRoyalty}% EXTRACTION ROYALTY" );
        if ( reward.Unlock is { } technology ) terms.Add( FleetSimulation.Tech( technology ).Name );
        return terms.Count > 0 ? string.Join( " / ", terms ) : "KEEP CURRENT STORES";
    }
}

internal sealed partial class FleetSimulation {
    // The scenario this campaign started from, or null.
    internal FleetScenario? Scenario { get; private set; }

    // Sets the faction's stores and research from the scenario. Its colonies, sites and hulls go to its own system: here
    // when it is Sol, or through FleetCampaign.Open for a scenario that starts elsewhere.
    internal void StartScenario( FleetScenario scenario ) {
        Scenario = scenario;
        FrontierProgression = scenario.FrontierProgression;
        (Ore, Energy, Science) = scenario.Stores;
        foreach ( var topic in scenario.Research ) PlayerFaction.Unlock( topic );
        if ( scenario.SystemIndex == SystemIndex ) Settle( scenario );
    }

    // Builds the scenario's starting sites, colonies and hulls in this system. A system beyond Sol counts as reached, as
    // if the expedition had arrived.
    internal void Settle( FleetScenario scenario ) {
        if ( scenario.SystemIndex != SystemIndex ) throw new InvalidOperationException( "A scenario settles only its own system." );
        if ( !IsSol ) _expeditionArrived = true;
        foreach ( var site in scenario.StartingSites ) _sites[site][Homeworld] = 1;
        // A seeded colony is surveyed, founded and supplied as if its colony ship had landed, then holds the scenario's food.
        foreach ( var colony in scenario.Colonies ) {
            if ( !TrueScale || !Colonizable( colony.Body ) ) throw new InvalidDataException( $"Scenario colony at body {colony.Body} cannot be settled." );
            _sites.Survey[colony.Body] = SurveyRequired;
            foreach ( var site in colony.Sites ) _sites[site][colony.Body] = 1;
            FoundColony( colony.Body, colony.Population );
            if ( colony.Food is { } food ) _food.InitializeStock( colony.Body, food );
        }
        StockHomeworld( );
        WorldPoint home = _bodyStore.Poses[Homeworld].Center + new Vector2( -OrbitRadius( Homeworld, 1 ), 0 );
        for ( int i = 0; i < scenario.Hulls.Length; ++i )
            Park( AddSquad( 1, 0, home + new Vector2( -5, 9 + 4 * i ), scenario.Hulls[i] ), Homeworld );
        // Zero denotes an empty site. Commission starting facilities on the first simulation tick.
        if ( scenario.StartingSites.Length > 0 || scenario.Colonies.Length > 0 ) Step();
    }
    internal bool MeetsTrigger( StoryEvent story ) => Tick >= story.Tick && _surveyedProspects >= story.Surveys &&
        (story.Body < 0 || Planet( story.Body ).Surveyed) &&
        (story.Requires is null || Researched( story.Requires.Value )) &&
        (story.Era is not { } era || FrontierProgression && EraLock( era ) is null);
    internal void ClaimDispatch( StoryReward reward ) {
        Refund( Granted( reward.Stores ) );
        if ( reward.Unlock is { } technology ) {
            if ( PlayerFaction.ResearchSystem is { } lab && lab.ActiveResearch == technology ) lab.CancelResearch();
            PlayerFaction.Unlock( technology );
        }
        OreRoyalty = Math.Max( OreRoyalty, reward.OreRoyalty );
    }
}
