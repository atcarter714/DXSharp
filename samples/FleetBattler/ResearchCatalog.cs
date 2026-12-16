using System.Text.Json;

namespace FleetBattler;

internal enum ResearchBranch { Industry, Propulsion, Sensors, Warfare, Infrastructure, Doctrine, Computing, Count }
// How far from Earth a project takes the player, from the first orbital yards to the first crossing to another star.
// The research desk groups projects by era; research.json gives each row one, and a row without one (a mod's) takes
// the latest era among its prerequisites.
internal enum ResearchEra { Orbit, Cislunar, Inner, Belt, Jovian, Outer, Interstellar, Count }
internal enum ResearchFieldwork { FrontierSurvey, OffworldExtraction }
internal enum ContentArt : uint { Scout, Miner, Corvette, Yard, Mine, Lab, Receiver, Flyby, Burn }

internal sealed record Technology( string Name, string Benefit, string Description, ContentArt Artwork,
    ResourceCost Cost, int Duration, ResearchBranch Branch, ResearchTopic[] Requires,
    int Damage, int Range, int ScanRate, string? Exclusive, int UpkeepReduction, int ExtractionBonus, int SurveyBonus, EffectStyle? PulseEffect,
    int ExhaustPercent = 100, int ResearchThroughput = 0, FactionId? ComputingPartner = null, ResearchFieldwork? Fieldwork = null,
    ResearchEra Era = ResearchEra.Orbit, bool Crossing = false, int ComputeBonus = 0, string[]? Surveys = null,
    int SerialCut = 0, int ColdCompute = 0, int DeepColdCompute = 0, int ComputeUpkeepCut = 0, int SolarYield = 0 ) {
    // Sol bodies research.json says must be surveyed before a campaign can start the project: field data from the place
    // itself, so the later projects send the player out to the far corners of the system.
    internal string[] Surveys { get; init; } = Surveys ?? [];
}

// What opens an era of research in a campaign: a share of the era before it researched, worlds surveyed beyond the
// homeworld, worlds settled, compute running in datacenters and stations, and colonists living off the homeworld. The
// player learns Sol before the projects that reach past it, and the deep-space and interstellar eras wait on a real
// empire across the system. WorkPercent scales the research work of every project in the era (its science price already
// climbs with each discovery), so the far eras take long, steady research that compute shortens. research.json's "eras"
// rows set the numbers.
internal readonly record struct EraGate( int PreviousPercent, int Surveyed, int Settled, int Compute = 0, int Colonists = 0, int WorkPercent = 100 );

internal sealed class ResearchCatalog {
    private static readonly Lazy<ResearchCatalog> Default = new( () => {
        using var document = FleetContent.Read( "research", "projects" );
        using var eras = FleetContent.Read( "research", "eras", optional: true );
        return Parse( document.RootElement, eras.RootElement.GetProperty( "eras" ) );
    } );
    private readonly Technology[] _projects;
    private readonly ResearchTopic[][] _branches;

    private readonly Dictionary<string, ResearchTopic> _ids;
    private readonly ResearchTopic[][] _eras;
    private readonly ResearchTopic[] _crossing;
    private readonly EraGate[] _gates;
    private ResearchCatalog( Technology[] projects, ResearchTopic[][] branches, Dictionary<string, ResearchTopic> ids, EraGate[] gates ) {
        (_projects, _branches, _ids, _gates) = (projects, branches, ids, gates);
        _eras = Enumerable.Range( 0, (int)ResearchEra.Count )
            .Select( era => Enumerable.Range( 0, projects.Length ).Where( i => (int)projects[i].Era == era ).Select( i => (ResearchTopic)i ).ToArray( ) )
            .ToArray( );
        _crossing = Enumerable.Range( 0, projects.Length ).Where( i => projects[i].Crossing ).Select( i => (ResearchTopic)i ).ToArray( );
    }

    // Every project of one era, in research.json order.
    internal ReadOnlySpan<ResearchTopic> Era( ResearchEra era ) => _eras[(int)era];

