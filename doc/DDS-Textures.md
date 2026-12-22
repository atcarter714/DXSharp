# DDS texture import (Preview 5)

DXSharp.Assets includes a portable DDS reader with no Direct3D dependency. It accepts tightly packed typed RGBA8/BGRA8, BC1–BC7 (including supported sRGB and signed variants), legacy DXT1/3/5 and supported legacy 32-bit channel masks. It preserves mip levels, array slices, cube faces and DXGI format values. It never decodes compressed bytes or silently changes their channel order. Unsupported volume/1D textures, typeless formats, unsupported legacy layouts, partial cubes, malformed headers, non-tight pitches and truncated/trailing data are rejected.

The caller creates a texture with the returned dimensions/format and records the upload with existing Core APIs:

```csharp
using DXSharp.Assets;
using DXSharp.Graphics;
using Windows.Win32.Graphics.Dxgi.Common;

DdsTexture asset = DdsTexture.Load(path);
using var texture = device.CreateTexture2D(new(
    asset.Width, asset.Height, (DXGI_FORMAT)asset.Format,
    asset.MipLevels, asset.ArraySize, asset.Cube), descriptors);
TextureSubresourceData[] data = asset.Subresources
    .Select(mip => new TextureSubresourceData(mip.Data, mip.RowPitch)).ToArray();
commands.UploadTexture(texture, uploads, data);
commands.Transition(texture, ResourceState.CopyDestination, ResourceState.PixelShaderResource);
```

The caller owns descriptor/upload pool sizing, actual device format support, submission and fence lifetime. The reader is independent of DirectStorage: a later streaming layer can use the same layout and validated metadata while replacing the whole-file CPU load with bounded file requests.

Qualification checks legacy FourCC and DX10 headers, odd-sized BC mip footprints, cube arrays, parser ownership, malformed headers and a real BC1 array GPU upload/readback. See the [Preview 5 release run](https://github.com/atcarter714/DXSharp/actions/runs/50578776180) for qualification evidence.
