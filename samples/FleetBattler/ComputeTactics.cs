using DXSharp.Graphics;
using DXSharp.Shaders;

namespace FleetBattler;

// Solves the AI's tactical picture on the GPU (see TacticalPicture). The simulation submits a sample; the next frame
// uploads it, runs Shaders/Tactics.hlsl and copies the readings into that frame slot's readback buffer, and when the frame
// loop comes back to the slot the readings are copied into the sample. When the simulation needs a sample before
// its readback is ready, the CPU solves it with the same result, so frame rate never changes the game.
//
// Submit, Claim and Record all run on the frame loop's thread, the one that steps the simulation.
internal sealed class ComputeTactics : ITacticalSolver, IDisposable {
    internal const int MaxContacts = 16_384, MaxProbes = 1_024;
    private const int ContactBytes = 16, ReadingBytes = 32;
    private const uint GroupSize = 64;
    private readonly PipelineState? _forces;
    private readonly GpuResource? _contacts, _probes, _readings;
    private readonly GpuResource[] _buffers;
    private readonly GpuResource?[] _uploads, _readbacks;
    private readonly (TacticalRequest? Request, int Generation)[] _inFlight;
    private TacticalRequest? _queued;

    internal ComputeTactics( GraphicsDevice device, ShaderCompiler compiler, int frameSlots = 2 ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero( frameSlots );
        _uploads = new GpuResource?[frameSlots];
        _readbacks = new GpuResource?[frameSlots];
        _inFlight = new (TacticalRequest?, int)[frameSlots];
        try {
            string source = File.ReadAllText( Path.Combine( AppContext.BaseDirectory, "Shaders", "Tactics.hlsl" ) );
            using var root = device.CreateRootSignature( 3, 4 );
            _forces = device.CreateComputePipeline( root, compiler.Compile( source, "Forces", "cs_6_0" ) );
            _contacts = device.CreateBuffer( MaxContacts * ContactBytes, unorderedAccess: true );
            _probes = device.CreateBuffer( MaxProbes * ContactBytes, unorderedAccess: true );
            _readings = device.CreateBuffer( MaxProbes * ReadingBytes, unorderedAccess: true );
            for ( int slot = 0; slot < frameSlots; ++slot ) {
                _uploads[slot] = device.CreateBuffer( (MaxContacts + MaxProbes) * ContactBytes, BufferMemory.Upload );
                _readbacks[slot] = device.CreateBuffer( MaxProbes * ReadingBytes, BufferMemory.Readback );
            }
            _buffers = [_contacts, _probes, _readings];
        } catch {
            Dispose( );
            throw;
        }
    }

    // Samples solved here so far, for the frame counter and tests.
    internal int Solved { get; private set; }

    public void Submit( TacticalRequest request ) {
        if ( request.ContactCount > MaxContacts || request.ProbeCount > MaxProbes ) return;
        _queued = request;
    }

    public bool Claim( TacticalRequest request ) {
        if ( request.Solved ) return true;
        // Too late: forget it. A readback still on its way is ignored when it lands, because the request will have moved on
        // to a new generation or been marked solved by the CPU.
        if ( ReferenceEquals( _queued, request ) ) _queued = null;
        for ( int slot = 0; slot < _inFlight.Length; ++slot )
            if ( ReferenceEquals( _inFlight[slot].Request, request ) ) _inFlight[slot] = default;
        return false;
    }

    // Records this frame's work. The frame loop only reuses a slot once the GPU has finished that slot's last frame, so the
    // slot's readback holds the readings recorded then.
    internal void Record( GraphicsCommandList commands, int slot ) {
        var (done, generation) = _inFlight[slot];
        _inFlight[slot] = default;
        if ( done is not null && done.Generation == generation && !done.Solved ) {
            _readbacks[slot]!.Read<ForceReading>( done.Readings.AsSpan( 0, done.ProbeCount ) );
            done.Solved = true;
            ++Solved;
        }
        if ( _queued is not { } request ) return;
        _queued = null;
        if ( request.ProbeCount == 0 ) {
            request.Solved = true;
            return;
        }

        var upload = _uploads[slot]!;
        upload.Write( request.ContactSpan );
        upload.Write( request.ProbeSpan, MaxContacts * ContactBytes );
        commands.Transition( _contacts!, ResourceState.Common, ResourceState.CopyDestination );
        commands.Transition( _probes!, ResourceState.Common, ResourceState.CopyDestination );
        if ( request.ContactCount > 0 ) commands.CopyBuffer( upload, _contacts!, (ulong)request.ContactCount * ContactBytes );
        commands.CopyBuffer( upload, _probes!, (ulong)request.ProbeCount * ContactBytes, sourceOffset: MaxContacts * ContactBytes );
        commands.Transition( _contacts!, ResourceState.CopyDestination, ResourceState.UnorderedAccess );
        commands.Transition( _probes!, ResourceState.CopyDestination, ResourceState.UnorderedAccess );
        commands.Transition( _readings!, ResourceState.Common, ResourceState.UnorderedAccess );
        var jobs = new ComputeJobBatch( commands, _buffers );
        ReadOnlySpan<uint> counts = [(uint)request.ContactCount, (uint)request.ProbeCount, 0, 0];
        jobs.DispatchGroups( _forces!, DispatchGrid.ForElements( (uint)request.ProbeCount, 1, 1, GroupSize ),
            readSlots: 0b011, writeSlots: 0b100, counts );
        commands.Transition( _readings!, ResourceState.UnorderedAccess, ResourceState.CopySource );
        commands.CopyBuffer( _readings!, _readbacks[slot]!, (ulong)request.ProbeCount * ReadingBytes );
        commands.Transition( _readings!, ResourceState.CopySource, ResourceState.Common );
        commands.Transition( _contacts!, ResourceState.UnorderedAccess, ResourceState.Common );
        commands.Transition( _probes!, ResourceState.UnorderedAccess, ResourceState.Common );
        _inFlight[slot] = (request, request.Generation);
    }

    public void Dispose( ) {
        foreach ( var buffer in _readbacks ) buffer?.Dispose( );
        foreach ( var buffer in _uploads ) buffer?.Dispose( );
        _readings?.Dispose( );
        _probes?.Dispose( );
        _contacts?.Dispose( );
        _forces?.Dispose( );
    }
}
