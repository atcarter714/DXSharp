using System.Numerics;

namespace FleetBattler;

// The attitude each ship is drawn with. The simulation turns a hull a fixed step per tick, and at high warp many ticks
// pass between two frames, so a simulated turn can finish between them and the drawn hull would jump to its new heading.
// The drawn hull instead chases the simulated heading at the hull's own spin rate and spin acceleration (attitude.json)
// in real seconds: it spins up, coasts and spins down to stop on the heading, so it always swings round and never snaps.
// At high warp the drawn turn speeds up with the square root of the warp, capped by drawn-warp-boost, so the nose keeps
// up. A burn's exhaust shows only as far as the drawn nose lines up with the simulated burn, so a ship is seen to turn
// before it thrusts. None of this touches the simulation: replays, hashes and tests see the simulated headings.
internal sealed partial class FleetSimulation {
    private Vector2[] _drawnHeadings = [];
    private float[] _drawnSpins = [];
    private bool[] _drawnLive = [];
    private bool _drawnAttitude;
    // A pilot's short correction burns last a tick or two, too brief to see at warp. The simulation only notes the world
    // tick of each ship's last burn (_burnTicks, deterministic); the view turns a new one into an exhaust pulse that fades
    // over attitude.json's burn-pulse seconds of real time, so the flash is the same length at every warp.
    private double[] _preStepTons = [];
    private int[] _burnTicks = [];
    private int[] _seenBurnTicks = [];
    private float[] _drawnPulses = [];

    private float RecentBurn( int ship ) =>
        _drawnAttitude && ship < _drawnPulses.Length && _drawnLive[ship] ? _drawnPulses[ship] : 0;

    // Records which ships spent propellant over the step that just ran, from their mass before it.
    private void NoteBurns( ReadOnlySpan<double> tonsAfter ) {
        for ( int ship = 0; ship < Count; ++ship )
            if ( Alive( ship ) && tonsAfter[ship] < _preStepTons[ship] - 1e-6 ) _burnTicks[ship] = WorldTick + 1;
    }

    // Moves every drawn hull toward its simulated heading for one frame. seconds is the real time since the last frame
    // and warp the clock speed (0 while paused, when drawn hulls still finish their turns).
    internal void AdvanceDrawnAttitude( double seconds, float warp, float interpolation = 1 ) {
        if ( _drawnHeadings.Length < Capacity ) {
            Array.Resize( ref _drawnHeadings, Capacity );
            Array.Resize( ref _drawnSpins, Capacity );
            Array.Resize( ref _drawnLive, Capacity );
            Array.Resize( ref _drawnPulses, Capacity );
            Array.Resize( ref _seenBurnTicks, Capacity );
        }
        _drawnAttitude = true;
        float dt = (float)Math.Clamp( seconds, 0, 0.1 );
        var tuning = AttitudeTuning.Current;
        float fade = dt / tuning.BurnPulseSeconds;
        float boost = Math.Clamp( MathF.Sqrt( MathF.Max( warp, 1 ) ), 1, tuning.DrawnWarpBoost );
        for ( int squad = 0; squad < SquadCount; ++squad ) {
            ref readonly var state = ref _squads[squad];
            float turn = Frontier ? Flight( squad ).TurnRate : 1;
            float rate = tuning.SpinRate * turn * boost, acceleration = tuning.SpinAcceleration * turn * boost * boost;
            int end = state.First + state.Count;
            for ( int ship = state.First; ship < end; ++ship ) {
                int burned = ship < _burnTicks.Length ? _burnTicks[ship] : 0;
                if ( !Alive( ship ) ) {
                    _drawnLive[ship] = false;
                    _drawnPulses[ship] = 0;
                    _seenBurnTicks[ship] = burned;
                    continue;
                }
                if ( burned != _seenBurnTicks[ship] ) {
                    _seenBurnTicks[ship] = burned;
                    _drawnPulses[ship] = 1;
                } else _drawnPulses[ship] = MathF.Max( 0, _drawnPulses[ship] - fade );
                var goal = SimulatedHeading( ship, interpolation );
                if ( goal.LengthSquared( ) < 0.5f ) continue;
                if ( !_drawnLive[ship] || _drawnHeadings[ship].LengthSquared( ) < 0.5f ) {
                    // A ship just launched, placed or arrived takes its heading outright.
                    _drawnHeadings[ship] = goal;
                    _drawnSpins[ship] = 0;
                    _drawnLive[ship] = true;
                    continue;
                }
                if ( dt <= 0 ) continue;
                _drawnHeadings[ship] = Steering.Rotate( _drawnHeadings[ship], ref _drawnSpins[ship], goal, rate, acceleration, dt );
            }
        }
    }

    internal Vector2 SimulatedHeadingForTest( int ship ) => SimulatedHeading( ship, 1 );

    private Vector2 SimulatedHeading( int ship, float interpolation ) {
        var heading = _ships.Headings[ship];
        if ( interpolation >= 1 ) return heading;
        var blend = Vector2.Lerp( _ships.PreviousHeadings[ship], heading, interpolation );
        return blend.LengthSquared( ) > 1e-8f ? Vector2.Normalize( blend ) : heading;
    }

    // The heading a ship is drawn with: its drawn attitude once the view has started advancing them, and its simulated
    // heading otherwise (tests and tools that never advance the drawn attitude).
    internal Vector2 DrawnHeading( int ship, float interpolation ) =>
        _drawnAttitude && ship < _drawnLive.Length && _drawnLive[ship] ? _drawnHeadings[ship] : SimulatedHeading( ship, interpolation );

    // The share of a ship's thrust its exhaust shows: all of it while the drawn nose lies on the simulated burn line,
    // fading to none as the drawn hull is still swinging round toward it.
    internal float DrawnThrust( int ship, float interpolation ) {
        float thrust = Math.Max( _ships.Thrust[ship], RecentBurn( ship ) );
        if ( thrust <= 0 || !_drawnAttitude || ship >= _drawnLive.Length || !_drawnLive[ship] ) return thrust;
        float cosine = Vector2.Dot( _drawnHeadings[ship], SimulatedHeading( ship, interpolation ) );
        return thrust * AttitudeTuning.Current.ExhaustShare( cosine );
    }
}
