using System.Numerics;

namespace FleetBattler;

internal enum FactionId { Sol, Raiders, Merchants, Rival, Compact, Consortium, Asteri, Veyran, Count }
internal enum Disposition { Allied, Neutral, Hostile }

// A faction's account: its research and its stores of ore, energy and science belong to the faction, not to any one
// star system, so every system it holds draws on and pays into the same stores.
internal sealed class CampaignFaction {
    private readonly SortedSet<ResearchTopic> _projects = [];
    private readonly List<FleetSimulation> _systems = [];
    internal int Ore { get; set; }
    internal int Energy { get; set; }
    internal int Science { get; set; }
    internal string Name { get; set; } = Factions.Name( FactionId.Sol );
    internal FleetSimulation? ResearchSystem { get; set; }
    // Projects set aside unfinished: the lab work still to do and the science already funded, kept until they resume.
    internal readonly SortedDictionary<ResearchTopic, (int Work, int Science)> ShelvedResearch = [];
    internal IEnumerable<ResearchTopic> Projects => _projects;
    internal int Extraction { get; private set; }
    internal int Survey { get; private set; }
    internal int Upkeep { get; private set; }
    internal int Damage { get; private set; }
    internal int Range { get; private set; }
    internal int Scan { get; private set; }
    internal int ComputingThroughput { get; private set; }
    // Compute research adds to every online datacenter (see Power).
    internal int ComputeBonus { get; private set; }
    // Computing research totals: points off Amdahl's serial share, compute at cold and deep-cold sites, and weekly
    // energy off each datacenter (see Power and computing.json).
    internal int SerialCut { get; private set; }
    internal int ColdCompute { get; private set; }
    internal int DeepColdCompute { get; private set; }
    internal int ComputeUpkeepCut { get; private set; }
    internal int SolarYield { get; private set; }
    internal FactionId? ComputingPartner { get; private set; }
    internal EffectStyle? PulseEffect { get; private set; }

    internal bool Knows( ResearchTopic topic ) => _projects.Contains( topic );
    // Projects the faction has finished in its labs, not the ones it started the campaign knowing. Each makes the next
    // dearer (economy.json's research-escalation).
    internal int Discoveries { get; private set; }
    internal void Discover( ResearchTopic topic ) {
        if ( !Knows( topic ) ) ++Discoveries;
        Unlock( topic );
    }

    internal void Join( FleetSimulation system ) {
        if ( !_systems.Contains( system ) ) _systems.Add( system );
    }

    internal void Leave( FleetSimulation system ) => _systems.Remove( system );
    internal bool HasFieldwork( ResearchFieldwork fieldwork ) {
        foreach ( var system in _systems )
            if ( system.HasFieldwork( fieldwork ) ) return true;
        return false;
    }

    // The first Sol body a project's research.json "surveys" names that no system the faction holds has surveyed yet, by
    // name, or null once every one has been.
    internal string? MissingSurvey( Technology tech ) {
        foreach ( string id in tech.Surveys )
            if ( !Surveyed( id ) ) return SurveyName( id );
        return null;
    }

    // Whether any system the faction holds has surveyed the Sol body with this bodies.json id in full.
    internal bool Surveyed( string id ) {
        foreach ( var system in _systems )
            if ( system.SurveyedSolBody( id ) ) return true;
        return false;
    }

    internal static string SurveyName( string id ) => SolarCatalog.Find( id ) is var body and >= 0 ? SolarCatalog.Get( body ).Name.ToUpperInvariant( ) : id.ToUpperInvariant( );

    // Worlds surveyed beyond each homeworld, worlds settled away from it, the compute its datacenters and stations run,
    // and the colonists living off the homeworld, across every system the faction holds.
    internal (int Surveyed, int Settled, int Compute, int Colonists) Milestones {
        get {
            int surveyed = 0, settled = 0, compute = 0, colonists = 0;
            foreach ( var system in _systems ) {
                surveyed += system.SurveyedWorlds;
                settled += system.SettledWorlds;
                compute += system.ComputeOutput;
                colonists += system.Colonists;
            }
            return (surveyed, settled, compute, colonists);
        }
    }

