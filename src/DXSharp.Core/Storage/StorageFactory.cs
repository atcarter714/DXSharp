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

/// <summary>Single-submission-at-a-time file queue with asynchronous completion.</summary>
/// <remarks>Calls are serialized. Native references and pinned memory survive until completion.
/// GPU buffers must be in COMMON and remain unused by other queues until the returned task completes.</remarks>
public sealed class StorageQueue : IDisposable, IAsyncDisposable {
    readonly ComOwner<IDStorageQueue> _queue;
    readonly ComOwner<IDStorageFactory> _factory;
    readonly object? _deviceIdentity;
    readonly SemaphoreSlim _gate = new(1, 1);
    int _disposeRequested;
    bool _closed;

    internal StorageQueue(ComOwner<IDStorageQueue> queue, ComOwner<IDStorageFactory> factory, object? deviceIdentity) {
        _queue = queue; _factory = factory; _deviceIdentity = deviceIdentity;
    }

    /// <summary>Reads an exact file range into a new managed byte array.</summary>
    public byte[] Read(StorageFile file, ulong offset, int count) =>
        ReadAsync(file, offset, count).GetAwaiter().GetResult();

    /// <summary>Reads an exact file range without blocking the caller while native I/O completes.</summary>
    /// <remarks>Cancellation is honored before submission only. A submitted operation completes or fails normally;
    /// its destination and native file reference are not released prematurely.</remarks>
    public async Task<byte[]> ReadAsync(StorageFile file, ulong offset, int count, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        _ = checked(offset + (ulong)count);
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        using var source = file.Owner.Retain();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            byte[] data = new byte[count];
            using var pin = data.AsMemory().Pin();
            using var status = SubmitMemory(source.DangerousGetHandle(), offset, count, pin);
            await WaitForCompletionAsync(status).ConfigureAwait(false);
            return data;
        } finally { _gate.Release(); }
    }

    /// <summary>Reads an exact file range into a default-heap buffer and waits for storage completion.</summary>
    public void ReadBuffer(StorageFile file, ulong fileOffset, GpuResource destination, ulong destinationOffset, uint count) =>
        ReadBufferAsync(file, fileOffset, destination, destinationOffset, count).GetAwaiter().GetResult();

    /// <summary>Reads an exact file range into a default-heap buffer asynchronously.</summary>
    /// <remarks>Cancellation is honored before submission only. The caller must establish resource state and queue
    /// ordering before and after this operation. The queue retains the resource until I/O is complete.</remarks>
    public async Task ReadBufferAsync(StorageFile file, ulong fileOffset, GpuResource destination, ulong destinationOffset,
                                      uint count, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentOutOfRangeException.ThrowIfZero(count);
        _ = checked(fileOffset + count);
        if (_deviceIdentity is null || !Equals(_deviceIdentity, destination.DeviceIdentity))
            throw new ArgumentException("Destination must belong to the queue's graphics device.", nameof(destination));
        if (destination.Memory != BufferMemory.Default) throw new ArgumentException("Default heap required.", nameof(destination));
        destination.ValidateRange(destinationOffset, count);
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        using var source = file.Owner.Retain();
        using var resource = destination.Native.Retain();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            using var status = SubmitBuffer(source.DangerousGetHandle(), fileOffset, resource.DangerousGetHandle(), destinationOffset, count);
            await WaitForCompletionAsync(status).ConfigureAwait(false);
        } finally { _gate.Release(); }
    }

    static DSTORAGE_REQUEST Request(nint file, ulong offset, uint count) {
        DSTORAGE_REQUEST request = default;
        request.Options.SourceType = DSTORAGE_REQUEST_SOURCE_TYPE.DSTORAGE_REQUEST_SOURCE_FILE;
        request.Source.File = new() { Source = file, Offset = offset, Size = count };
        request.UncompressedSize = count;
        return request;
    }

    unsafe ComOwner<IDStorageStatusArray> SubmitMemory(nint file, ulong offset, int count, System.Buffers.MemoryHandle pin) {
        DSTORAGE_REQUEST request = Request(file, offset, (uint)count);
        request.Options.DestinationType = DSTORAGE_REQUEST_DESTINATION_TYPE.DSTORAGE_REQUEST_DESTINATION_MEMORY;
        request.Destination.Memory = new() { Buffer = pin.Pointer, Size = (uint)count };
        return Submit(&request);
    }

    unsafe ComOwner<IDStorageStatusArray> SubmitBuffer(nint file, ulong offset, nint resource, ulong destinationOffset, uint count) {
        DSTORAGE_REQUEST request = Request(file, offset, count);
        request.Options.DestinationType = DSTORAGE_REQUEST_DESTINATION_TYPE.DSTORAGE_REQUEST_DESTINATION_BUFFER;
        request.Destination.Buffer = new() { Resource = resource, Offset = destinationOffset, Size = count };
        return Submit(&request);
    }

    unsafe ComOwner<IDStorageStatusArray> Submit(DSTORAGE_REQUEST* request) {
        Guid id = typeof(IDStorageStatusArray).GUID;
        nint pointer = 0;
        Results.Check(_factory.Interface.CreateStatusArray(1, null, &id, &pointer), "IDStorageFactory.CreateStatusArray");
        var status = ComOwner<IDStorageStatusArray>.Adopt(pointer);
        try {
            using var lease = status.Borrow();
            _queue.Interface.EnqueueRequest(request);
            _queue.Interface.EnqueueStatus(lease.Pointer, 0);
            _queue.Interface.Submit();
            return status;
        } catch {
            try { CloseCore(); }
            finally { status.Dispose(); }
            throw;
        }
    }

    async Task WaitForCompletionAsync(ComOwner<IDStorageStatusArray> status) {
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        try {
            while (!status.Interface.IsComplete(0)) {
                if (deadline.Elapsed >= TimeSpan.FromSeconds(30)) throw new TimeoutException("DirectStorage read timed out.");
                await Task.Delay(1).ConfigureAwait(false);
            }
        } catch {
            // Close completes native queue shutdown before references and pinned memory can be released.
            CloseCore();
            throw;
        }
        Results.Check(status.Interface.GetHResult(0), "DirectStorage read");
    }

    void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeRequested) != 0, this);

    // Called exclusively under the gate; waiting operations will reject a closed queue.
    void CloseCore() {
        Interlocked.Exchange(ref _disposeRequested, 1);
        if (_closed) return;
        _closed = true;
        try { _queue.Interface.Close(); }
        finally { _queue.Dispose(); _factory.Dispose(); }
    }

    /// <summary>Waits for in-flight work and closes the native queue. Pending operations are rejected.</summary>
    public void Dispose() {
        Interlocked.Exchange(ref _disposeRequested, 1);
        _gate.Wait();
        try { CloseCore(); }
        finally { _gate.Release(); }
    }

    /// <summary>Asynchronously waits for in-flight work and closes the native queue.</summary>
    public async ValueTask DisposeAsync() {
        Interlocked.Exchange(ref _disposeRequested, 1);
        await _gate.WaitAsync().ConfigureAwait(false);
        try { CloseCore(); }
        finally { _gate.Release(); }
    }
}
