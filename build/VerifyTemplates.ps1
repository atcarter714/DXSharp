[CmdletBinding()]
param([ValidateSet('10','11')][string]$RuntimeMajor = '10', [switch]$Smoke)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$temp = Join-Path ([IO.Path]::GetTempPath()) ("dxsharp-templates-" + [Guid]::NewGuid().ToString('N'))
$hive = Join-Path $temp hive
function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $args failed ($LASTEXITCODE)" }
}
New-Item -ItemType Directory -Path $temp | Out-Null
try {
    Invoke-Dotnet pack (Join-Path $root 'templates/DXSharp.Templates.csproj') -c Release -o $temp
    $package = @(Get-ChildItem $temp -Filter 'DXSharp.Templates.*.nupkg')
    if ($package.Count -ne 1) { throw 'Expected one template package' }
    $archive = [IO.Compression.ZipFile]::OpenRead($package[0].FullName)
    try {
        $configs = @($archive.Entries | Where-Object FullName -like 'content/*/.template.config/template.json')
        $icons = @($archive.Entries | Where-Object FullName -like 'content/*/.template.config/icon.png')
        if ($configs.Count -ne 19 -or $icons.Count -ne $configs.Count) { throw "Template metadata/icon count: $($configs.Count)/$($icons.Count)" }
    } finally { $archive.Dispose() }
    Invoke-Dotnet new install $package[0].FullName --debug:custom-hive $hive
    Push-Location $temp
    try {
        foreach ($kind in @('blank','native','desktop','wpf','winui','game','compute','ml','library','engine','lab')) {
            $name = "Qualification$kind"
            $output = Join-Path $temp $name
            Invoke-Dotnet new "dxsharp-$kind" -n $name -o $output --framework "net$RuntimeMajor.0" --debug:custom-hive $hive
            Invoke-Dotnet build $output -c Release
            if ($Smoke -and $kind -in @('blank','compute','ml')) { Invoke-Dotnet run --project $output -c Release --no-build -- --warp }
            if ($Smoke -and $kind -in @('native','desktop','wpf','winui','game')) { Invoke-Dotnet run --project $output -c Release --no-build -- --warp --frames=4 }
        }
        foreach ($hostKind in @('native','winforms','wpf','winui')) {
            $output = Join-Path $temp "Option$hostKind"
            Invoke-Dotnet new dxsharp-game -n "Option$hostKind" -o $output --framework "net$RuntimeMajor.0" --host $hostKind --shader-build true --debug:custom-hive $hive
            Invoke-Dotnet build $output -c Release
            if ($Smoke) { Invoke-Dotnet run --project $output -c Release --no-build -- --warp --frames=4 }
        }
        $items = Join-Path $temp Items
        Invoke-Dotnet new dxsharp-library -n Items -o $items --framework "net$RuntimeMajor.0" --debug:custom-hive $hive
        foreach ($kind in @('vs','ps','cs','dxr','hlsli','workload','pass','layout')) {
            Invoke-Dotnet new "dxsharp-$kind" -n "Item$kind" -o $items --debug:custom-hive $hive
        }
        Invoke-Dotnet build $items -c Release
    } finally { Pop-Location }
    Write-Host 'PASS: template packaging, installation, generation and builds.'
} finally { Remove-Item $temp -Recurse -Force }
