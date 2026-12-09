using System.Windows.Media;

namespace FleetBattler;

// Plays one sound cue at a time on its own media player, so cues never interrupt the music. A hostile-contact alert holds
// the player for AlertMs, so a routine cue in the same moment cannot cut it off.
internal sealed class CuePlayer {
    private const long AlertMs = 500;
    private readonly MediaPlayer _player = new( );
    private long _alertUntil;

    internal CuePlayer( double volume ) {
        _player.Volume = volume;
        _player.MediaFailed += ( _, error ) => Console.WriteLine( $"Fleet audio cue: {error.ErrorException.Message}" );
    }

    internal void Play( SoundCue cue ) {
        bool alert = cue == SoundCue.Hostile;
        if ( !alert && Environment.TickCount64 < _alertUntil ) return;
        try {
            _player.Close( );
            _player.Open( new Uri( SynthAudio.PathFor( cue ) ) );
            _player.Play( );
            if ( alert ) _alertUntil = Environment.TickCount64 + AlertMs;
        } catch ( Exception error ) when ( error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException ) {
            Console.WriteLine( $"Fleet audio cue: {error.Message}" );
        }
    }

    internal void Stop( ) => _player.Close( );
}
