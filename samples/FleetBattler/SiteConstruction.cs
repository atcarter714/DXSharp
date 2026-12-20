using System.Numerics;
using FleetBattler.Orbits;

namespace FleetBattler;

internal enum SiteLayer { Surface, Orbit }
internal readonly record struct FacilityPlan( string Name, ResourceCost Cost, int Duration, SiteLayer Layer = SiteLayer.Orbit,
    int Output = 0, int UpgradeBonus = 0, int UpgradeTicks = 0, ResourceCost UpgradeCost = default, ResearchTopic? Requirement = null,
    ResearchTopic? BuildRequirement = null, string[]? LevelNames = null, ResearchTopic?[]? LevelRequirements = null ) {
    // How many times the structure can be upgraded: once for a plain upgrade package, once more for each structures.json
    // refit, and none without a package.
    internal int UpgradeLevels => UpgradeBonus == 0 ? 0 : LevelNames?.Length ?? 1;
    // The research the next upgrade after `level` finished ones needs: its refit's own, or the structure's.
    internal ResearchTopic? LevelRequirement( int level ) =>
        LevelRequirements is { } list && level < list.Length && list[level] is { } own ? own : Requirement;
    internal string LevelName( int level ) => LevelNames is { } names && level < names.Length ? names[level] : "UPGRADE";
}
internal readonly record struct SiteSlots( int Surface, int Orbit ) {
    internal int For( SiteLayer layer ) => layer == SiteLayer.Surface ? Surface : Orbit;
}
// A site whose constructor was called away keeps its progress and its paid price, Paused, until a constructor is sent
// back to it or the player cancels it.
internal record struct ConstructionSite( FleetSelection? Worker, Vector2 Orbit, bool Working, OrbitalElements? LocalOrbit = null, ResourceCost? Paid = null,
    bool Paused = false );

internal sealed partial class FleetSimulation {
    internal const int FacilityCount = SiteStore.FacilityCount;
    internal static ReadOnlySpan<PlanetFacility> Facilities => [
        PlanetFacility.Mine, PlanetFacility.Observatory, PlanetFacility.Skimmer, PlanetFacility.Lab,
        PlanetFacility.Yard, PlanetFacility.Depot, PlanetFacility.Solar, PlanetFacility.Habitat,
        PlanetFacility.SurfaceStore, PlanetFacility.OrbitalStore, PlanetFacility.Soletta, PlanetFacility.Platform, PlanetFacility.MassDriver,
        PlanetFacility.Hydroponics, PlanetFacility.Greenhouse, PlanetFacility.Bioreactor, PlanetFacility.Datacenter,
        PlanetFacility.ComputeStation, PlanetFacility.SurfaceReactor
    ];
    internal SiteOrder LastStartedSite { get; private set; }
    // Sites set aside when their constructor took another order or was lost, for the alert feed.
    internal int PausedConstruction { get; private set; }
    internal SiteOrder LastPausedSite { get; private set; }

    internal static FacilityPlan Facility( PlanetFacility facility ) => GameCatalog.Facility( facility );
    // The catalogue plan at this scenario's prices: a campaign scales build and upgrade costs (see economy.json).
    internal FacilityPlan SitePlan( PlanetFacility facility ) {
        var plan = Facility( facility );
        return FrontierProgression ? plan with { Cost = Priced( plan.Cost ), UpgradeCost = Priced( plan.UpgradeCost ) } : plan;
    }

    // Emergency commissioning uses extra prefabricated hardware when the grid cannot supply the startup draw.
    internal bool EmergencySolar( PlanetFacility facility ) => facility is (PlanetFacility.Solar or PlanetFacility.SurfaceReactor) && PowerShortage;
    internal ResourceCost ConstructionCost( PlanetFacility facility ) {
        var cost = SitePlan( facility ).Cost;
        return EmergencySolar( facility ) ? cost with { Ore = cost.Ore + 2 * cost.Energy, Energy = 0 } : cost;
    }

