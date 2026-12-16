namespace FleetBattler;

internal enum FleetFilter { All, Civilian, Naval }

// Which HUD panels are open, which page each shows and how far the outliner is scrolled: the player's interface state.
// Drawing (FleetHud.Record) and hit testing (FleetHud.Hit) both read it, so the two always agree on what is on screen.
internal sealed class HudPanels {
    internal BodyMenu? Menu;
    internal CommandTab CommandTab = CommandTab.Hidden;
    internal int Dispatch, FleetScroll, YardInspector = -1, YardPage;
    internal readonly HashSet<int> ExpandedFleets = [];
    internal bool OutlinerCollapsed;
    // The fleet whose quick orders show in the outliner: the one last picked there, by fleet id, or -1.
    internal int OrderFleet = -1;
    internal FleetFilter OutlinerFilter;
    internal bool ShipDetails, BuildCatalog;
    // Whether the ship's live camera and local sensor scope are folded to their title bars. Preferences, kept across systems.
    internal bool CameraCollapsed, ScopeCollapsed;
    // Whether this frame shows the camera and scope at all (one living ship picked at true scale, no world open). The HUD
    // sets it as it draws, so ship details and clicks make room for the same stack.
    internal bool FeedsShown;
    // Whether the shipyard lists warships rather than civilian hulls.
    internal bool YardMilitary;
    // Whether the planet inspector shows the colony supply page in place of the site list.
    internal bool ColonyView;
    internal ResearchBranch ResearchBranch = ResearchBranch.Industry;
    // The colony overview's page: a stockpile's books (Stockpile) or the worlds list (FleetHud.WorldsView).
    internal int LedgerView;
    internal SiteLayer CatalogLayer = SiteLayer.Orbit;
    // The map overlays on show. A preference, so entering another system keeps it.
    internal HudLayers Layers = HudLayers.All;
    internal CivilianContact? InspectedTraffic;
    internal ForeignContact? InspectedForeign;
    // The choices waiting on the player, as the list under the flight plan shows them. PlayerState fills it each frame.
    internal readonly List<DecisionRow> Decisions = [];

    // Closes everything on entering a system; dispatch is the newest report to show when the events tab opens.
    internal void Reset( int dispatch ) {
        FleetScroll = 0;
        ExpandedFleets.Clear();
        OrderFleet = -1;
        ShipDetails = false;
        InspectedTraffic = null;
        InspectedForeign = null;
        YardInspector = -1;
        CatalogLayer = SiteLayer.Orbit;
        BuildCatalog = false;
        ColonyView = false;
        ResearchBranch = ResearchBranch.Industry;
        CommandTab = CommandTab.Hidden;
        Dispatch = dispatch;
        Menu = null;
    }
}
