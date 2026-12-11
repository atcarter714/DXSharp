using DXSharp.Graphics;

namespace DXSharp.Framework.Workloads;

/// <summary>Completion of a submitted GPU workload. A default handle is already complete.</summary>
/// <remarks>Handles remain usable until the owning scheduler is disposed.</remarks>
public readonly struct GpuWorkHandle {
    internal readonly GpuWorkScheduler? Owner;
    internal readonly ulong Fence;
    internal GpuWorkHandle( GpuWorkScheduler owner, ulong fence ) { Owner = owner; Fence = fence; }
    /// <summary>The queue-local completion value, or zero for an empty handle.</summary>
    public ulong CompletionValue => Fence;
    /// <summary>Polls completion without waiting for GPU execution.</summary>
    public bool IsCompleted => Owner is null || Owner.IsCompleted( Fence );
    /// <summary>Waits for GPU completion, preserving outstanding work on timeout.</summary>
    public void Complete( TimeSpan? timeout = null ) => Owner?.Complete( Fence, timeout );
}

/// <summary>Records and submits independent GPU work using an owned queue and reusable command slots.</summary>
/// <remarks>
/// This scheduler is single-thread-affine. A recording callback executes synchronously on the caller.
/// GPU execution is asynchronous. The caller owns resource states and inter-queue resource sharing.
/// Same-scheduler dependencies are ordered by the queue; foreign dependencies are rejected.
/// CPU dependencies complete before recording. Dispose drains submitted work.
/// </remarks>
public sealed class GpuWorkScheduler : IDisposable {
    private sealed class Slot( CommandAllocator allocator, GraphicsCommandList commands ) : IDisposable {
        internal readonly CommandAllocator Allocator = allocator;
        internal readonly GraphicsCommandList Commands = commands;
        internal ulong Fence;
        internal bool Fresh = true;
        public void Dispose( ) { Commands.Dispose( ); Allocator.Dispose( ); }
    }
    private readonly CommandQueue _queue;
    private readonly Slot[] _slots;
    private int _next;
    private bool _disposed, _recording, _faulted;

    /// <summary>Creates a bounded set of reusable recording slots on a direct or compute queue.</summary>
    public GpuWorkScheduler( GraphicsDevice device, int slots = 3, QueueKind kind = QueueKind.Compute ) {
        ArgumentNullException.ThrowIfNull( device );
        if ( slots is < 1 or > 64 ) throw new ArgumentOutOfRangeException( nameof(slots) );
        if ( kind is not (QueueKind.Direct or QueueKind.Compute) ) throw new ArgumentOutOfRangeException( nameof(kind) );
        _queue = device.CreateCommandQueue( kind );
        _slots = new Slot[slots];
        try {
            for ( int i = 0; i < slots; ++i ) {
                var allocator = device.CreateCommandAllocator( kind );
                try { _slots[i] = new( allocator, device.CreateCommandList( allocator ) ); }
                catch { allocator.Dispose( ); throw; }
            }
        } catch {
            foreach ( var slot in _slots ) slot?.Dispose( );
            _queue.Dispose( );
            throw;
        }
    }

    /// <summary>Maximum number of outstanding recordings before the scheduler applies backpressure.</summary>
    public int Capacity => _slots.Length;

    /// <summary>Submits a workload after its CPU dependency and any earlier same-queue GPU dependency.</summary>
    /// <remarks>May wait for an available recording slot. Do not close, reset or dispose the supplied command list.</remarks>
    public GpuWorkHandle Schedule( Action<GraphicsCommandList> record, GpuWorkHandle dependency = default,
        WorkHandle cpuDependency = default, TimeSpan? slotTimeout = null ) {
        EnsureUsable( );
        ArgumentNullException.ThrowIfNull( record );
        if ( dependency.Owner is not null && !ReferenceEquals( dependency.Owner, this ) )
            throw new ArgumentException( "Cross-queue dependencies require explicit synchronization.", nameof(dependency) );
        cpuDependency.Task?.GetAwaiter( ).GetResult( );
        var slot = _slots[_next];
        if ( slot.Fence != 0 ) _queue.Wait( slot.Fence, slotTimeout );
        if ( !slot.Fresh ) {
            slot.Allocator.Reset( );
            slot.Commands.Reset( slot.Allocator );
        }
        slot.Fresh = false;
        _recording = true;
        try {
            try { record( slot.Commands ); }
            catch {
                // Close the abandoned recording so its allocator can be reused. No GPU work was submitted.
                try { slot.Commands.Close( ); } catch { _faulted = true; }
                slot.Fence = 0;
                throw;
            }
            try {
                slot.Commands.Close( );
                slot.Fence = _queue.Submit( slot.Commands );
            } catch { _faulted = true; throw; }
            _next = (_next + 1) % _slots.Length;
            return new( this, slot.Fence );
        } finally { _recording = false; }
    }

    /// <summary>Waits for a GPU handle and then schedules CPU batches over its completed results.</summary>
    public WorkHandle ScheduleCpu<TJob>( IWorkScheduler scheduler, in TJob job, int count, int batchSize,
        GpuWorkHandle dependency ) where TJob : struct, IBatchJob {
        EnsureUsable( );
        ArgumentNullException.ThrowIfNull( scheduler );
        if ( dependency.Owner is not null && !ReferenceEquals( dependency.Owner, this ) )
            throw new ArgumentException( "Dependency belongs to another scheduler.", nameof(dependency) );
        dependency.Complete( );
        return scheduler.Schedule( job, count, batchSize );
    }

    internal bool IsCompleted( ulong fence ) { ObjectDisposedException.ThrowIf( _disposed, this ); return _queue.TryWait( fence ); }
    internal void Complete( ulong fence, TimeSpan? timeout ) { ObjectDisposedException.ThrowIf( _disposed, this ); _queue.Wait( fence, timeout ); }

    private void EnsureUsable( ) {
        ObjectDisposedException.ThrowIf( _disposed, this );
        if ( _recording ) throw new InvalidOperationException( "Recursive GPU scheduling is not supported." );
        if ( _faulted ) throw new InvalidOperationException( "The scheduler cannot accept work after a recording or submission failure." );
    }

    /// <summary>Drains the queue and releases its recording resources.</summary>
    public void Dispose( ) {
        if ( _disposed ) return;
        if ( _recording ) throw new InvalidOperationException( "Cannot dispose while recording." );
        _queue.Dispose( );
        foreach ( var slot in _slots ) slot.Dispose( );
        _disposed = true;
    }
}
