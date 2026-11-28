namespace FleetBattler.Engine;

// CPU work submission for batches over structure-of-arrays data.
//
// Data-oriented side: a job is a small struct holding the arrays it reads and writes, run over index ranges, so the
// hot loop touches contiguous memory and allocates nothing. SOLID side: systems depend on IWorkScheduler, not on a
// thread pool, so the simulation runs inline in tests and replays, threaded in the game, and the two must agree.
//
// Determinism rule: a job writes only the elements inside the range it is given. Anything that combines elements
// (a sum, a best pick, a list) happens after Complete, in index order, on the calling thread. Follow that and a
// threaded run produces the same bits as an inline one, which keeps the JIT and NativeAOT hash checks meaningful.

internal readonly record struct WorkRange( int Start, int End ) {
    internal int Count => End - Start;
}

internal interface IBatchJob {
    void Execute( WorkRange range );
}

// Handle to scheduled work. Pass it as a dependency to order later work after it, and Complete it before reading
// what it wrote. The default handle is already complete.
internal readonly struct WorkHandle {
    internal readonly Task? Task;
    internal WorkHandle( Task task ) => Task = task;
    internal bool IsCompleted => Task is null || Task.IsCompleted;
}

internal interface IWorkScheduler {
    // Run job over [0, count) in batches of about batchSize, after dependency completes.
    WorkHandle Schedule<TJob>( in TJob job, int count, int batchSize, WorkHandle dependency = default ) where TJob : struct, IBatchJob;

    // Wait for the work and rethrow the first failure, so a job's exception surfaces where its results are read.
    void Complete( WorkHandle handle );

    int Workers { get; }
}

internal static class WorkSchedulerExtensions {
    // Schedule and wait, for callers that need the results straight away.
    internal static void Run<TJob>( this IWorkScheduler scheduler, in TJob job, int count, int batchSize ) where TJob : struct, IBatchJob =>
        scheduler.Complete( scheduler.Schedule( job, count, batchSize ) );

    // The batches a range splits into. Fixed by count and size alone, never by thread count, so the partition is the
    // same on every machine.
    internal static int BatchCount( int count, int batchSize ) => count <= 0 ? 0 : (count + Math.Max( 1, batchSize ) - 1) / Math.Max( 1, batchSize );

    internal static WorkRange Batch( int index, int count, int batchSize ) {
        int size = Math.Max( 1, batchSize ), start = index * size;
        return new( start, Math.Min( count, start + size ) );
    }
}

// Runs every batch immediately on the calling thread, in index order. The reference behavior: tests, replays and
// determinism checks use it, and the threaded scheduler must match it.
internal sealed class InlineWorkScheduler : IWorkScheduler {
    internal static readonly InlineWorkScheduler Instance = new( );
    public int Workers => 1;

    public WorkHandle Schedule<TJob>( in TJob job, int count, int batchSize, WorkHandle dependency = default ) where TJob : struct, IBatchJob {
        Complete( dependency );
        int batches = WorkSchedulerExtensions.BatchCount( count, batchSize );
        for ( int i = 0; i < batches; ++i ) job.Execute( WorkSchedulerExtensions.Batch( i, count, batchSize ) );
        return default;
    }

    public void Complete( WorkHandle handle ) {
        if ( handle.Task is { } task ) task.GetAwaiter( ).GetResult( );
    }
}

// Spreads batches across the .NET thread pool. Small jobs run inline: a single batch isn't worth a thread hop.
internal sealed class ThreadPoolWorkScheduler( int workers = 0 ) : IWorkScheduler {
    public int Workers { get; } = workers > 0 ? workers : Math.Max( 1, Environment.ProcessorCount - 1 );

    public WorkHandle Schedule<TJob>( in TJob job, int count, int batchSize, WorkHandle dependency = default ) where TJob : struct, IBatchJob {
        int batches = WorkSchedulerExtensions.BatchCount( count, batchSize );
        if ( batches == 0 ) return dependency;
        if ( batches == 1 && dependency.IsCompleted ) {
            Complete( dependency );
            job.Execute( new( 0, count ) );
            return default;
        }
        var copy = job;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Workers };
        void RunAll( ) => Parallel.For( 0, batches, options, i => copy.Execute( WorkSchedulerExtensions.Batch( i, count, batchSize ) ) );
        var task = dependency.Task is { } before
            ? before.ContinueWith( previous => { previous.GetAwaiter( ).GetResult( ); RunAll( ); }, TaskScheduler.Default )
            : Task.Run( RunAll );
        return new( task );
    }

    public void Complete( WorkHandle handle ) {
        if ( handle.Task is not { } task ) return;
        try { task.Wait( ); }
        catch ( AggregateException failure ) when ( failure.InnerExceptions.Count > 0 ) {
            var first = failure.Flatten( ).InnerExceptions[0];
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture( first ).Throw( );
        }
    }
}
