using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Foundation;
using DXSharp.Interop;

namespace DXSharp.Graphics;

/// <summary>A command-memory allocator with explicit pending-submission tracking.</summary>
public sealed class CommandAllocator : GraphicsObject {
    internal readonly ComOwner<ID3D12CommandAllocator> Native;
    internal int Pending;
    private readonly object _recordingGate = new( );
    private object? _recording;
    /// <summary>The command-list type this allocator serves.</summary>
    public QueueKind Kind { get; }
    internal CommandAllocator( ComOwner<ID3D12CommandAllocator> owner, QueueKind kind ) : base( owner ) { Native = owner; Kind = kind; }
    internal override ComReference Retain( ) => Native.Retain( );
    /// <summary>Reclaims command memory after all associated submissions complete and no list is recording.</summary>
    /// <remarks>Synchronize reset with submissions. Discarded closed recordings must be reset before reuse.</remarks>
    public void Reset( ) {
        lock ( _recordingGate ) {
            ObjectDisposedException.ThrowIf( IsDisposed, this );
            if ( _recording is not null ) throw new InvalidOperationException( "Close or dispose the command list recording with this allocator before resetting it." );
            if ( Volatile.Read( ref Pending ) != 0 ) throw new InvalidOperationException( "The allocator still has GPU work pending." );
            Results.Check( Native.Interface.Reset( ), "CommandAllocator.Reset" );
        }
    }
    internal void AcquireRecording( object token ) {
        lock ( _recordingGate ) {
            ObjectDisposedException.ThrowIf( IsDisposed, this );
            if ( _recording is not null ) throw new InvalidOperationException( "This allocator already has a recording command list. Close or dispose that list, or use a separate allocator." );
            _recording = token;
        }
    }
    internal void ReleaseRecording( object token ) {
        lock ( _recordingGate ) {
            if ( ReferenceEquals( _recording, token ) ) _recording = null;
        }
    }
}

/// <summary>A generated-COM command list. Recording is single-threaded per list; independent lists share no scratch state.</summary>
public sealed unsafe partial class GraphicsCommandList : GraphicsObject {
    internal readonly ComOwner<ID3D12GraphicsCommandList> Native;
    internal CommandAllocator Allocator;
    internal QueueKind Kind => Allocator.Kind;
    private Dictionary<object, ComReference> _retained = new( ReferenceEqualityComparer.Instance );
    private readonly Dictionary<GraphicsAllocation, IDisposable> _allocationRetained = new( ReferenceEqualityComparer.Instance );
    private readonly D3D12_RESOURCE_BARRIER[] _barrier = new D3D12_RESOURCE_BARRIER[1];
    private readonly float[] _color = new float[4];
    private int _state; // 0 recording, 1 closed, 2 submitted, 3 retired; reset before another submission.
    private readonly object _recordingToken;
    internal GraphicsCommandList( ComOwner<ID3D12GraphicsCommandList> owner, CommandAllocator allocator, object recordingToken ) : base( owner ) {
        Native = owner; Allocator = allocator; _recordingToken = recordingToken;
        DeviceIdentity = allocator.DeviceIdentity; Track( allocator );
    }
    internal override ComReference Retain( ) => Native.Retain( );
    private void Recording( ) {
        ObjectDisposedException.ThrowIf( IsDisposed, this );
        if ( _state != 0 ) throw new InvalidOperationException( "The command list is not recording." );
    }
    private void Track( GraphicsObject value ) { RequireSameDevice( value ); if ( !_retained.ContainsKey( value ) ) _retained.Add( value, value.Retain( ) ); }

    internal void RetainDependency( GraphicsObject value ) { Recording( ); Track( value ); }
    internal void RetainNative( object key, ComReference lease ) {
        Recording( ); if ( !_retained.TryAdd( key, lease ) ) lease.Dispose( );
    }

