namespace FleetBattler.Orbits;

// The running campaign clock: one clock for planets, ships and the economy.
//
// The game always takes sixty steps per real second. Each step covers the warp's share of game time, so a step is a
// sixtieth of a second at real time and a day's sixtieth (24 minutes) at a day per second. Warps are whole game seconds
// per second, so every step is a whole number of sixtieths of a second, and the clock counts those frames as a long:
// it never drifts, however long a campaign runs, and the same inputs land on the same instant in every build.
//
// Two layers read it. The physical layer (bodies, coasting and burning ships) advances by StepSeconds, whatever that
// is. The economy settles on a fixed period of game time; Step says how many of those periods the step completed, so
// mines, yards and research run the same at any warp.
//
// Warp is the player's choice, held down by a cap the flight layer sets each step (see FlightSystem.WarpCap): a burn
// or a fight drops the clock, and it climbs back to the chosen warp by itself when the cap lifts.
internal sealed class CampaignClock {
    internal const int FramesPerSecond = 60;
    internal const double RealStep = 1.0 / FramesPerSecond;

    internal readonly CampaignCalendar Calendar;
    private readonly long _economyFrames;
    private long _frames, _economy;
    private int _warp, _cap;

    internal CampaignClock( CampaignCalendar calendar, double economySeconds ) {
        Calendar = calendar;
        double frames = economySeconds * FramesPerSecond;
        if ( !(frames >= 1) || frames != Math.Floor( frames ) )
            throw new ArgumentOutOfRangeException( nameof( economySeconds ), "The economy period must be a whole number of frames." );
        _economyFrames = (long)frames;
        _warp = calendar.DefaultWarp;
        _cap = calendar.Warps.Length - 1;
    }

    // Seconds since J2000 now. Frames are exact; the one division rounds once and never accumulates.
    internal double Seconds => Calendar.StartSeconds + (double)_frames / FramesPerSecond;
    internal long Frames => _frames;
    internal DateTime Date => CampaignCalendar.DateAt( Seconds );

    // The warp the player picked, and the warp the clock actually runs at this step.
    internal int Warp {
        get => _warp;
        set => _warp = Math.Clamp( value, 0, Calendar.Warps.Length - 1 );
    }

    internal int Cap {
        get => _cap;
        set => _cap = Math.Clamp( value, 0, Calendar.Warps.Length - 1 );
    }

    internal int Effective => Math.Min( _warp, _cap );
    internal bool Dropped => _cap < _warp;
    internal long StepFrames => (long)Calendar.Warps[Effective];
    internal double StepSeconds => (double)StepFrames / FramesPerSecond;

    // How far into the current economy period the clock is, from 0 to 1, for progress bars.
    internal double EconomyProgress => (double)_economy / _economyFrames;

    // Advances one step and returns how many economy periods it completed.
    internal int Step( ) {
        long frames = StepFrames;
        _frames += frames;
        _economy += frames;
        long periods = _economy / _economyFrames;
        _economy -= periods * _economyFrames;
        return (int)periods;
    }

    // The highest warp whose step is no longer than seconds, never below real time.
    internal int LevelFor( double seconds ) {
        int level = 0;
        for ( int i = 1; i < Calendar.Warps.Length; ++i )
            if ( Calendar.Warps[i] * RealStep <= seconds ) level = i;
        return level;
    }
}
