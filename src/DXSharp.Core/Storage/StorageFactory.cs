using System.Runtime.InteropServices;
using DXSharp.Graphics;
using DXSharp.Interop;
using Windows.Win32.Storage.DirectStorage;
using Windows.Win32.Graphics.Direct3D12;

namespace DXSharp.Storage;

/// <summary>Owned DirectStorage factory. The application supplies the Microsoft DirectStorage runtime.</summary>
/// <remarks>Windows x64 only. No runtime is loaded until Create is called.</remarks>
public sealed unsafe class StorageFactory : IDisposable {
    private readonly ComOwner<IDStorageFactory> _owner;
    private StorageFactory( ComOwner<IDStorageFactory> owner ) => _owner = owner;

    /// <summary>Acquires the native factory.</summary>
    public static StorageFactory Create() {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException("DirectStorage requires Windows x64.");
        Guid id = typeof(IDStorageFactory).GUID;
        nint pointer = 0;
        Results.Check(DirectStorageNative.DStorageGetFactory(&id, &pointer), "DStorageGetFactory");
        return new(ComOwner<IDStorageFactory>.Adopt(pointer));
    }

    /// <summary>Opens a file for DirectStorage reads.</summary>
    public StorageFile OpenFile(string path) {
        ArgumentException.ThrowIfNullOrEmpty(path);
        string absolute = Path.GetFullPath(path);
        if (absolute.Contains('\0')) throw new ArgumentException("Embedded null.", nameof(path));
        Guid id = typeof(IDStorageFile).GUID;
        nint pointer = 0;
        fixed (char* name = absolute)
            Results.Check(_owner.Interface.OpenFile(name, &id, &pointer), "IDStorageFactory.OpenFile");
        return new(ComOwner<IDStorageFile>.Adopt(pointer));
    }

    /// <summary>Creates a file-source queue. Supply a device for GPU buffer destinations.</summary>
    public StorageQueue CreateQueue(GraphicsDevice? device = null, ushort capacity = 128) {
        if (capacity < 128 || capacity > 8192) throw new ArgumentOutOfRangeException(nameof(capacity));
        using var deviceLease = device?.QueryNativeInterface<ID3D12Device>();
        DSTORAGE_QUEUE_DESC desc = new() {
            SourceType = DSTORAGE_REQUEST_SOURCE_TYPE.DSTORAGE_REQUEST_SOURCE_FILE,
            Capacity = capacity,
            Priority = DSTORAGE_PRIORITY.DSTORAGE_PRIORITY_NORMAL,
            Device = deviceLease?.Pointer ?? 0
        };
        Guid id = typeof(IDStorageQueue).GUID;
        nint pointer = 0;
        Results.Check(_owner.Interface.CreateQueue(&desc, &id, &pointer), "IDStorageFactory.CreateQueue");
        var queue = ComOwner<IDStorageQueue>.Adopt(pointer);
        try { return new(queue, _owner.Clone(), device?.DeviceIdentity); }
        catch { queue.Dispose(); throw; }
    }

    /// <inheritdoc/>
    public void Dispose() => _owner.Dispose();
}

/// <summary>Owns a DirectStorage file reference. Queued work retains independent references.</summary>
public sealed class StorageFile : IDisposable {
    internal readonly ComOwner<IDStorageFile> Owner;
    internal StorageFile(ComOwner<IDStorageFile> owner) => Owner = owner;
    /// <inheritdoc/>
    public void Dispose() => Owner.Dispose();
}

/// <summary>Single-submission-at-a-time file queue with explicit completion.</summary>
/// <remarks>Calls are serialized. The destination must not be used by another queue until completion.
/// GPU buffers must be in COMMON and remain in COMMON until the read completes.</remarks>
public sealed unsafe class StorageQueue : IDisposable {
    private readonly ComOwner<IDStorageQueue> _queue;
    private readonly ComOwner<IDStorageFactory> _factory;
    private readonly object? _deviceIdentity;
    private readonly object _gate = new();
    private bool _disposed;
    internal StorageQueue(ComOwner<IDStorageQueue> queue, ComOwner<IDStorageFactory> factory, object? deviceIdentity) {
        _queue = queue; _factory = factory; _deviceIdentity = deviceIdentity;
    }

