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
            using var vs = typeof(TriangleScene).Assembly.GetManifestResourceStream( "DXSharpTemplate.VS.dxil" )!;
            using var ps = typeof(TriangleScene).Assembly.GetManifestResourceStream( "DXSharpTemplate.PS.dxil" )!;
            pipeline = device.CreateGraphicsPipeline( root, ShaderBytecode.Load( vs ), ShaderBytecode.Load( ps ) );
#else
            using var stream = typeof(TriangleScene).Assembly.GetManifestResourceStream( "DXSharpTemplate.Triangle.hlsl" )!;
            using var reader = new StreamReader( stream );
            string source = reader.ReadToEnd();
            using var compiler = new ShaderCompiler();
            pipeline = device.CreateGraphicsPipeline( root, compiler.Compile( source, "VS", "vs_6_0" ).RequireSuccess(),
                compiler.Compile( source, "PS", "ps_6_0" ).RequireSuccess() );
#endif
        } catch { root.Dispose(); throw; }
    }
    public void Draw( GraphicsCommandList commands ) { commands.SetGraphicsPipeline( pipeline ); commands.Draw( 3 ); }
    public void Dispose() { pipeline.Dispose(); root.Dispose(); }
}
