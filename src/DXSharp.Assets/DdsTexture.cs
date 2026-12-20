using System.Buffers.Binary;
using System.Numerics;

namespace DXSharp.Assets;

/// <summary>One tightly packed mip and array slice, in DDS/D3D12 subresource order.</summary>
/// <param name="Data">Stored color or block-compressed bytes.</param>
/// <param name="RowPitch">Bytes per pixel row or block row.</param>
public readonly record struct DdsSubresource( ReadOnlyMemory<byte> Data, uint RowPitch );

/// <summary>A strict reader for tightly packed, single-plane DDS 2D textures, arrays and cube arrays.
/// Format values are numeric DXGI formats; this library does not depend on Windows or a graphics device.</summary>
public sealed class DdsTexture {
    readonly IReadOnlyList<DdsSubresource> _subresources;

    DdsTexture( uint width, uint height, uint format, ushort mips, ushort slices, bool cube, uint alphaMode, DdsSubresource[] data ) {
        Width = width; Height = height; Format = format; MipLevels = mips; ArraySize = slices; Cube = cube; AlphaMode = alphaMode;
        _subresources = Array.AsReadOnly(data);
    }

    /// <summary>Base mip width in pixels.</summary>
    public uint Width { get; }
    /// <summary>Base mip height in pixels.</summary>
    public uint Height { get; }
    /// <summary>Numeric typed DXGI_FORMAT value; sRGB and signed formats retain their original values.</summary>
    public uint Format { get; }
    /// <summary>Number of stored mips per slice.</summary>
    public ushort MipLevels { get; }
    /// <summary>Number of array slices, including all six faces per cube.</summary>
    public ushort ArraySize { get; }
    /// <summary>Whether slices represent cube faces.</summary>
    public bool Cube { get; }
    /// <summary>DDS alpha-mode metadata; zero means unspecified.</summary>
    public uint AlphaMode { get; }
    /// <summary>Subresources ordered mip + slice * MipLevels.</summary>
    public IReadOnlyList<DdsSubresource> Subresources => _subresources;

    /// <summary>Reads a DDS file. The file is closed before returning.</summary>
    public static DdsTexture Load( string path ) => Read(File.ReadAllBytes(path));

