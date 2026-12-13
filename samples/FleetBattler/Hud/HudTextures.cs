using DXSharp.Graphics;

namespace FleetBattler;

// One HUD draw samples two textures, the art atlas or menu artwork at t0 and the icon sheet at t1. A command list can
// bind only one shader-visible descriptor heap at a time, so every texture the HUD samples takes its view from this one
// descriptor pool. Each upload gets its own ring sized to the image, kept until the textures go.
// Dispose this after the textures it made.
internal sealed class HudTextures( GraphicsDevice device ) : IDisposable {
    private const uint Capacity = 4;
    private readonly DescriptorPool _descriptors = device.CreateDescriptorPool( Capacity );
    private readonly List<UploadRing> _uploads = [];

    internal SampledTexture2D Upload( GraphicsCommandList commands, int width, int height, byte[] rgba, bool srgb ) {
        ulong pitch = ((ulong)width * 4 + 255) & ~255ul;
        var ring = device.CreateUploadRing( checked(pitch * (ulong)height + UploadRing.TexturePlacementAlignment) );
        _uploads.Add( ring );
        return device.CreateSampledTexture2D( commands, _descriptors, ring, (uint)width, (uint)height, rgba, srgb );
    }

    public void Dispose( ) {
        foreach ( var ring in _uploads ) ring.Dispose( );
        _uploads.Clear( );
        _descriptors.Dispose( );
    }
}