    private ref int UpgradeDeadline( int body, PlanetFacility facility ) => ref _sites.Upgrades[SiteStore.Slot( body, facility )];

    // Ticks until the latest ordered upgrade finishes: -1 when none was ever ordered, 0 once it is done.
    internal int SiteUpgradeRemaining( int body, PlanetFacility facility ) => Remaining( UpgradeDeadline( body, facility ) );
    // Finished upgrades: the refits folded in when the next was ordered, and the latest if it is done.
    internal int SiteUpgradeLevel( int body, PlanetFacility facility ) {
        int slot = SiteStore.Slot( body, facility ), deadline = _sites.Upgrades[slot];
        return _sites.Levels[slot] + (deadline > 0 && deadline <= Tick ? 1 : 0);
    }
    // Each finished upgrade adds the structure's upgrade bonus.
    internal int SiteUpgradeBonus( int body, PlanetFacility facility ) => SiteUpgradeLevel( body, facility ) * Facility( facility ).UpgradeBonus;
    // The next upgrade's price: the structure's upgrade price times the level it brings the structure to, so each refit
    // costs more than the last.
    internal ResourceCost NextUpgradeCost( int body, PlanetFacility facility ) {
        var cost = SitePlan( facility ).UpgradeCost;
        int next = SiteUpgradeLevel( body, facility ) + 1;
        return new( cost.Ore * next, cost.Energy * next, cost.Science * next );
    }
    // The name of the upgrade under way, or of the next one when none is.
    internal string NextUpgradeName( int body, PlanetFacility facility ) {
        int level = SiteUpgradeLevel( body, facility );
        // While one is under way its deadline is still ahead, so the level count has not taken it in yet.
        return Facility( facility ).LevelName( level );
    }
    internal int StructureOutput( PlanetFacility facility ) {
        int output = 0;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            if ( SiteActive( body, facility ) ) output += SiteOutput( body, facility );
        return output;
    }

    internal int SiteIntegrity( int body, PlanetFacility facility ) => 100 - _sites.Damage[SiteStore.Slot( body, facility )];
    // A staffed, fed colony lab, observatory or datacenter earns its crew bonus on top (see ColonyFood); a rig's crew bonus
    // is in ExtractionIncome.
    // A campaign structure short of crew makes food.json's uncrewed share (see Crews).
    internal int SiteOutput( int body, PlanetFacility facility ) =>
        Crewed( body, facility, (Facility( facility ).Output + SiteUpgradeBonus( body, facility )) * SiteIntegrity( body, facility ) / 100 ) +
        (facility != PlanetFacility.Mine ? CrewBonus( body, facility ) : 0);

    private void DamageSite( int body, PlanetFacility facility, int damage ) {
        ref byte state = ref _sites.Damage[SiteStore.Slot( body, facility )];
        state = (byte)Math.Min( 100, state + damage );
    }

