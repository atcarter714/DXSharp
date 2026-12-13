using System.Text.Json;
using FleetBattler.Orbits;

namespace FleetBattler;

// The hull fittings every ship type takes, from Content/fittings.json: propellant tanks, the engine, a cargo hold on
// freighters and tankers, and work gear on scouts, prospectors and constructors. Warships take tanks and an engine
// beside their combat modules.
internal enum FitSlot { Tanks, Engine, Hold, Gear, Count }

internal sealed record FittingDefinition( int Id, string Name, string Summary, int PropellantPercent, int DryPercent, int ThrustPercent,
    int ExhaustPercent, int CargoPercent, int WorkPercent, int Ore, int Energy, int Ticks, ResearchTopic? Requirement, HullRole[]? Roles ) {
    internal bool Fits( HullRole role ) => Roles is null || Array.IndexOf( Roles, role ) >= 0;
}

// The fittings one hull carries, by id in each slot; the default is the hull as built.
internal readonly record struct HullFit( byte Tanks = 0, byte Engine = 0, byte Hold = 0, byte Gear = 0 ) {
    internal bool IsStandard => this == default;
    internal int Variant( FitSlot slot ) => slot switch {
        FitSlot.Tanks => Tanks, FitSlot.Engine => Engine, FitSlot.Hold => Hold, FitSlot.Gear => Gear,
        _ => throw new ArgumentOutOfRangeException( nameof(slot) )
    };
    internal HullFit Install( FitSlot slot, int id ) => slot switch {
        FitSlot.Tanks => this with { Tanks = (byte)id }, FitSlot.Engine => this with { Engine = (byte)id },
        FitSlot.Hold => this with { Hold = (byte)id }, FitSlot.Gear => this with { Gear = (byte)id },
        _ => throw new ArgumentOutOfRangeException( nameof(slot) )
    };
    internal FittingDefinition Fitted( FitSlot slot ) => Fittings.Option( slot, Variant( slot ) );

    private double Scale( Func<FittingDefinition, int> percent ) {
        double scale = 1;
        for ( var slot = (FitSlot)0; slot < FitSlot.Count; ++slot ) scale *= percent( Fitted( slot ) ) / 100.0;
        return scale;
    }
    private int Product( Func<FittingDefinition, int> percent ) => (int)Math.Round( Scale( percent ) * 100 );
    internal int WorkPercent => Product( fitting => fitting.WorkPercent );
    internal int CargoPercent => Product( fitting => fitting.CargoPercent );
    internal int Ore => Fitted( FitSlot.Tanks ).Ore + Fitted( FitSlot.Engine ).Ore + Fitted( FitSlot.Hold ).Ore + Fitted( FitSlot.Gear ).Ore;
    internal int Energy => Fitted( FitSlot.Tanks ).Energy + Fitted( FitSlot.Engine ).Energy + Fitted( FitSlot.Hold ).Energy + Fitted( FitSlot.Gear ).Energy;
    internal int Ticks => Fitted( FitSlot.Tanks ).Ticks + Fitted( FitSlot.Engine ).Ticks + Fitted( FitSlot.Hold ).Ticks + Fitted( FitSlot.Gear ).Ticks;

    // The hull's drive with these fittings: each percentage scales its column, and they multiply across slots.
    internal Drive Apply( Drive drive ) {
        if ( IsStandard ) return drive;
        return new( drive.DryTons * Scale( f => f.DryPercent ), drive.PropellantTons * Scale( f => f.PropellantPercent ),
            drive.ThrustKn * Scale( f => f.ThrustPercent ), drive.ExhaustKmS * Scale( f => f.ExhaustPercent ),
            drive.CargoCapacity * Scale( f => f.CargoPercent ) );
    }

    // A fit is legal for a hull when each slot it uses is one the hull has and each option fits the hull.
    internal bool FitsHull( HullRole role ) {
        for ( var slot = (FitSlot)0; slot < FitSlot.Count; ++slot ) {
            int id = Variant( slot );
            if ( id == 0 ) continue;
            if ( !Fittings.HasSlot( role, slot ) || id >= Fittings.Options( slot ).Length || !Fittings.Option( slot, id ).Fits( role ) ) return false;
        }
        return true;
    }
}

internal static class Fittings {
    private static readonly Lazy<FittingDefinition[][]> Table = new( Read );

    internal static ReadOnlySpan<FittingDefinition> Options( FitSlot slot ) => Table.Value[(int)slot];
    internal static FittingDefinition Option( FitSlot slot, int id ) => Table.Value[(int)slot][id];
    internal static void Validate( ) => _ = Table.Value;

