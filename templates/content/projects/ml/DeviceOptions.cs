using DXSharp.Graphics;

namespace TemplateProject;

static class DeviceOptions {
    public static GraphicsDevice Create( string[] args ) => GraphicsDevice.Create( new() {
        UseWarp = args.Contains( "--warp" ), UseAgility = !args.Contains( "--system-runtime" ),
        EnableDebugLayer = !args.Contains( "--no-debug" ) && (args.Contains( "--debug-gpu" ) || bool.Parse( "DXSHARP_VALIDATION" ))
    } );
    public static int FrameLimit( string[] args ) {
        int n = int.Parse( args.FirstOrDefault( x => x.StartsWith( "--frames=", StringComparison.Ordinal ) )?[9..] ?? "0" );
        return n >= 0 ? n : throw new ArgumentOutOfRangeException( nameof(args) );
    }
    public static void Verify( GraphicsDevice device ) {
        var d = device.GetDiagnostics();
        if ( d.DeviceRemovedReason < 0 || d.Messages.Any( x => x.Contains( "SEVERITY_ERROR" ) || x.Contains( "SEVERITY_CORRUPTION" ) ) )
            throw new InvalidOperationException( "D3D12 validation failed." );
    }
}
