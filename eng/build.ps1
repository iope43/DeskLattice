[CmdletBinding()]
param(
    [switch]$CI,
    [string]$OutputRoot
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Set-Location "$PSScriptRoot/.."

function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $args failed ($LASTEXITCODE)" }
}

$isWin = if (Test-Path variable:IsWindows) { $IsWindows } else { $true }
if (-not $isWin) { throw 'Windows x64 required' }

$project = 'src/DeskFlow/DeskFlow.csproj'
$checks = 'tests/DeskFlow.Checks'
$csprojXml = [xml](Get-Content $project -Raw)
$version = [string]$csprojXml.Project.PropertyGroup.Version
$tfm = [string]$csprojXml.Project.PropertyGroup.TargetFramework

if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -cne "v$version") {
    throw 'Tag differs from project version'
}

Invoke-Dotnet build $checks -c Release
$mode = if ($CI) { '--ci' } else { '--skip-live-media' }
foreach ($test in $mode, '--stage-ui', '--desktop-layer') {
    Invoke-Dotnet run --project $checks -c Release --no-build -- $test
}

$root = if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    Join-Path $PWD "artifacts/$version"
} else {
    $OutputRoot
}
$app = Join-Path $root 'app'
if (Test-Path $root) { throw "Use a fresh build directory. Existing files preserved at $root" }

Invoke-Dotnet publish $project -c Release -r win-x64 --self-contained true `
    '-p:PublishSingleFile=true' `
    '-p:IncludeNativeLibrariesForSelfExtract=true' `
    '-p:EnableCompressionInSingleFile=true' `
    '-p:DebugType=None' `
    '-p:DebugSymbols=false' `
    '-p:SatelliteResourceLanguages=zh-Hans' `
    -o $app

# Defense-in-depth: ensure no diagnostic dump helper or symbol file leaks into the clean single-file output.
Get-ChildItem -Path $app -File | Where-Object { $_.Name -ieq 'createdump.exe' -or $_.Extension -ieq '.pdb' } |
    Remove-Item -Force

$publishedFiles = @(Get-ChildItem -Path $app -Recurse -File)
if ($publishedFiles.Count -ne 1 -or $publishedFiles[0].Name -cne 'DeskLattice.exe') {
    $names = ($publishedFiles | ForEach-Object { $_.Name }) -join ', '
    throw "Expected single-file publish containing only DeskLattice.exe, found: $names"
}

$runtimeConfigPath = Join-Path $PWD "src/DeskFlow/bin/Release/$tfm/win-x64/DeskLattice.runtimeconfig.json"
if (!(Test-Path $runtimeConfigPath)) { throw "Missing runtimeconfig at $runtimeConfigPath" }
$runtime = (Get-Content $runtimeConfigPath -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks
$assets = Get-Content 'src/DeskFlow/obj/project.assets.json' -Raw | ConvertFrom-Json
$packages = @($assets.packageFolders.PSObject.Properties | ForEach-Object { $_.Name })

$licensesDir = Join-Path $app 'licenses'
$null = New-Item -ItemType Directory -Path $licensesDir -Force
foreach ($fw in $runtime) {
    $name = $fw.name.ToLowerInvariant()
    $folder = $packages | ForEach-Object { Join-Path $_ "$name.runtime.win-x64/$($fw.version)" } |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (!$folder) { throw "Runtime license missing for $name" }
    $license = Get-ChildItem -Path $folder -File | Where-Object { $_.Name -match '^license(\.txt)?$' } | Select-Object -First 1
    if (!$license) { throw "Missing license for $name" }
    Copy-Item $license.FullName (Join-Path $licensesDir "LICENSE-$name.txt")
    Get-ChildItem -Path $folder -Filter '*THIRD*NOTICE*' -File | ForEach-Object {
        Copy-Item $_.FullName (Join-Path $licensesDir "$name-$($_.Name)")
    }
}

Copy-Item 'LICENSE' (Join-Path $app 'LICENSE')
Copy-Item 'eng/PORTABLE_README.txt' (Join-Path $app '使用说明.txt')

$exe = Join-Path $app 'DeskLattice.exe'
if (!(Test-Path $exe)) { throw 'Missing DeskLattice.exe' }
$actualVer = (Get-Item $exe).VersionInfo.ProductVersion.Split('+')[0]
if ($actualVer -ne $version) { throw "Stale app version: expected $version, got $actualVer" }

if ($env:GITHUB_OUTPUT) { "version=$version" >> $env:GITHUB_OUTPUT }
Write-Host "Single-file build ready at $app ($((Get-ChildItem $app -Recurse -File).Count) files). Packaging pending."
