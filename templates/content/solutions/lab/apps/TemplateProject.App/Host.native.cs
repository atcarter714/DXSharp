using DXSharp.Framework.Hosting;

namespace TemplateProject;
static class Program {
    [STAThread]
    static int Main( string[] args ) {
        try {

            using var device = DeviceOptions.Create( args );
            using var scene = new TriangleScene( device );
            int limit = DeviceOptions.FrameLimit( args );
            var result = NativeGame.Run( device, new() {
                Title = "TemplateProject | DXSharp native", FrameLimit = limit, FramesInFlight = 2
            }, frame => scene.Draw( frame.Commands ) );
            DeviceOptions.Verify( device );
            return limit > 0 && result.Frames != limit ? 1 : 0;
        } catch ( Exception error ) { Console.Error.WriteLine( error ); return 1; }
    }
}
