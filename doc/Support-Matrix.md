# SDK support matrix

This matrix distinguishes declarations, managed workflows and runtime qualification for the published Preview 5 SDK (.NET 10/11). It includes the modern Framework, hosts and media path from Preview 4 plus CPU/GPU workloads, graph recording, GPU queue dependencies, FP64 mathematics, DDS, initial DirectStorage and X3DAudio. It does not declare every native feature production-qualified. See the [release evidence](https://github.com/atcarter714/DXSharp/actions/runs/50578776180).

## Build and deployment

| Dimension | Contract |
| --- | --- |
| Build SDK | .NET SDK 11.0.100, pinned in global.json |
| Modern package targets | net10.0-windows10.0.26100.0 and net11.0-windows10.0.26100.0 |
| Assets and Mathematics packages | net10.0 and net11.0 |
| Graphics architecture | Windows x64; other architectures are not qualified |
| Windows API target | Windows SDK 10.0.26100.0; older Windows builds require separate qualification |
| Native runtime dependencies | Agility 1.722.1-preview, DXC 1.10.2611.19, optional DirectML 1.15.4 |
| Native declarations | CsWin32 0.3.371, Win32Metadata 71.0.45-preview, Agility 1.722.1-preview WinMD |
| Compatibility packages | Existing RCW surface remains separate; modern AOT promises do not apply to it |
| Desktop hosts | Native Win32 and WinForms HWND presentation; optional WPF child-HWND viewport ([contract](Wpf-Hosting.md)); optional WinUI 3 composition viewport ([contract](WinUI-Hosting.md)) |
| Linux | Portable native COM fixture only; no D3D12 renderer support |

Samples default to .NET 10. Select the newer runtime with `-p:DXSharpRuntimeMajor=11` or the qualification scripts' `-RuntimeMajor 11` option. Each runtime has its own JIT/NativeAOT CI jobs and evidence. Building the checkout requires the pinned SDK; consuming the net10 package assets does not require changing an application's target to net11.

## Feature qualification

| Family | Native declarations | Managed workflow | Required runtime evidence |
| --- | --- | --- | --- |
| D3D12/DXGI | Current pinned Agility preview inventory | Devices, queues, resources, pipelines, meshes, depth/stencil and HWND presentation | WARP pixels/numerics, lifecycle and hardware checks |
| DXC | Pinned declarations | Compilation and include callbacks | Native callback fixture and real shader compilation |
| DirectML | Pinned declarations | Add/GEMM with optional fused ReLU | Expected-value checks on supported runtime/device |
| D3D9/10/11 and on12 interop | Pinned declarations | No equivalent modern owned framework | Individual native workloads before broader support claims |
| D2D/DirectWrite/WIC/composition | Pinned declarations | Native escape hatch | Family-specific end-to-end qualification remains |
| Audio/input | Pinned audio, Raw Input, DirectInput/HID, XInput and older GameInput; separately projected X3DAudio 1.7 | X3DAudio mono-source spatial coefficients, selected sample-local behavior | Header/ABI and stereo calculation tests; current GameInput, audio graph integration, voice lifecycle and hardware audio remain separate |
| DDS | Portable parser; numeric typed DXGI formats | Tight 2D mip/array/cube color and BC payloads, upload through Core | Portable invalid-input and BC1 upload/readback fixtures; streaming integration and additional layouts remain |
| DirectStorage | Separately pinned 1.4 native subset | Owned file-source queue, synchronous and asynchronous uncompressed reads to CPU memory/default-heap buffers; app-local runtime required | Dedicated native ABI and runtime byte verification; async lifetime/cancellation tests included in Preview 5; compression, wider destinations and full redistribution remain outside this slice |
| CPU/GPU workloads | D3D12 compute and queue declarations | Deterministic CPU scheduling, multidimensional GPU dispatch, resource hazards and fence-backed GPU scheduling | WARP numerical/readback, slot reuse and dependency tests; multiqueue orchestration and hardware measurements remain |
| Mathematics | Not applicable | Portable double-precision vectors, quaternion and matrix | Numerical/layout JIT and AOT fixtures |
| Media Foundation | Pinned namespace projected and name/IID coverage checked | Optional Media Engine frame-server playback; WIC/CPU transfer and D3D12 texture rendering | Fixture playback, colors, clock/seek/loop and shutdown; audible A/V sync remains hardware qualification |
| D3D12 video | Pinned declarations under Media.MediaFoundation | Native escape hatch; no owned decode/encode workflow | Direct video-command-queue workloads remain unqualified |
| Advanced D3D12 features | Availability varies by pinned interface | Selected native recording paths | Query interface/features and qualify each claimed workflow |

CI validates only the matrix recorded for its exact commit. A skipped hardware capability is not a pass, compilation is not execution, and a name/IID gate is not a complete ABI proof. Retain adapter/driver/runtime details with hardware results. See [qualification](SDK-Release-Qualification.md), [coverage and migration notes](API-Coverage.md), and [the parity roadmap](Competitive-Parity-Roadmap.md).

## Recording and ownership

Only one command list may record with an allocator at a time. Close or dispose the active recording before reusing that allocator; an allocator reset also requires completed submissions. A command-list reset requires a closed, retired list. These checks reject invalid use before native reset/create calls. Native recording callbacks must preserve the list's allocator and recording state and declare their DXSharp dependencies.

Recording remains single-threaded per list. Applications synchronize owner disposal, allocator reset and submissions, and remain responsible for barriers, resource states and cross-queue ordering. Recorded resource references are retained through the relevant submission fence.

## Allocation infrastructure in preview 3

Preview 3 adds bounded descriptor pools and upload rings with per-recording allocation leases. See [resource allocation](tutorials/08-resource-allocation.md) for ownership, no-overwrite and exhaustion contracts. A retired recording must be reset before another submission because its suballocations may have been reclaimed. Multi-queue lifetime tracking does not supply queue ordering or resource barriers. Preview 4 extends this infrastructure with readback rings and typed texture transfers; general pipeline expansion remains separate work.

## Preview 4: texture transfers

Bounded readback rings, typed single-plane sampled Texture2D resources, explicit mip/array/cube descriptions, pitched subresource upload/readback and BC block transfer were introduced in Preview 4. Native format/plane support is queried. Preview 5 adds DDS parsing and GPU-side queue handoffs; generated mips and depth/video planes remain separate. See [texture transfers](tutorials/09-texture-transfers.md); runtime qualification is recorded by the exact CI commit.

## Preview 4: framework and character workload

Framework is now a modern Core/Assets consumer, with GameClock, AnimationPlayer and a persistent GPU skinning/material renderer. Its former experimental public helpers are removed in an explicit breaking migration; see [Framework vision](Framework-Vision.md). CharacterLab uses project references in the checkout and the same isolated package qualification as every other sample. Native camera/message bindings are shared through DXSharp.Native; Desktop schedules frames from idle with Present pacing and retains a timer wakeup for minimized/closing states. Qualification status belongs to the exact CI run, not this description.

## Preview 4 hardware acceptance

Aaron accepted the WinUI samples on Roci (RTX 3080 Ti) on 2026-11-25, reporting that crashes/freezes were resolved and functionality/stability passed. The [hardware record](qualification/WinUI-RTX3080Ti-2026-11-25.md) distinguishes this from a soak, cross-vendor coverage and measured audio latency. Preview 5 adds fractional slider steps; this historical hardware report is not a new Preview 5 hardware acceptance.

## Preview 5: queue handoffs and graph composition

`CommandQueue.WaitGpu` explicitly enqueues a native wait on an already-submitted value from a same-device producer and retains its fence through local completion; it does not infer barriers or resource states. The Framework render graph provides borrowed resource bindings, dependency compilation and pass/barrier recording. Resource residency, automatic multiqueue graph scheduling and transient allocation reuse remain separate work. See [workload patterns](Workload-Patterns.md), [DDS textures](DDS-Textures.md), [DirectStorage](DirectStorage.md) and [X3DAudio](X3DAudio.md).