    internal EraGate Gate( ResearchEra era ) => _gates[(int)era];

    // The projects research.json marks "crossing": the first expedition to another star needs all of them.
    internal ReadOnlySpan<ResearchTopic> Crossing => _crossing;

    // Projects that list this one as a prerequisite.
    internal int Dependents( ResearchTopic topic, Span<ResearchTopic> found ) {
        int count = 0;
        for ( int i = 0; i < _projects.Length && count < found.Length; ++i )
            if ( Array.IndexOf( _projects[i].Requires, topic ) >= 0 ) found[count++] = (ResearchTopic)i;
        return count;
    }
    internal int Count => _projects.Length;
    internal ResearchTopic Resolve( string id ) => _ids.TryGetValue( id, out var topic ) ? topic
        : throw new InvalidDataException( $"Unknown research project '{id}'." );

    internal bool TryResolve( string id, out ResearchTopic topic ) => _ids.TryGetValue( id, out topic );
    internal static ResearchCatalog Current => Default.Value;
    internal Technology this[ResearchTopic topic] => _projects[(int)topic];
    internal ReadOnlySpan<ResearchTopic> Topics( ResearchBranch branch ) {
        var all = _branches[(int)branch % (int)ResearchBranch.Count];
        int offset = (int)branch / (int)ResearchBranch.Count * 4;
        return all.AsSpan( offset, Math.Min( 4, all.Length - offset ) );
    }
    internal int PageCount( ResearchBranch branch ) => (_branches[(int)branch % (int)ResearchBranch.Count].Length + 3) / 4;
    internal ResearchBranch NextPage( ResearchBranch branch ) {
        int count = (int)ResearchBranch.Count;
        return (ResearchBranch)((int)branch % count + ((int)branch / count + 1) % PageCount( branch ) * count);
    }
    internal ResearchBranch PageOf( ResearchTopic topic ) {
        var branch = this[topic].Branch;
        return branch + Array.IndexOf( _branches[(int)branch], topic ) / 4 * (int)ResearchBranch.Count;
    }

    internal static ResearchCatalog Load( string path ) {
        using var input = File.OpenRead( path );
        using var document = JsonDocument.Parse( input );
        return Parse( document.RootElement );
    }

