using DXSharp.Framework.Rendering;
using DXSharp.Graphics;
using Windows.Win32.Graphics.Dxgi.Common;

namespace InteropQualification;

static class RenderGraphQualification {
    internal static void Run( ) {
        VerifyHazardOrder( );
        VerifyFrontierEquivalence( );
        // Physical bindings need a D3D12 device (WARP), so they run with the Windows qualification only.
        if ( !OperatingSystem.IsWindows( ) ) {
            Console.WriteLine( "PASS: render graph ordering (physical bindings run on Windows)." );
            return;
        }
        VerifyPhysicalBindings( );
        Console.WriteLine( "PASS: render graph ordering, buffer and texture bindings, preflight rejection, and resized texture reuse." );
    }

    static void VerifyFrontierEquivalence( ) {
        Random random = new( 37 );
        ResourceState[] states = [ResourceState.PixelShaderResource, ResourceState.CopySource, ResourceState.UnorderedAccess];
        const int count = 24;
        for ( int iteration = 0; iteration < 200; ++iteration ) {
            var graph = new RenderGraph<int>( );
            RenderResource[] handles = [
                graph.Import( "A", ResourceState.Common, ResourceState.Common ),
                graph.Import( "B", ResourceState.Common, ResourceState.Common )
            ];
            var access = new (int Resource, ResourceState State, RenderAccess Mode)[count];
            var layers = new int[count];
            var edges = new bool[count, count];
            for ( int i = 0; i < count; ++i ) {
                var use = access[i] = (random.Next( handles.Length ), states[random.Next( states.Length )],
                    random.Next( 5 ) < 4 ? RenderAccess.Read : RenderAccess.Write);
                layers[i] = random.Next( 4 );
                var pass = graph.AddPass( $"Pass{i}", _ => { }, layers[i] ).Use( handles[use.Resource], use.State, use.Mode );
                if ( random.Next( 6 ) == 0 ) {
                    int dependency = random.Next( count );
                    pass.After( $"Pass{dependency}" );
                    edges[dependency, i] = true;
                }
                for ( int j = 0; j < i; ++j ) {
                    var previous = access[j];
                    if ( previous.Resource == use.Resource &&
                         (previous.State != use.State || previous.Mode != RenderAccess.Read || use.Mode != RenderAccess.Read) )
                        edges[j, i] = true;
                }
            }
            List<string> expected = [];
            bool[] emitted = new bool[count];
            while ( expected.Count < count ) {
                int next = -1;
                for ( int i = 0; i < count; ++i ) {
                    if ( emitted[i] || next >= 0 && layers[i] >= layers[next] ) continue;
                    bool ready = true;
                    for ( int j = 0; j < count; ++j ) ready &= emitted[j] || !edges[j, i];
                    if ( ready ) next = i;
                }
                if ( next < 0 ) break;
                emitted[next] = true;
                expected.Add( $"Pass{next}" );
            }
            if ( expected.Count != count ) Reject<InvalidOperationException>( () => graph.Compile( ), $"reference cycle {iteration}" );
            else Require( graph.Compile( ).Order.SequenceEqual( expected ), $"all-pairs reference order {iteration}" );
        }
    }

    static void VerifyHazardOrder( ) {
        // Adjacent same-state readers can reorder. Readers in a later state still wait for the full previous group.
        var graph = new RenderGraph<int>( );
        var image = graph.Import( "Image", ResourceState.Common, ResourceState.Common );
        graph.AddPass( "A", _ => { }, layer: 5 ).Read( image, ResourceState.PixelShaderResource );
        graph.AddPass( "B", _ => { }, layer: 4 ).Read( image, ResourceState.PixelShaderResource );
        graph.AddPass( "C", _ => { }, layer: 3 ).Read( image, ResourceState.CopySource );
        graph.AddPass( "D", _ => { }, layer: 2 ).Read( image, ResourceState.CopySource );
        graph.AddPass( "E", _ => { }, layer: 1 ).Write( image, ResourceState.RenderTarget );
        var compiled = graph.Compile( );
        Require( compiled.Order.SequenceEqual( ["B", "A", "D", "C", "E"] ), "read-state changes order all conflicting readers" );
        Require( compiled.TransitionCount == 4 && compiled.UavBarrierCount == 0, "counts entry, read, write and exit transitions" );
        graph.AddPass( "Unknown", _ => { } ).After( "Never declared" );
        Reject<InvalidOperationException>( () => graph.Compile( ), "unknown predecessors" );

        var other = new RenderGraph<int>( );
        var foreign = other.Import( "Image", ResourceState.Common, ResourceState.Common );
        var pass = graph.AddPass( "Foreign", _ => { } );
        Reject<ArgumentException>( () => pass.Read( foreign, ResourceState.CopySource ), "handles from another graph" );
    }