    /// <summary>Records native commands and retains the supplied DXSharp dependencies through GPU completion.</summary>
    /// <param name="record">A synchronous callback using this list's generated Direct3D 12 interface.</param>
    /// <param name="dependencies">Every DXSharp resource, descriptor heap, or pipeline referenced by the native commands.</param>
    /// <remarks>
    /// Call during recording. The callback must keep the command list open and
    /// preserve the allocator. It must retain external resources separately.
    /// Rebind pipeline, descriptor, and render-target state before later draws
    /// when the callback changes that state.
    /// </remarks>
    public void RecordNative( Action<ID3D12GraphicsCommandList> record, params GraphicsObject[] dependencies ) {
        ArgumentNullException.ThrowIfNull( record );
        ArgumentNullException.ThrowIfNull( dependencies );
        Recording( );
        foreach ( var dependency in dependencies ) Track( dependency );
        record( Native.Interface );
    }

    /// <summary>Closes the current recording.</summary>
    public void Close( ) {
        Recording( ); Results.Check( Native.Interface.Close( ), "CommandList.Close" );
        _state = 1; Allocator.ReleaseRecording( _recordingToken );
    }
    /// <summary>Starts a new recording after its previous submission completes. Reset the allocator separately.</summary>
    public void Reset( CommandAllocator allocator ) {
        RequireSameDevice( allocator );
        if ( _state == 2 ) throw new InvalidOperationException( "The command list still has GPU work pending." );
        if ( _state == 0 ) throw new InvalidOperationException( "Close the command list before resetting it." );
        if ( allocator.Kind != Kind ) throw new ArgumentException( "The allocator kind does not match the command list." );
        allocator.AcquireRecording( _recordingToken );
        try { Results.Check( Native.Interface.Reset( allocator.Native.Interface, null! ), "CommandList.Reset" ); }
        catch { allocator.ReleaseRecording( _recordingToken ); throw; }
        ReleaseRecording( ); Allocator = allocator; Track( allocator ); _state = 0;
    }
    /// <summary>Records a transition while retaining the native resource until submission retirement.</summary>
    public void Transition( GpuResource resource, ResourceState before, ResourceState after ) {
        Recording( ); Track( resource );
        using var lease = resource.Native.Borrow( );
        _barrier[0] = default;
        _barrier[0].Type = D3D12_RESOURCE_BARRIER_TYPE.D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
        _barrier[0].Anonymous.Transition = new( ) {
            pResource = (ID3D12Resource_unmanaged*)lease.Pointer,
            StateBefore = (D3D12_RESOURCE_STATES)before, StateAfter = (D3D12_RESOURCE_STATES)after, Subresource = uint.MaxValue
        };
        Native.Interface.ResourceBarrier( 1, _barrier );
    }
    /// <summary>Orders dependent UAV operations on a resource.</summary>
    public void UavBarrier( GpuResource resource ) {
        Recording( ); Track( resource ); using var lease = resource.Native.Borrow( );
        _barrier[0] = default; _barrier[0].Type = D3D12_RESOURCE_BARRIER_TYPE.D3D12_RESOURCE_BARRIER_TYPE_UAV;
        _barrier[0].Anonymous.UAV.pResource = (ID3D12Resource_unmanaged*)lease.Pointer;
        Native.Interface.ResourceBarrier( 1, _barrier );
    }
    /// <summary>Copies a bounded buffer region. Supply appropriate source/destination states.</summary>
    public void CopyBuffer( GpuResource source, GpuResource destination, ulong size, ulong sourceOffset = 0, ulong destinationOffset = 0 ) {
        Recording( ); source.ValidateRange( sourceOffset, size ); destination.ValidateRange( destinationOffset, size );
        Track( source ); Track( destination );
        Native.Interface.CopyBufferRegion( destination.Native.Interface, destinationOffset, source.Native.Interface, sourceOffset, size );
    }
    internal void CopyTextureFromUpload( GpuResource upload, GpuResource texture, D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint ) {
        Recording( );
        Track( upload );
        Track( texture );
        using var uploadLease = upload.Native.Borrow( );
        using var textureLease = texture.Native.Borrow( );
        D3D12_TEXTURE_COPY_LOCATION source = new( ) {
            pResource = (ID3D12Resource_unmanaged*)uploadLease.Pointer,
            Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT
        };
        source.Anonymous.PlacedFootprint = footprint;
        D3D12_TEXTURE_COPY_LOCATION target = new( ) {
            pResource = (ID3D12Resource_unmanaged*)textureLease.Pointer,
            Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX
        };
        Native.Interface.CopyTextureRegion( target, 0, 0, 0, source, null );
    }

