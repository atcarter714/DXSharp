using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DXSharp.Framework.Workloads;

namespace FleetBattler;

// A ship the tactical picture counts: where it was, whose it is and how much fight it has, in fixed point.
[StructLayout( LayoutKind.Sequential )]
internal struct TacticalContact {
    internal int X, Y, Faction, Power;
}

// A point the picture reports on and how far around it to count, in fixed point.
[StructLayout( LayoutKind.Sequential )]
internal struct TacticalProbe {
    internal int X, Y, Reach, Unused;
}

// Combat power per faction within one probe's reach.
[InlineArray( (int)FactionId.Count )]
internal struct ForceReading {
    private int _power;
}

// The fixed-point frame the picture works in. Every test is integer arithmetic, so the CPU and any GPU count exactly the
// same contacts and add them to exactly the same totals in any order. That is what lets the AI read GPU results without
// the replay depending on which device produced them.
internal static class TacticalFrame {
    // Fixed-point steps per world unit.
    internal const int Scale = 16;
    // Coordinates are clamped here so that the difference of two never overflows.
    internal const int CoordinateLimit = 1 << 28;
    // The largest reach, 256 units, keeps a squared distance within an int.
    internal const int MaxReach = 4096;

    internal static int Fix( double value ) => (int)Math.Clamp( Math.Round( value * Scale ), -CoordinateLimit, CoordinateLimit );
    internal static int Reach( float units ) => Math.Clamp( (int)MathF.Round( units * Scale ), 0, MaxReach );

    internal static bool Covers( in TacticalProbe probe, in TacticalContact contact ) {
        int dx = contact.X - probe.X, dy = contact.Y - probe.Y;
        return Math.Abs( dx ) <= probe.Reach && Math.Abs( dy ) <= probe.Reach && dx * dx + dy * dy <= probe.Reach * probe.Reach;
    }
}

// One sample of the battlefield: the contacts and probes taken on one tick, and the readings once solved.
internal sealed class TacticalRequest( int contactCapacity, int probeCapacity ) {
    internal readonly TacticalContact[] Contacts = new TacticalContact[contactCapacity];
    internal readonly TacticalProbe[] Probes = new TacticalProbe[probeCapacity];
    internal readonly ForceReading[] Readings = new ForceReading[probeCapacity];
    internal int ContactCount, ProbeCount;
    // The tick the contacts and probes were taken on.
    internal int Tick;
    // Bumps on every new sample, so a solver can tell a result for an earlier sample from one for this sample.
    internal int Generation;
    // The readings hold this sample's result.
    internal bool Solved;

    internal ReadOnlySpan<TacticalContact> ContactSpan => Contacts.AsSpan( 0, ContactCount );
    internal ReadOnlySpan<TacticalProbe> ProbeSpan => Probes.AsSpan( 0, ProbeCount );
}

// Somewhere the picture's readings can be worked out away from the simulation, such as the GPU. Submit and Claim run on
// the simulation's thread, and so must anything that writes a request's readings.
internal interface ITacticalSolver {
    // Starts work on a sample. The solver may fill the readings and set Solved any time before the picture claims it.
    void Submit( TacticalRequest request );
    // The picture needs the readings now. True when Solved; otherwise the solver drops the sample and must not touch it
    // again, and the picture solves it on the CPU. Both give the same readings.
    bool Claim( TacticalRequest request );
}

// Counts every contact within every probe's reach on the CPU. This is the reference the GPU kernel must match, and the
// fallback whenever a sample isn't back from the GPU in time. It defers all of its work to the claim.
internal sealed class CpuTacticalSolver : ITacticalSolver {
    internal static readonly CpuTacticalSolver Instance = new( );
    private const int BatchSize = 16;

    public void Submit( TacticalRequest request ) { }
    public bool Claim( TacticalRequest request ) => request.Solved;

    internal static void Solve( TacticalRequest request, IWorkScheduler scheduler ) {
        scheduler.Run( new SolveJob( request ), request.ProbeCount, BatchSize );
        request.Solved = true;
    }

    private readonly record struct SolveJob( TacticalRequest Request ) : IBatchJob {
        public void Execute( WorkRange range ) {
            var contacts = Request.ContactSpan;
            for ( int probe = range.Start; probe < range.End; ++probe ) {
                ref readonly var at = ref Request.Probes[probe];
                ref var reading = ref Request.Readings[probe];
                reading = default;
                foreach ( ref readonly var contact in contacts )
                    if ( TacticalFrame.Covers( at, contact ) ) reading[contact.Faction] += contact.Power;
            }
        }
    }
}

// What the AI knows of the battlefield: power per faction around each squad and each place it cares about, as seen a
// short sensor delay ago. The simulation samples it every Interval ticks and reads it Lag ticks later, so a solver has
// that long to return it. Rules such as weapons and blockades still read the exact state; only decisions use this.
//
// Two requests take turns, so the readings the AI last read stay put while the next sample is being solved.
internal sealed class TacticalPicture( int contactCapacity, int probeCapacity ) {
    internal const int Interval = 30, Lag = 12;
    private readonly TacticalRequest[] _requests = [new( contactCapacity, probeCapacity ), new( contactCapacity, probeCapacity )];
    private int _latest = -1, _pending = -1;

    internal ITacticalSolver Solver { get; set; } = CpuTacticalSolver.Instance;
    internal int ContactCapacity => contactCapacity;
    internal int ProbeCapacity => probeCapacity;

    internal static bool SampleDue( int tick ) => (tick + Lag) % Interval == 0;

    // Starts a new sample on the request the AI isn't reading. A sample still pending is dropped.
    internal TacticalRequest Begin( int tick ) {
        if ( _pending >= 0 ) Solver.Claim( _requests[_pending] );
        _pending = _latest == 0 ? 1 : 0;
        var request = _requests[_pending];
        request.Tick = tick;
        ++request.Generation;
        request.Solved = false;
        request.ContactCount = request.ProbeCount = 0;
        return request;
    }

    internal void Submit( ) => Solver.Submit( _requests[_pending] );

    // The newest readings the AI may use at this tick, or null before the first. A sample becomes readable Lag ticks
    // after it was taken, solved by the GPU if it is back and on the CPU if not.
    internal TacticalRequest? Latest( int tick, IWorkScheduler scheduler ) {
        if ( _pending >= 0 && _requests[_pending].Tick + Lag <= tick ) {
            var request = _requests[_pending];
            if ( !Solver.Claim( request ) ) CpuTacticalSolver.Solve( request, scheduler );
            _latest = _pending;
            _pending = -1;
        }
        return _latest >= 0 ? _requests[_latest] : null;
    }
}
