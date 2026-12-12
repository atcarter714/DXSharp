using System.Text.Json;

namespace FleetBattler;

// The game's sound: the soundtrack (MusicPlayer), the cues (CuePlayer) and the player's mute and music volume settings.
// The app tells it each frame what the player is looking at; CombatContact turns flickering battle states into a steady
// "under attack" for the music. Where Windows media playback is unavailable it stays silent and every call does nothing.
internal sealed class FleetAudio : IDisposable, IAudioCues {
    private readonly MusicPlayer? _music;
    private readonly CuePlayer? _cues;
    private readonly CombatContact _contact = new( );
    private bool _muted;

    internal FleetAudio( bool muted ) {
        _muted = muted;
        string folder = Path.Combine( AppContext.BaseDirectory, "Music" );
        Jukebox jukebox;
        try {
            jukebox = Jukebox.Read( Path.Combine( folder, "jukebox.json" ) );
        } catch ( Exception error ) when ( error is IOException or JsonException or UnauthorizedAccessException ) {
            Console.WriteLine( $"Jukebox configuration: {error.Message}" );
            jukebox = new( );
        }
        try {
            _music = new( folder, jukebox, jukebox.MusicVolume, !muted );
            _cues = new( jukebox.EffectsVolume );
        } catch ( Exception error ) when ( error is InvalidOperationException or NotSupportedException ) {
            Console.WriteLine( $"Fleet audio unavailable: {error.Message}" );
            _music?.Dispose( );
            _music = null;
            _cues = null;
        }
    }

    private bool Available => _music is not null;

    // What the player is looking at this frame: the system, whether the galaxy chart or title screen is up, whether the
    // system is being fought over and whether the campaign is won.
    internal void SetSituation( int system, bool galaxy, bool contested, bool victory, bool title = false ) {
        bool contact = _contact.Update( system, contested, title, Environment.TickCount64 );
        _music?.Update( system, galaxy, contact, victory, title );
    }

    internal bool Muted => _muted;
    internal TimeSpan MusicPosition => _music?.Position ?? TimeSpan.Zero;
    internal int MusicPercent => (int)Math.Round( (_music?.Volume ?? 0) * 100 );

    internal void AdjustMusic( int amount ) {
        if ( _music is not null && amount != 0 ) _music.Volume = Math.Clamp( (MusicPercent + (double)amount) / 100d, 0, 1 );
    }

    internal void Toggle( ) {
        if ( !Available ) return;
        _muted = !_muted;
        _music!.SetEnabled( !_muted );
        if ( _muted ) _cues!.Stop( );
    }

    public void Cue( SoundCue cue ) {
        if ( Available && !_muted ) _cues!.Play( cue );
    }

    public void Dispose( ) {
        if ( !Available ) return;
        _muted = true;
        _music!.Dispose( );
        _cues!.Stop( );
    }
}