    // Era gates come from root's own "eras" array, or from eras when content packs were merged into it.
    internal static ResearchCatalog Parse( JsonElement root, JsonElement? eras = null ) {
        if ( Number( root, "version", 1, 1 ) != 1 ) throw new InvalidDataException( "Unsupported research catalog version." );
        var ids = Enum.GetValues<ResearchTopic>( ).Where( t => t != ResearchTopic.Count )
            .ToDictionary( t => t.ToString( ), t => t, StringComparer.OrdinalIgnoreCase );
        var rows = root.GetProperty( "projects" );
        foreach ( var row in rows.EnumerateArray( ) ) {
            string id = row.GetProperty( "id" ).GetString( ) ?? "";
            if ( id.Length is 0 or > 80 || id.Equals( "Count", StringComparison.OrdinalIgnoreCase ) ||
                !id.All( c => char.IsAsciiLetterOrDigit( c ) || c is '.' or '-' or '_' ) )
                throw new InvalidDataException( $"Invalid research ID '{id}'." );
            ids.TryAdd( id, (ResearchTopic)ids.Count );
        }
        ResearchTopic Resolve( JsonElement value ) => ids.TryGetValue( value.GetString( ) ?? "", out var found )
            ? found : throw new InvalidDataException( $"Unknown prerequisite '{value}'." );
        var projects = new Technology[ids.Count];
        var branches = Enumerable.Range( 0, (int)ResearchBranch.Count ).Select( _ => new List<ResearchTopic>( ) ).ToArray( );
        foreach ( var item in root.GetProperty( "projects" ).EnumerateArray( ) ) {
            var topic = Resolve( item.GetProperty( "id" ) );
            if ( projects[(int)topic] is not null )
                throw new InvalidDataException( $"Invalid or duplicate research project {topic}." );
            var branch = Named<ResearchBranch>( item, "branch" );
            if ( branch == ResearchBranch.Count ) throw new InvalidDataException( "Unknown research category." );
            var prerequisites = item.GetProperty( "requires" ).EnumerateArray( ).Select( Resolve ).ToArray( );
            if ( prerequisites.Distinct( ).Count( ) != prerequisites.Length )
                throw new InvalidDataException( $"Invalid prerequisites for {topic}." );
            FactionId? partner = item.TryGetProperty( "computingPartner", out var partnerId ) ? CatalogJson.EnumId<FactionId>( partnerId ) : null;
            if ( partner is FactionId.Count or FactionId.Sol ) throw new InvalidDataException( $"Invalid computing partner for {topic}." );
            projects[(int)topic] = new( Copy( item, "name", 36 ), Copy( item, "benefit", 64 ), Copy( item, "description", 640 ),
                Named<ContentArt>( item, "artwork" ),
                new( Number( item, "ore", 0, 400, 0 ), Number( item, "energy", 0, 400, 0 ), Number( item, "science", 0, 400, 0 ) ),
                Number( item, "work", 1, 36_000 ), branch, prerequisites,
                Number( item, "damageBonus", 0, 60, 0 ), Number( item, "rangeBonus", 0, 60, 0 ),
                Number( item, "scanRate", 2, 12, 2 ),
                item.TryGetProperty( "exclusive", out _ ) ? Copy( item, "exclusive", 32 ) : null,
                Number( item, "upkeepReduction", 0, 8, 0 ), Number( item, "extractionBonus", 0, 8, 0 ),
                Number( item, "surveyBonus", 0, 30, 0 ),
                item.TryGetProperty( "pulseEffect", out var effect ) ? CatalogJson.EnumId<EffectStyle>( effect ) : null,
                Number( item, "exhaustPercent", 100, 1000, 100 ),
                Number( item, "researchThroughput", 0, 8, topic == ids.GetValueOrDefault( "ParallelComputing", ResearchTopic.Count ) ? 1 : 0 ),
                partner, item.TryGetProperty( "fieldwork", out var fieldwork ) ? CatalogJson.EnumId<ResearchFieldwork>( fieldwork ) : null,
                item.TryGetProperty( "era", out var era ) ? Named<ResearchEra>( era ) : ResearchEra.Count,
                item.TryGetProperty( "crossing", out var crossing ) && crossing.ValueKind == JsonValueKind.True,
                Number( item, "computeBonus", 0, 8, 0 ), Surveys( item, topic ),
                // Computing projects: points off Amdahl's serial share, compute at cold and deep-cold sites (computing.json),
                // and weekly energy off every datacenter.
                Number( item, "serialCut", 0, 50, 0 ), Number( item, "coldCompute", 0, 12, 0 ), Number( item, "deepColdCompute", 0, 12, 0 ),
                Number( item, "computeUpkeepCut", 0, 20, 0 ),
                // Points of solar array efficiency, added to economy.json's solar-yield share.
                Number( item, "solarYield", 0, 40, 0 ) );
            branches[(int)branch].Add( topic );
        }
        if ( projects.Any( item => item is null ) ) throw new InvalidDataException( "The research catalog must define every built-in project." );
        if ( branches.Any( branch => branch.Count == 0 ) ) throw new InvalidDataException( "Research categories require at least one project." );
        var marks = new byte[projects.Length];
        for ( int i = 0; i < projects.Length; ++i ) Visit( (ResearchTopic)i );
        var gates = new EraGate[(int)ResearchEra.Count];
        if ( eras is { } merged || root.TryGetProperty( "eras", out merged ) )
            foreach ( var row in merged.EnumerateArray( ) ) {
                var era = Named<ResearchEra>( row, "id" );
                if ( era == ResearchEra.Count ) throw new InvalidDataException( "Unknown research era." );
                gates[(int)era] = new( Number( row, "previousPercent", 0, 100, 0 ), Number( row, "surveyed", 0, 200, 0 ), Number( row, "settled", 0, 100, 0 ),
                    Number( row, "compute", 0, 1000, 0 ), Number( row, "colonists", 0, 10_000, 0 ), Number( row, "workPercent", 10, 1000, 100 ) );
            }
        // Each project takes its era's share of work: a far era's projects run longer than the work they list.
        for ( int i = 0; i < projects.Length; ++i ) {
            var project = projects[i]!;
            int percent = gates[(int)project.Era] is { WorkPercent: > 0 and var set } ? set : 100;
            if ( percent != 100 ) projects[i] = project with { Duration = Math.Max( 1, (int)((long)project.Duration * percent / 100) ) };
        }
        return new( projects, branches.Select( branch => branch.ToArray( ) ).ToArray( ), ids, gates );

        void Visit( ResearchTopic topic ) {
            ref byte mark = ref marks[(int)topic];
            if ( mark == 1 ) throw new InvalidDataException( $"Research prerequisite cycle at {topic}." );
            if ( mark == 2 ) return;
            mark = 1;
            foreach ( var required in projects[(int)topic].Requires ) {
                if ( projects[(int)topic].Exclusive is { } group && projects[(int)required].Exclusive == group )
                    throw new InvalidDataException( $"Conflicting prerequisite for {topic}." );
                Visit( required );
            }
            // A row without an era takes its latest prerequisite's; one with an era may not come before a prerequisite.
            var project = projects[(int)topic]!;
            var latest = project.Requires.Select( required => projects[(int)required]!.Era ).DefaultIfEmpty( ResearchEra.Orbit ).Max( );
            if ( project.Era == ResearchEra.Count ) projects[(int)topic] = project with { Era = latest };
            else if ( project.Era < latest ) throw new InvalidDataException( $"Research project {topic} comes in an earlier era than its prerequisites." );
            mark = 2;
        }
    }

