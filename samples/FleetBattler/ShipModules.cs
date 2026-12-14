using System.Numerics;

namespace FleetBattler;

// Each value is the module's id in Content/modules.json. Later research adds tiers at the end of each list.
internal enum ArmorModule { Standard, Heavy, Composite, SlagCast, Whipple, Nanolattice }
internal enum ShieldModule { Standard, Reinforced, None, Capacitor, Magnetic }
internal enum ComputerModule { General, Targeting, RapidCycle, Parallax, Autonomous, Neuromorphic, ShipMind }
internal enum ReactorModule { Standard, HighOutput, Fission, SwarmReceiver, NuclearElectric, Helium3, Torch }
internal enum DriveModule { Cruise, HighThrust, LongRange, ArgonIon, RadiatorTug, Magnetoplasma, FusionTorch }
internal enum ModuleSlot { Weapon, Armor, Shield, Computer, Power, Drive, Count }

// Fold flat bonuses before scaling. Combine sources without allocating modifier lists.
internal readonly record struct StatModifier<T>( T Flat, T Scale ) where T : INumber<T> {
    internal static StatModifier<T> FlatBonus( T amount ) => new( amount, T.One );
    internal static StatModifier<T> Multiplier( T factor ) => new( T.Zero, factor );
    public static StatModifier<T> operator +( StatModifier<T> left, StatModifier<T> right ) =>
        new( left.Flat + right.Flat, left.Scale * right.Scale );
    internal T Apply( T basis ) => (basis + Flat) * Scale;
}

// What sits in one hardpoint: nothing, a weapon module, or an armor or shield module in a defense slot.
internal enum MountModule : byte { Empty, Weapon, Armor, Shield }