    /// <summary>Binds t0 for a graphics pipeline created with a texture root signature.
    /// This replaces the current shader-visible CBV/SRV/UAV heap.</summary>
    public void SetGraphicsTexture( SampledTexture2D texture ) => SetGraphicsTexture( texture, 0 );

    /// <summary>Binds a sampled texture and replaces the current shader-visible CBV/SRV/UAV heap.</summary>
    /// <param name="texture">The texture uploaded on this device.</param>
    /// <param name="parameterIndex">The root signature's texture table index.</param>
    public void SetGraphicsTexture( SampledTexture2D texture, uint parameterIndex ) {
        ArgumentNullException.ThrowIfNull( texture );
        RequireDirectRecording( );
        Track( texture.Resource );
        Track( texture.Heap );
        if ( texture.View is not null ) RetainAllocation( texture.View );
        Native.Interface.SetDescriptorHeaps( 1, [texture.Heap.Native.Interface] );
        Native.Interface.SetGraphicsRootDescriptorTable( parameterIndex, texture.View?.GetGpuHandle( ) ?? texture.Heap.Native.Interface.GetGPUDescriptorHandleForHeapStart( ) );
    }

    /// <summary>Sets a viewport and scissor rectangle.</summary>
    public void SetViewport( uint width, uint height ) {
        Recording( ); if ( width == 0 || height == 0 ) throw new ArgumentOutOfRangeException( nameof(width) );
        D3D12_VIEWPORT viewport = new( ) { Width = width, Height = height, MaxDepth = 1 };
        RECT scissor = new( ) { right = checked((int)width), bottom = checked((int)height) };
        Native.Interface.RSSetViewports( 1, &viewport ); Native.Interface.RSSetScissorRects( 1, &scissor );
    }
    /// <summary>Clears a render target.</summary>
    public void Clear( RenderTargetView target, float red, float green, float blue, float alpha = 1 ) {
        Recording( ); Track( target.Heap ); Track( target.Resource );
        _color[0] = red; _color[1] = green; _color[2] = blue; _color[3] = alpha;
        Native.Interface.ClearRenderTargetView( target.Handle, _color, 0, null );
    }
    /// <summary>Binds a render target.</summary>
    public void SetRenderTarget( RenderTargetView target ) => SetRenderTargets( [target] );

    /// <summary>Binds color and depth-stencil targets, optionally clearing depth to 1.</summary>
    public void SetRenderTarget( RenderTargetView target, DepthTarget depth, bool clearDepth = false ) {
        ArgumentNullException.ThrowIfNull( depth );
        SetRenderTargets( [target], depth );
        if ( clearDepth ) ClearDepthStencil( depth );
    }

    /// <summary>Binds up to eight color targets and an optional depth-stencil target.</summary>
    /// <param name="targets">Color descriptors from this device. An empty span enables depth-only rendering.</param>
    /// <param name="depth">An optional target in the depth-write state.</param>
    /// <remarks>The command list retains the resources and descriptor heaps through GPU completion.</remarks>
    public void SetRenderTargets( ReadOnlySpan<RenderTargetView> targets, DepthTarget? depth = null ) {
        Recording( );
        if ( targets.Length > 8 ) throw new ArgumentOutOfRangeException( nameof(targets) );
        Span<D3D12_CPU_DESCRIPTOR_HANDLE> handles = stackalloc D3D12_CPU_DESCRIPTOR_HANDLE[targets.Length];
        for ( int i = 0; i < targets.Length; ++i ) {
            Track( targets[i].Heap );
            Track( targets[i].Resource );
            handles[i] = targets[i].Handle;
        }

        D3D12_CPU_DESCRIPTOR_HANDLE depthHandle = default;
        if ( depth is not null ) {
            Track( depth.Heap );
            Track( depth.Resource );
            depthHandle = depth.Heap.CpuHandle( 0 );
        }
        fixed ( D3D12_CPU_DESCRIPTOR_HANDLE* pointer = handles )
            Native.Interface.OMSetRenderTargets( (uint)handles.Length, pointer, false, depth is null ? null : &depthHandle );
    }

