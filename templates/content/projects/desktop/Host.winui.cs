using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.XamlTypeInfo;
using DXSharp.Framework.WinUI;
namespace TemplateProject;
static class Program {
    internal static int ExitCode = 1;
    [STAThread]
    static int Main( string[] args ) {
        try {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start( parameters => {
                SynchronizationContext.SetSynchronizationContext( new DispatcherQueueSynchronizationContext( DispatcherQueue.GetForCurrentThread() ) );
                _ = new GameApplication( args );
            } );
            return ExitCode;
        } catch ( Exception error ) { Console.Error.WriteLine( error ); return 1; }
    }
}
sealed class GameApplication( string[] args ) : Application, IXamlMetadataProvider {
    XamlControlsXamlMetaDataProvider? metadata;
    XamlControlsXamlMetaDataProvider Metadata => metadata ??= new();
    IXamlType IXamlMetadataProvider.GetXamlType( Type type ) => Metadata.GetXamlType( type );
    IXamlType IXamlMetadataProvider.GetXamlType( string name ) => Metadata.GetXamlType( name );
    XmlnsDefinition[] IXamlMetadataProvider.GetXmlnsDefinitions() => Metadata.GetXmlnsDefinitions();
    protected override async void OnLaunched( LaunchActivatedEventArgs launch ) {
        try {
            DispatcherShutdownMode = Microsoft.UI.Xaml.DispatcherShutdownMode.OnExplicitShutdown;
            XamlControlsXamlMetaDataProvider.Initialize();
            Resources.MergedDictionaries.Add( new Microsoft.UI.Xaml.Controls.XamlControlsResources() );
            using var device = DeviceOptions.Create( args );
            using var scene = new TriangleScene( device );
            var window = new Window { Title = "TemplateProject | DXSharp WinUI 3" };
            var viewport = new D3D12Viewport();
            window.Content = viewport;
            window.AppWindow.Resize( new Windows.Graphics.SizeInt32( 1024, 720 ) );
            int limit = DeviceOptions.FrameLimit( args ), frames = 0;
            bool closing = false, closed = false;
            Exception? failure = null;
            var completion = new TaskCompletionSource( TaskCreationOptions.RunContinuationsAsynchronously );
            async void CloseOrderly() {
                if ( closing ) return;
                closing = true;
                await Task.Yield();
                try { await viewport.StopAsync(); }
                catch ( Exception error ) { failure ??= error; }
                finally {
                    try { viewport.Dispose(); } catch ( Exception error ) { failure ??= error; }
                    closed = true; window.Close(); completion.TrySetResult();
                }
            }
            window.AppWindow.Closing += ( _, e ) => { if ( !closed ) { e.Cancel = true; CloseOrderly(); } };
            window.Closed += ( _, _ ) => completion.TrySetResult();
            viewport.FramePresented += stats => { frames = stats.Frames; if ( limit > 0 && frames >= limit ) CloseOrderly(); };
            viewport.RenderFailed += error => { failure = error; CloseOrderly(); };
            UnhandledException += ( _, e ) => { failure ??= e.Exception; e.Handled = true; CloseOrderly(); };
            viewport.Start( device, new() { FramesInFlight = 2 }, frame => scene.Draw( frame.Commands ), owner: window );
            window.Activate();
            await completion.Task;
            if ( failure is not null ) throw new InvalidOperationException( "WinUI rendering failed.", failure );
            DeviceOptions.Verify( device );
            Program.ExitCode = limit > 0 && frames != limit ? 1 : 0;
        } catch ( Exception error ) { Console.Error.WriteLine( error ); }
        finally { Exit(); }
    }
}