    // What still stands between the faction and an era of research, such as "OPENS WITH 2 MORE SURVEYS, 1 MORE SETTLED
    // WORLD, 4 MORE COMPUTE", or null once the era is open.
    internal string? EraLock( ResearchEra era ) {
        var catalog = ResearchCatalog.Current;
        var gate = catalog.Gate( era );
        var (surveyed, settled, compute, colonists) = Milestones;
        int projects = 0;
        if ( era > 0 && gate.PreviousPercent > 0 ) {
            var previous = catalog.Era( era - 1 );
            int done = 0;
            foreach ( var topic in previous ) if ( Knows( topic ) ) ++done;
            projects = (previous.Length * gate.PreviousPercent + 99) / 100 - done;
        }
        int surveys = gate.Surveyed - surveyed, worlds = gate.Settled - settled, flops = gate.Compute - compute, people = gate.Colonists - colonists;
        if ( projects <= 0 && surveys <= 0 && worlds <= 0 && flops <= 0 && people <= 0 ) return null;
        var parts = new List<string>( 5 );
        if ( projects > 0 ) parts.Add( $"{projects} MORE {ResearchDesk.EraLabels[(int)era - 1]} PROJECT{(projects == 1 ? "" : "S")}" );
        if ( surveys > 0 ) parts.Add( $"{surveys} MORE SURVEY{(surveys == 1 ? "" : "S")}" );
        if ( worlds > 0 ) parts.Add( $"{worlds} MORE SETTLED WORLD{(worlds == 1 ? "" : "S")}" );
        if ( flops > 0 ) parts.Add( $"{flops} MORE COMPUTE" );
        if ( people > 0 ) parts.Add( $"{people} MORE COLONIST{(people == 1 ? "" : "S")}" );
        return $"OPENS WITH {string.Join( ", ", parts )}";
    }

    // The account holds a base allowance plus every store the faction has built, in any system.
    internal ResourceCost Capacity {
        get {
            int ore = 400, energy = 400 + (Knows( ResearchTopic.ThermalStores ) ? 150 : 0), science = 400;
            // A campaign starts from economy.json's smaller science allowance; its labs and observatories add the rest.
            foreach ( var system in _systems )
                if ( system.FrontierProgression ) { science = FleetSimulation.Economy.ScienceBase; break; }
            foreach ( var system in _systems ) {
                var stores = system.StoreCapacity;
                ore += stores.Ore;
                energy += stores.Energy;
                science += stores.Science;
            }
            return new( ore, energy, science );
        }
    }

    internal void Unlock( ResearchTopic topic ) {
        if ( !_projects.Add( topic ) || topic < ResearchTopic.Count ) return;
        var project = FleetSimulation.Tech( topic );
        Extraction += project.ExtractionBonus;
        Survey += project.SurveyBonus;
        Upkeep += project.UpkeepReduction;
        Damage += project.Damage;
        PulseEffect = project.PulseEffect ?? PulseEffect;
        Range += project.Range;
        Scan = Math.Max( Scan, project.ScanRate );
        ComputingThroughput += project.ResearchThroughput;
        ComputeBonus += project.ComputeBonus;
        SerialCut += project.SerialCut;
        ColdCompute += project.ColdCompute;
        DeepColdCompute += project.DeepColdCompute;
        ComputeUpkeepCut += project.ComputeUpkeepCut;
        SolarYield += project.SolarYield;
        ComputingPartner = project.ComputingPartner ?? ComputingPartner;
    }
}

internal static class Factions {
    private sealed record Identity( string Name, Vector4 Tint, HashSet<FactionId> Hostiles );
    private static readonly Identity[] Entries = Load( );
    internal static string Name( FactionId id ) => Entries[(int)id].Name;
    internal static Vector4 ShipTint( FactionId id ) => Entries[(int)id].Tint;
    internal static Disposition Attitude( FactionId from, FactionId toward ) => from == toward ? Disposition.Allied :
        Entries[(int)from].Hostiles.Contains( toward ) || Entries[(int)toward].Hostiles.Contains( from ) ? Disposition.Hostile : Disposition.Neutral;

    private static Identity[] Load( ) {
        using var data = FleetContent.Read( "factions", "factions" );
        var entries = new Identity[(int)FactionId.Count];
        foreach ( var row in data.RootElement.GetProperty( "factions" ).EnumerateArray( ) ) {
            var id = CatalogJson.EnumId<FactionId>( row.GetProperty( "id" ) );
            var color = row.GetProperty( "tint" ).EnumerateArray( ).Select( c => c.GetSingle( ) ).ToArray( );
            if ( id == FactionId.Count || color.Length != 4 || color.Any( c => !float.IsFinite( c ) || c < 0 ) )
                throw new InvalidDataException( $"Invalid faction {id}." );
            var hostiles = row.GetProperty( "hostiles" ).EnumerateArray( ).Select( CatalogJson.EnumId<FactionId> ).ToHashSet( );
            if ( hostiles.Contains( id ) || hostiles.Contains( FactionId.Count ) ) throw new InvalidDataException( $"Invalid rival for {id}." );
            entries[(int)id] = new( CatalogJson.Text( row, "name", 36 ), new( color[0], color[1], color[2], color[3] ), hostiles );
        }
        if ( entries.Any( e => e is null ) ) throw new InvalidDataException( "Missing faction definition." );
        return entries;
    }
}
