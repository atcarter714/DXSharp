# DXSharp

**A modern GPU workload orchestration SDK for C# and .NET.**

DXSharp brings explicit Direct3D 12 graphics and GPU compute, source-generated native interop, DXC, DirectML, asset processing, animation, media and workload orchestration into a modular SDK. It preserves control over GPU resources, resource states, queues and synchronization while providing reusable managed workflows.

## Choose a package

| Package | Purpose |
| --- | --- |
| [DXSharp.Core](https://www.nuget.org/packages/DXSharp.Core) | Owned Direct3D 12 devices, resources, command recording, pipelines, synchronization and DXC |
| [DXSharp.Native](https://www.nuget.org/packages/DXSharp.Native) | Generated native interfaces and data types |
| [DXSharp.Mathematics](https://www.nuget.org/packages/DXSharp.Mathematics) | Portable double-precision vectors, quaternion and matrix types |
| [DXSharp.Assets](https://www.nuget.org/packages/DXSharp.Assets) | Portable glTF/GLB model, animation and DDS texture data |
| [DXSharp.Framework](https://www.nuget.org/packages/DXSharp.Framework) | CPU/GPU scheduling, render graphs, animation, GPU skinning and frame rendering |
| [DXSharp.Framework.Desktop](https://www.nuget.org/packages/DXSharp.Framework.Desktop) | WinForms hosting |
| [DXSharp.Framework.Wpf](https://www.nuget.org/packages/DXSharp.Framework.Wpf) | WPF viewport hosting |
| [DXSharp.Framework.WinUI](https://www.nuget.org/packages/DXSharp.Framework.WinUI) | WinUI composition hosting |
| [DXSharp.DirectML](https://www.nuget.org/packages/DXSharp.DirectML) | DirectML operator and tensor execution |
| [DXSharp.Media](https://www.nuget.org/packages/DXSharp.Media) | Media Foundation playback with D3D12 presentation |
| [DXSharp.Tools.Builds](https://www.nuget.org/packages/DXSharp.Tools.Builds) | Build-time DXC compilation with MSBuild |

The original DXSharp and DXSharp.Dxc packages retain the legacy compatibility API. New applications should use the modern Core, Native and optional packages above.

## Get started

Use Windows x64 with a supported .NET target and D3D12-capable adapter. Assets and Mathematics are portable; the build task targets .NET Standard 2.0 for MSBuild compatibility. See the package's **Frameworks** and **Dependencies** tabs for its exact targets and references.

To install the current Core prerelease in an SDK-style Windows project:

```powershell
dotnet add package DXSharp.Core --prerelease
```

For reproducible builds, pin the intended published version. A minimal device check:

```csharp
using DXSharp.Graphics;

using var device = GraphicsDevice.Create();
Console.WriteLine(device.AdapterName);
```

Alternatively, install [DXSharp.Templates](https://www.nuget.org/packages/DXSharp.Templates) to start a graphics, compute or engine project.

## Documentation and samples

- [Repository and latest Fleet Battler playtest](https://github.com/atcarter714/DXSharp)
- [Versioned SDK releases](https://github.com/atcarter714/DXSharp/releases)
- [First application tutorial](https://github.com/atcarter714/DXSharp/blob/main/doc/tutorials/01-get-started.md)
- [Runnable samples](https://github.com/atcarter714/DXSharp/tree/main/samples)
- [CPU/GPU workload patterns](https://github.com/atcarter714/DXSharp/blob/main/doc/Workload-Patterns.md)
- [Support matrix and qualification boundaries](https://github.com/atcarter714/DXSharp/blob/main/doc/Support-Matrix.md)
- [Report an issue](https://github.com/atcarter714/DXSharp/issues)

Native API declarations do not imply managed helpers or device-specific runtime qualification for every feature. Check the release notes and query feature support on the target adapter.

Created by Aaron T. Carter / Arkaen Solutions. [MIT license](https://github.com/atcarter714/DXSharp/blob/main/LICENSE.md).