    private void RestoreSites() {
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            if ( IsPirateControlled( body ) ) continue;
            foreach ( var facility in Facilities ) {
                ref byte damage = ref _sites.Damage[SiteStore.Slot( body, facility )];
                if ( damage == 0 || Energy == 0 ) continue;
                --Energy;
                damage = (byte)Math.Max( 0, damage - 15 );
            }
        }
    }

    internal string? UpgradeBlock( int body, PlanetFacility facility ) {
        if ( !Frontier || body <= 0 || body >= _bodyStore.Poses.Length || SiteRemaining( body, facility ) != 0 ) return "NEEDS AN ONLINE SITE";
        var plan = SitePlan( facility );
        if ( plan.UpgradeBonus == 0 ) return "NO UPGRADE PACKAGE";
        int level = SiteUpgradeLevel( body, facility );
        if ( SiteUpgradeRemaining( body, facility ) > 0 || level >= plan.UpgradeLevels && plan.UpgradeLevels == 1 ) return "UPGRADE ALREADY ORDERED";
        if ( level >= plan.UpgradeLevels ) return "FULLY REFITTED";
        if ( plan.LevelRequirement( level ) is { } requirement && !Researched( requirement ) ) return $"REQUIRES {Tech( requirement ).Name}";
        return Shortfall( NextUpgradeCost( body, facility ) );
    }

    internal bool UpgradeSite( int body, PlanetFacility facility ) {
        if ( UpgradeBlock( body, facility ) is not null ) return false;
        var plan = SitePlan( facility );
        var cost = NextUpgradeCost( body, facility );
        // A finished upgrade is folded into the level count before the next one's deadline takes its place.
        ref int deadline = ref UpgradeDeadline( body, facility );
        if ( deadline > 0 && deadline <= Tick ) ++_sites.Levels[SiteStore.Slot( body, facility )];
        deadline = checked(Tick + Manufactured( plan.UpgradeTicks ));
        Spend( cost );
        return true;
    }

    private ref ConstructionSite Construction( int body, PlanetFacility facility ) =>
        ref _sites.Construction[SiteStore.Slot( body, facility )];

    internal SiteSlots Slots( int body ) {
        if ( body <= 0 || body >= _bodyStore.Poses.Length ) return default;
        // Slots follow the catalog radius, so the scale.json body-size factor and the campaign's larger bodies stay visual.
        // Sol's poses are true kilometres, so its slots read the catalog row itself.
        float radius = TrueScale ? CatalogBody( body ).Radius / SolarCatalog.Scale.BodySize
            : _bodyStore.Poses[body].Radius / BoardRadius / (Frontier ? CelestialSystem.CampaignBodyScale : 1);
        int surface = !Colonizable( body ) ? 0 : radius >= 0.045f ? 3 : radius >= 0.030f ? 2 : 1;
        int orbit = radius >= 0.060f ? 5 : radius >= 0.030f ? 4 : 3;
        return new( surface, orbit );
    }

    internal bool FitsBody( int body, PlanetFacility facility ) {
        var slots = Slots( body );
        return slots.For( Facility( facility ).Layer ) > 0;
    }

    // The rows of a body's build list for one layer, written into rows: every facility type the body can hold, the ones
    // still to build first and then the ones already built or under way, so nothing that was built drops out of the list.
    internal int CatalogSites( int body, SiteLayer layer, Span<PlanetFacility> rows ) {
        int count = 0;
        for ( int pass = 0; pass < 2; ++pass )
            foreach ( var facility in Facilities )
                if ( Facility( facility ).Layer == layer && FitsBody( body, facility ) && (SiteRemaining( body, facility ) >= 0) == (pass == 1) )
                    rows[count++] = facility;
        return count;
    }

    internal int OccupiedSlots( int body, SiteLayer layer ) {
        int used = 0;
        foreach ( var facility in Facilities )
            if ( Facility( facility ).Layer == layer && SiteRemaining( body, facility ) >= 0 && !SharesRigSite( facility ) ) ++used;
        return used;
    }

    // A mass driver is built at the end of an extraction rig's own works, so it shares the rig's site and needs no slot of its own.
    private static bool SharesRigSite( PlanetFacility facility ) => facility == PlanetFacility.MassDriver;

    internal int ExtractionRemaining( int body ) => Math.Max( Remaining( _sites[PlanetFacility.Mine][body] ), Remaining( _sites[PlanetFacility.Skimmer][body] ) );

    internal string? ConstructionBlock( int body, PlanetFacility facility, FleetSelection? unit ) {
        if ( body <= 0 || body >= _bodyStore.Poses.Length || !Planet( body ).Surveyed ) return "SURVEY THIS BODY FIRST";
        if ( !FitsBody( body, facility ) ) return "INCOMPATIBLE BODY TYPE";
        // A belt organization's outpost keeps Sol from building there until Sol buys it out or takes it.
        if ( !SharedOutpost( body ) && OutpostOwner( body ) is >= 0 and var holder ) return $"HELD BY THE {OrganizationName( holder ).ToUpperInvariant( )}";
        if ( SiteRemaining( body, facility ) >= 0 ) return SitePaused( body, facility ) ? ResumeBlock( body, unit ) : "SITE ALREADY ASSIGNED";
        var plan = SitePlan( facility );
        int used = OccupiedSlots( body, plan.Layer );
        if ( !SharesRigSite( facility ) && used >= Slots( body ).For( plan.Layer ) ) return "NO FREE SITE SLOTS";
        if ( plan.Layer == SiteLayer.Surface && !SharesRigSite( facility ) && used >= SurfaceWorkLimit( body ) )
            return _population[body] == 0 ? "FOUND A COLONY FIRST" : "NEEDS MORE POPULATION";
        if ( facility is PlanetFacility.Mine or PlanetFacility.Skimmer && !HasDeposit( body ) ) return "NO ORE DEPOSIT";
        // A structure that structures.json marks with buildRequires waits for that research before it can be ordered at all.
        if ( plan.BuildRequirement is { } needed && !Researched( needed ) ) return $"REQUIRES {Tech( needed ).Name}";
        // The mass driver throws a working rig's ore up to orbit, so it needs that rig online beside it.
        if ( facility == PlanetFacility.MassDriver && SiteRemaining( body, PlanetFacility.Mine ) != 0 ) return "NEEDS AN ONLINE EXTRACTION RIG";
        if ( facility == PlanetFacility.Greenhouse && Sunlight( body ) < Food.GreenhouseMinLight ) return "TOO LITTLE SUNLIGHT";
        if ( facility == PlanetFacility.Yard && !(Established && body == Homeworld) ) {
            if ( _population[body] < YardPopulation ) return "SHIPYARD NEEDS 6 POPULATION";
            if ( DepotAt( body ) != 0 ) return "SHIPYARD NEEDS AN ONLINE DEPOT";
        }
        if ( facility == PlanetFacility.Habitat && !Researched( ResearchTopic.Habitation ) ) return "REQUIRES HABITAT ENGINEERING";
        if ( facility == PlanetFacility.Habitat && FrontierProgression ) {
            if ( !Researched( ResearchTopic.OrbitalEngineering ) ) return "REQUIRES ORBITAL ENGINEERING";
            if ( SiteRemaining( body, PlanetFacility.Depot ) != 0 || SiteIntegrity( body, PlanetFacility.Depot ) < 50 )
                return "REQUIRES A WORKING LOCAL DEPOT";
        }
        if ( facility == PlanetFacility.Soletta ) {
            if ( plan.Requirement is { } technology && !Researched( technology ) ) return $"REQUIRES {Tech( technology ).Name}";
            if ( SiteRemaining( body, PlanetFacility.Habitat ) != 0 || SiteRemaining( body, PlanetFacility.Solar ) != 0 )
                return "NEEDS AN ORBITAL HABITAT AND SOLAR ARRAY";
        }
        if ( plan.Layer == SiteLayer.Orbit && ConstructorBlock( body, unit ) is { } constructor ) return constructor;
        return Shortfall( ConstructionCost( facility ) );
    }

    // Resuming a paused site costs nothing more: it only needs a free constructor that can reach it.
    private string? ResumeBlock( int body, FleetSelection? unit ) => ConstructorBlock( body, unit );

    private string? ConstructorBlock( int body, FleetSelection? unit ) {
        if ( unit is not { } worker || !ValidConstructor( worker ) ) return "SELECT A CONSTRUCTOR";
        if ( !CanReach( worker, body ) ) return "OUTSIDE CONSTRUCTOR RANGE";
        foreach ( var assignment in _sites.Construction )
            if ( assignment.Worker?.Squad == worker.Squad ) return "CONSTRUCTOR ALREADY ASSIGNED";
        return null;
    }

    // The site a fleet's constructor is assigned to, en route or at work, if any.
    internal SiteOrder? AssignedSite( int squad ) {
        if ( !Frontier ) return null;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            foreach ( var facility in Facilities )
                if ( Construction( body, facility ).Worker?.Squad == squad && SiteRemaining( body, facility ) > 0 ) return new( body, facility );
        return null;
    }

    internal bool SitePaused( int body, PlanetFacility facility ) =>
        body > 0 && body < _bodyStore.Poses.Length && SiteRemaining( body, facility ) > 0 && Construction( body, facility ).Paused;

    // Sets a site aside with its progress and price kept; it stops advancing until a constructor returns.
    private void PauseSite( int body, PlanetFacility facility ) {
        ref var site = ref Construction( body, facility );
        if ( site.Worker is { } worker ) ReleaseConstructor( body, facility, worker );
        site = site with { Worker = null, Working = false, Paused = true };
        LastPausedSite = new( body, facility );
        ++PausedConstruction;
    }

    private bool ValidConstructor( FleetSelection worker ) => (uint)worker.Squad < (uint)SquadCount &&
        IsPlayerSquad( worker.Squad ) && Role( worker.Squad ) == HullRole.Miner &&
        (worker.IsShip ? Alive( worker.Ship ) && SquadronOf( worker.Ship ) == worker.Squad : ShipCount( worker.Squad ) > 0);

    private bool StartConstruction( int body, PlanetFacility facility, FleetSelection? unit ) {
        if ( ConstructionBlock( body, facility, unit ) is not null ) return false;
        if ( SitePaused( body, facility ) ) {
            var paid = Construction( body, facility ).Paid;
            DispatchConstructor( body, facility, unit!.Value );
            Construction( body, facility ).Paid = paid;
            return true;
        }
        var plan = SitePlan( facility );
        var cost = ConstructionCost( facility );
        if ( plan.Layer == SiteLayer.Orbit ) DispatchConstructor( body, facility, unit!.Value );
        Construction( body, facility ).Paid = cost;
        Spend( cost );
        // A constructor's assembly gear shortens an orbital build.
        int duration = ConstructionDuration( facility );
        if ( plan.Layer == SiteLayer.Orbit ) duration = Math.Max( 1, duration * 100 / WorkPercent( unit!.Value.Squad ) );
        _sites[facility][body] = Tick + duration;
        _sites.Idle[SiteStore.Slot( body, facility )] = false;
        return true;
    }

    private void DispatchConstructor( int body, PlanetFacility facility, FleetSelection worker ) {
        var localOrbit = TrueScale ? LocalConstructionOrbit( worker, body ) : null;
        var berth = TrueScale ? FacilityOrbit( body, facility ) : default;
        if ( localOrbit is { } parked ) berth.X = (float)parked.SemiMajorAxis;
        var orbit = TrueScale ? PlotTransfer( worker, body, false, fixedBerth: berth ) : OrbitalOrder( worker, body, survey: false );
        orbit.Construction = (byte)((int)facility + 1);
        orbit.Service = ServiceOrder.None;
        orbit.ServiceTicks = 0;
        Construction( body, facility ) = new( worker, TrueScale ? berth : new( orbit.Radius, orbit.Phase + 0.24f ), false, localOrbit );
        SetOrder( worker, orbit );
    }

    // How long a structure takes to build here, after any powered datacenters' speed-up (see Power).
    internal int ConstructionDuration( PlanetFacility facility ) {
        if ( !FrontierProgression ) return Manufactured( Facility( facility ).Duration );
        var table = Pacing.Table;
        int fixedTicks = table.StructureTicks[(int)facility];
        return Manufactured( fixedTicks > 0 ? fixedTicks : Pacing.Scale( Facility( facility ).Duration, table.StructureScale ) );
    }

    internal FleetSelection? SiteWorker( int body, PlanetFacility facility ) => Construction( body, facility ).Worker;
    internal bool SiteEnRoute( int body, PlanetFacility facility ) =>
        SiteWorker( body, facility ) is { } worker && !AtConstructionSite( worker, body, facility, SolNow );

    private bool AtConstructionSite( FleetSelection worker, int body, PlanetFacility facility, double time ) {
        if ( !TrueScale ) return InSurveyRange( worker, body );
        return SiteBuilder( worker, body, facility, time ) >= 0;
    }

    internal int SiteBuilder( FleetSelection worker, int body, PlanetFacility facility ) =>
        TrueScale ? SiteBuilder( worker, body, facility, SolNow ) : InSurveyRange( worker, body ) ? RouteShip( worker ) : -1;

    // Diagnostic snapshot of the actual rendezvous gate, not a rendered position.
    internal string SiteRendezvousDiagnostic( FleetSelection worker, int body, PlanetFacility facility ) {
        if ( !TrueScale ) return $"non-solar site remaining={SiteRemaining( body, facility )}";
        var berth = ConstructionBerth( body, facility );
        var (position, velocity) = berth.BerthAt( SolSystem, SolNow );
        int frame = SolSystem.SphereOfInfluence[body] > 0 ? body : SolSystem.Parent[body];
        int ship = RouteShip( worker );
        if ( ship < 0 ) return "No live route ship";
        var flight = _flight!;
        var pilots = _pilots!;
        return $"tick={Tick} ship={ship} host={flight.Body[ship]} expectedHost={frame} phase={pilots.Phase[ship]} failure={pilots.Failure[ship]} mode={flight.Mode[ship]} planned={flight.Planned[ship]} deltaV={flight.DeltaVLeft( ship ):G17} radius={flight.Position[ship].Length:G17} berthRadius={berth.Radius:G17} distance={(flight.Position[ship]-position).Length:G17} relativeSpeed={(flight.Velocity[ship]-velocity).Length:G17} remaining={SiteRemaining( body, facility )} started={Construction( body, facility ).Working} leg={pilots.Leg[ship]}";
    }

    private int SiteBuilder( FleetSelection worker, int body, PlanetFacility facility, double time ) {
        var berth = ConstructionBerth( body, facility );
        int frame = SolSystem.SphereOfInfluence[body] > 0 ? body : SolSystem.Parent[body];
        var (position, velocity) = berth.BerthAt( SolSystem, time );
        ref readonly var squad = ref _squads[worker.Squad];
        int first = worker.IsShip ? worker.Ship : squad.First, end = worker.IsShip ? first + 1 : squad.First + squad.Count;
        for ( int ship = first; ship < end; ++ship )
            if ( Alive( ship ) && (worker.IsShip || !_ships.Orders[ship].Detached) && _flight!.Body[ship] == frame &&
                 (_flight.Position[ship] - position).LengthSquared <= 4 * berth.Standoff * berth.Standoff &&
                 (_flight.Velocity[ship] - velocity).LengthSquared <= .020 * .020 ) return ship;
        return -1;
    }

    private void AdvanceConstruction( int body, PlanetFacility facility ) {
        ref var site = ref Construction( body, facility );
        var deadlines = _sites[facility];
        if ( site.Worker is not { } worker ) {
            // A paused site holds its remaining work by moving its finish a tick later each tick.
            if ( site.Paused && deadlines[body] > Tick ) ++deadlines[body];
            return;
        }
        var order = EffectiveOrder( worker );
        if ( !ValidConstructor( worker ) || order.Body != body + 1 || order.Construction != (int)facility + 1 ) {
            PauseSite( body, facility );
            ++deadlines[body];
            return;
        }
        if ( !AtConstructionSite( worker, body, facility, SolSeconds( WorldTick + 1 ) ) ) {
            ++deadlines[body];
            return;
        }
        if ( !site.Working ) {
            site.Working = true;
            LastStartedSite = new( body, facility );
            ++StartedConstruction;
        }
        if ( deadlines[body] <= Tick + 1 ) {
            ReleaseConstructor( body, facility, worker );
            site.Worker = null;
        }
    }

    private void ReleaseConstructor( int body, PlanetFacility facility, FleetSelection worker ) {
        ref var order = ref (worker.IsShip ? ref _ships.Orders[worker.Ship] : ref _squads[worker.Squad].Order);
        if ( order.Body == body + 1 && order.Construction == (int)facility + 1 ) order.Construction = 0;
    }

    internal WorldPoint SitePosition( int body, PlanetFacility facility, float interpolation ) =>
        SitePositionAt( body, facility, Math.Max( 0, Tick - 1 + (double)interpolation ), VisualBody( body, interpolation ).Center );

    private PilotGoal ConstructionBerth( int body, PlanetFacility facility ) {
        var orbit = FacilityOrbit( body, facility );
        return new( body, orbit.X, Standoff: 12, BerthPhase: orbit.Y, Epoch: SolSeconds( _ephemerisEpoch ),
            BerthOrbit: Construction( body, facility ).LocalOrbit );
    }

    // A constructor already parked here can assemble a new site in its own orbit.
    private OrbitalElements? LocalConstructionOrbit( FleetSelection worker, int body ) {
        int ship = RouteShip( worker );
        var flight = _flight!;
        if ( ship < 0 || flight.Body[ship] != body || flight.Mode[ship] != FlightMode.Coast ||
             flight.Planned[ship] || _pilots!.Phase[ship] != PilotPhase.Arrived ) return null;
        var orbit = Kepler.Elements( flight.Position[ship], flight.Velocity[ship], SolSystem.Mu[body], SolNow );
        return orbit.Bound && orbit.Periapse > SolSystem.Radius[body] && orbit.Apoapse < SolSystem.SphereOfInfluence[body] * .5
            ? orbit : null;
    }

    private Vector2 FacilityOrbit( int body, PlanetFacility facility ) {
        var orbit = Construction( body, facility ).Orbit;
        if ( orbit.X > 0 ) return orbit;
        if ( TrueScale ) {
            // Put stations above ordinary ship parking where the host has room for a higher orbit.
            double parking = SolParking( body, 0 );
            double high = Math.Max( parking, SolSystem.SphereOfInfluence[body] * .25 );
            double radius = Math.Clamp( SolSystem.Radius[body] * 2.5, parking, high );
            return new( (float)radius, (int)facility * 2.399963f );
        }
        float phase = facility switch {
            PlanetFacility.Lab => MathF.PI, PlanetFacility.Depot => MathF.PI / 2,
            PlanetFacility.Solar => MathF.PI / 4, _ => -MathF.PI / 2
        };
        return new( OrbitRadius( body, 1 ) + 4, phase );
    }

    private WorldPoint SitePositionAt( int body, PlanetFacility facility, double tick, WorldPoint center ) {
        if ( Frontier && Facility( facility ).Layer == SiteLayer.Surface ) {
            float offset = facility switch { PlanetFacility.Mine => -1.4f, PlanetFacility.Observatory => 1.2f, _ => 2.8f };
            var (surfaceY, surfaceX) = Math.SinCos( offset + 0.003f * tick );
            return center + new Vector2( (float)surfaceX, (float)surfaceY ) * (_bodyStore.Poses[body].Radius * 0.84f);
        }
        if ( TrueScale ) {
            var berth = ConstructionBerth( body, facility );
            double time = berth.Epoch + tick * (60 * Pacing.CalendarMinutesPerTick);
            var offset = berth.BerthAt( SolSystem, time ).Position;
            if ( SolSystem.SphereOfInfluence[body] <= 0 ) offset -= SolSystem.Local( body, time ).Position;
            return center.Offset( offset.X, offset.Y, offset.Z );
        }
        var orbit = FacilityOrbit( body, facility );
        var (sin, cos) = Math.SinCos( orbit.Y + tick * OrbitRate( body, orbit.X ) );
        return center + new Vector2( (float)cos, (float)sin ) * orbit.X;
    }
}