    // Every hull has tanks and an engine; holds go on hulls that carry cargo, gear on hulls with a job it can speed up.
    internal static bool HasSlot( HullRole role, FitSlot slot ) => slot switch {
        FitSlot.Tanks or FitSlot.Engine => true,
        FitSlot.Hold => role is HullRole.Freighter or HullRole.Tanker,
        FitSlot.Gear => HasGear( role ),
        _ => false
    };

    private static bool HasGear( HullRole role ) {
        var options = Options( FitSlot.Gear );
        for ( int i = 1; i < options.Length; ++i )
            if ( options[i].Roles is not null && options[i].Fits( role ) ) return true;
        return false;
    }

    // The options one hull may pick in a slot, as ids in catalogue order; returns how many it wrote.
    internal static int Choices( HullRole role, FitSlot slot, Span<int> ids ) {
        if ( !HasSlot( role, slot ) ) return 0;
        int count = 0;
        var options = Options( slot );
        for ( int i = 0; i < options.Length && count < ids.Length; ++i )
            if ( options[i].Fits( role ) ) ids[count++] = i;
        return count;
    }

    private static FittingDefinition[][] Read( ) {
        using var doc = CatalogJson.Open( "fittings" );
        var lists = new List<FittingDefinition>[(int)FitSlot.Count];
        for ( int i = 0; i < lists.Length; ++i ) lists[i] = [];
        foreach ( var row in doc.RootElement.GetProperty( "fittings" ).EnumerateArray( ) ) {
            var slot = CatalogJson.EnumId<FitSlot>( row.GetProperty( "slot" ) );
            if ( slot == FitSlot.Count ) throw new InvalidDataException( "Unknown fitting slot." );
            int id = CatalogJson.Int( row, "id", 0, 63 );
            if ( id != lists[(int)slot].Count ) throw new InvalidDataException( $"fittings.json {slot} ids must run 0, 1, 2 in order; found {id}." );
            HullRole[]? roles = null;
            if ( row.TryGetProperty( "roles", out var list ) ) {
                roles = list.EnumerateArray( ).Select( CatalogJson.EnumId<HullRole> ).ToArray( );
                if ( roles.Length == 0 || id == 0 ) throw new InvalidDataException( $"fittings.json {slot} {id}: roles needs at least one hull and can't limit the standard option." );
            }
            int Percent( string key ) => CatalogJson.Int( row, key, 10, 1000, 100 );
            var fitting = new FittingDefinition( id, CatalogJson.Text( row, "name", 26 ), CatalogJson.Text( row, "summary", 40 ),
                Percent( "propellant" ), Percent( "dry" ), Percent( "thrust" ), Percent( "exhaust" ), Percent( "cargo" ), Percent( "work" ),
                CatalogJson.Int( row, "ore", 0, 1000, 0 ), CatalogJson.Int( row, "energy", 0, 1000, 0 ), CatalogJson.Int( row, "ticks", 0, 3600, 0 ),
                CatalogJson.Requirement( row ), roles );
            if ( id == 0 && (fitting.Requirement is not null || fitting.Ore + fitting.Energy + fitting.Ticks > 0 ||
                    fitting is not { PropellantPercent: 100, DryPercent: 100, ThrustPercent: 100, ExhaustPercent: 100, CargoPercent: 100, WorkPercent: 100 }) )
                throw new InvalidDataException( $"fittings.json {slot} 0 is the hull as built: no cost, research or change." );
            lists[(int)slot].Add( fitting );
        }
        for ( int i = 0; i < lists.Length; ++i )
            if ( lists[i].Count == 0 ) throw new InvalidDataException( $"fittings.json needs a standard {(FitSlot)i} option (id 0)." );
        return lists.Select( list => list.ToArray( ) ).ToArray( );
    }
}

internal sealed partial class FleetSimulation {
    // How hard a squad's gear lets it work, as a percentage of the hull as built: scans, belt ore and construction.
    internal int WorkPercent( int squad ) => (uint)squad < (uint)SquadCount ? _squads[squad].Design.Fit.WorkPercent : 100;
    // How much of the hull's cargo its hold carries, as a percentage of the hull as built.
    internal int CargoPercent( int squad ) => (uint)squad < (uint)SquadCount ? _squads[squad].Design.Fit.CargoPercent : 100;
    internal HullFit Fit( int squad ) => (uint)squad < (uint)SquadCount ? _squads[squad].Design.Fit : default;
}