    private static string[] Surveys( JsonElement item, ResearchTopic topic ) {

        if ( !item.TryGetProperty( "surveys", out var list ) ) return [];

        var ids = list.EnumerateArray( ).Select( value => value.GetString( ) ?? "" ).ToArray( );

        if ( ids.Length > 4 || ids.Distinct( ).Count( ) != ids.Length ||

             ids.Any( id => id.Length is 0 or > 24 || !id.All( c => char.IsAsciiLetterLower( c ) || char.IsAsciiDigit( c ) || c == '-' ) ) )

            throw new InvalidDataException( $"Invalid survey requirements for {topic}." );

        return ids;

    }


    private static string Copy( JsonElement item, string key, int max ) {
        string? value = item.GetProperty( key ).GetString( );
        if ( string.IsNullOrWhiteSpace( value ) || value.Length > max )
            throw new InvalidDataException( $"Research field {key} must contain 1 to {max} characters." );
        return value.Trim( ).ToUpperInvariant( );
    }

    private static int Number( JsonElement item, string key, int min, int max, int? fallback = null ) {
        if ( !item.TryGetProperty( key, out var value ) && fallback is { } amount ) return amount;
        if ( value.ValueKind == JsonValueKind.Number && value.TryGetInt32( out int parsed ) && parsed >= min && parsed <= max ) return parsed;
        throw new InvalidDataException( $"Research field {key} must be an integer from {min} to {max}." );
    }

    private static T Named<T>( JsonElement item, string key ) where T : struct, Enum => Named<T>( item.GetProperty( key ) );
    private static T Named<T>( JsonElement value ) where T : struct, Enum {
        string? name = value.GetString( );
        if ( name is not null && Enum.TryParse( name, ignoreCase: true, out T result ) &&
             string.Equals( Enum.GetName( result ), name, StringComparison.OrdinalIgnoreCase ) ) return result;
        throw new InvalidDataException( $"Unknown {typeof(T).Name} '{name}'." );
    }
}