    /// <summary>Clears selected components of a depth-stencil target.</summary>
    /// <param name="target">A target from this device in the depth-write state.</param>
    /// <param name="components">Depth, stencil, or both. Stencil requires a stencil-capable format.</param>
    /// <param name="depth">Depth clear value between 0 and 1 when clearing depth.</param>
    /// <param name="stencil">Eight-bit stencil clear value when clearing stencil.</param>
    public void ClearDepthStencil( DepthTarget target, DepthStencilClear components = DepthStencilClear.Depth,
        float depth = 1, byte stencil = 0 ) {
        ArgumentNullException.ThrowIfNull( target );
        Recording( );
        if ( components == 0 || (components & ~DepthStencilClear.DepthAndStencil) != 0 )
            throw new ArgumentOutOfRangeException( nameof(components) );
        if ( (components & DepthStencilClear.Stencil) != 0 && !target.HasStencil )
            throw new ArgumentException( "The target has no stencil component.", nameof(components) );
        if ( (components & DepthStencilClear.Depth) != 0 && (!float.IsFinite( depth ) || depth < 0 || depth > 1) )
            throw new ArgumentOutOfRangeException( nameof(depth) );
        Track( target.Heap );
        Track( target.Resource );
        Native.Interface.ClearDepthStencilView( target.Heap.CpuHandle( 0 ), (D3D12_CLEAR_FLAGS)components, depth, stencil, 0, null );
    }

    /// <summary>Sets the stencil reference used by the current graphics pipeline.</summary>
    public void SetStencilReference( byte reference ) {
        Recording( );
        Native.Interface.OMSetStencilRef( reference );
    }

    /// <summary>Copies inline values to b0 for a graphics pipeline with a graphics constants root signature.</summary>
    public void SetGraphicsConstants( ReadOnlySpan<uint> values ) => SetGraphicsConstants( values, 0 );

    /// <summary>Copies inline values to a DWORD offset within the b0 root constant parameter.</summary>
    /// <param name="values">The constants to copy.</param>
    /// <param name="destinationOffset">The first DWORD to write. The current signature must declare the complete range.</param>
    public void SetGraphicsConstants( ReadOnlySpan<uint> values, uint destinationOffset ) {
        Recording( );
        if ( destinationOffset >= 64 ) throw new ArgumentOutOfRangeException( nameof(destinationOffset) );
        if ( values.Length == 0 || (uint)values.Length > 64 - destinationOffset ) throw new ArgumentOutOfRangeException( nameof(values) );
        fixed ( uint* pointer = values )
            Native.Interface.SetGraphicsRoot32BitConstants( 0, (uint)values.Length, pointer, destinationOffset );
    }

    /// <summary>Binds a 256-byte-aligned root constant-buffer view and retains its backing resource. The shader controls the interpreted layout.</summary>
    public void SetGraphicsConstantBuffer(uint parameterIndex, GpuResource buffer, ulong byteOffset = 0) {
        RequireDirectRecording(); RequireSameDevice(buffer);
        if (buffer.Memory == BufferMemory.Readback || byteOffset % 256 != 0) throw new ArgumentException("Use GPU-readable constant storage with a 256-byte-aligned offset.", nameof(byteOffset));
        buffer.ValidateRange(byteOffset, 256); Track(buffer);
        Native.Interface.SetGraphicsRootConstantBufferView(parameterIndex, checked(buffer.GpuAddress + byteOffset));
    }

