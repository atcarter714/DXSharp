using System.Windows.Media;

namespace FleetBattler;

// Plays the soundtrack: the jukebox's playlist for the current situation (in a system, on the galaxy chart, under attack,
// victory, the title screen), one track after another. A track fades in, plays at least MinimumPlayMs before a change of
// situation fades it out, and fades out before its own end. A track that fails to open, decode or advance is skipped
// for the rest of the session; Ogg Vorbis files are decoded to WAV off the UI thread, since the media player cannot
// read them.
internal sealed class MusicPlayer {
    private const int MinimumPlayMs = 28_000, FadeMs = 2_200, StallMs = 8_000, RetryMs = 5_000;

    private readonly string _folder;
    private readonly Jukebox _jukebox;
    private readonly PlaylistRotation[] _rotations;
    private readonly MusicDirector _director;
    private readonly MediaPlayer _player = new( );
    private readonly HashSet<string> _badTracks = new( StringComparer.OrdinalIgnoreCase );
    private bool _enabled, _started, _preparing;
    // Each start of a track bumps the request, so a decode that finishes after a newer start is dropped.
    private int _request;
    private string? _lastPlayed, _playingTrack;
    private PlaylistRotation? _playingRotation;
    private TimeSpan _position;
    private long _startedAt, _fadeOutAt, _lastProgress, _retryAt;

    internal MusicPlayer( string folder, Jukebox jukebox, double volume, bool enabled ) {
        _folder = folder;
        _enabled = enabled;
        _jukebox = jukebox;
        _rotations = jukebox.CreateRotations( Random.Shared );
        _director = new( _rotations[(int)MusicSituation.System] != _rotations[(int)MusicSituation.Victory] );
        Volume = volume;
        _player.Volume = 0;
        _player.MediaEnded += OnEnded;
        _player.MediaFailed += OnFailed;
    }

    internal double Volume { get; set; }
    internal TimeSpan Position => _player.Position;

    // Moves to the playlist for this situation and advances fades; call once a frame.
    internal void Update( int system, bool galaxy, bool contact, bool victory, bool title ) {
        long now = Environment.TickCount64;
        _director.Update( system, galaxy, contact, victory, title );
        if ( !_enabled ) _director.FinishVictory( );
        _started = true;
        if ( !_enabled || _preparing ) return;
        if ( _playingTrack is null ) {
            if ( now >= _retryAt ) PlayNext( );
            return;
        }
        var position = _player.Position;
        if ( _playingRotation != _rotations[(int)_director.Situation] && position.TotalMilliseconds >= MinimumPlayMs && _fadeOutAt == 0 )
            _fadeOutAt = now;
        if ( _fadeOutAt != 0 && now - _fadeOutAt >= FadeMs ) { PlayNext( ); return; }
        double gain = Math.Clamp( (now - _startedAt) / (double)FadeMs, 0, 1 );
        if ( _fadeOutAt != 0 ) gain *= 1 - (now - _fadeOutAt) / (double)FadeMs;
        if ( _player.NaturalDuration.HasTimeSpan )
            gain *= Math.Clamp( (_player.NaturalDuration.TimeSpan - position).TotalMilliseconds / FadeMs, 0, 1 );
        _player.Volume = Volume * gain;
        if ( position > _position ) {
            _position = position;
            _lastProgress = now;
        } else if ( now - _lastProgress >= StallMs ) {
            if ( _player.NaturalDuration.HasTimeSpan && _player.NaturalDuration.TimeSpan - position < TimeSpan.FromSeconds( 1 ) )
                FinishPlayingVictory( );
            else if ( _badTracks.Add( _playingTrack ) )
                Console.WriteLine( $"Fleet music stopped advancing: {_playingTrack}" );
            PlayNext( );
        }
    }