    static void VerifyPhysicalBindings( ) {
#if DEBUG
        const bool debug = true;
#else
        const bool debug = false;
#endif
        using var device = GraphicsDevice.Create( new( ) { UseWarp = true, EnableDebugLayer = debug } );
        using var pool = device.CreateDescriptorPool( 2 );
        using var targets = device.CreateRenderTargetHeap( 2 );
        using var buffer = device.CreateBuffer( 256, unorderedAccess: true );
        using var first = device.CreateRenderTexture( new( 8, 8, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM ), pool );
        using var resized = device.CreateRenderTexture( new( 16, 12, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM ), pool );
        var firstView = device.CreateRenderTargetView( first, targets, 0 );
        var resizedView = device.CreateRenderTargetView( resized, targets, 1 );
        using var queue = device.CreateCommandQueue( );
        using var allocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( allocator );
        var graph = new RenderGraph<RenderTargetView>( );
        graph.AddPass( "Compute", _ => { }, layer: 1 ).Write( buffer, ResourceState.UnorderedAccess );
        graph.Import( buffer, ResourceState.Common, ResourceState.Common );
        var image = graph.Import( "Image", ResourceState.CopyDestination, ResourceState.CopyDestination );
        int recorded = 0;
        graph.AddPass( "Draw", view => { ++recorded; commands.Clear( view, 1, 0, 0, 1 ); } )
            .Read( buffer, ResourceState.UnorderedAccess ).Write( image, ResourceState.RenderTarget );
        graph.AddPass( "Sample", _ => { } ).Read( image, ResourceState.PixelShaderResource );
        var compiled = graph.Compile( );
        var bindings = new RenderBindings( );
        Reject<InvalidOperationException>( () => compiled.Execute( commands, firstView, bindings ), "unbound imported texture" );
        bindings.Set( image, buffer );
        Reject<InvalidOperationException>( () => compiled.Execute( commands, firstView, bindings ), "alias with fixed import" );
        Require( recorded == 0, "invalid bindings rejected before any pass records" );
        Require( compiled.TransitionCount == 5 && compiled.UavBarrierCount == 1, "counts buffer UAV and texture barriers" );

        bindings.Set( image, first );
        compiled.Execute( commands, firstView, bindings );
        commands.Close( );
        queue.Wait( queue.Submit( commands ) );
        allocator.Reset( );
        commands.Reset( allocator );

        bindings.Set( image, resized );
        compiled.Execute( commands, resizedView, bindings );
        commands.Close( );
        queue.Wait( queue.Submit( commands ) );
        Require( recorded == 2, "same compiled graph recorded with both allocations" );
        var diagnostics = device.GetDiagnostics( );
        Require( diagnostics.DeviceRemovedReason >= 0 && !diagnostics.Messages.Any( message =>
            message.Contains( "SEVERITY_ERROR" ) || message.Contains( "SEVERITY_CORRUPTION" ) ),
            string.Join( Environment.NewLine, diagnostics.Messages ) );
    }

    static void Reject<T>( Action action, string name ) where T : Exception {
        try { action( ); }
        catch ( T ) { return; }
        throw new InvalidOperationException( $"Render graph accepted {name}." );
    }

    static void Require( bool condition, string name ) {
        if ( !condition ) throw new InvalidOperationException( $"Render graph qualification failed: {name}" );
    }
}