    /// <summary>Binds a structured or raw buffer to t0 for a graphics buffer root signature.</summary>
    public void SetGraphicsShaderBuffer( GpuResource buffer ) => SetGraphicsShaderBuffer( 1, buffer );

    /// <summary>Binds a buffer SRV at an explicit graphics root parameter and aligned byte offset, retaining its resource through retirement.</summary>
    public void SetGraphicsShaderBuffer( uint parameterIndex, GpuResource buffer, ulong byteOffset = 0 ) {
        Recording( );
        if ( buffer.SizeInBytes == 0 || buffer.Memory == BufferMemory.Readback )
            throw new ArgumentException( "A shader-readable buffer is required.", nameof(buffer) );
        Track( buffer );
        buffer.ValidateRange( byteOffset, 1 );
        if (byteOffset % 16 != 0) throw new ArgumentException("Buffer SRV offset must be 16-byte aligned.", nameof(byteOffset));
        Native.Interface.SetGraphicsRootShaderResourceView( parameterIndex, checked(buffer.GpuAddress + byteOffset) );
    }

    /// <summary>Binds a graphics root signature and pipeline.</summary>
    public void SetGraphicsPipeline( PipelineState pipeline ) {
        Recording( ); if ( pipeline.IsCompute ) throw new ArgumentException( "A graphics pipeline is required." );
        Track( pipeline );
        if ( !_retained.ContainsKey( pipeline.RootNative ) ) _retained.Add( pipeline.RootNative, pipeline.RootNative.Retain( ) );
        Native.Interface.SetPipelineState( pipeline.Native.Interface );
        Native.Interface.SetGraphicsRootSignature( pipeline.RootNative.Interface );
        Native.Interface.IASetPrimitiveTopology( D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST );
    }
    /// <summary>Binds a compute root signature and pipeline.</summary>
    public void SetComputePipeline( PipelineState pipeline ) {
        Recording( ); if ( !pipeline.IsCompute ) throw new ArgumentException( "A compute pipeline is required." );
        Track( pipeline );
        if ( !_retained.ContainsKey( pipeline.RootNative ) ) _retained.Add( pipeline.RootNative, pipeline.RootNative.Retain( ) );
        Native.Interface.SetPipelineState( pipeline.Native.Interface );
        Native.Interface.SetComputeRootSignature( pipeline.RootNative.Interface );
    }
    /// <summary>Binds a buffer to a compute root UAV.</summary>
    public void SetComputeBuffer( uint parameterIndex, GpuResource buffer ) {
        Recording( ); Track( buffer ); Native.Interface.SetComputeRootUnorderedAccessView( parameterIndex, buffer.GpuAddress );
    }
    /// <summary>Binds a buffer to a compute root shader resource view.</summary>
    public void SetComputeShaderBuffer( uint parameterIndex, GpuResource buffer, ulong byteOffset = 0 ) {
        Recording( ); ArgumentNullException.ThrowIfNull( buffer );
        if ( byteOffset >= buffer.SizeInBytes || (byteOffset & 3) != 0 ) throw new ArgumentOutOfRangeException( nameof(byteOffset) );
        Track( buffer ); Native.Interface.SetComputeRootShaderResourceView( parameterIndex, checked(buffer.GpuAddress + byteOffset) );
    }
    /// <summary>Binds a 256-byte-aligned compute root constant buffer address.</summary>
    public void SetComputeConstantBuffer( uint parameterIndex, GpuResource buffer, ulong byteOffset = 0 ) {
        Recording( ); ArgumentNullException.ThrowIfNull( buffer );
        if ( byteOffset >= buffer.SizeInBytes || (byteOffset & 255) != 0 ) throw new ArgumentOutOfRangeException( nameof(byteOffset) );
        Track( buffer ); Native.Interface.SetComputeRootConstantBufferView( parameterIndex, checked(buffer.GpuAddress + byteOffset) );
    }
    /// <summary>Copies inline values to the specified compute root constant parameter.</summary>
    public void SetComputeConstants( uint parameterIndex, ReadOnlySpan<uint> values ) {
        Recording( );
        if ( values.Length is 0 or > 64 ) throw new ArgumentOutOfRangeException( nameof(values) );
        fixed ( uint* pointer = values )
            Native.Interface.SetComputeRoot32BitConstants( parameterIndex, (uint)values.Length, pointer, 0 );
    }

