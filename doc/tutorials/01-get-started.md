# Create your first DXSharp application

Use a Windows x64 machine with .NET 10 or 11 and the Windows API target shown below. Preview 5 is published on NuGet.org; a source checkout is not required. For building the SDK itself, see [building and qualification](../Building.md).

In a separate directory, create `FirstGpuApp.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0-windows10.0.26100.0</TargetFramework>
    <RuntimeIdentifier>win-x64</RuntimeIdentifier>
    <SelfContained>false</SelfContained>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="DXSharp.Core" Version="0.4.0-preview.5" />
  </ItemGroup>
</Project>
```

Create `Program.cs`:

```csharp
using DXSharp.Graphics;

using var device = GraphicsDevice.Create(new() { UseWarp = args.Contains("--warp") });
Console.WriteLine(device.AdapterName);
```

Restore from NuGet.org and run the bounded device-creation example:

```powershell
dotnet restore --source https://api.nuget.org/v3/index.json
dotnet run --no-restore -- --warp
```

The program prints the software adapter name. Omit `--warp` to let DXSharp choose a hardware adapter. The packaged Agility SDK is enabled by default. The application owns the device, so use `using` or a longer-lived owner for it and dispose objects after their final CPU use.

For local SDK development, substitute the qualified package directory as an additional restore source. The [published templates](../../templates/README.md) provide an alternative starting point.

Next, [present a buffered frame](02-buffered-rendering.md).
