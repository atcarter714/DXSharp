using DXSharp.Graphics;
public static class TemplateProject {
    public static void Record( GraphicsCommandList commands, PipelineState pipeline ) { commands.SetGraphicsPipeline( pipeline ); commands.Draw( 3 ); }
}
