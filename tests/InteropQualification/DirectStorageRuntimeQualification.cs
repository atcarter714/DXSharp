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
            using var device = GraphicsDevice.Create(new() { UseWarp = true });
            using var storage = factory.CreateQueue(device);
            using var buffer = device.CreateBuffer(count);
            storage.ReadBuffer(file, offset, buffer, 0, count);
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
            Console.WriteLine("PASS: DirectStorage owned file-to-memory and file-to-GPU buffer reads.");
        } finally { File.Delete(path); }
    }
}
