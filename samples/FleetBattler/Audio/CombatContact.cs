namespace FleetBattler;

// Decides when the music should treat the system on screen as under attack. A fight's contested ticks come and go, so
// contact begins after OnsetMs of unbroken fighting and ends after QuietMs without any; changing system or returning to
// the title screen ends it at once.
internal sealed class CombatContact {
    internal const long OnsetMs = 1_500, QuietMs = 20_000;

    private int _system = -1;
    private bool _contact;
    private long _contestedSince, _quietSince;

    // Reads this frame's state at time now, in milliseconds, and returns whether the system is in contact.
    internal bool Update( int system, bool contested, bool title, long now ) {
        if ( title || system != _system ) {
            _system = system;
            _contact = false;
            _contestedSince = _quietSince = 0;
        }
        if ( contested && !title ) {
            _quietSince = 0;
            if ( _contestedSince == 0 ) _contestedSince = now;
            _contact |= now - _contestedSince >= OnsetMs;
        } else {
            _contestedSince = 0;
            if ( _quietSince == 0 ) _quietSince = now;
            if ( now - _quietSince >= QuietMs ) _contact = false;
        }
        return _contact;
    }
}
