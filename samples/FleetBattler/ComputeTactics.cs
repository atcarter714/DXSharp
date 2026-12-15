using DXSharp.Framework.Rendering;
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
    readonly CompiledRenderGraph<TacticalFrame> _graph;
    readonly RenderBindings[] _bindings;
    private readonly (TacticalRequest? Request, int Generation)[] _inFlight;
    private TacticalRequest? _queued;

    readonly record struct TacticalFrame( GraphicsCommandList Commands, TacticalRequest Request, GpuResource Upload, GpuResource Readback );

    internal ComputeTactics( GraphicsDevice device, ShaderCompiler compiler, int frameSlots = 2 ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero( frameSlots );
        _uploads = new GpuResource?[frameSlots];
        _readbacks = new GpuResource?[frameSlots];
        _inFlight = new (TacticalRequest?, int)[frameSlots];
        _bindings = new RenderBindings[frameSlots];
        try {
            string source = File.ReadAllText( Path.Combine( AppContext.BaseDirectory, "Shaders", "Tactics.hlsl" ) );
            using var root = device.CreateRootSignature( 3, 4 );
            _forces = device.CreateComputePipeline( root, compiler.Compile( source, "Forces", "cs_6_0" ) );
            _contacts = device.CreateBuffer( MaxContacts * ContactBytes, unorderedAccess: true );
            _probes = device.CreateBuffer( MaxProbes * ContactBytes, unorderedAccess: true );
            _readings = device.CreateBuffer( MaxProbes * ReadingBytes, unorderedAccess: true );
            _buffers = [_contacts, _probes, _readings];

            var graph = new RenderGraph<TacticalFrame>( );
            graph.Import( _contacts, ResourceState.Common, ResourceState.Common )
                .Import( _probes, ResourceState.Common, ResourceState.Common )
                .Import( _readings, ResourceState.Common, ResourceState.Common );
            var upload = graph.Import( "Tactical.Upload", ResourceState.GenericRead, ResourceState.GenericRead );
            var readback = graph.Import( "Tactical.Readback", ResourceState.CopyDestination, ResourceState.CopyDestination );
            graph.AddPass( "Tactical.Upload", RecordUpload ).Read( upload, ResourceState.GenericRead )
                .Write( _contacts, ResourceState.CopyDestination ).Write( _probes, ResourceState.CopyDestination );
            graph.AddPass( "Tactical.Solve", RecordSolve ).Read( _contacts, ResourceState.UnorderedAccess )
                .Read( _probes, ResourceState.UnorderedAccess ).Write( _readings, ResourceState.UnorderedAccess );
            graph.AddPass( "Tactical.Readback", RecordReadback ).Read( _readings, ResourceState.CopySource )
                .Write( readback, ResourceState.CopyDestination );
            _graph = graph.Compile( );
            for ( int slot = 0; slot < frameSlots; ++slot ) {
                var uploadBuffer = _uploads[slot] = device.CreateBuffer( (MaxContacts + MaxProbes) * ContactBytes, BufferMemory.Upload );
                var readbackBuffer = _readbacks[slot] = device.CreateBuffer( MaxProbes * ReadingBytes, BufferMemory.Readback );
                var bindings = _bindings[slot] = new RenderBindings( );
                bindings.Set( upload, uploadBuffer );
                bindings.Set( readback, readbackBuffer );
            }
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
        _graph.Execute( commands, new( commands, request, upload, _readbacks[slot]! ), _bindings[slot] );
        _inFlight[slot] = (request, request.Generation);
    }

    void RecordUpload( TacticalFrame frame ) {
        if ( frame.Request.ContactCount > 0 )
            frame.Commands.CopyBuffer( frame.Upload, _contacts!, (ulong)frame.Request.ContactCount * ContactBytes );
        frame.Commands.CopyBuffer( frame.Upload, _probes!, (ulong)frame.Request.ProbeCount * ContactBytes,
            sourceOffset: MaxContacts * ContactBytes );
    }

    void RecordSolve( TacticalFrame frame ) {
        var jobs = new ComputeJobBatch( frame.Commands, _buffers );
        ReadOnlySpan<uint> counts = [(uint)frame.Request.ContactCount, (uint)frame.Request.ProbeCount, 0, 0];
        jobs.DispatchGroups( _forces!, DispatchGrid.ForElements( (uint)frame.Request.ProbeCount, 1, 1, GroupSize ),
            readSlots: 0b011, writeSlots: 0b100, counts );
    }

    void RecordReadback( TacticalFrame frame ) =>
        frame.Commands.CopyBuffer( _readings!, frame.Readback, (ulong)frame.Request.ProbeCount * ReadingBytes );

    public void Dispose( ) {
        foreach ( var buffer in _readbacks ) buffer?.Dispose( );
        foreach ( var buffer in _uploads ) buffer?.Dispose( );
        _readings?.Dispose( );
        _probes?.Dispose( );
        _contacts?.Dispose( );
        _forces?.Dispose( );
    }
}
