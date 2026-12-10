using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32.Storage.DirectStorage;

namespace InteropQualification;

internal static class DirectStorageAbiQualification {
    internal static void Run() {
        if (IntPtr.Size != 8) throw new PlatformNotSupportedException("DirectStorage projection requires x64.");
        Size<DSTORAGE_QUEUE_DESC>(32);
        Size<DSTORAGE_QUEUE_INFO>(40);
        Offset<DSTORAGE_QUEUE_DESC>(nameof(DSTORAGE_QUEUE_DESC.Capacity), 8);
        Offset<DSTORAGE_QUEUE_DESC>(nameof(DSTORAGE_QUEUE_DESC.Priority), 10);
        Offset<DSTORAGE_QUEUE_DESC>(nameof(DSTORAGE_QUEUE_DESC.Name), 16);
        Offset<DSTORAGE_QUEUE_DESC>(nameof(DSTORAGE_QUEUE_DESC.Device), 24);
        Size<DSTORAGE_REQUEST_OPTIONS>(16);
        Size<DSTORAGE_SOURCE>(24);
        Size<DSTORAGE_DESTINATION>(40);
        Size<DSTORAGE_REQUEST>(104);
        Offset<DSTORAGE_REQUEST>(nameof(DSTORAGE_REQUEST.Options), 0);
        Offset<DSTORAGE_REQUEST>(nameof(DSTORAGE_REQUEST.Source), 16);
        Offset<DSTORAGE_REQUEST>(nameof(DSTORAGE_REQUEST.Destination), 40);
        Offset<DSTORAGE_REQUEST>(nameof(DSTORAGE_REQUEST.UncompressedSize), 80);
        Offset<DSTORAGE_REQUEST>(nameof(DSTORAGE_REQUEST.CancellationTag), 88);
        Offset<DSTORAGE_REQUEST>(nameof(DSTORAGE_REQUEST.Name), 96);
        DSTORAGE_REQUEST_OPTIONS options = default;
        options.CompressionFormat = 0x12;
        options.GaclTransformType = 0x34;
        options.SourceType = DSTORAGE_REQUEST_SOURCE_TYPE.DSTORAGE_REQUEST_SOURCE_MEMORY;
        options.DestinationType = DSTORAGE_REQUEST_DESTINATION_TYPE.DSTORAGE_REQUEST_DESTINATION_BUFFER;
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref options, 1));
        if (bytes[0] != 0x12 || bytes[1] != 0x34 || bytes[8] != 3)
            throw new InvalidOperationException("DirectStorage request bit-field layout mismatch.");
        for (int i = 0; i < bytes.Length; ++i)
            if (i != 0 && i != 1 && i != 8 && bytes[i] != 0)
                throw new InvalidOperationException("Reserved DirectStorage bits must remain zero.");
        Console.WriteLine("PASS: DirectStorage x64 request ABI sizes, offsets and bit fields.");
    }
    private static void Size<T>(int expected) where T : unmanaged {
        if (Unsafe.SizeOf<T>() != expected)
            throw new InvalidOperationException($"DirectStorage ABI size mismatch: {typeof(T).Name}.");
    }
    private static void Offset<T>(string name, int expected) where T : unmanaged {
        if (Marshal.OffsetOf<T>(name).ToInt64() != expected)
            throw new InvalidOperationException($"DirectStorage ABI offset mismatch: {typeof(T).Name}.{name}.");
    }
}
