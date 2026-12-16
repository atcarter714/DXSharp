using System.Numerics;

namespace FleetBattler;

// What one frame of the flight HUD shows, apart from which panels are open (HudPanels): the system, the selection, where
// the camera put bodies and sites on screen, the clock, alerts and the pointer. SystemView fills one each frame.
internal ref struct FlightHudFrame {
    // The system on screen, and the window in pixels.
    internal required FleetSimulation Fleet;
    internal required int Width, Height;

    // The selection: its lead unit, how many ships (-1 means the lead squad), which ships, and the unit whose flight plan
    // the HUD shows when the selection is a single squad or ship.
    internal FleetSelection Selected;
    internal int SelectionCount = -1;
    internal ReadOnlySpan<bool> SelectedShips;
    internal FleetSelection? SurveyUnit;
    // The inspected body, or -1.
    internal int Planet = -1;

    // Screen positions from the camera: bodies as (x, y, radius, depth), the relay beacon, the yard, map sites, Kuiper belt
    // label candidates, and the drag-select box as two corners.
    internal ReadOnlySpan<Vector4> Bodies;
    internal Span<Vector4> BodyLabels;
    // Filled as the HUD draws: each site's icon tile beside its body, in pixels, so the next frame's clicks can pick it.
    internal Span<Vector4> SiteBadges;
    internal Vector4? WaitingDestination;
    internal float WorldPerPixel;
    internal int TrackedBody = -1;
    internal Vector2? Beacon, Yard;
    internal ReadOnlySpan<MapSite> Sites;
    internal ReadOnlySpan<Vector2> KuiperLabels;
    internal Vector4? Drag;
    // Hostile squads the player can see, where the camera put them (MapContacts).
    internal ReadOnlySpan<MapContact> Contacts;
    internal Span<bool> ContactHits;
    internal ForeignContact? InspectedForeign;
    internal ContactIntel? Intel;
    internal ReadOnlySpan<Vector2> ContactPath;
    // Commercial haulers in view (MapContacts.GatherHauls).
    internal ReadOnlySpan<MapHaul> Hauls;
    internal Span<bool> HaulHits;
    internal MapHaul? InspectedHaul { get; init; }
    // The clock.
    internal float Speed = 1;
    internal bool Paused;
    internal int CampaignTick;
    internal FleetClockSample Clock { get; init; }

    // Messages: a hostile contact banner and the corner notices.
    internal string? HostileAlert;
    internal bool OreShort;
    internal ReadOnlySpan<MinorNotice> Notices;
    internal long NoticeNow;

    // The pointer and what it hovers, the body navigator, the ship designer and an open briefing.
    internal Vector2? Pointer;
    internal MapHover Hover;
    internal NavigatorView? NavigatorView;
    internal ShipDesigner? Designer;
    internal Briefing? Briefing;

    public FlightHudFrame( ) { }
}
