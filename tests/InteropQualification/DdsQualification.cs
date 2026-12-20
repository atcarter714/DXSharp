using System.Buffers.Binary;
using DXSharp.Assets;

internal static class DdsQualification {
    internal static byte[] Fixture(uint width, uint height, uint mips, uint arrays, uint format, bool cube, int payloadBytes) {
        byte[] data = new byte[148 + payloadBytes];
        Put(data,0,0x20534444); Put(data,4,124);
        Put(data,8,0x1007 | (mips > 1 ? 0x20000u : 0)); Put(data,12,height); Put(data,16,width); Put(data,28,mips);
        Put(data,76,32); Put(data,80,4); Put(data,84,0x30315844);
        Put(data,108,0x1000); Put(data,128,format); Put(data,132,3); Put(data,136,cube ? 4u : 0u); Put(data,140,arrays);
        for (int i=148; i<data.Length; ++i) data[i]=(byte)(i*37+19);
        return data;
    }

    internal static void Run() {
        byte[] bytes = Fixture(7,5,3,2,71,false,96);
        // Each array slice: 2x2 BC1 blocks, followed by two single blocks.
        var dds = DdsTexture.Read(bytes);
        Check(dds.Width == 7 && dds.Height == 5 && dds.Format == 71 && dds.MipLevels == 3 &&
            dds.ArraySize == 2 && !dds.Cube && dds.Subresources.Count == 6,"BC array description");
        Check(dds.Subresources.Select(x=>x.Data.Length).SequenceEqual(new[]{32,8,8,32,8,8}),"BC subresource lengths");
        Check(dds.Subresources.Select(x=>x.RowPitch).SequenceEqual(new uint[]{16,8,8,16,8,8}),"BC row pitch");
        Check(dds.Subresources.SelectMany(x=>x.Data.ToArray()).SequenceEqual(bytes.Skip(148)),"serialized subresource order");
        bytes[148] ^= 255;
        Check(dds.Subresources[0].Data.Span[0] != bytes[148],"parser owns payload");
        var cube = DdsTexture.Read(Fixture(4,4,2,2,29,true,12*80));
        Check(cube.Cube && cube.ArraySize == 12 && cube.Subresources.Count == 24 &&
              cube.Format == 29 && cube.Subresources[0].RowPitch == 16,"sRGB cube-array layout");

        byte[] legacy = new byte[128+8];
        Fixture(4,4,1,1,71,false,8).AsSpan(0,128).CopyTo(legacy);
        Put(legacy,84,0x31545844);
        for(int i=128;i<legacy.Length;++i) legacy[i]=0xab;
        Check(DdsTexture.Read(legacy).Subresources[0].Data.Span.SequenceEqual(new byte[]{0xab,0xab,0xab,0xab,0xab,0xab,0xab,0xab}),"legacy DXT1");
        Invalid<InvalidDataException>(()=>DdsTexture.Read(bytes.AsSpan(0,bytes.Length-1)));
        Invalid<InvalidDataException>(()=>DdsTexture.Read(bytes.Concat(new byte[]{0}).ToArray()));
        byte[] malformed = bytes.ToArray(); Put(malformed,28,99);
        Invalid<InvalidDataException>(()=>DdsTexture.Read(malformed));
        malformed = bytes.ToArray(); Put(malformed,140,0);
        Invalid<InvalidDataException>(()=>DdsTexture.Read(malformed));
        malformed = bytes.ToArray(); Put(malformed,128,70); // typeless
        Invalid<NotSupportedException>(()=>DdsTexture.Read(malformed));
        malformed = bytes.ToArray(); Put(malformed,132,4); // 3D
        Invalid<NotSupportedException>(()=>DdsTexture.Read(malformed));
        malformed = bytes.ToArray(); Put(malformed,8,0x81007|0x20000); Put(malformed,20,36);
        Invalid<NotSupportedException>(()=>DdsTexture.Read(malformed));
        Console.WriteLine("PASS: DDS BC array/cube layouts, legacy FourCC, sRGB metadata, ownership and malformed inputs.");
    }

    static void Put(byte[] bytes, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset,4),value);
    static void Check(bool condition,string name) { if(!condition) throw new InvalidOperationException("DDS: "+name); }
    static void Invalid<T>(Action action) where T : Exception {
        try { action(); } catch(T) { return; }
        throw new InvalidOperationException("DDS expected "+typeof(T).Name);
    }
}
