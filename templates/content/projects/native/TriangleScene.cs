using System.IO;
using DXSharp.Graphics;
using DXSharp.Shaders;

namespace TemplateProject;

public sealed class TriangleScene : IDisposable {
    readonly RootSignature root;
    readonly PipelineState pipeline;
    public TriangleScene( GraphicsDevice device ) {
        root = device.CreateRootSignature();
        try {
#if DXSHARP_PRECOMPILED
            pipeline = device.CreateGraphicsPipeline( root,
                ShaderBytecode.Load( ShaderPath( "Triangle.VS.dxil" ) ),
                ShaderBytecode.Load( ShaderPath( "Triangle.PS.dxil" ) ) );
#else
            string source = File.ReadAllText( ShaderPath( "Triangle.hlsl" ) );
            using var compiler = new ShaderCompiler();
            pipeline = device.CreateGraphicsPipeline( root, compiler.Compile( source, "VS", "vs_6_0" ).RequireSuccess(),
                compiler.Compile( source, "PS", "ps_6_0" ).RequireSuccess() );
#endif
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
