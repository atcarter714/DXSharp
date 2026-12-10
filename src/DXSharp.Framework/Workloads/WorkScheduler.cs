namespace DXSharp.Framework.Workloads;

/// <summary>A half-open contiguous range of element indices.</summary>
public readonly record struct WorkRange( int Start, int End ) {
    /// <summary>Number of elements in this range.</summary>
    public int Count => End - Start;
}

/// <summary>A value-type job that processes independent ranges of data.</summary>
/// <remarks>Each invocation receives a separate job copy. Writes must be confined to its range;
/// shared inputs must remain valid and unchanged until completion. Perform reductions separately.</remarks>
public interface IBatchJob {
    /// <summary>Processes the supplied range.</summary>
    void Execute( WorkRange range );
}

/// <summary>Completion of a scheduled batch. The default value represents completed work.</summary>
public readonly struct WorkHandle {
    internal readonly Task? Task;
    /// <summary>Wraps a task representing completion of a batch.</summary>
    public WorkHandle( Task task ) => Task = task ?? throw new ArgumentNullException( nameof(task) );
    /// <summary>Whether execution has finished, including faulted or canceled execution.</summary>
    public bool IsCompleted => Task is null || Task.IsCompleted;
}

/// <summary>Schedules independent CPU batches with explicit dependencies.</summary>
public interface IWorkScheduler {
    /// <summary>Schedules work over [0, count), after the dependency succeeds.</summary>
    /// <remarks>Count must be nonnegative and batchSize positive. Inline execution may throw synchronously.</remarks>
    WorkHandle Schedule<TJob>( in TJob job, int count, int batchSize, WorkHandle dependency = default ) where TJob : struct, IBatchJob;
    /// <summary>Waits for completion and propagates failure.</summary>
    void Complete( WorkHandle handle );
    /// <summary>Maximum parallelism of an individual scheduled batch group.</summary>
    int Workers { get; }
}

/// <summary>Deterministic partitioning and synchronous scheduling helpers.</summary>
public static class WorkSchedulerExtensions {
    /// <summary>Schedules and completes a job before returning.</summary>
    public static void Run<TJob>( this IWorkScheduler scheduler, in TJob job, int count, int batchSize ) where TJob : struct, IBatchJob {
        ArgumentNullException.ThrowIfNull( scheduler );
        scheduler.Complete( scheduler.Schedule( job, count, batchSize ) );
    }

    /// <summary>Returns the number of batches, without overflowing at large counts.</summary>
    public static int BatchCount( int count, int batchSize ) {
        ArgumentOutOfRangeException.ThrowIfNegative( count );
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero( batchSize );
        return count == 0 ? 0 : 1 + (count - 1) / batchSize;
    }

    /// <summary>Returns the indexed batch, clipped to the element count.</summary>
    public static WorkRange Batch( int index, int count, int batchSize ) {
        int batches = BatchCount( count, batchSize );
        if ( (uint)index >= (uint)batches ) throw new ArgumentOutOfRangeException( nameof(index) );
        int start = index * batchSize;
        return new( start, start + Math.Min( batchSize, count - start ) );
    }
}

/// <summary>Runs batches synchronously in ascending index order.</summary>
public sealed class InlineWorkScheduler : IWorkScheduler {
    /// <summary>Shared stateless scheduler.</summary>
    public static InlineWorkScheduler Instance { get; } = new( );
    /// <inheritdoc />
    public int Workers => 1;

    /// <inheritdoc />
    public WorkHandle Schedule<TJob>( in TJob job, int count, int batchSize, WorkHandle dependency = default ) where TJob : struct, IBatchJob {
        int batches = WorkSchedulerExtensions.BatchCount( count, batchSize );
        Complete( dependency );
        for ( int i = 0; i < batches; ++i ) {
            var copy = job;
            copy.Execute( WorkSchedulerExtensions.Batch( i, count, batchSize ) );
        }
        return default;
    }

    /// <inheritdoc />
    public void Complete( WorkHandle handle ) => handle.Task?.GetAwaiter( ).GetResult( );
}

/// <summary>Executes independent batches on the .NET thread pool.</summary>
/// <remarks>The worker limit applies to each scheduled group, not globally across concurrent groups.
/// Scheduling allocates tasks; it is intended for sufficiently coarse work.</remarks>
public sealed class ThreadPoolWorkScheduler : IWorkScheduler {
    /// <summary>Creates a scheduler. Zero selects a processor-count-based default.</summary>
    public ThreadPoolWorkScheduler( int workers = 0 ) {
        ArgumentOutOfRangeException.ThrowIfNegative( workers );
        Workers = workers == 0 ? Math.Max( 1, Environment.ProcessorCount - 1 ) : workers;
    }

    /// <inheritdoc />
    public int Workers { get; }

    /// <inheritdoc />
    public WorkHandle Schedule<TJob>( in TJob job, int count, int batchSize, WorkHandle dependency = default ) where TJob : struct, IBatchJob {
        int batches = WorkSchedulerExtensions.BatchCount( count, batchSize );
        if ( batches == 0 ) return dependency;
        if ( batches == 1 && dependency.IsCompleted ) {
            Complete( dependency );
            var single = job;
            single.Execute( new( 0, count ) );
            return default;
        }
        var template = job;
        var options = new ParallelOptions { MaxDegreeOfParallelism = Workers };
        void RunAll( ) => Parallel.For( 0, batches, options, i => {
            var copy = template;
            copy.Execute( WorkSchedulerExtensions.Batch( i, count, batchSize ) );
        } );
        async Task RunAfter( Task before ) {
            await before.ConfigureAwait( false );
            await System.Threading.Tasks.Task.Run( RunAll ).ConfigureAwait( false );
        }
        return new( dependency.Task is { } before ? RunAfter( before ) : System.Threading.Tasks.Task.Run( RunAll ) );
    }

    /// <inheritdoc />
    public void Complete( WorkHandle handle ) {
        if ( handle.Task is not { } task ) return;
        try { task.GetAwaiter( ).GetResult( ); }
        catch ( AggregateException failure ) when ( failure.InnerExceptions.Count > 0 ) {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture( failure.Flatten( ).InnerExceptions[0] ).Throw( );
        }
    }
}