    /// <summary>Reads an exact file range into a new managed byte array.</summary>
    public byte[] Read(StorageFile file, ulong offset, int count) {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        _ = checked(offset + (ulong)count);
        byte[] data = new byte[count];
        lock (_gate) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var source = file.Owner.Borrow();
            fixed (byte* destination = data) {
                DSTORAGE_REQUEST request = Request(source.Pointer, offset, (uint)count);
                request.Options.DestinationType = DSTORAGE_REQUEST_DESTINATION_TYPE.DSTORAGE_REQUEST_DESTINATION_MEMORY;
                request.Destination.Memory = new() { Buffer = destination, Size = (uint)count };
                SubmitAndWait(&request);
            }
        }
        return data;
    }

    /// <summary>Reads an exact file range into a default-heap buffer and waits for storage completion.</summary>
    public void ReadBuffer(StorageFile file, ulong fileOffset, GpuResource destination, ulong destinationOffset, uint count) {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfZero(count);
        _ = checked(fileOffset + count);
        if (_deviceIdentity is null || !Equals(_deviceIdentity, destination.DeviceIdentity))
            throw new ArgumentException("Destination must belong to the queue's graphics device.", nameof(destination));
        if (destination.Memory != BufferMemory.Default) throw new ArgumentException("Default heap required.", nameof(destination));
        destination.ValidateRange(destinationOffset, count);
        lock (_gate) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var source = file.Owner.Borrow();
            using var resource = destination.Native.Borrow();
            DSTORAGE_REQUEST request = Request(source.Pointer, fileOffset, count);
            request.Options.DestinationType = DSTORAGE_REQUEST_DESTINATION_TYPE.DSTORAGE_REQUEST_DESTINATION_BUFFER;
            request.Destination.Buffer = new() { Resource = resource.Pointer, Offset = destinationOffset, Size = count };
            SubmitAndWait(&request);
        }
    }

    private static DSTORAGE_REQUEST Request(nint file, ulong offset, uint count) {
        DSTORAGE_REQUEST request = default;
        request.Options.SourceType = DSTORAGE_REQUEST_SOURCE_TYPE.DSTORAGE_REQUEST_SOURCE_FILE;
        request.Source.File = new() { Source = file, Offset = offset, Size = count };
        request.UncompressedSize = count;
        return request;
    }

    private void SubmitAndWait(DSTORAGE_REQUEST* request) {
        Guid id = typeof(IDStorageStatusArray).GUID;
        nint pointer = 0;
        Results.Check(_factory.Interface.CreateStatusArray(1, null, &id, &pointer), "IDStorageFactory.CreateStatusArray");
        using var status = ComOwner<IDStorageStatusArray>.Adopt(pointer);
        using var lease = status.Borrow();
        _queue.Interface.EnqueueRequest(request);
        _queue.Interface.EnqueueStatus(lease.Pointer, 0);
        _queue.Interface.Submit();
        // Do not return while native storage can still write into a pinned or borrowed destination.
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        try {
            while (!status.Interface.IsComplete(0)) {
                if (deadline.Elapsed >= TimeSpan.FromSeconds(30)) throw new TimeoutException("DirectStorage read timed out.");
                Thread.Sleep(1);
            }
        } catch {
            // Close prevents further requests from completing before the caller's destination is released.
            Dispose();
            throw;
        }
        Results.Check(status.Interface.GetHResult(0), "DirectStorage read");
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (_gate) {
            if (_disposed) return;
            _disposed = true;
            try { _queue.Interface.Close(); }
            finally { _queue.Dispose(); _factory.Dispose(); }
        }
    }
}