    /// <summary>Draws a triangle-list vertex sequence.</summary>
    public void Draw( uint vertexCount, uint instanceCount = 1 ) { Recording( ); Native.Interface.DrawInstanced( vertexCount, instanceCount, 0, 0 ); }
    /// <summary>Records a compute dispatch.</summary>
    public void Dispatch( uint x, uint y = 1, uint z = 1 ) {
        Recording( ); if ( x is 0 or > 65_535 ) throw new ArgumentOutOfRangeException( nameof(x) );
        if ( y is 0 or > 65_535 ) throw new ArgumentOutOfRangeException( nameof(y) );
        if ( z is 0 or > 65_535 ) throw new ArgumentOutOfRangeException( nameof(z) );
        Native.Interface.Dispatch( x, y, z );
    }

    internal List<IDisposable> Submit( ) {
        if ( _state != 1 ) throw new InvalidOperationException( "Close a fresh recording before submission. Reset a retired list before submitting it again." );
        Track( this ); _state = 2; Interlocked.Increment( ref Allocator.Pending );
        var result = _retained.Values.Cast<IDisposable>( ).Concat( _allocationRetained.Values ).ToList( );
        _retained.Clear( ); _allocationRetained.Clear( ); return result;
    }
    internal void Retired( ) { _state = 3; Interlocked.Decrement( ref Allocator.Pending ); }
    private void ReleaseRecording( ) {
        foreach ( var lease in _retained.Values ) lease.Dispose( ); _retained.Clear( );
        foreach ( var lease in _allocationRetained.Values ) lease.Dispose( ); _allocationRetained.Clear( );
    }
    /// <inheritdoc />
    public override void Dispose( ) {
        try { base.Dispose( ); }
        finally {
            ReleaseRecording( );
            if ( _state == 0 ) Allocator.ReleaseRecording( _recordingToken );
        }
    }
}

