using DXSharp.Framework.Desktop;
using System.Windows.Forms;
namespace TemplateProject;
static class Program {
    [STAThread]
    static int Main( string[] args ) {
        try {
            Application.SetUnhandledExceptionMode( UnhandledExceptionMode.ThrowException );
            ApplicationConfiguration.Initialize();
            using var device = DeviceOptions.Create( args );
            using var scene = new TriangleScene( device );
            int limit = DeviceOptions.FrameLimit( args );
            var result = DesktopGame.Run( device, new() {
                Title = "TemplateProject | DXSharp winforms", FrameLimit = limit, FramesInFlight = 2
            }, frame => scene.Draw( frame.Commands ) );
            DeviceOptions.Verify( device );
            return limit > 0 && result.Frames != limit ? 1 : 0;
        } catch ( Exception error ) { Console.Error.WriteLine( error ); return 1; }
    }
}
