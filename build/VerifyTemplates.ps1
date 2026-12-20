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
$failures = [System.Collections.Generic.List[string]]::new()
function Test-ShaderAssets([string]$Output, [string]$Application, [bool]$Precompiled, [switch]$Published) {
    $executables = @(Get-ChildItem $Output -Filter "$Application.exe" -File -Recurse |
        Where-Object { $Published -or $_.FullName -match '[\\/]bin[\\/]' })
    if ($executables.Count -ne 1) { throw "Expected one built apphost for $Application; got $($executables.Count)" }
    $shaderDir = Join-Path $executables[0].DirectoryName 'Shaders'
    $required = if ($Precompiled) { @('Triangle.VS.dxil','Triangle.PS.dxil') } else { @('Triangle.hlsl') }
    foreach ($name in $required) {
        $file = Join-Path $shaderDir $name
        if (-not (Test-Path $file -PathType Leaf)) { throw "Missing deployed shader: $file" }
        $bytes = [IO.File]::ReadAllBytes($file)
        if ($bytes.Length -eq 0) { throw "Empty shader: $file" }
        if ($Precompiled -and ($bytes.Length -lt 32 -or [Text.Encoding]::ASCII.GetString($bytes,0,4) -ne 'DXBC')) {
            throw "Invalid compiled shader: $file"
        }
    }
    Write-Host "PASS: deployed shader assets for $Application"
    if ($Smoke) {
        $process = Start-Process -FilePath $executables[0].FullName -ArgumentList @('--warp','--frames=4') -PassThru -NoNewWindow
        try {
            if (-not $process.WaitForExit(120000)) {
                $process.Kill($true)
                throw "Graphics smoke test timed out: $Application"
            }
            if ($process.ExitCode -ne 0) { throw "Graphics smoke test failed: $Application ($($process.ExitCode))" }
        } finally { $process.Dispose() }
    }
}
function Test-Case([string]$Name, [scriptblock]$Body) {
    Write-Host "=== $Name ==="
    try { & $Body; Write-Host "PASS: $Name" }
    catch {
        $message = "${Name}: $($_.Exception.Message)"
        $failures.Add($message)
        Write-Warning $message
    }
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
            Test-Case "project/$kind" {
            $name = "Qualification$kind"
            $output = Join-Path $temp $name
            Invoke-Dotnet new "dxsharp-$kind" -n $name -o $output --framework "net$RuntimeMajor.0" --debug:custom-hive $hive
            Invoke-Dotnet build $output -c Release
            if ($Smoke -and $kind -in @('blank','compute','ml')) { Invoke-Dotnet run --project $output -c Release --no-build -- --warp }
            if ($kind -in @('native','desktop','wpf','winui','game')) { Test-ShaderAssets $output $name $false }
            if ($kind -in @('engine','lab')) { Test-ShaderAssets (Join-Path $output "apps/$name.App") "$name.App" $false }
            }
        }
        foreach ($hostKind in @('native','winforms','wpf','winui')) {
            Test-Case "precompiled/$hostKind" {
            $output = Join-Path $temp "Option$hostKind"
            Invoke-Dotnet new dxsharp-game -n "Option$hostKind" -o $output --framework "net$RuntimeMajor.0" --host $hostKind --shader-build true --debug:custom-hive $hive
            Invoke-Dotnet build $output -c Release
            Test-ShaderAssets $output "Option$hostKind" $true
            }
        }
        Test-Case "debug/winui/precompiled/dashed-name" {
            $name = 'DXSharp-Demo-1'
            $output = Join-Path $temp 'WinUIDebug'
            Invoke-Dotnet new dxsharp-game -n $name -o $output --framework "net$RuntimeMajor.0" --host winui --shader-build true --debug:custom-hive $hive
            Invoke-Dotnet build $output -c Debug
            Test-ShaderAssets $output $name $true
        }
        foreach ($kind in @('engine','lab')) {
            Test-Case "precompiled/$kind/winui" {
                $name = "Precompiled$kind"
                $output = Join-Path $temp $name
                Invoke-Dotnet new "dxsharp-$kind" -n $name -o $output --framework "net$RuntimeMajor.0" --host winui --shader-build true --debug:custom-hive $hive
                Invoke-Dotnet build $output -c Release
                Test-ShaderAssets (Join-Path $output "apps/$name.App") "$name.App" $true
            }
        }
        foreach ($precompiled in @($false,$true)) {
            Test-Case "clean-and-publish/winui/precompiled=$precompiled" {
                $name = if ($precompiled) { 'PublishedDxil' } else { 'PublishedHlsl' }
                $output = Join-Path $temp $name
                $published = Join-Path $temp "$name-publish"
                $shaderBuild = $precompiled.ToString().ToLowerInvariant()
                Invoke-Dotnet new dxsharp-game -n $name -o $output --framework "net$RuntimeMajor.0" --host winui --shader-build $shaderBuild --debug:custom-hive $hive
                Invoke-Dotnet build $output -c Release
                Invoke-Dotnet clean $output -c Release
                Invoke-Dotnet build $output -c Release
                Test-ShaderAssets $output $name $precompiled
                Invoke-Dotnet publish $output -c Release -o $published --no-build
                # WinUI requires the project's resource index, not only the runtime PRIs.
                $builtApp = @(Get-ChildItem $output -Filter "$name.exe" -File -Recurse |
                    Where-Object FullName -match '[\\/]bin[\\/]')
                if ($builtApp.Count -ne 1) { throw "Expected one built WinUI apphost for $name" }
                $appPri = Join-Path $builtApp[0].DirectoryName "$name.pri"
                if (-not (Test-Path $appPri -PathType Leaf)) { throw "Missing build PRI: $appPri" }
                $publishedPri = Join-Path $published "$name.pri"
                if (-not (Test-Path $publishedPri -PathType Leaf)) { throw "Missing published PRI: $publishedPri" }
                if ((Get-FileHash $appPri).Hash -ne (Get-FileHash $publishedPri).Hash) { throw "Published PRI differs from build: $publishedPri" }
                Test-ShaderAssets $published $name $precompiled -Published
            }
        }
        Test-Case "item generation and HLSL compilation" {
        $items = Join-Path $temp Items
        Invoke-Dotnet new dxsharp-library -n Items -o $items --framework "net$RuntimeMajor.0" --debug:custom-hive $hive
        foreach ($kind in @('vs','ps','cs','dxr','hlsli','workload','pass','layout')) {
            Invoke-Dotnet new "dxsharp-$kind" -n "Item$kind" -o $items --debug:custom-hive $hive
        }
        $projectPath = Join-Path $items 'Items.csproj'
        [xml]$project = Get-Content $projectPath -Raw
        $group = $project.CreateElement('ItemGroup')
        $reference = $project.CreateElement('PackageReference')
        $reference.SetAttribute('Include', 'DXSharp.Tools.Builds')
        $reference.SetAttribute('Version', '$(DXSharpVersion)')
        $reference.SetAttribute('PrivateAssets', 'all')
        [void]$group.AppendChild($reference)
        foreach ($shader in @(
            @{ File='Itemvs.hlsl'; Entry='VS'; Profile='vs_6_0' },
            @{ File='Itemps.hlsl'; Entry='PS'; Profile='ps_6_0' },
            @{ File='Itemcs.hlsl'; Entry='CS'; Profile='cs_6_0' },
            @{ File='Itemdxr.hlsl'; Entry=''; Profile='lib_6_3' },
            @{ File='Itemworkload.hlsl'; Entry='CS'; Profile='cs_6_0' }
        )) {
            $entry = $project.CreateElement('DXSharpShader')
            $entry.SetAttribute('Include', $shader.File)
            $entry.SetAttribute('Profile', $shader.Profile)
            if ($shader.Entry) { $entry.SetAttribute('EntryPoint', $shader.Entry) }
            [void]$group.AppendChild($entry)
        }
        [void]$project.Project.AppendChild($group)
        $project.Save($projectPath)
        Invoke-Dotnet build $items -c Release
        }
    } finally { Pop-Location }
    if ($failures.Count) {
        throw ("Template qualification failed:" + [Environment]::NewLine + ($failures -join [Environment]::NewLine))
    }
    Write-Host 'PASS: template packaging, installation, generation and builds.'
} finally { Remove-Item $temp -Recurse -Force }
