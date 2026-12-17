using System.IO;
using DXSharp.Graphics;
using DXSharp.Shaders;

namespace TemplateProject;

public sealed partial class TriangleScene {
    static PipelineState CreatePipeline( GraphicsDevice device, RootSignature root ) {
        string source = File.ReadAllText( ShaderPath( "Triangle.hlsl" ) );
        using var compiler = new ShaderCompiler();
        return device.CreateGraphicsPipeline( root,
            compiler.Compile( source, "VS", "vs_6_0" ).RequireSuccess(),
            compiler.Compile( source, "PS", "ps_6_0" ).RequireSuccess() );
    }
}
