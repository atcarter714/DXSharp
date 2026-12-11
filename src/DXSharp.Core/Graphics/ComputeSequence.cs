namespace DXSharp.Graphics;

/// <summary>Root descriptor type used by a compute kernel.</summary>
public enum ComputeBufferKind {
    /// <summary>Root unordered-access view.</summary>
    UnorderedAccess,
    /// <summary>Root shader-resource view.</summary>
    ShaderResource,
    /// <summary>Root constant-buffer view.</summary>
    ConstantBuffer
}

/// <summary>Explicit root-buffer binding. Access describes whether a UAV may be written by the shader.</summary>
public readonly record struct ComputeBufferBinding( uint Parameter, GpuResource Buffer, ComputeBufferKind Kind, bool Writes = false, ulong Offset = 0 );

/// <summary>Resource-identity-based compute recording with explicit root descriptors and UAV ordering.</summary>
/// <remarks>Resource states and aliasing remain caller responsibilities. Use one recorder per ordered sequence.
/// Calls must accurately declare all UAV writes. External commands that access these resources require explicit barriers.
/// Root descriptor layout and buffer bounds must agree with the shader.</remarks>
public sealed class ComputeSequence {
    private readonly GraphicsCommandList _commands;
    private readonly Dictionary<GpuResource,bool> _pending = new( ReferenceEqualityComparer.Instance );

    /// <summary>Creates an ordered recorder for an open command list.</summary>
    public ComputeSequence( GraphicsCommandList commands ) => _commands = commands ?? throw new ArgumentNullException( nameof(commands) );

    /// <summary>Records a dispatch with explicitly numbered root descriptors and optional inline constants.</summary>
    public void Dispatch( PipelineState pipeline, DispatchGrid grid, ReadOnlySpan<ComputeBufferBinding> bindings,
        uint constantsParameter = 0, ReadOnlySpan<uint> constants = default ) {
        ArgumentNullException.ThrowIfNull( pipeline );
        if ( !pipeline.IsCompute ) throw new ArgumentException( "Compute pipeline required.", nameof(pipeline) );
        grid.Validate( );
        if ( constants.Length > 64 ) throw new ArgumentOutOfRangeException( nameof(constants) );
        for ( int i = 0; i < bindings.Length; ++i ) {
            var b = bindings[i];
            ArgumentNullException.ThrowIfNull( b.Buffer );
            if ( b.Kind is not (ComputeBufferKind.UnorderedAccess or ComputeBufferKind.ShaderResource or ComputeBufferKind.ConstantBuffer) )
                throw new ArgumentOutOfRangeException( nameof(bindings) );
            if ( b.Writes && b.Kind != ComputeBufferKind.UnorderedAccess )
                throw new ArgumentException( "Only UAV bindings may declare writes.", nameof(bindings) );
            if ( b.Offset >= b.Buffer.SizeInBytes || (b.Offset & (b.Kind == ComputeBufferKind.ConstantBuffer ? 255UL : 3UL)) != 0 )
                throw new ArgumentException( "Invalid root descriptor offset.", nameof(bindings) );
            if ( b.Kind == ComputeBufferKind.UnorderedAccess && (!b.Buffer.SupportsUnorderedAccess || b.Offset != 0) )
                throw new ArgumentException( "Root UAV requires a UAV-capable buffer and zero offset.", nameof(bindings) );
            if ( !constants.IsEmpty && b.Parameter == constantsParameter )
                throw new ArgumentException( "Root parameter is also used by constants.", nameof(bindings) );
            for ( int j = 0; j < i; ++j ) {
                if ( bindings[j].Parameter == b.Parameter ) throw new ArgumentException( "Duplicate root parameter.", nameof(bindings) );
                if ( ReferenceEquals(bindings[j].Buffer,b.Buffer) && bindings[j].Kind != b.Kind &&
                     (bindings[j].Kind == ComputeBufferKind.UnorderedAccess || b.Kind == ComputeBufferKind.UnorderedAccess) )
                    throw new ArgumentException( "Cannot bind one buffer as both UAV and read-only root descriptor.", nameof(bindings) );
            }
        }
        foreach ( var b in bindings ) {
            if ( b.Kind != ComputeBufferKind.UnorderedAccess ) continue;
            if ( _pending.TryGetValue( b.Buffer, out bool wrote ) && (wrote || b.Writes) ) {
                _commands.UavBarrier( b.Buffer );
                _pending.Remove( b.Buffer );
            }
        }
        _commands.SetComputePipeline( pipeline );
        foreach ( var b in bindings ) {
            switch ( b.Kind ) {
                case ComputeBufferKind.UnorderedAccess: _commands.SetComputeBuffer( b.Parameter, b.Buffer ); break;
                case ComputeBufferKind.ShaderResource: _commands.SetComputeShaderBuffer( b.Parameter, b.Buffer, b.Offset ); break;
                case ComputeBufferKind.ConstantBuffer: _commands.SetComputeConstantBuffer( b.Parameter, b.Buffer, b.Offset ); break;
            }
        }
        if ( !constants.IsEmpty ) _commands.SetComputeConstants( constantsParameter, constants );
        _commands.Dispatch( grid.X, grid.Y, grid.Z );
        foreach ( var b in bindings ) {
            if ( b.Kind != ComputeBufferKind.UnorderedAccess ) continue;
            _pending[b.Buffer] = b.Writes || (_pending.TryGetValue( b.Buffer, out bool wrote ) && wrote);
        }
    }

    /// <summary>Records a caller-specified resource transition and clears prior UAV access history for that resource.</summary>
    public void Transition( GpuResource resource, ResourceState before, ResourceState after ) {
        ArgumentNullException.ThrowIfNull( resource );
        if ( before == after ) return;
        _commands.Transition( resource, before, after );
        _pending.Remove( resource );
    }
}
