# DirectStorage file-to-resource workflow (Preview 5 candidate)

Use the optional Microsoft DirectStorage 1.4 x64 desktop redistributable in the application output directory. DXSharp does not load the Windows system stub or redistribute the vendor runtime automatically. The dedicated qualification script acquires the pinned Microsoft package and verifies the native header fixture.

```csharp
using DXSharp.Graphics;
using DXSharp.Storage;

// With an existing device, and an application-owned file:
using var factory = StorageFactory.Create();
using var file = factory.OpenFile(path);
await using var storage = factory.CreateQueue(device);
using var buffer = device.CreateBuffer(byteCount);
await storage.ReadBufferAsync(file, fileOffset, buffer, 0, byteCount);

// The buffer is now ready in COMMON; record the appropriate transition
// on the consuming graphics/compute/copy command list before using it.
```

For CPU destinations, `await storage.ReadAsync(file, offset, count)` returns a managed byte array. The existing synchronous APIs remain available. Each queue serializes submissions; waiting for I/O does not occupy a managed thread. This is not a multi-request batching or GPU-fence-handoff abstraction.

- Source and destination leases remain alive through native completion. CPU memory stays pinned until its last native use.
- Cancellation applies before native submission; once submitted, the task completes or fails normally. This avoids exposing memory that native I/O may still be writing.
- GPU resources must be in COMMON, belong to the queue device, and not be accessed by another queue until the task completes. The caller owns resource transitions and cross-queue ordering.
- Queue disposal rejects new/waiting work and drains active work. Use asynchronous disposal on a UI thread.
- A 30-second native-completion timeout closes the queue before releasing its destination. A closed queue must be recreated.
- Only uncompressed file-to-memory and file-to-default-heap-buffer transfers are covered; compression, texture destinations, true batched in-flight requests, GPU fence signaling, redistributable packaging and asset streaming are separately tracked.

The runtime fixture compares deterministic bytes at a nonzero file offset, exercises simultaneous managed callers, early file-owner disposal, pre-submission cancellation, disposal during I/O and GPU readback. Qualification belongs to the exact CI commit; this document does not claim the new async tests have already passed.
