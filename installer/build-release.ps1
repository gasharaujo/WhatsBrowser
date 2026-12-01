param(
    [string]$Dotnet = 'dotnet',
    [string]$Wix = 'wix'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'WhatsBrowser.csproj'
$out = Join-Path $root 'dist/release'
$portable = Join-Path $out 'portable'
$exe = Join-Path $out 'WhatsBrowser-win-x64.exe'
$msi = Join-Path $out 'WhatsBrowser-Setup-win-x64.msi'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
New-Item -ItemType Directory -Path $portable -Force | Out-Null

& $Dotnet publish $project -c Release -r win-x64 --self-contained true -o $portable -p:RestorePackagesPath="$(Join-Path $root '.packages')" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o executável.' }

Copy-Item -LiteralPath (Join-Path $portable 'WhatsBrowser.exe') -Destination $exe -Force
& $Wix build (Join-Path $PSScriptRoot 'WhatsBrowser.wxs') -arch x64 -d "AppVersion=$version" -d "AppPath=$exe" -o $msi
if ($LASTEXITCODE -ne 0) { throw 'Falha ao compilar o instalador MSI.' }

Get-Item -LiteralPath $exe, $msi