    // Silences the music, or starts it again where the playlists stand.
    internal void SetEnabled( bool enabled ) {
        _enabled = enabled;
        if ( !enabled ) {
            ++_request;
            _preparing = false;
            _director.FinishVictory( );
            Close( );
        } else if ( _started ) {
            PlayNext( );
        }
    }

    private void OnEnded( object? sender, EventArgs args ) {
        if ( _playingTrack is null ) return;
        FinishPlayingVictory( );
        PlayNext( );
    }

    private void FinishPlayingVictory( ) {
        if ( _playingRotation == _rotations[(int)MusicSituation.Victory] ) _director.FinishVictory( );
    }

    private void OnFailed( object? sender, ExceptionEventArgs args ) {
        if ( _playingTrack is not { } track ) return;
        if ( _badTracks.Add( track ) ) Console.WriteLine( $"Fleet music track {track}: {args.ErrorException.Message}" );
        PlayNext( );
    }

    // Starts the next playable track in the situation's playlist, falling back to the procedural theme. A victory that has
    // nothing playable ends, so the system playlist takes over.
    private async void PlayNext( ) {
        if ( !_enabled || !_started ) return;
        int request = ++_request;
        _preparing = true;
        Close( );
        var situation = _director.Situation;
        var rotation = _rotations[(int)situation];
        int playlistAttempts = 2 * rotation.Count - 1;
        bool victory = situation == MusicSituation.Victory;
        int attempts = victory ? playlistAttempts : playlistAttempts + 1;
        for ( int attempt = 0; attempt < attempts; ++attempt ) {
            string choice = attempt == playlistAttempts ? _jukebox.Fallback( (int)situation ) : rotation.Next( _lastPlayed );
            if ( _badTracks.Contains( choice ) ) continue;
            try {
                string? file = Resolve( choice );
                if ( file is null || !File.Exists( file ) ) {
                    if ( _badTracks.Add( choice ) ) Console.WriteLine( $"Fleet music track unavailable: {choice}" );
                    continue;
                }
                if ( Path.GetExtension( file ).Equals( ".ogg", StringComparison.OrdinalIgnoreCase ) ) {
                    string source = file;
                    file = await Task.Run( ( ) => VorbisTrack.Prepare( source ) );
                    if ( request != _request ) return;
                }
                _playingTrack = choice;
                _playingRotation = rotation;
                _lastPlayed = choice;
                _player.Open( new Uri( file ) );
                _player.Volume = 0;
                _player.Play( );
                _position = TimeSpan.Zero;
                _startedAt = _lastProgress = Environment.TickCount64;
                _preparing = false;
                return;
            } catch ( Exception error ) when ( error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or ArgumentException ) {
                if ( request != _request ) return;
                Close( );
                if ( _badTracks.Add( choice ) ) Console.WriteLine( $"Fleet music track {choice}: {error.Message}" );
            }
        }
        _preparing = false;
        _retryAt = Environment.TickCount64 + RetryMs;
        if ( !victory ) _badTracks.Clear( );
        if ( victory ) {
            _director.FinishVictory( );
            PlayNext( );
        }
    }

    private void Close( ) {
        _playingTrack = null;
        _playingRotation = null;
        _fadeOutAt = 0;
        _player.Close( );
    }

    // A playlist entry's file: "@name" is a procedural track, and anything else a path inside the Music folder.
    private string? Resolve( string choice ) {
        if ( choice.StartsWith( '@' ) ) return SynthAudio.PathFor( choice[1..] );
        if ( Path.IsPathRooted( choice ) ) return null;
        string path = Path.GetFullPath( choice, _folder );
        string relative = Path.GetRelativePath( _folder, path );
        return relative == ".." || relative.StartsWith( ".." + Path.DirectorySeparatorChar, StringComparison.Ordinal ) ? null : path;
    }

    internal void Dispose( ) {
        _enabled = false;
        ++_request;
        _player.MediaEnded -= OnEnded;
        _player.MediaFailed -= OnFailed;
        Close( );
    }
}
