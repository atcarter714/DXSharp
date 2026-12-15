namespace FleetBattler;

// Campaign prices and science pacing from Content/economy.json. Every rule here applies only with frontier progression;
// skirmish and sandbox scenarios keep the catalogue costs and the old science rules.
internal sealed partial class FleetSimulation {
    internal static EconomyTable Economy => EconomyCatalog.Table;

    // A catalogue cost at this scenario's prices.
    internal ResourceCost Priced( ResourceCost cost ) => FrontierProgression ? EconomyTable.Percent( cost, Economy.PricePercent ) : cost;

    // The lab science a project needs before it completes: the campaign's research price, raised by each project the
    // faction has already finished.
    internal int ResearchScience( Technology tech ) =>
        FrontierProgression ? EconomyTable.Percent( EconomyTable.Percent( tech.Cost.Science, Economy.ResearchPricePercent ), ResearchEscalation )
            : tech.Cost.Science;

    // The percent of its listed price research costs now: 100 plus research-escalation for each finished project.
    internal int ResearchEscalation => 100 + Economy.EscalationPercent * PlayerFaction.Discoveries;

    // What an event or survey find pays out: a campaign receives economy.json's share of its science.
    internal ResourceCost Granted( ResourceCost reward ) =>
        FrontierProgression ? reward with { Science = reward.Science * Economy.GrantPercent / 100 } : reward;

    // An event's briefing with its effects as this scenario pays them.
    internal Briefing BriefingFor( StoryEvent story ) => !FrontierProgression ? story.Briefing : story.Briefing with {
        AcceptEffect = ScenarioCatalog.Describe( story.Accept with { Stores = Granted( story.Accept.Stores ) } ),
        DismissEffect = ScenarioCatalog.Describe( story.Decline with { Stores = Granted( story.Decline.Stores ) } )
    };

    // The science this system's online labs and observatories, and their finished upgrades, let the faction hold.
    private int ScienceStorage {
        get {
            if ( !FrontierProgression ) return 0;
            var table = Economy;
            int storage = 0;
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
                if ( SiteRemaining( body, PlanetFacility.Lab ) == 0 )
                    storage += table.LabStore + (SiteUpgradeRemaining( body, PlanetFacility.Lab ) == 0 ? table.UpgradeStore : 0);
                if ( SiteRemaining( body, PlanetFacility.Observatory ) == 0 )
                    storage += table.ObservatoryStore + (SiteUpgradeRemaining( body, PlanetFacility.Observatory ) == 0 ? table.UpgradeStore : 0);
            }
            return storage;
        }
    }
}
