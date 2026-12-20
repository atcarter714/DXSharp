# DXSharp Templates

Official project, solution and item templates for Windows x64 .NET 10/11.

Install development sources: `dotnet new install ./templates/content`. Pack: `dotnet pack templates/DXSharp.Templates.csproj -c Release`. Install the resulting .nupkg by path. Once published, install from NuGet.org with `dotnet new install DXSharp.Templates@0.4.0-preview.5`.

Projects: dxsharp-blank, dxsharp-game, dxsharp-native, dxsharp-desktop, dxsharp-wpf, dxsharp-winui, dxsharp-compute, dxsharp-ml, dxsharp-library.
Solutions: dxsharp-engine, dxsharp-lab.
Items: dxsharp-vs, dxsharp-ps, dxsharp-cs, dxsharp-dxr, dxsharp-hlsli, dxsharp-workload, dxsharp-pass, dxsharp-layout.

Every project/solution supports --framework net10.0|net11.0 and --sdk-version. Executable projects offer --gpu-validation. All windowed projects and solutions offer --host native|winforms|wpf|winui and --shader-build (runtime DXC by default).

    dotnet new dxsharp-game -n MyGame --host winui --framework net11.0
    dotnet new dxsharp-engine -n MyEngine --host native --shader-build true

WinUI uses an unpackaged x64 apphost with self-contained Windows App SDK dependencies. Windows Desktop runtime is required for WPF/WinForms; graphics applications require a suitable Windows/D3D12 environment. WARP smoke flags: --warp --frames=4. Windows Graphics Tools is required for debug layer.

Item templates produce source files; add shader build entries and bind resources as appropriate. Graphics pass is a recording helper, not a render graph API; DXR item is a shader library, not a complete pipeline. Visual Studio new-project discovery depends on IDE support; Add New Item integration requires separate IDE tooling.

Run build/VerifyTemplates.ps1 on Windows. Default SDK package version is 0.4.0-preview.5; use `--sdk-version` to override it. The independent `templates-release.yml` workflow qualifies the template package on .NET 10 and 11, publishes the tested artifact using NuGet trusted publishing, and verifies public installs. Configure the NuGet trusted publishing policy for `atcarter714/DXSharp`, workflow `templates-release.yml`, environment `nuget`, scoped to `DXSharp.Templates` (new package and new versions). Never commit credentials.

### Shader deployment

Windowed templates deploy HLSL source as ordinary files under the application output Shaders directory in runtime-DXC mode. Build-time DXC mode deploys compiled Triangle.VS.dxil and Triangle.PS.dxil files instead. Both modes load assets relative to AppContext.BaseDirectory, not the process working directory or WinUI resource names. Qualification checks deployed assets and runs the actual generated apphosts with WARP and bounded presentation.

Shader mode is selected at MSBuild time via conditional Compile Remove items, not C# preprocessor directives in template content. This keeps the generated source consistent with the selected shader assets and allows switching modes by changing DXSharpPrecompileShaders and rebuilding. The unused partial implementation is retained in the project directory but excluded from compilation.

### Template revision 0.4.0-preview.5

The template package version is independent of the generated SDK reference, which now defaults to 0.4.0-preview.5. For a clean local upgrade, uninstall the existing DXSharp.Templates package and install the new .nupkg by path. Already generated projects are not modified by template updates.

WinUI projects include a design-time-only workaround for WindowsAppSDK #6666 (Rider runtime payload clutter), imported when no custom after-common targets have already been configured. Real builds and publish retain the self-contained Windows App SDK payload. IDE presentation still requires interactive verification.