/// <summary>A queue whose submissions retain native resources through fence completion. Dispose to drain pending work.</summary>
public sealed class CommandQueue : GraphicsObject {
    internal readonly ComOwner<ID3D12CommandQueue> Native;
    private readonly ComOwner<ID3D12Fence> _fence;
    private readonly ComOwner<ID3D12Device> _device;
    private readonly AutoResetEvent _event = new( false );
    private readonly object _gate = new( );
    private readonly List<Pending> _pending = new( );
    private readonly ID3D12CommandList[] _execute = new ID3D12CommandList[1];
    private ulong _nextValue;
    /// <summary>The work type of this queue.</summary>
    public QueueKind Kind { get; }
    internal CommandQueue( ComOwner<ID3D12CommandQueue> owner, ComOwner<ID3D12Fence> fence, GraphicsDevice device, QueueKind kind ) : base( owner ) {
        Native = owner; _fence = fence; _device = device.Native.Clone( ); Kind = kind;
    }
    internal override ComReference Retain( ) => Native.Retain( );
    /// <summary>Submits a fresh closed recording once and returns its monotonic completion value. Reset after retirement before resubmitting.</summary>
    public ulong Submit( GraphicsCommandList commands ) {
        RequireSameDevice( commands );
        if ( commands.Kind != Kind ) throw new ArgumentException( "The command-list kind does not match this queue." );
        lock ( _gate ) {
            _ = Native.Interface;
            ulong value = checked(_nextValue + 1);
            var native = commands.Native.Interface;
            var pending = new Pending( value, commands, commands.Submit( ) );
            _pending.Add( pending ); _nextValue = value; SubmissionRoots.Add( this );
            _execute[0] = native;
            try {
                Native.Interface.ExecuteCommandLists( 1, _execute );
                int result = Native.Interface.Signal( _fence.Interface, value );
                pending.SignalFailure = result;
                Results.Check( result, "CommandQueue.Signal" );
            } finally { _execute[0] = null!; }
            return value;
        }
    }
    /// <summary>Enqueues a GPU-side wait for a previously submitted value on another queue and signals a new local completion value.</summary>
    /// <remarks>Does not wait on the CPU for the producer. Establish resource states before and after the handoff.
    /// The producer fence is retained through the local completion marker. Both queues must belong to the same device.</remarks>
    public ulong WaitGpu( CommandQueue producer, ulong value ) {
        RequireSameDevice( producer );
        if ( ReferenceEquals( this, producer ) ) throw new ArgumentException( "Use queue order for work on the same queue.", nameof(producer) );
        // Take a fence lease without holding the consumer lock: opposite-direction handoffs
        // on independent threads must never acquire both queue locks in reverse order.
        var dependency = producer.RetainSubmittedFence( value );
        bool tracked = false;
        try {
            lock ( _gate ) {
                _ = Native.Interface;
                ulong localValue = checked(_nextValue + 1);
                var pending = new Pending( localValue, null, [dependency] );
                _pending.Add( pending ); tracked = true; _nextValue = localValue; SubmissionRoots.Add( this );
                int result = Native.Interface.Wait( dependency.Interface, value );
                pending.SignalFailure = result;
                Results.Check( result, "CommandQueue.Wait(GPU dependency)" );
                result = Native.Interface.Signal( _fence.Interface, localValue );
                pending.SignalFailure = result;
                Results.Check( result, "CommandQueue.Signal(GPU dependency)" );
                return localValue;
            }
        } finally { if ( !tracked ) dependency.Dispose( ); }
    }

    ComOwner<ID3D12Fence> RetainSubmittedFence( ulong value ) {
        lock ( _gate ) {
            ObjectDisposedException.ThrowIf( IsDisposed, this );
            if ( value == 0 || value > _nextValue ) throw new ArgumentOutOfRangeException( nameof(value) );
            Pending? failed = _pending.Find( x => x.Value <= value && x.SignalFailure < 0 );
            if ( failed is not null ) throw new GraphicsException( "CommandQueue dependency submission", failed.SignalFailure );
            return _fence.Clone( );
        }
    }

