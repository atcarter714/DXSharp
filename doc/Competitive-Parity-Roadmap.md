# DXSharp engineering roadmap

Updated December 22, 2026. Baseline: [0.4.0-preview.5](https://github.com/atcarter714/DXSharp/releases/tag/v0.4.0-preview.5), published and verified against NuGet.org on .NET 10/11. This is an engineering direction, not a committed release date or blanket support claim.

## Product target

Build an independently usable Windows GPU workload orchestration SDK and game/engine laboratory for .NET. Maintain explicit resource ownership and execution while unifying analytical, procedural and learned computations. Keep creative tooling and engine architecture flexible.

Native interop breadth, managed workflow quality and runtime qualification are separate. Vortice, Silk.NET and TerraFX are useful comparative references; SharpDX is a historical reference. Full parity across every backend is not an exit condition.

## Published baseline

| Area | Preview 5 delivery | Remaining work |
| --- | --- | --- |
| Runtime and native foundation ([#32](https://github.com/atcarter714/DXSharp/issues/32)) | .NET 10/11, public generated COM, updated Agility metadata; isolated package/JIT/AOT gates | Signature and ABI expansion, hardware-specific validation, newer runtime revisions |
| Rendering infrastructure ([#33](https://github.com/atcarter714/DXSharp/issues/33)) | Bounded descriptors, upload/readback rings, typed textures, DDS, explicit queue handoffs, render graph | Bindings, residency/placed resources, transient allocations, fine-grained synchronization |
| Windows game APIs ([#34](https://github.com/atcarter714/DXSharp/issues/34)) | Initial DirectStorage 1.4 reads, X3DAudio spatial calculations, Media Foundation playback, desktop hosts | Current GameInput, advanced storage/streaming, reusable audio lifecycle, D3D12 video |
| Production and performance ([#35](https://github.com/atcarter714/DXSharp/issues/35)) | Qualification fixtures and 17 sample consumers; independent template release | Hardware benchmarks and coverage, DRED/diagnostics, production soak |

The earlier retail metadata audit identified 107 absent D3D12 names; the Preview 4 inventory accounts for these, and Preview 5 uses a newer pinned preview metadata baseline. Consult [API coverage](API-Coverage.md) and the [support matrix](Support-Matrix.md) for precise evidence. Do not use the historical audit as a current gap count.

## Next priorities

The following is a proposed sequence for the next development cycle; exact scope depends on qualification and integration needs.

1. **Ecosystem consumers:** update the independent [Noesis](https://github.com/atcarter714/DXSharp.Noesis) and [Houdini](https://github.com/atcarter714/DXSharp.Houdini) integrations against Preview 5. Keep vendor runtime and licensing boundaries separate. Fleet Battler remains a standalone SDK sample.
2. **GPU execution fundamentals:** owned command bundles, indirect draw/dispatch, enhanced barriers, richer root bindings, explicit feature queries and safe resource/allocator lifetimes.
3. **Autonomous GPU workloads:** qualify native Work Graphs, mesh shaders and capability-gated mesh nodes with conventional compute/indirect paths available as appropriate. Separate native GPU work graphs from the SDK's CPU-defined render/execution graph.
4. **Heterogeneous execution:** persistent typed entity attribute buffers, explicit dirty-range transfers, generalized CPU/GPU dependencies, cross-queue execution planning and transient-resource reuse. Avoid hiding the cost of synchronization and memory movement.
5. **Content and Windows APIs:** deepen the Houdini asset pipeline and glTF/DDS support; evaluate FBX as a stretch goal, not a delivered feature. Current GameInput, broader DirectStorage and XAudio2 voice/streaming workflows remain open.
6. **Neural and advanced rendering research:** capability-gated SM 6.10 LinAlg, DirectX Compute Graph Compiler integration evaluation, richer DXR workflows, and neural workloads interoperating with conventional GPU buffers. Keep private research separate from public SDK commitments.
7. **Production readiness:** reproducible diagnostics, equivalent throughput benchmarks, multi-vendor hardware evidence and bounded lifecycle stress tests.

## Acceptance and release policy

- Preserve explicit ownership and fence retirement, including native recording dependencies and all consuming queues.
- Verify published packages using clean external consumers on both supported runtimes; retain exact commit, package manifest and device/driver evidence.
- Measure native declarations, ABI/lifetime behavior, managed workflows and runtime workloads independently. Feature skips are not passes.
- Use native fixtures for ABI and ownership, WARP numeric/pixel tests where supported, and hardware-specific qualification for advanced features.
- Measure CPU recording cost, memory/allocations, GPU time, p50/p95/p99 frame timing, and resource throughput with reproducible workloads before making comparative claims.
- Keep new features in focused PRs and publish immutable versions only after the applicable gates pass.
- Windows PC x64 is the current qualified graphics target. Xbox, ARM64 and other backends require separate platform qualification.

See [workload patterns](Workload-Patterns.md), [architecture](SDK-Architecture.md), [framework direction](Framework-Vision.md), [release qualification](SDK-Release-Qualification.md), and the [sample index](../samples/README.md).
