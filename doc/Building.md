# Build DXSharp from source

For package consumption, start with the [published Preview 5 packages](https://github.com/atcarter714/DXSharp/releases/tag/v0.4.0-preview.5) or [templates](../templates/README.md). A checkout is only needed to develop the SDK or its samples.

## Requirements

- Windows x64, PowerShell 7, Visual Studio C++ build tools and Windows SDK 10.0.26100.0.
- .NET SDK selected by [global.json](../global.json) (11.0.100, servicing patches allowed). Install the .NET 10 and 11 runtimes as needed for both package-consumer matrices.
- Python for shader and release package verification.
- Windows Graphics Tools for debug-layer runs; adapter and driver support vary by feature.

## Build and validate

From an x64 Visual Studio Developer PowerShell in the repository root:

```powershell
./build.ps1 -Configuration Release
./build/VerifySamples.ps1
./build/VerifyTemplates.ps1
```

Debug builds are supported by `./build.ps1 -Configuration Debug`. The [build script](../build.ps1) performs locked restore, solution compilation, API coverage checks, baseline tests, interop qualification, packing, and isolated package, shader-task and sample-consumer checks for both supported runtimes. Sample and template verification have their own bounded workloads. CI also qualifies applicable JIT and NativeAOT fixtures.

Outputs include `artifacts/bin`, `artifacts/obj`, `artifacts/test-results`, `artifacts/packages`, and `artifacts/build.binlog`.

Samples default to .NET 10. For .NET 11:

```powershell
dotnet run --project samples/ModernTriangle -c Release -p:DXSharpRuntimeMajor=11
```

Legacy tests outside the baseline filter can be deliberately enabled on a suitable Windows machine with `./build.ps1 -Configuration Debug -RunGraphicsTests`. A failure is not a passing baseline result. Non-Windows cross-compilation requires `-SkipTests` and applicable native build/shader tools; it is not a supported D3D12 runtime configuration.

## Dependency maintenance

Central versions live in [Directory.Packages.props](../Directory.Packages.props). Restore normally uses committed lock files; for intentional changes, update the central pins, run `dotnet restore DXSharp.sln --force-evaluate -m:1`, inspect the lock-file changes and requalify. The modern and legacy compatibility projections carry independent contracts.

Consult [API coverage](API-Coverage.md), the [support matrix](Support-Matrix.md), [release qualification](SDK-Release-Qualification.md) and [publishing guide](Publishing-Previews.md) before changing native versions or distributing new packages. For the initial migration record, see [the archived .NET 10 baseline](archive/NET10-Build-Baseline.md).