    /// <summary>Polls a submitted fence without waiting for the GPU or a busy queue. Completed submissions release their retained resources.</summary>
    public bool TryWait( ulong value ) {
        if ( !Monitor.TryEnter( _gate ) ) return false;
        try {
            ObjectDisposedException.ThrowIf( IsDisposed, this );
            if ( value > _nextValue ) throw new ArgumentOutOfRangeException( nameof(value) );
            foreach ( var pending in _pending )
                if ( pending.Value <= value && pending.SignalFailure < 0 ) throw new GraphicsException( "CommandQueue.Signal", pending.SignalFailure );
            ulong completed = _fence.Interface.GetCompletedValue( );
            if ( completed == ulong.MaxValue ) throw new GraphicsException( "Fence/device removed", _device.Interface.GetDeviceRemovedReason( ).Value );
            RetireThrough( completed ); return completed >= value;
        } finally { Monitor.Exit( _gate ); }
    }
    /// <summary>Waits for a submitted value. A timeout retains pending resources and prevents premature reuse.</summary>
    public void Wait( ulong value, TimeSpan? timeout = null ) {
        lock ( _gate ) {
            if ( value > _nextValue ) throw new ArgumentOutOfRangeException( nameof(value) );
            Pending? failed = _pending.Find( x => x.Value <= value && x.SignalFailure < 0 );
            if ( failed is not null ) throw new GraphicsException( "CommandQueue.Signal", failed.SignalFailure );
            TimeSpan duration = timeout ?? TimeSpan.FromSeconds( 30 );
            if ( duration < TimeSpan.Zero || duration.TotalMilliseconds > int.MaxValue ) throw new ArgumentOutOfRangeException( nameof(timeout) );
            long started = Environment.TickCount64;
            ulong completed = _fence.Interface.GetCompletedValue( );
            if ( completed < value ) Results.Check( _fence.Interface.SetEventOnCompletion( value,
                new HANDLE( _event.SafeWaitHandle.DangerousGetHandle( ) ) ), "Fence.SetEventOnCompletion" );
            while ( completed < value ) {
                double remaining = duration.TotalMilliseconds - (Environment.TickCount64 - started);
                bool signaled = remaining > 0 && _event.WaitOne( TimeSpan.FromMilliseconds( remaining ) );
                // A previous wait can signal this event, or completion can race a timed-out wait.
                completed = _fence.Interface.GetCompletedValue( );
                if ( !signaled && completed < value )
                    throw new TimeoutException( $"GPU fence {value} did not complete (last completed: {completed}); submission resources are still retained." );
            }
            if ( completed == ulong.MaxValue ) throw new GraphicsException( "Fence/device removed", _device.Interface.GetDeviceRemovedReason( ).Value );
            RetireThrough( completed );
        }
    }
    /// <summary>Signals a fresh fence and waits for earlier queue work, including swap-chain presents.</summary>
    public void WaitIdle( ) {
        lock ( _gate ) {
            ulong value = checked(_nextValue + 1);
            Results.Check( Native.Interface.Signal( _fence.Interface, value ), "CommandQueue.Signal(idle)" );
            _nextValue = value;
            Wait( value );
        }
    }
    private void PollCompletion( ) {
        if ( !Monitor.TryEnter( _gate ) ) return;
        try {
            if ( !IsDisposed ) RetireThrough( _fence.Interface.GetCompletedValue( ) );
        } finally { Monitor.Exit( _gate ); }
    }
    private void RetireThrough( ulong completed ) {
        while ( _pending.Count > 0 && _pending[0].Value <= completed ) {
            var item = _pending[0]; _pending.RemoveAt( 0 );
            item.Commands?.Retired( ); foreach ( var lease in item.References ) lease.Dispose( );
        }
        if ( _pending.Count == 0 ) SubmissionRoots.Remove( this );
    }
    /// <inheritdoc />
    public override void Dispose( ) {
        lock ( _gate ) {
            if ( IsDisposed ) return;
            try { WaitIdle( ); }
            catch ( GraphicsException ) when ( _device.Interface.GetDeviceRemovedReason( ).Value < 0 ) { RetireThrough( ulong.MaxValue ); }
            _event.Dispose( ); _fence.Dispose( ); _device.Dispose( ); base.Dispose( );
        }
    }
    // Pending GPU work is an external root. Collection of a forgotten queue must not
    // finalize the resources the GPU is still using. Polling never waits on a busy queue.
    private static class SubmissionRoots {
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<CommandQueue, byte> Queues = new( );
        private static readonly Timer Poller = new( _ => {
            foreach ( var queue in Queues.Keys ) {
                try { queue.PollCompletion( ); }
                catch ( Exception error ) { System.Diagnostics.Debug.WriteLine( $"DXSharp retirement retained a queue after: {error}" ); }
            }
        }, null, 100, 100 );
        internal static void Add( CommandQueue queue ) { Queues.TryAdd( queue, 0 ); GC.KeepAlive( Poller ); }
        internal static void Remove( CommandQueue queue ) => Queues.TryRemove( queue, out _ );
    }
    private sealed class Pending( ulong value, GraphicsCommandList? commands, List<IDisposable> references ) {
        internal readonly ulong Value = value;
        internal readonly GraphicsCommandList? Commands = commands;
        internal readonly List<IDisposable> References = references;
        internal int SignalFailure;
    }
}
