#requires -Version 7.2
[CmdletBinding()]
param([switch]$CI)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Set-Location "$PSScriptRoot/.."
function Invoke-Dotnet {
    & dotnet @args
    if ($LASTEXITCODE) { throw "dotnet $args failed ($LASTEXITCODE)" }
}
if (-not $IsWindows) { throw 'Windows x64 required' }
$project = 'src/DeskFlow/DeskFlow.csproj'
$checks = 'tests/DeskFlow.Checks'
$version = ([xml](Get-Content $project -Raw)).Project.PropertyGroup.Version
if ($env:GITHUB_REF_TYPE -eq 'tag' -and $env:GITHUB_REF_NAME -cne "v$version") { throw 'Tag differs from project version' }
Invoke-Dotnet build $checks -c Release
$mode = if ($CI) { '--ci' } else { '--skip-live-media' }
foreach ($test in $mode,'--stage-ui','--desktop-layer') {
    Invoke-Dotnet run --project $checks -c Release --no-build -- $test
}
$root = Join-Path $PWD "artifacts/$version"
$app = Join-Path $root 'app'
if (Test-Path $root) { throw "Use a fresh build directory. Existing files preserved at $root" }
Invoke-Dotnet publish $project -c Release -r win-x64 --self-contained true '-p:PublishSingleFile=false' '-p:DebugType=None' -o $app
$runtime = (Get-Content "$app/DeskLattice.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks
$packages = (Get-Content 'src/DeskFlow/obj/project.assets.json' -Raw | ConvertFrom-Json -AsHashtable).packageFolders.Keys
foreach ($fw in $runtime) {
    $name = $fw.name.ToLowerInvariant()
    $folder = $packages | ForEach-Object { Join-Path $_ "$name.runtime.win-x64/$($fw.version)" } |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if (!$folder) { throw "Runtime license missing for $name" }
    $license = Get-ChildItem -Path $folder -File | Where-Object Name -Match '^license(\.txt)?$' | Select-Object -First 1
    if (!$license) { throw "Missing license for $name" }
    Copy-Item $license.FullName "$app/LICENSE-$name.txt"
    Get-ChildItem -Path $folder -Filter '*THIRD*NOTICE*' -File | ForEach-Object {
        Copy-Item $_.FullName "$app/$name-$($_.Name)"
    }
}
Copy-Item LICENSE,README.md $app
if (!(Test-Path "$app/DeskLattice.exe") -or !(Test-Path "$app/DeskLattice.dll")) { throw 'Missing app host or assembly' }
if ($env:GITHUB_OUTPUT) { "version=$version" >> $env:GITHUB_OUTPUT }
Write-Host "Build ready at $app. Signing and release verification pending."
