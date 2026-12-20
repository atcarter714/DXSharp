using DXSharp.Graphics;
using DXSharp.Storage;

namespace InteropQualification;

internal static class DirectStorageRuntimeQualification {
    internal static void Run() {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        Console.WriteLine($"Process: {Environment.ProcessPath}");
        Console.WriteLine($"Base directory: {AppContext.BaseDirectory}");
        Console.WriteLine($"Working directory: {Environment.CurrentDirectory}");
        Console.WriteLine($"DirectStorage module: {Windows.Win32.Storage.DirectStorage.DirectStorageNative.LoadedModulePath}");
        string path = Path.Combine(Path.GetTempPath(), $"dxsharp-storage-{Guid.NewGuid():N}.bin");
        const int count = 65536, offset = 4096;
        byte[] expected = new byte[count + offset];
        for (int i = 0; i < expected.Length; ++i) expected[i] = (byte)((i * 73 + (i >> 8) * 11) & 255);
        File.WriteAllBytes(path, expected);
        try {
            using var factory = StorageFactory.Create();
            using var file = factory.OpenFile(path);
            using (var cpu = factory.CreateQueue()) {
                if (!cpu.Read(file, offset, count).AsSpan().SequenceEqual(expected.AsSpan(offset)))
                    throw new InvalidOperationException("DirectStorage CPU data mismatch.");
            }
            // Both requests acquire their file leases before returning, including the one
            // waiting for the single native submission slot.
            using (var cpu = factory.CreateQueue()) {
                using var asyncFile = factory.OpenFile(path);
                var first = cpu.ReadAsync(asyncFile, offset, count);
                var second = cpu.ReadAsync(asyncFile, 0, count);
                asyncFile.Dispose();
                Task.WhenAll(first, second).GetAwaiter().GetResult();
                if (!first.Result.AsSpan().SequenceEqual(expected.AsSpan(offset)) ||
                    !second.Result.AsSpan().SequenceEqual(expected.AsSpan(0, count)))
                    throw new InvalidOperationException("DirectStorage asynchronous CPU data mismatch.");

                using var cancellation = new CancellationTokenSource();
                cancellation.Cancel();
                try {
                    _ = cpu.ReadAsync(file, offset, count, cancellation.Token).GetAwaiter().GetResult();
                    throw new InvalidOperationException("DirectStorage accepted a pre-cancelled request.");
                } catch (OperationCanceledException) { }

                var pending = cpu.ReadAsync(file, offset, count);
                cpu.DisposeAsync().AsTask().GetAwaiter().GetResult();
                if (!pending.GetAwaiter().GetResult().AsSpan().SequenceEqual(expected.AsSpan(offset)))
                    throw new InvalidOperationException("DirectStorage disposal corrupted in-flight data.");
                try {
                    _ = cpu.ReadAsync(file, offset, count).GetAwaiter().GetResult();
                    throw new InvalidOperationException("DirectStorage accepted a request on a closed queue.");
                } catch (ObjectDisposedException) { }
            }
            using var device = GraphicsDevice.Create(new() { UseWarp = true });
            using var storage = factory.CreateQueue(device);
            using var buffer = device.CreateBuffer(count);
            storage.ReadBufferAsync(file, offset, buffer, 0, count).GetAwaiter().GetResult();
            using var readback = device.CreateBuffer(count, BufferMemory.Readback);
            using var queue = device.CreateCommandQueue();
            using var allocator = device.CreateCommandAllocator();
            using var commands = device.CreateCommandList(allocator);
            commands.Transition(buffer, ResourceState.Common, ResourceState.CopySource);
            commands.CopyBuffer(buffer, readback, count);
            commands.Close();
            queue.Wait(queue.Submit(commands));
            byte[] actual = new byte[count];
            readback.Read<byte>(actual);
            if (!actual.AsSpan().SequenceEqual(expected.AsSpan(offset)))
                throw new InvalidOperationException("DirectStorage GPU data mismatch.");
            Console.WriteLine("PASS: DirectStorage synchronous/asynchronous file-to-memory and asynchronous file-to-GPU buffer reads, cancellation and lifetime.");
        } finally { File.Delete(path); }
    }
}
