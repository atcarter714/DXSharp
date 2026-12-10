// DirectStorage 1.4 desktop subset. The separate native fixture records the reference ABI.
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
namespace Windows.Win32.Storage.DirectStorage;

public enum DSTORAGE_REQUEST_SOURCE_TYPE : ulong {
    DSTORAGE_REQUEST_SOURCE_FILE = 0, DSTORAGE_REQUEST_SOURCE_MEMORY = 1
}
public enum DSTORAGE_REQUEST_DESTINATION_TYPE : ulong {
    DSTORAGE_REQUEST_DESTINATION_MEMORY = 0, DSTORAGE_REQUEST_DESTINATION_BUFFER = 1,
    DSTORAGE_REQUEST_DESTINATION_TEXTURE_REGION = 2, DSTORAGE_REQUEST_DESTINATION_MULTIPLE_SUBRESOURCES = 3,
    DSTORAGE_REQUEST_DESTINATION_TILES = 4, DSTORAGE_REQUEST_DESTINATION_MULTIPLE_SUBRESOURCES_RANGE = 5
}
public enum DSTORAGE_PRIORITY : short {
    DSTORAGE_PRIORITY_LOW = -1, DSTORAGE_PRIORITY_NORMAL = 0, DSTORAGE_PRIORITY_HIGH = 1, DSTORAGE_PRIORITY_REALTIME = 2
}

[StructLayout(LayoutKind.Explicit, Size = 32)]
public unsafe struct DSTORAGE_QUEUE_DESC {
    [FieldOffset(0)] public DSTORAGE_REQUEST_SOURCE_TYPE SourceType;
    [FieldOffset(8)] public ushort Capacity;
    [FieldOffset(10)] public DSTORAGE_PRIORITY Priority;
    [FieldOffset(16)] public byte* Name;
    [FieldOffset(24)] public nint Device;
}

