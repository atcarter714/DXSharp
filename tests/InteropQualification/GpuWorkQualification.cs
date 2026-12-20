using DXSharp.Framework.Workloads;
using DXSharp.Graphics;
using DXSharp.Shaders;

namespace InteropQualification;

internal static class GpuWorkQualification {
    internal static void Run( GraphicsDevice device, ShaderCompiler compiler ) {
        const string source = """
            RWStructuredBuffer<uint> Values : register(u0);
            cbuffer Params : register(b0) { uint Width; uint Height; uint Depth; uint Add; };
            [numthreads(4, 4, 2)]
            void Fill(uint3 id : SV_DispatchThreadID) {
                if (id.x >= Width || id.y >= Height || id.z >= Depth) return;
                uint index = id.x + Width * (id.y + Height * id.z);
                Values[index] = index;
            }
            [numthreads(4, 4, 2)]
            void Increment(uint3 id : SV_DispatchThreadID) {
                if (id.x >= Width || id.y >= Height || id.z >= Depth) return;
                uint index = id.x + Width * (id.y + Height * id.z);
                Values[index] += Add;
            }
            """;
        const uint width=13,height=7,depth=3,count=width*height*depth;
        const ulong bytes=count*4;
        var grid=DispatchGrid.ForElements(width,height,depth,4,4,2);
        Require(grid == new DispatchGrid(4,2,2),"multidimensional ceil");
        using var root=device.CreateRootSignature(1,4);
        using var fill=device.CreateComputePipeline(root,compiler.Compile(source,"Fill","cs_6_0"));
        using var increment=device.CreateComputePipeline(root,compiler.Compile(source,"Increment","cs_6_0"));
        using var values=device.CreateBuffer(bytes,unorderedAccess:true);
        using var readback=device.CreateBuffer(bytes,BufferMemory.Readback);
        using var gpu=new GpuWorkScheduler(device,slots:1);
        GpuResource[] buffers=[values];
        uint[] parameters=[width,height,depth,7];
        var first=gpu.Schedule(commands => {
            commands.Transition(values,ResourceState.Common,ResourceState.UnorderedAccess);
            var jobs=new ComputeJobBatch(commands,buffers);
            jobs.DispatchGroups(fill,grid,0,1,parameters);
            jobs.DispatchGroups(increment,grid,1,1,parameters);
            commands.Transition(values,ResourceState.UnorderedAccess,ResourceState.CopySource);
            commands.CopyBuffer(values,readback,bytes);
            commands.Transition(values,ResourceState.CopySource,ResourceState.Common);
        });
        first.Complete();
        Require(first.IsCompleted && first.CompletionValue>0,"fence completion");
        uint[] data=new uint[count];
        readback.Read<uint>(data);
        for(uint i=0;i<count;i++) Require(data[i]==i+7,"3D dispatch and UAV hazard result");
        bool rejected=false;
        try { gpu.Schedule(_ => throw new InvalidOperationException("recording fixture")); }
        catch(InvalidOperationException e) when(e.Message=="recording fixture") { rejected=true; }
        Require(rejected,"callback failure propagation");
        var second=gpu.Schedule(commands => {
            commands.Transition(values,ResourceState.Common,ResourceState.UnorderedAccess);
            var jobs=new ComputeSequence(commands);
            jobs.Dispatch(increment,grid,[new ComputeBufferBinding(0,values,ComputeBufferKind.UnorderedAccess,true)],1,parameters);
            commands.Transition(values,ResourceState.UnorderedAccess,ResourceState.CopySource);
            commands.CopyBuffer(values,readback,bytes);
            commands.Transition(values,ResourceState.CopySource,ResourceState.Common);
        },first);
        second.Complete();
        Require(second.CompletionValue>first.CompletionValue,"monotonic slot reuse");
        readback.Read<uint>(data);
        for(uint i=0;i<count;i++) Require(data[i]==i+14,"reused command slot result");
        var cpu = new ThreadPoolWorkScheduler(2);
        uint[] prepared = new uint[count];
        var preparation = cpu.Schedule(new Prepare(prepared), prepared.Length, 32);
        using var upload = device.CreateBuffer(bytes, BufferMemory.Upload);
        var third = gpu.Schedule(commands => {
            upload.Write<uint>(prepared);
            commands.Transition(values,ResourceState.Common,ResourceState.CopyDestination);
            commands.CopyBuffer(upload,values,bytes);
            commands.Transition(values,ResourceState.CopyDestination,ResourceState.UnorderedAccess);
            var sequence = new ComputeSequence(commands);
            ComputeBufferBinding[] bindings = [new(0,values,ComputeBufferKind.UnorderedAccess,true)];
            sequence.Dispatch(increment,grid,bindings,1,parameters);
            sequence.Dispatch(increment,grid,bindings,1,parameters);
            sequence.Transition(values,ResourceState.UnorderedAccess,ResourceState.CopySource);
            commands.CopyBuffer(values,readback,bytes);
            sequence.Transition(values,ResourceState.CopySource,ResourceState.Common);
        },second,preparation);
        third.Complete();
        readback.Read<uint>(data);
        var verified = new int[data.Length];
        var verification = gpu.ScheduleCpu(cpu,new Verify(data,verified),data.Length,32,third);
        cpu.Complete(verification);
        Require(verified.All(value => value == 1),"CPU-GPU-CPU dependency results");
        // A real compute-to-copy handoff: do not CPU-wait the producer.
        using var producer = device.CreateCommandQueue(QueueKind.Compute);
        using var consumer = device.CreateCommandQueue(QueueKind.Copy);
        using var producerAllocator = device.CreateCommandAllocator(QueueKind.Compute);
        using var consumerAllocator = device.CreateCommandAllocator(QueueKind.Copy);
        using var producerCommands = device.CreateCommandList(producerAllocator);
        using var consumerCommands = device.CreateCommandList(consumerAllocator);
        using var handoffBuffer = device.CreateBuffer(bytes, unorderedAccess:true);
        using var handoffReadback = device.CreateBuffer(bytes, BufferMemory.Readback);
        producerCommands.Transition(handoffBuffer,ResourceState.Common,ResourceState.UnorderedAccess);
        var handoff = new ComputeSequence(producerCommands);
        handoff.Dispatch(fill,grid,[new ComputeBufferBinding(0,handoffBuffer,ComputeBufferKind.UnorderedAccess,true)],1,parameters);
        producerCommands.Transition(handoffBuffer,ResourceState.UnorderedAccess,ResourceState.Common);
        producerCommands.Close();

        consumerCommands.Transition(handoffBuffer,ResourceState.Common,ResourceState.CopySource);
        consumerCommands.CopyBuffer(handoffBuffer,handoffReadback,bytes);
        consumerCommands.Transition(handoffBuffer,ResourceState.CopySource,ResourceState.Common);
        consumerCommands.Close();
        ulong produced = producer.Submit(producerCommands);
        try {
            _ = consumer.WaitGpu(producer, produced + 1);
            throw new InvalidOperationException("Future producer fence was accepted.");
        } catch (ArgumentOutOfRangeException) { }
        try {
            _ = producer.WaitGpu(producer, produced);
            throw new InvalidOperationException("Self dependency was accepted.");
        } catch (ArgumentException) { }
        ulong marker = consumer.WaitGpu(producer, produced);
        ulong copied = consumer.Submit(consumerCommands);
        Require(copied > marker, "GPU dependency completion marker");
        handoffBuffer.Dispose(); // Both recordings own independent resource leases.
        consumer.Wait(copied);
        handoffReadback.Read<uint>(data);
        for (uint i = 0; i < count; i++) Require(data[i] == i, "GPU queue handoff result");
        producer.Wait(produced); // Retire producer leases only after dependent GPU completion was verified.
        Console.WriteLine("PASS: GPU workload scheduler, 3D dispatch, UAV hazards, fence completion, recording recovery, CPU/GPU dependency bridges and GPU-side compute-to-copy handoff.");
    }
    private readonly record struct Prepare(uint[] Data) : IBatchJob {
        public void Execute(WorkRange range) {
            for(int i=range.Start;i<range.End;i++) Data[i]=(uint)i*3;
        }
    }
    private readonly record struct Verify(uint[] Data,int[] Verified) : IBatchJob {
        public void Execute(WorkRange range) {
            for(int i=range.Start;i<range.End;i++) Verified[i]=Data[i]==(uint)i*3+14?1:0;
        }
    }
    private static void Require(bool condition,string name) {
        if(!condition) throw new InvalidOperationException("GPU workload qualification: "+name);
    }
}