// Mounts holds the modules in the hull's hardpoints, one byte each, low byte first: the module kind in the top two bits
// and its id in modules.json below. A design with no hardpoints filled flies exactly as before.
internal readonly record struct ShipDesign( WeaponKind Weapon, ArmorModule Plates, ShieldModule Shielding = ShieldModule.Standard,
    ComputerModule Computer = ComputerModule.General, ReactorModule Reactor = ReactorModule.Standard, DriveModule Drive = DriveModule.Cruise, HullFit Fit = default,
    ulong Mounts = 0 ) {
    internal const int MaxMounts = 8;
    // The older two-tier form: plating means heavy plating.
    internal ShipDesign( WeaponKind weapon, bool plating, ShieldModule Shielding = ShieldModule.Standard,
        ComputerModule Computer = ComputerModule.General, ReactorModule Reactor = ReactorModule.Standard, DriveModule Drive = DriveModule.Cruise,
        HullFit Fit = default ) : this( weapon, plating ? ArmorModule.Heavy : ArmorModule.Standard, Shielding, Computer, Reactor, Drive, Fit, 0 ) { }

    internal static byte MountCode( MountModule kind, int id ) => kind == MountModule.Empty ? (byte)0 : (byte)((int)kind << 6 | id & 63);
    internal static MountModule MountKindOf( byte code ) => (MountModule)(code >> 6);
    internal static int MountId( byte code ) => code & 63;
    internal byte Mount( int index ) => (byte)(Mounts >> index * 8);
    internal ShipDesign WithMount( int index, byte code ) =>
        this with { Mounts = Mounts & ~(0xFFUL << index * 8) | (ulong)code << index * 8 };
    internal static ModuleDefinition? MountStats( byte code ) => MountKindOf( code ) switch {
        MountModule.Weapon => GameCatalog.Module( ModuleSlot.Weapon, MountId( code ) ),
        MountModule.Armor => GameCatalog.Module( ModuleSlot.Armor, MountId( code ) ),
        MountModule.Shield => GameCatalog.Module( ModuleSlot.Shield, MountId( code ) ),
        _ => null
    };
    // The sum of one stat over every filled hardpoint, optionally of one kind.
    private int MountSum( Func<ModuleDefinition, int> stat, MountModule only = MountModule.Empty ) {
        int sum = 0;
        for ( int i = 0; i < MaxMounts && Mounts >> i * 8 != 0; ++i ) {
            byte code = Mount( i );
            if ( (only == MountModule.Empty || MountKindOf( code ) == only) && MountStats( code ) is { } stats ) sum += stat( stats );
        }
        return sum;
    }
    internal int FilledMounts( MountModule kind ) {
        int count = 0;
        for ( int i = 0; i < MaxMounts; ++i ) if ( MountKindOf( Mount( i ) ) == kind ) ++count;
        return count;
    }

    // True for any armor above standard plating. Setting it picks heavy plating, or standard when cleared.
    internal bool Plating {
        get => Plates != ArmorModule.Standard;
        init => Plates = value ? (Plates == ArmorModule.Standard ? ArmorModule.Heavy : Plates) : ArmorModule.Standard;
    }
    private ModuleDefinition WeaponStats => GameCatalog.Module( ModuleSlot.Weapon, WeaponModule );
    private int WeaponModule => Math.Max( 0, (int)Weapon - 1 );
    private ModuleDefinition ArmorStats => GameCatalog.Module( ModuleSlot.Armor, (int)Plates );
    private ModuleDefinition ShieldStats => GameCatalog.Module( ModuleSlot.Shield, (int)Shielding );
    private ModuleDefinition ComputerStats => GameCatalog.Module( ModuleSlot.Computer, (int)Computer );
    private ModuleDefinition PowerStats => GameCatalog.Module( ModuleSlot.Power, (int)Reactor );
    private ModuleDefinition DriveStats => GameCatalog.Module( ModuleSlot.Drive, (int)Drive );

    // Every shield and armor module adds its pool, kept to what a ship's byte counters hold.
    internal int Shield => Math.Min( 250, ShieldStats.Health + (Mounts == 0 ? 0 : MountSum( m => m.Health, MountModule.Shield )) );
    internal int Armor => Math.Min( 250, ArmorStats.Health + (Mounts == 0 ? 0 : MountSum( m => m.Health, MountModule.Armor )) );
    internal int Range => WeaponStats.Range + ComputerStats.Range;
    internal int Reload => Math.Max( 8, WeaponStats.Reload + ComputerStats.Reload );
    // The core weapon sets range, reload and family; every weapon in a hardpoint adds its damage to each volley.
    internal int Damage => WeaponStats.Damage + (Mounts == 0 ? 0 : MountSum( m => m.Damage, MountModule.Weapon ));
    internal WeaponFamily Family => WeaponStats.Family;
    internal EffectStyle ShotEffect => WeaponStats.Effect ?? Family switch {
        WeaponFamily.Kinetic => EffectStyle.Rail, WeaponFamily.Missile => EffectStyle.Thermal, _ => EffectStyle.Pulse };
    internal ExhaustStyle Exhaust( HullRole role ) => DriveStats.Exhaust ?? (role switch {
        HullRole.Scout or HullRole.Prospector => ExhaustStyle.Ion,
        HullRole.Colony or HullRole.Carrier or HullRole.Titan => ExhaustStyle.Fusion,
        _ => ExhaustStyle.Thermal
    });
    internal int PowerAvailable => PowerStats.Supply;
    internal int PowerUsed => WeaponStats.Draw + ArmorStats.Draw + ShieldStats.Draw + ComputerStats.Draw + DriveStats.Draw +
        (Mounts == 0 ? 0 : MountSum( m => m.Draw ));
    internal bool Valid => PowerUsed <= PowerAvailable;
    internal int ExtraOre => WeaponStats.Ore + ArmorStats.Ore + ShieldStats.Ore + ComputerStats.Ore + PowerStats.Ore + DriveStats.Ore + Fit.Ore +
        (Mounts == 0 ? 0 : MountSum( m => m.Ore ));
    internal int ExtraEnergy => WeaponStats.Energy + ArmorStats.Energy + ShieldStats.Energy + ComputerStats.Energy + PowerStats.Energy + DriveStats.Energy + Fit.Energy +
        (Mounts == 0 ? 0 : MountSum( m => m.Energy ));
    internal int ExtraTicks => WeaponStats.Ticks + ArmorStats.Ticks + ShieldStats.Ticks + ComputerStats.Ticks + PowerStats.Ticks + DriveStats.Ticks + Fit.Ticks +
        (Mounts == 0 ? 0 : MountSum( m => m.Ticks ));

    internal float Handling( ) => ArmorStats.Handling * DriveStats.Handling;
    internal float Reach => DriveStats.Reach;
    internal int Variant( ModuleSlot slot ) => slot switch {
        ModuleSlot.Weapon => WeaponModule, ModuleSlot.Armor => (int)Plates,
        ModuleSlot.Shield => (int)Shielding, ModuleSlot.Computer => (int)Computer, ModuleSlot.Power => (int)Reactor,
        ModuleSlot.Drive => (int)Drive, _ => throw new ArgumentOutOfRangeException( nameof(slot) )
    };
    internal ShipDesign Install( ModuleSlot slot, int option ) => slot switch {
        ModuleSlot.Weapon => this with { Weapon = (WeaponKind)(option + 1) },
        ModuleSlot.Armor => this with { Plates = (ArmorModule)option }, ModuleSlot.Shield => this with { Shielding = (ShieldModule)option },
        ModuleSlot.Computer => this with { Computer = (ComputerModule)option }, ModuleSlot.Power => this with { Reactor = (ReactorModule)option },
        ModuleSlot.Drive => this with { Drive = (DriveModule)option }, _ => throw new ArgumentOutOfRangeException( nameof(slot) )
    };

    internal ShipDesign Cycle( ModuleSlot slot ) => Install( slot, (Variant( slot ) + 1) % GameCatalog.Options( slot ).Length );

    internal string Installed( ModuleSlot slot ) => GameCatalog.Module( slot, Variant( slot ) ).Name;
}

internal readonly record struct FlightStats( float Cruise, float Acceleration, float TurnRate, float Range );

internal sealed partial class FleetSimulation {
    internal void CycleModule( ModuleSlot slot, bool frigate = false ) {
        if ( frigate ) FrigateDesign = FrigateDesign.Cycle( slot );
        else Design = Design.Cycle( slot );
    }
    internal FlightStats Flight( int squad ) {
        bool player = IsPlayerSquad( squad );
        var flight = Flight( Role( squad ), _squads[squad].Design, DriveUpgrade && player );
        if ( !player ) return flight;
        return flight with {
            Acceleration = flight.Acceleration * (Researched( ResearchTopic.Radiators ) ? 1.15f : 1),
            TurnRate = flight.TurnRate * (Researched( ResearchTopic.AttitudeJets ) ? 1.25f : 1)
        };
    }

    internal static FlightStats Flight( HullRole role, ShipDesign design, bool improved ) {
        var baseline = GameCatalog.Hull( role ).Flight;
        float handling = IsWarship( role ) ? design.Handling( ) : 1;
        float range = IsWarship( role ) ? design.Reach : 1;
        var propulsion = StatModifier<float>.Multiplier( handling ) +
            StatModifier<float>.Multiplier( improved ? 1.18f : 1f );
        return new( propulsion.Apply( baseline.Cruise ),
            (propulsion + StatModifier<float>.FlatBonus( improved ? 12f : 0f )).Apply( baseline.Acceleration ),
            baseline.TurnRate * handling, range );
    }
}