[StructLayout(LayoutKind.Sequential)]
public struct DSTORAGE_REQUEST_OPTIONS {
    private ulong _compression;
    private ulong _routing;
    public byte CompressionFormat {
        readonly get => (byte)_compression;
        set => _compression = (_compression & ~0xffUL) | value;
    }
    public byte GaclTransformType {
        readonly get => (byte)(_compression >> 8);
        set => _compression = (_compression & ~0xff00UL) | ((ulong)value << 8);
    }
    public DSTORAGE_REQUEST_SOURCE_TYPE SourceType {
        readonly get => (DSTORAGE_REQUEST_SOURCE_TYPE)(_routing & 1);
        set {
            if ((uint)value > 1) throw new ArgumentOutOfRangeException(nameof(value));
            _routing = (_routing & ~1UL) | (uint)value;
        }
    }
    public DSTORAGE_REQUEST_DESTINATION_TYPE DestinationType {
        readonly get => (DSTORAGE_REQUEST_DESTINATION_TYPE)((_routing >> 1) & 127);
        set {
            if ((uint)value > 127) throw new ArgumentOutOfRangeException(nameof(value));
            _routing = (_routing & ~0xfeUL) | ((ulong)value << 1);
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct DSTORAGE_SOURCE_FILE {
    public nint Source;
    public ulong Offset;
    public uint Size;
}
[StructLayout(LayoutKind.Sequential)]
public unsafe struct DSTORAGE_SOURCE_MEMORY {
    public void* Source;
    public uint Size;
}
[StructLayout(LayoutKind.Explicit, Size = 24)]
public struct DSTORAGE_SOURCE {
    [FieldOffset(0)] public DSTORAGE_SOURCE_FILE File;
    [FieldOffset(0)] public DSTORAGE_SOURCE_MEMORY Memory;
}
[StructLayout(LayoutKind.Sequential)]
public unsafe struct DSTORAGE_DESTINATION_MEMORY {
    public void* Buffer;
    public uint Size;
}
[StructLayout(LayoutKind.Sequential)]
public struct DSTORAGE_DESTINATION_BUFFER {
    public nint Resource;
    public ulong Offset;
    public uint Size;
}
// Other union arms require their own projection before use.
[StructLayout(LayoutKind.Explicit, Size = 40)]
public struct DSTORAGE_DESTINATION {
    [FieldOffset(0)] public DSTORAGE_DESTINATION_MEMORY Memory;
    [FieldOffset(0)] public DSTORAGE_DESTINATION_BUFFER Buffer;
}
[StructLayout(LayoutKind.Sequential)]
public unsafe struct DSTORAGE_REQUEST {
    public DSTORAGE_REQUEST_OPTIONS Options;
    public DSTORAGE_SOURCE Source;
    public DSTORAGE_DESTINATION Destination;
    public uint UncompressedSize;
    public ulong CancellationTag;
    public byte* Name;
}
[StructLayout(LayoutKind.Sequential)]
public struct DSTORAGE_QUEUE_INFO {
    public DSTORAGE_QUEUE_DESC Desc;
    public ushort EmptySlotCount;
    public ushort RequestCountUntilAutoSubmit;
}

[GeneratedComInterface, Guid("6924EA0C-C3CD-4826-B10A-F64F4ED927C1")]
public unsafe partial interface IDStorageFactory {
    [PreserveSig] int CreateQueue(DSTORAGE_QUEUE_DESC* desc, Guid* iid, nint* result);
    [PreserveSig] int OpenFile(char* path, Guid* iid, nint* result);
    [PreserveSig] int CreateStatusArray(uint capacity, byte* name, Guid* iid, nint* result);
    [PreserveSig] void SetDebugFlags(uint flags);
    [PreserveSig] int SetStagingBufferSize(uint size);
}
[GeneratedComInterface, Guid("5DE95E7B-955A-4868-A73C-243B29F4B8DA")]
public unsafe partial interface IDStorageFile {
    [PreserveSig] void Close();
    [PreserveSig] int GetFileInformation(void* info);
}
[GeneratedComInterface, Guid("82397587-7CD5-453B-A02E-31379BD64656")]
public partial interface IDStorageStatusArray {
    [PreserveSig] [return: MarshalAs(UnmanagedType.I1)] bool IsComplete(uint index);
    [PreserveSig] int GetHResult(uint index);
}
[GeneratedComInterface, Guid("CFDBD83F-9E06-4FDA-8EA5-69042137F49B")]
public unsafe partial interface IDStorageQueue {
    [PreserveSig] void EnqueueRequest(DSTORAGE_REQUEST* request);
    [PreserveSig] void EnqueueStatus(nint statusArray, uint index);
    [PreserveSig] void EnqueueSignal(nint fence, ulong value);
    [PreserveSig] void Submit();
    [PreserveSig] void CancelRequestsWithTag(ulong mask, ulong value);
    [PreserveSig] void Close();
    [PreserveSig] nint GetErrorEvent();
    [PreserveSig] void RetrieveErrorRecord(void* record);
    [PreserveSig] void Query(DSTORAGE_QUEUE_INFO* info);
}
public static unsafe partial class DirectStorageNative {
    // Keep the module loaded for the lifetime of all COM objects created by its exports.
    private static readonly Lazy<nint> Module = new(LoadModule);

    private static nint LoadModule() {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("DirectStorage requires Windows x64.");
        string path = Path.Combine(AppContext.BaseDirectory, "dstorage.dll");
        if (!File.Exists(path))
            throw new DllNotFoundException($"DirectStorage redistributable not found: {path}");
        return NativeLibrary.Load(path, typeof(DirectStorageNative).Assembly,
            DllImportSearchPath.UseDllDirectoryForDependencies | DllImportSearchPath.System32);
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetModuleFileNameW", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint GetModuleFileName(nint module, char* path, uint capacity);

    /// <summary>Reports the actual loaded DirectStorage module, useful when diagnosing runtime initialization.</summary>
    public static string LoadedModulePath {
        get {
            char* buffer = stackalloc char[1024];
            uint length = GetModuleFileName(Module.Value, buffer, 1024);
            if (length == 0 || length >= 1024)
                throw new InvalidOperationException("Unable to resolve the loaded DirectStorage module path.");
            return new string(buffer, 0, (int)length);
        }
    }

    public static int DStorageGetFactory(Guid* iid, nint* result) {
        nint export = NativeLibrary.GetExport(Module.Value, "DStorageGetFactory");
        return ((delegate* unmanaged[Stdcall]<Guid*, nint*, int>)export)(iid, result);
    }
}
