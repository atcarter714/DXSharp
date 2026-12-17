using System.IO;
using DXSharp.Graphics;

namespace TemplateProject;

public sealed partial class TriangleScene : IDisposable {
    readonly RootSignature root;
    readonly PipelineState pipeline;
    public TriangleScene( GraphicsDevice device ) {
        root = device.CreateRootSignature();
        try {
            pipeline = CreatePipeline( device, root );
        } catch { root.Dispose(); throw; }
    }
    static string ShaderPath( string name ) {
        string path = Path.Combine( AppContext.BaseDirectory, "Shaders", name );
        if ( !File.Exists( path ) )
            throw new FileNotFoundException( $"Required shader asset '{name}' is missing from the application output. Rebuild the project and verify shader asset deployment.", path );
        return path;
    }

    public void Draw( GraphicsCommandList commands ) { commands.SetGraphicsPipeline( pipeline ); commands.Draw( 3 ); }
    public void Dispose() { pipeline.Dispose(); root.Dispose(); }
}
