[CmdletBinding()]
param([switch] $Runtime, [string] $SdkDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
$version = '1.4.0'
$work = Join-Path $root "artifacts/directstorage/$version"
New-Item -ItemType Directory -Force $work | Out-Null
if (-not $SdkDirectory) {
    $SdkDirectory = Join-Path $work 'sdk'
    $archive = Join-Path $work 'Microsoft.Direct3D.DirectStorage.nupkg'
    $url = "https://api.nuget.org/v3-flatcontainer/microsoft.direct3d.directstorage/$version/microsoft.direct3d.directstorage.$version.nupkg"
    if (-not (Test-Path $archive)) {
        $temporary = "$archive.tmp"
        Invoke-WebRequest -Uri $url -OutFile $temporary
        Move-Item $temporary $archive -Force
    }
    & dotnet nuget verify $archive --all
    if ($LASTEXITCODE -ne 0) { throw 'DirectStorage package signature verification failed.' }
    if (-not (Test-Path (Join-Path $SdkDirectory 'native/include/dstorage.h'))) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::ExtractToDirectory($archive, $SdkDirectory, $true)
    }
    Get-FileHash $archive -Algorithm SHA256 | Format-List
}
$include = Join-Path $SdkDirectory 'native/include'
if (-not (Test-Path (Join-Path $include 'dstorage.h'))) { throw 'Missing DirectStorage header.' }
$lib = @(Get-ChildItem $SdkDirectory -Recurse -File -Filter 'dstorage.lib' | Where-Object { $_.FullName -match '[\\/]x64[\\/]' })
if ($lib.Count -ne 1) { throw 'Expected exactly one x64 DirectStorage import library.' }
$bin = Join-Path $SdkDirectory 'native/bin/x64'
if (-not (Test-Path (Join-Path $bin 'dstorage.dll'))) { throw 'Missing x64 DirectStorage runtime.' }
$exe = Join-Path $work 'DirectStorageQualification.exe'
$object = Join-Path $work 'DirectStorageQualification.obj'
$source = Join-Path $root 'tests/DirectStorageQualification/NativeQualification.cpp'
& cl.exe /nologo /std:c++20 /EHsc /W4 "/I$include" "/Fo$object" "/Fe$exe" $source $lib[0].FullName
if ($LASTEXITCODE -ne 0) { throw 'DirectStorage native qualification compilation failed.' }
Copy-Item (Join-Path $bin '*.dll') $work -Force
$runArgs = @()
if ($Runtime) { $runArgs += (Join-Path $work 'fixture.bin') }
try {
    & $exe @runArgs | Tee-Object -FilePath (Join-Path $work 'native-abi.txt')
    if ($LASTEXITCODE -ne 0) { throw 'DirectStorage native qualification failed.' }
} finally {
    if ($Runtime) { Remove-Item (Join-Path $work 'fixture.bin') -ErrorAction SilentlyContinue }
}