// What finishing a project opens up, for the research desk: the projects that list it as a prerequisite, then the hulls,
// ship modules, hull fittings and structures whose content rows require it.
internal static class ResearchUnlocks {
    // A few letters for the research graph's node: what kinds of thing a project gives the player to build or fit, such
    // as "HULL+SHIP", or null when it only improves numbers and opens later projects.
    internal static string? Tag( ResearchTopic topic ) {
        bool hull = false, ship = false, build = false;
        foreach ( var role in Enum.GetValues<HullRole>( ) ) {
            var plan = GameCatalog.Hull( role );
            hull |= plan.Requirement == topic;
            foreach ( var mount in plan.Hardpoints ) ship |= mount.Requirement == topic;
        }
        for ( var slot = (ModuleSlot)0; slot < ModuleSlot.Count; ++slot )
            foreach ( var module in GameCatalog.Options( slot ) ) ship |= module.Requirement == topic;
        for ( var slot = (FitSlot)0; slot < FitSlot.Count; ++slot )
            foreach ( var fitting in Fittings.Options( slot ) ) ship |= fitting.Requirement == topic;
        foreach ( var facility in Enum.GetValues<PlanetFacility>( ) ) {
            var plan = GameCatalog.Facility( facility );
            build |= plan.Requirement == topic || plan.BuildRequirement == topic;
        }
        var parts = new List<string>( 2 );
        if ( hull ) parts.Add( "HULL" );
        if ( ship && parts.Count < 2 ) parts.Add( "SHIP" );
        if ( build && parts.Count < 2 ) parts.Add( "BUILD" );
        return parts.Count == 0 ? null : string.Join( "+", parts );
    }

    // The ship modules a project unlocks, joined for a one-line notice, or null when it unlocks none.
    internal static string? Modules( ResearchTopic topic ) {
        var names = new List<string>( );
        for ( var slot = (ModuleSlot)0; slot < ModuleSlot.Count; ++slot )
            foreach ( var module in GameCatalog.Options( slot ) )
                if ( module.Requirement == topic ) names.Add( module.Name.ToUpperInvariant( ) );
        return names.Count == 0 ? null : string.Join( ", ", names );
    }

    internal static List<string> Of( ResearchTopic topic ) {
        var names = new List<string>( );
        Span<ResearchTopic> dependents = stackalloc ResearchTopic[ResearchCatalog.Current.Count];
        foreach ( var dependent in dependents[..ResearchCatalog.Current.Dependents( topic, dependents )] )
            names.Add( ResearchCatalog.Current[dependent].Name );
        foreach ( var role in Enum.GetValues<HullRole>( ) )
            if ( GameCatalog.Hull( role ).Requirement == topic ) names.Add( $"{GameCatalog.Hull( role ).Name.ToUpperInvariant( )} HULL" );
        foreach ( var role in Enum.GetValues<HullRole>( ) ) {
            int weapons = 0, defense = 0;
            foreach ( var mount in GameCatalog.Hull( role ).Hardpoints )
                if ( mount.Requirement == topic ) _ = mount.Kind == MountKind.Weapon ? ++weapons : ++defense;
            if ( weapons > 0 ) names.Add( $"{GameCatalog.Hull( role ).Name.ToUpperInvariant( )} WEAPON HARDPOINT" );
            if ( defense > 0 ) names.Add( $"{GameCatalog.Hull( role ).Name.ToUpperInvariant( )} DEFENSE SLOT" );
        }
        for ( var slot = (ModuleSlot)0; slot < ModuleSlot.Count; ++slot )
            foreach ( var module in GameCatalog.Options( slot ) )
                if ( module.Requirement == topic ) names.Add( module.Name.ToUpperInvariant( ) );
        for ( var slot = (FitSlot)0; slot < FitSlot.Count; ++slot )
            foreach ( var fitting in Fittings.Options( slot ) )
                if ( fitting.Requirement == topic ) names.Add( fitting.Name.ToUpperInvariant( ) );
        foreach ( var facility in Enum.GetValues<PlanetFacility>( ) ) {
            var plan = GameCatalog.Facility( facility );
            if ( plan.Requirement == topic || plan.BuildRequirement == topic ) names.Add( plan.Name.ToUpperInvariant( ) );
        }
        return names;
    }
}
