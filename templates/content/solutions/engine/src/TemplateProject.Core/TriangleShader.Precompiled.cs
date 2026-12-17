using DXSharp.Graphics;
using DXSharp.Shaders;

namespace TemplateProject;

public sealed partial class TriangleScene {
    static PipelineState CreatePipeline( GraphicsDevice device, RootSignature root ) =>
        device.CreateGraphicsPipeline( root,
            ShaderBytecode.Load( ShaderPath( "Triangle.VS.dxil" ) ),
            ShaderBytecode.Load( ShaderPath( "Triangle.PS.dxil" ) ) );
}
