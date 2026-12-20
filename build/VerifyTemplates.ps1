[CmdletBinding()]
param([ValidateSet('10','11')][string]$RuntimeMajor = '10', [switch]$Smoke, [string]$ArtifactDirectory, [switch]$PublicPackage)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$temp = Join-Path ([IO.Path]::GetTempPath()) ("dxsharp-templates-" + [Guid]::NewGuid().ToString('N'))
$hive = Join-Path $temp hive
$templateProject = Join-Path $root 'templates/DXSharp.Templates.csproj'
[xml]$templateXml = Get-Content $templateProject -Raw
$templateVersion = [string]$templateXml.Project.PropertyGroup.PackageVersion
$sdkVersion = (Get-Content (Join-Path $root 'templates/content/projects/game/.template.config/template.json') -Raw | ConvertFrom-Json).symbols.'sdk-version'.defaultValue
$oldPackages = $env:NUGET_PACKAGES
$oldHttpCache = $env:NUGET_HTTP_CACHE_PATH
$oldNodeReuse = $env:MSBUILDDISABLENODEREUSE
function Test-SdkRestore([string]$Output) {
    $assets = @(Get-ChildItem $Output -Filter project.assets.json -File -Recurse)
    if (-not $assets.Count) { throw "Missing restore assets: $Output" }
    $count = 0
    foreach ($file in $assets) {
        $graph = Get-Content $file.FullName -Raw | ConvertFrom-Json
        foreach ($entry in $graph.libraries.PSObject.Properties) {
            if ($entry.Value.type -eq 'package' -and $entry.Name -like 'DXSharp.*/*') {
                if (($entry.Name -split '/', 2)[1] -cne $sdkVersion) {
                    throw "Unexpected SDK dependency $($entry.Name) in $($file.FullName)"
                }
                $count++
            }
        }
    }
    if (-not $count) { throw "No DXSharp package restored: $Output" }
}
function Invoke-Dotnet {
    # Do not retain MSBuild worker nodes or Roslyn servers holding the isolated cache.
    if ($args[0] -in @('build','pack','publish')) {
        & dotnet @args --disable-build-servers
    } else { & dotnet @args }
    if ($LASTEXITCODE -ne 0) { throw "dotnet $args failed ($LASTEXITCODE)" }
    if ($args[0] -eq 'build') { Test-SdkRestore $args[1] }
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
        $stdout = Join-Path $temp "$Application-smoke-$([Guid]::NewGuid().ToString('N')).out"
        $stderr = "$stdout.err"
        $process = Start-Process -FilePath $executables[0].FullName -ArgumentList @('--warp','--frames=4') -PassThru -NoNewWindow -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        try {
            if (-not $process.WaitForExit(120000)) {
                $process.Kill($true)
                throw "Graphics smoke test timed out: $Application"
            }
            if ($process.ExitCode -ne 0) { throw "Graphics smoke test failed: $Application ($($process.ExitCode))" }
        } finally {
            $process.Dispose()
            foreach ($log in @($stdout, $stderr)) {
                if (Test-Path $log) { Get-Content $log | ForEach-Object { Write-Host $_ } }
            }
        }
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
    $env:MSBUILDDISABLENODEREUSE = '1'
    $env:NUGET_PACKAGES = Join-Path $temp 'packages'
    $env:NUGET_HTTP_CACHE_PATH = Join-Path $temp 'http-cache'
    @'
<?xml version="1.0" encoding="utf-8"?>
<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>
'@ | Set-Content (Join-Path $temp 'NuGet.Config') -Encoding utf8
    if ($PublicPackage) {
        Push-Location $temp
        try {
            $installed = $false
            for ($attempt = 0; $attempt -lt 12; $attempt++) {
                & dotnet new install "DXSharp.Templates@$templateVersion" --nuget-source https://api.nuget.org/v3/index.json --debug:custom-hive $hive
                if ($LASTEXITCODE -eq 0) { $installed = $true; break }
                Start-Sleep -Seconds 20
            }
            if (-not $installed) { throw 'Public template install failed.' }
        } finally { Pop-Location }
    } else {
    Invoke-Dotnet pack $templateProject -c Release -o $temp
    $package = @(Get-ChildItem $temp -Filter 'DXSharp.Templates.*.nupkg')
    if ($package.Count -ne 1) { throw 'Expected one template package' }
    $archive = [IO.Compression.ZipFile]::OpenRead($package[0].FullName)
    try {
        $configs = @($archive.Entries | Where-Object FullName -like 'content/*/.template.config/template.json')
        $icons = @($archive.Entries | Where-Object FullName -like 'content/*/.template.config/icon.png')
        if ($configs.Count -ne 19 -or $icons.Count -ne $configs.Count) { throw "Template metadata/icon count: $($configs.Count)/$($icons.Count)" }
        $projects = 0
        foreach ($config in $configs) {
            $reader = [IO.StreamReader]::new($config.Open())
            try { $metadata = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
            if ($metadata.symbols.'sdk-version') {
                if ($metadata.symbols.'sdk-version'.defaultValue -cne $sdkVersion) {
                    throw "Wrong SDK default in $($config.FullName)"
                }
                $projects++
            }
        }
        if ($projects -ne 11) { throw "Expected 11 project/solution SDK defaults; found $projects" }
    } finally { $archive.Dispose() }
    Invoke-Dotnet new install $package[0].FullName --debug:custom-hive $hive
    }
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
        Test-Case "explicit SDK version override" {
            $output = Join-Path $temp 'OverrideVersion'
            Invoke-Dotnet new dxsharp-library -n OverrideVersion -o $output --framework "net$RuntimeMajor.0" --sdk-version 0.4.0-preview.4 --debug:custom-hive $hive
            [xml]$generated = Get-Content (Join-Path $output 'OverrideVersion.csproj') -Raw
            if ([string]$generated.Project.PropertyGroup.DXSharpVersion -cne '0.4.0-preview.4') {
                throw 'Explicit SDK version override was not retained.'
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
    if ($ArtifactDirectory -and -not $PublicPackage) {
        New-Item -ItemType Directory -Path $ArtifactDirectory -Force | Out-Null
        Copy-Item $package[0].FullName -Destination $ArtifactDirectory
    }
    Write-Host 'PASS: template packaging, installation, generation and builds.'
} finally {
    $env:NUGET_PACKAGES = $oldPackages
    $env:NUGET_HTTP_CACHE_PATH = $oldHttpCache
    $env:MSBUILDDISABLENODEREUSE = $oldNodeReuse
    for ($attempt = 0; $attempt -lt 6; $attempt++) {
        try { Remove-Item $temp -Recurse -Force -ErrorAction Stop; break }
        catch {
            if ($attempt -eq 5) { throw }
            Start-Sleep -Seconds 2
        }
    }
}
