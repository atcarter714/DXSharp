# CPU and GPU workload patterns

DXSharp.Framework.Workloads contains the CPU batch scheduler and the independently submitted GPU scheduler. DXSharp.Core.Graphics contains frame-integrated compute recorders.

## Choose an execution model

- Use IWorkScheduler for independent CPU ranges. Jobs are copied by value; shared arrays remain owned by the caller.
- Use ComputeJobBatch for fixed root UAV layouts and allocation-free hazard bookkeeping on an existing command list.
- Use ComputeSequence for explicit root bindings and resource-based UAV ordering. It allocates a dictionary; do not assume it is allocation-free.
- Use GpuWorkScheduler for separate queue submissions and fence completion. Recording is synchronous, GPU execution is asynchronous, and slot exhaustion applies blocking backpressure.

## Frame-integrated compute

Transition the buffers to UAV state before dispatch. The following assumes four distinct UAV buffers, compatible pipelines with four root UAVs and an inline constants parameter, and a positive count:

```csharp
var batch = new ComputeJobBatch( commands, buffers );
var grid = DispatchGrid.ForElements( count, 1, 1, 64 );
batch.DispatchGroups( integrate, grid, 0b0011, 0b0100, constants );
batch.DispatchGroups( transform, grid, 0b0100, 0b1000, constants );
commands.Transition( buffers[3], ResourceState.UnorderedAccess, ResourceState.VertexAndConstantBuffer );
```

The second dispatch is ordered against the first by a UAV barrier. The transition makes the generated vertex data usable by rendering. The caller establishes subsequent resource states and manages frame-slot retirement.

## Independent queue execution

```csharp
using var scheduler = new GpuWorkScheduler( device, slots: 3 );
GpuWorkHandle handle = scheduler.Schedule( commands => {
    commands.Transition( output, ResourceState.Common, ResourceState.UnorderedAccess );
    var sequence = new ComputeSequence( commands );
    sequence.Dispatch( kernel, DispatchGrid.ForElements( count, 1, 1, 64 ),
        [new( 0, output, ComputeBufferKind.UnorderedAccess, true )], 1, [count] );
    sequence.Transition( output, ResourceState.UnorderedAccess, ResourceState.CopySource );
    commands.CopyBuffer( output, readback, bytes );
    sequence.Transition( output, ResourceState.CopySource, ResourceState.Common );
} );
handle.Complete();
readback.Read<uint>( results );
```

Here output is a default-heap UAV buffer, readback is a readback-heap buffer and the kernel uses one root UAV followed by one inline constant. The scheduler owns the queue and recording slots, not the input and output buffers. Do not reuse an upload or readback region until its previous GPU use completes. For multiple outstanding jobs, use separate staging regions.

## CPU/GPU dependencies

```csharp
WorkHandle prepared = cpu.Schedule( prepareJob, count, 256 );
GpuWorkHandle computed = gpu.Schedule( RecordCompute, cpuDependency: prepared );
WorkHandle consumed = gpu.ScheduleCpu( cpu, consumeJob, count, 256, computed );
cpu.Complete( consumed );
```

RecordCompute runs after preparation completes. ScheduleCpu waits for the GPU fence before scheduling CPU consumers. If the consumer needs mapped/readback data, acquire it only after fence completion and before reusing the staging region. These bridges block at the dependency boundary; they are not an asynchronous task graph.

## Fleet Battler

Traffic, tactical evaluation and orbital geometry use the frame-integrated pattern, preserving persistent buffers, explicit transitions, frame-slot readback retirement and CPU-authoritative fallback. The independent scheduler is qualified separately using a CPU preparation job, real GPU dispatches and CPU verification. No additional queue is introduced into the game merely to demonstrate an API.

## Qualification

GpuWorkQualification tests actual WARP dispatch and readback, non-divisible three-dimensional element counts, dependent UAV accesses, command slot reuse, failed recording recovery and CPU/GPU dependency bridges. Existing traffic, tactical and orbit visibility qualification remains in place.

Automatic resource-state inference, cross-queue synchronization and nonblocking heterogeneous DAG scheduling are not implemented by these APIs.
