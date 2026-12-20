using DXSharp.Graphics;
using DXSharp.Shaders;
namespace TemplateProject;
public static class ComputeWorkload {
    public static uint Run( GraphicsDevice device, string source ) {
        using var compiler = new ShaderCompiler();
        var shader = compiler.Compile( source, "CS", "cs_6_0" ).RequireSuccess();
        using var queue = device.CreateCommandQueue( QueueKind.Compute );
        using var allocator = device.CreateCommandAllocator( QueueKind.Compute );
        using var commands = device.CreateCommandList( allocator );
        using var root = device.CreateRootSignature( 1 );
        using var pipeline = device.CreateComputePipeline( root, shader );
        using var output = device.CreateBuffer( 4, unorderedAccess: true );
        using var readback = device.CreateBuffer( 4, BufferMemory.Readback );
        commands.Transition( output, ResourceState.Common, ResourceState.UnorderedAccess );
        commands.SetComputePipeline( pipeline );
        commands.SetComputeBuffer( 0, output );
        commands.Dispatch( 1 );
        commands.UavBarrier( output );
        commands.Transition( output, ResourceState.UnorderedAccess, ResourceState.CopySource );
        commands.CopyBuffer( output, readback, 4 );
        commands.Close();
        queue.Wait( queue.Submit( commands ) );
        Span<uint> values = stackalloc uint[1];
        readback.Read( values );
        return values[0];
    }
}
