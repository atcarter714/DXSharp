namespace FleetBattler;

// The title, pause and loading menus: the label each action shows, what choosing one does, and the quote under the title.
// Navigation between screens belongs to GameFlow; this class only reads it and asks it to move.
internal sealed class MenuScreen {
    private readonly GameFlow _flow;
    private readonly FleetAudio _audio;
    private readonly FullscreenToggle _display;
    private readonly PlayerState _player;
    private readonly RenameDialogs _names;
    private readonly string[] _sayings;
    private readonly string[] _labels = new string[8];
    private int _quoteIndex;

    internal string Quote { get; private set; }

    internal MenuScreen( GameFlow flow, FleetAudio audio, FullscreenToggle display, PlayerState player, RenameDialogs names ) {
        _flow = flow;
        _audio = audio;
        _display = display;
        _player = player;
        _names = names;
        using var quotes = FleetContent.Read( "quotes", "quotes" );
        _sayings = quotes.RootElement.GetProperty( "quotes" ).EnumerateArray().Select( row =>
        $"{row.GetProperty( "text" ).GetString()}  /  {row.GetProperty( "credit" ).GetString()}".ToUpperInvariant() ).ToArray();
        _quoteIndex = _sayings.Length > 0 ? Random.Shared.Next( _sayings.Length ) : 0;
        Quote = _sayings.Length > 0 ? _sayings[_quoteIndex] : "";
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
        MenuAction.Resume => "RESUME FLIGHT",
        MenuAction.ReturnToTitle => "RETURN TO TITLE",
        MenuAction.Sound => _audio.Muted ? "SOUND  OFF" : "SOUND  ON",
        MenuAction.Display => _display.Active ? "DISPLAY  FULLSCREEN" : "DISPLAY  WINDOWED",
        MenuAction.Exit => "EXIT GAME",
        MenuAction.Music => $"[-]   MUSIC {_audio.MusicPercent}%   [+]",
        _ => throw new ArgumentOutOfRangeException( nameof(action) )
    };

    internal void Activate( Form window, MenuAction action, int volumeStep = 5 ) {
        switch ( action ) {
            case MenuAction.Music: _audio.AdjustMusic( volumeStep ); return;
            case MenuAction.Faction: _names.RenameFaction( window ); return;
            case MenuAction.Sound: _audio.Toggle(); return;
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
