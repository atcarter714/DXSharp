using System.Numerics;

namespace FleetBattler;

internal enum MerchantDecision { Pending, Trade, Research }
internal readonly record struct RivalProject( FactionId Organization, string Milestone, PlanetFacility? Facility, string? Technology,
    int EarliestDay, int WindowDays, ResourceCost Award );
internal readonly record struct RivalProgress( int Deadline, FactionId? Winner, bool PlayerCompleted );

internal sealed partial class FleetSimulation {
    private static readonly RivalProject[] Competitions = [
        new( FactionId.Consortium, "ORBITAL LAB", PlanetFacility.Lab, null, 150, 80, new( 0, 12, 12 ) ),
        new( FactionId.Consortium, "MACHINE PERCEPTION", null, "MachinePerception", 330, 150, new( 0, 12, 24 ) ),
        new( FactionId.Compact, "ORBITAL SHIPYARD", PlanetFacility.Yard, null, 280, 120, new( 28, 16 ) ),
        new( FactionId.Compact, "AUTONOMOUS FABRICATION", null, "AutonomousFabrication", 460, 150, new( 48, 20 ) )
    ];
    private RivalProgress[]? _rivalProgress;
    internal ReadOnlySpan<RivalProject> RivalProjects => _rivalProgress is null ? [] : Competitions;
    internal ReadOnlySpan<RivalProgress> RivalStandings => _rivalProgress;

    private void AdvanceCompetition() {
        if ( !FrontierProgression ) return;
        if ( _rivalProgress is null ) {
            _rivalProgress = new RivalProgress[Competitions.Length];
            for ( int i = 0; i < Competitions.Length; ++i ) {
                var project = Competitions[i];
                int deadline = Pacing.Ticks( project.EarliestDay + project.WindowDays * RaidFraction( (uint)(240 + i) ) );
                _rivalProgress[i] = new( deadline, null, false );
            }
        }
        for ( int i = 0; i < Competitions.Length; ++i ) {
            ref var progress = ref _rivalProgress[i];
            if ( progress.PlayerCompleted ) continue;
            var project = Competitions[i];
            bool complete = project.Facility is { } facility ? _sites.OnlineCount( facility, Tick ) > 0 :
                project.Technology is { } id && ResearchCatalog.Current.TryResolve( id, out var technology ) && Researched( technology );
            if ( complete ) {
                if ( progress.Winner is null ) Refund( project.Award );
                progress = progress with { Winner = progress.Winner ?? FactionId.Sol, PlayerCompleted = true };
            } else if ( progress.Winner is null && Tick >= progress.Deadline )
                progress = progress with { Winner = project.Organization };
        }
    }

    internal MerchantDecision MerchantAgreement { get; private set; }
    internal int MerchantShipments { get; private set; }
    internal bool HasMerchantOffer => Established && _surveyedProspects > 0;

    internal static ResourceCost ContractCost( MerchantDecision decision ) => decision switch {
        MerchantDecision.Trade => new( 0, 12 ),
        MerchantDecision.Research => new( 15, 0 ),
        _ => throw new ArgumentOutOfRangeException( nameof(decision) )
    };

    internal bool CanAcceptContract( MerchantDecision decision ) => HasMerchantOffer && MerchantAgreement == MerchantDecision.Pending &&
        decision is MerchantDecision.Trade or MerchantDecision.Research && CanAfford( ContractCost( decision ) );

    internal bool AcceptContract( MerchantDecision decision ) {
        if ( !CanAcceptContract( decision ) ) return false;
        Spend( ContractCost( decision ) );
        MerchantAgreement = decision;
        if ( decision == MerchantDecision.Trade ) {
            Refund( new( 25, 0 ) );
            var arrival = _bodyStore.Poses[Homeworld].Center + new Vector2( 19, 6 );
            Park( AddSquad( 1, (int)FactionId.Merchants, arrival, HullRole.Freighter ), Homeworld );
        } else Refund( new( 0, 0, 18 ) );
        return true;
    }

    internal Disposition Relationship( FactionId from, FactionId to ) =>
        Charter == ReceiverCharter.Shared &&
        (from == FactionId.Sol && to == FactionId.Consortium || from == FactionId.Consortium && to == FactionId.Sol)
            ? Disposition.Allied : (from == FactionId.Sol && to == PlayerFaction.ComputingPartner ||
                                    to == FactionId.Sol && from == PlayerFaction.ComputingPartner)
            ? Disposition.Allied : MerchantAgreement == MerchantDecision.Trade &&
        (from == FactionId.Sol && to == FactionId.Merchants || from == FactionId.Merchants && to == FactionId.Sol)
            ? Disposition.Allied : Factions.Attitude( from, to );

    private void AdvanceContracts( ) {
        if ( MerchantAgreement != MerchantDecision.Trade || (Tick + 1) % (EconomyInterval * 5) != 0 ||
             Energy < 5 || Ore > ResourceCapacity.Ore - 12 ) return;
        Energy -= 5;
        Ore += 12;
        ++MerchantShipments;
    }
}
