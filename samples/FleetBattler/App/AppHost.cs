using DXSharp.Framework.Desktop;

namespace FleetBattler;

// One object per top-level screen. Each draws a whole frame; none knows about the others.
internal interface IAppScreen {
    void Update( DesktopFrame frame ) { }
    void Draw( DesktopFrame frame );
}

// The top of every frame. It records the viewport and the music situation, then hands the frame to the screen for the
// current GameFlow state: the menus, the research archive or flight. GameFlow owns the transitions between states; this
// class only maps each state to the object that draws it. No screen draws over another, so a single current screen is
// enough and there is no stack to manage. When the title menu reaches Loading it builds the new campaign the player flies.
internal sealed class AppHost {
    private readonly GameFlow _flow;
    private readonly FleetAudio _audio;
    private readonly PlayerState _player;
    private readonly FrameView _view;
    private readonly ComputeTraffic _traffic;
    private readonly ComputeTactics _tactics;
    private readonly uint _seed;
    private readonly IAppScreen _menu, _archive, _flight;

    // Which frame slots have drawn at least once, as bits, so the resize qualification can check both were used.
    internal int FrameSlotsUsed { get; private set; }

    internal AppHost( GameFlow flow, FleetAudio audio, PlayerState player, FrameView view, ComputeTraffic traffic, ComputeTactics tactics, uint seed,
        IAppScreen menu, IAppScreen archive, IAppScreen flight ) {
        _flow = flow;
        _audio = audio;
        _player = player;
        _view = view;
        _traffic = traffic;
        _tactics = tactics;
        _seed = seed;
        _menu = menu;
        _archive = archive;
        _flight = flight;
    }

    internal void Draw( DesktopFrame frame ) {
        _view.Viewport = frame.Size;
        var fleet = _player.Fleet;
        FrameSlotsUsed |= 1 << frame.FrameSlotIndex;
        // Collects the AI's last tactical picture from this slot and sends the next one, on every screen.
        _tactics.Record( frame.Commands, frame.FrameSlotIndex );
        _audio.SetSituation( fleet.SystemIndex, _player.Galaxy, fleet.MusicContact(), fleet.Won,
            title: _flow.IsTitle );
        switch ( _flow.Screen ) {
            case GameScreen.ResearchArchive:
                _archive.Draw( frame );
                break;
            case GameScreen.Flight:
                _flight.Update( frame );
                _flight.Draw( frame );
                break;
            default:
                _menu.Draw( frame );
                if ( _flow.Screen == GameScreen.Loading ) StartCampaign( );
                break;
        }
    }

    // Builds the chosen scenario's home system and campaign, sharing the process's work scheduler, and enters flight.
    private void StartCampaign() {
        var choice = _flow.Scenario;
        var scenario = choice.Skirmish ? null : ScenarioCatalog.Load( choice.Id );
        var home = new FleetSimulation( FleetSimulation.DefaultShips, _seed, rivalPatrol: true,
            battle: scenario?.Raids ?? true, frontier: !choice.Skirmish, classicBoard: !_flow.TrueScaleSystems ) {
            Scheduler = _player.Home.Scheduler, TacticalSolver = _player.Home.TacticalSolver
        };
        if ( scenario is not null ) home.StartScenario( scenario );
        home.PlayerFaction.Name = _player.FactionName;
        var campaign = new FleetCampaign( home, _seed );
        _traffic.Reset();
        _player.Restart( home, campaign, scenario );
        _flow.FinishLoading();
    }
}
