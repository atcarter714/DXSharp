using DXSharp.Framework.Desktop;

namespace FleetBattler;

// The title, pause and loading menus: drawing them, the label each action shows, what choosing one does, and the quote
// under the title. Navigation between screens belongs to GameFlow; this class only reads it and asks it to move.
internal sealed class MenuScreen : IAppScreen {
    private readonly GameFlow _flow;
    private readonly FleetAudio _audio;
    private readonly FullscreenToggle _display;
    private readonly PlayerState _player;
    private readonly RenameDialogs _names;
    private readonly FleetHud _hud;
    private readonly SceneAssets _assets;
    private readonly FrameView _view;
    private readonly string[] _sayings;
    private readonly string[] _labels = new string[9];
    private int _quoteIndex;

    internal string Quote { get; private set; }

    internal MenuScreen( GameFlow flow, FleetAudio audio, FullscreenToggle display, PlayerState player, RenameDialogs names,
        FleetHud hud, SceneAssets assets, FrameView view ) {
        _flow = flow;
        _audio = audio;
        _display = display;
        _player = player;
        _names = names;
        _hud = hud;
        _assets = assets;
        _view = view;
        using var quotes = FleetContent.Read( "quotes", "quotes" );
        _sayings = quotes.RootElement.GetProperty( "quotes" ).EnumerateArray().Select( row =>
        $"{row.GetProperty( "text" ).GetString()}  /  {row.GetProperty( "credit" ).GetString()}".ToUpperInvariant() ).ToArray();
        _quoteIndex = _sayings.Length > 0 ? Random.Shared.Next( _sayings.Length ) : 0;
        Quote = _sayings.Length > 0 ? _sayings[_quoteIndex] : "";
    }

    // Draws the title, loading or pause menu over the menu artwork.
    public void Draw( DesktopFrame frame ) {
        var viewport = _view.Viewport;
        bool pause = _flow.Screen == GameScreen.PauseMenu;
        _hud.DrawMenu( frame.Commands, _assets.Hud, _assets.Uploads[frame.FrameSlotIndex].Hud, _assets.MenuArt, viewport.Width, viewport.Height, _flow.Screen,
            pause ? _player.Scenario?.Name ?? "SKIRMISH" : _flow.Scenario.Name,
            pause ? "RETURN TO FLIGHT OR ADJUST DISPLAY AND SOUND." : _flow.Scenario.Description,
            Labels( ), _flow.Focus, Quote );
    }

    // The labels for the current screen's actions, in order.
    internal ReadOnlySpan<string> Labels( ) {
        var actions = _flow.Actions;
        var labels = _labels.AsSpan( 0, actions.Length );
        for ( int row = 0; row < labels.Length; ++row ) labels[row] = ActionLabel( actions[row] );
        return labels;
    }

    internal string ActionLabel( MenuAction action ) => action switch {
        MenuAction.Launch => _flow.Scenario.Skirmish ? "LAUNCH SKIRMISH" : "LAUNCH CAMPAIGN",
        MenuAction.NextScenario => "CHANGE SCENARIO  >",
        MenuAction.Faction => $"FACTION / {_player.FactionName}",
        MenuAction.ResearchArchive => "TECHNOLOGY ARCHIVE",
        MenuAction.StarScale => _flow.TrueScaleSystems ? "STAR SYSTEMS  TRUE SCALE" : "STAR SYSTEMS  COMPACT",
        MenuAction.Resume => "RESUME FLIGHT",
        MenuAction.ReturnToTitle => "RETURN TO TITLE",
        MenuAction.Sound => _audio.Muted ? "SOUND  OFF" : "SOUND  ON",
        MenuAction.Display => _display.Active ? "DISPLAY  FULLSCREEN" : "DISPLAY  WINDOWED",
        MenuAction.Exit => "EXIT GAME",
        MenuAction.Music => $"MUSIC {_audio.MusicPercent}%",
        _ => throw new ArgumentOutOfRangeException( nameof(action) )
    };

    internal void Activate( Form window, MenuAction action, int volumeStep = 0 ) {
        switch ( action ) {
            case MenuAction.Music: _audio.AdjustMusic( volumeStep ); return;
            case MenuAction.Faction: _names.RenameFaction( window ); return;
            case MenuAction.Sound: _audio.Toggle(); return;
            case MenuAction.StarScale: _flow.ToggleSystemScale( ); return;
            case MenuAction.Display: _display.Toggle( window ); return;
            case MenuAction.Exit: window.Close(); return;
            default: _flow.Navigate( action ); break;
        }
        if ( action == MenuAction.Launch && _sayings.Length > 1 ) {
            _quoteIndex = (_quoteIndex + 1) % _sayings.Length;
            Quote = _sayings[_quoteIndex];
        }
    }
}