    /// <summary>Validates and copies a complete DDS payload. Unsupported layouts and corrupt sizes are rejected.</summary>
    public static DdsTexture Read( ReadOnlySpan<byte> bytes ) {
        const uint Magic = 0x20534444, FourCc = 4, Rgb = 0x40, AlphaPixels = 1;
        const uint CubeFlag = 0x200, CubeFaces = 0xfc00, Volume = 0x200000;
        const uint PitchFlag = 8, LinearFlag = 0x80000, MipFlag = 0x20000, DepthFlag = 0x800000;
        if ( bytes.Length < 128 || U32(bytes,0) != Magic || U32(bytes,4) != 124 || U32(bytes,76) != 32 )
            throw new InvalidDataException("Invalid DDS header.");
        uint flags = U32(bytes,8), height = U32(bytes,12), width = U32(bytes,16), pitch = U32(bytes,20);
        uint depth = U32(bytes,24), mips = U32(bytes,28), pixelFlags = U32(bytes,80), code = U32(bytes,84), caps2 = U32(bytes,112);
        if ( (flags & 0x1007) != 0x1007 || (U32(bytes,108) & 0x1000) == 0 || width is 0 or > 16384 || height is 0 or > 16384 )
            throw new InvalidDataException("Invalid DDS dimensions, flags or texture caps.");
        if ( (flags & DepthFlag) != 0 || depth > 1 || (caps2 & Volume) != 0 )
            throw new NotSupportedException("Volume DDS textures are not supported.");
        if ( (flags & MipFlag) == 0 ) {
            if ( mips > 1 ) throw new InvalidDataException("Mip count without mip flag.");
            mips = 1;
        }
        if ( mips == 0 || mips > 1 + BitOperations.Log2(Math.Max(width,height)) )
            throw new InvalidDataException("Invalid DDS mip count.");

        uint format, slices = 1, alphaMode = 0;
        int offset = 128;
        bool cube = (caps2 & CubeFlag) != 0;
        if ( (caps2 & CubeFaces) != 0 && !cube ) throw new InvalidDataException("Cube faces without cube flag.");
        if ( cube && (caps2 & CubeFaces) != CubeFaces ) throw new NotSupportedException("Partial legacy cubes are not supported.");
        if ( (pixelFlags & FourCc) != 0 && code == 0x30315844 ) {
            if ( bytes.Length < 148 ) throw new InvalidDataException("Truncated DDS DX10 header.");
            format = U32(bytes,128);
            if ( U32(bytes,132) != 3 ) throw new NotSupportedException("Only DDS Texture2D is supported.");
            uint misc = U32(bytes,136), array = U32(bytes,140);
            alphaMode = U32(bytes,144);
            if ( (misc & ~4u) != 0 || alphaMode > 4 ) throw new NotSupportedException("Unsupported DDS resource or alpha metadata.");
            bool dxCube = (misc & 4) != 0;
            if ( cube && !dxCube ) throw new InvalidDataException("Conflicting DDS cube flags.");
            cube = dxCube;
            if ( array == 0 || array > (cube ? 2048u / 6 : 2048u) ) throw new InvalidDataException("Invalid DDS array size.");
            slices = cube ? array * 6 : array;
            offset = 148;
        } else if ( (pixelFlags & FourCc) != 0 ) {
            format = code switch {
                0x31545844 => 71, // DXT1 / BC1
                0x33545844 => 74, // DXT3 / BC2
                0x35545844 => 77, // DXT5 / BC3
                _ => throw new NotSupportedException($"Unsupported legacy DDS FourCC 0x{code:X8}.")
            };
            slices = cube ? 6u : 1u;
        } else if ( (pixelFlags & (Rgb|AlphaPixels)) == (Rgb|AlphaPixels) && U32(bytes,88) == 32 &&
                    U32(bytes,96) == 0xff00 && U32(bytes,104) == 0xff000000 ) {
            uint r = U32(bytes,92), b = U32(bytes,100);
            format = (r,b) switch {
                (0xff,0xff0000) => 28,
                (0xff0000,0xff) => 87,
                _ => throw new NotSupportedException("Unsupported DDS 32-bit channel masks.")
            };
            slices = cube ? 6u : 1u;
        } else throw new NotSupportedException("Unsupported legacy DDS pixel format.");
        if ( cube && width != height ) throw new InvalidDataException("Cube faces must be square.");

        // Explicitly restrict to formats with one unambiguous tightly-packed row layout.
        var (block, size) = format switch {
            28 or 29 or 87 or 91 => (1u,4u),
            71 or 72 or 80 or 81 => (4u,8u),
            74 or 75 or 77 or 78 or 83 or 84 or 95 or 96 or 98 or 99 => (4u,16u),
            _ => throw new NotSupportedException($"Unsupported DDS DXGI format {format}.")
        };
        var layouts = new (int Offset, int Length, uint Pitch)[checked((int)(mips*slices))];
        ulong cursor = (uint)offset;
        for ( int i=0; i<layouts.Length; ++i ) {
            int mip = i % (int)mips;
            uint w = Math.Max(1u,width>>mip), h = Math.Max(1u,height>>mip);
            uint row = ((w+block-1)/block)*size, rows = (h+block-1)/block;
            ulong length = (ulong)row*rows;
            if ( i == 0 && (((flags & PitchFlag) != 0 && pitch != row) ||
                            ((flags & LinearFlag) != 0 && pitch != length)) )
                throw new NotSupportedException("Non-tight or inconsistent DDS top-level pitch/size.");
            if ( cursor + length > (ulong)bytes.Length ) throw new InvalidDataException("Truncated DDS subresource payload.");
            layouts[i] = (checked((int)(cursor-(uint)offset)),checked((int)length),row);
            cursor += length;
        }
        if ( cursor != (ulong)bytes.Length ) throw new InvalidDataException("Unexpected trailing DDS payload.");
        byte[] payload = bytes[offset..].ToArray();
        var resources = new DdsSubresource[layouts.Length];
        for ( int i=0; i<resources.Length; ++i ) {
            var layout = layouts[i];
            resources[i] = new(payload.AsMemory(layout.Offset,layout.Length),layout.Pitch);
        }
        return new(width,height,format,(ushort)mips,(ushort)slices,cube,alphaMode,resources);
    }

    static uint U32( ReadOnlySpan<byte> bytes, int offset ) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset,4));
}
