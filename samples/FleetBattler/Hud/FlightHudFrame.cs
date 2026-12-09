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
    internal Vector4? WaitingDestination;
    internal float WorldPerPixel;
    internal int TrackedBody = -1;
    internal Vector2? Beacon, Yard;
    internal ReadOnlySpan<MapSite> Sites;
    internal ReadOnlySpan<Vector2> KuiperLabels;
    internal Vector4? Drag;
    // Hostile squads the player can see, where the camera put them (MapContacts).
    internal ReadOnlySpan<MapContact> Contacts;
    // Depth change per pixel of sphere bulge for planet sprites; zero draws them flat.
    internal float DepthPerPixel;
    // The camera's axes in world space, for planet sprites' tilt and rings.
    internal ViewAxes View;
    // How far between simulation ticks this frame falls, for planet spin.
    internal float Interpolation = 1;

    // The clock.
    internal float Speed = 1;
    internal bool Paused;
    internal int CampaignTick;

    // Messages: a status override for the bottom bar, a hostile contact banner, and the corner notices.
    internal string? Notice, HostileAlert;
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
