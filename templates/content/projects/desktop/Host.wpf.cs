using System.Windows;
using DXSharp.Framework.Wpf;
namespace TemplateProject;
static class Program {
    [STAThread]
    static int Main( string[] args ) {
        try {
            using var device = DeviceOptions.Create( args );
            using var scene = new TriangleScene( device );
            var app = new Application();
            var viewport = new D3D12Viewport();
            var window = new Window { Title = "TemplateProject | DXSharp WPF", Width = 1024, Height = 720, Content = viewport };
            int limit = DeviceOptions.FrameLimit( args ), frames = 0;
            bool closing = false, allowClose = false;
            Exception? failure = null;
            window.Closing += async ( _, e ) => {
                if ( allowClose ) return;
                e.Cancel = true;
                if ( closing ) return;
                closing = true;
                await System.Windows.Threading.Dispatcher.Yield();
                try { await viewport.StopAsync(); }
                catch ( Exception error ) { failure ??= error; }
                finally {
                    try { viewport.Dispose(); } catch ( Exception error ) { failure ??= error; }
                    allowClose = true; window.Close();
                }
            };
            viewport.FramePresented += stats => { frames = stats.Frames; if ( limit > 0 && frames >= limit ) window.Close(); };
            viewport.RenderFailed += error => { failure = error; window.Close(); };
            viewport.Start( device, new() { FramesInFlight = 2 }, frame => scene.Draw( frame.Commands ) );
            app.Run( window );
            if ( failure is not null ) throw new InvalidOperationException( "WPF rendering failed.", failure );
            DeviceOptions.Verify( device );
            return limit > 0 && frames != limit ? 1 : 0;
        } catch ( Exception error ) { Console.Error.WriteLine( error ); return 1; }
    }
}
