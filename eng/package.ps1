#requires -Version 7.2
[CmdletBinding()]
param([ValidateSet('unsigned','signed')][string]$Mode='unsigned', [string]$ExpectedSigner)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Set-Location "$PSScriptRoot/.."
$version = ([xml](Get-Content src/DeskFlow/DeskFlow.csproj -Raw)).Project.PropertyGroup.Version
$root = Join-Path $PWD "artifacts/$version"
$app = Join-Path $root 'app'
$name = "DeskLattice-$version-win-x64-$Mode"
if ($Mode -eq 'unsigned' -and $version -notmatch '-preview\.\d+$') { throw 'Stable releases require signing.' }
if ($Mode -eq 'signed' -and [string]::IsNullOrWhiteSpace($ExpectedSigner)) { throw 'Missing approved signer subject.' }
foreach ($ext in 'exe','dll') {
    $file = "$app/DeskLattice.$ext"
    $sig = Get-AuthenticodeSignature -LiteralPath $file
    if ($Mode -eq 'signed') {
        if ($sig.Status -ne 'Valid' -or !$sig.TimeStamperCertificate -or $sig.SignerCertificate.Subject -cne $ExpectedSigner) {
            throw "Rejected signature, timestamp or publisher for $ext"
        }
    } elseif ($sig.Status -ne 'NotSigned') { throw "Unexpected signature status for $ext" }
}
if ((Get-Item "$app/DeskLattice.exe").VersionInfo.ProductVersion.Split('+')[0] -ne $version) { throw 'Stale app version' }
$files = Get-ChildItem $app -Recurse -Force -File
if ($files | Where-Object { $_.Extension -notin '.dll','.exe','.json','.txt','.md','' -or
    ($_.Extension -eq '.json' -and $_.Name -notin 'DeskLattice.deps.json','DeskLattice.runtimeconfig.json') -or
    ($_.Extension -eq '' -and $_.Name -ne 'LICENSE') }) { throw 'Unexpected file in publish directory' }
foreach ($required in 'LICENSE','README.md','coreclr.dll','PresentationFramework.dll','DeskLattice.runtimeconfig.json','DeskLattice.deps.json') {
    if (!(Test-Path "$app/$required")) { throw "Missing $required" }
}
function Assert-NormalLaunch([string]$exe) {
    $proc = Start-Process -FilePath $exe -ArgumentList '--check-integrity' -PassThru -WindowStyle Hidden
    try {
        if (!$proc.WaitForExit(15000)) { throw 'Integrity probe timed out' }
        if ($proc.ExitCode -ne 0) { throw "Integrity gate failed (exit $($proc.ExitCode)). No release. Build on a normal Windows runner." }
    } finally { $proc.Dispose() }
}
Assert-NormalLaunch "$app/DeskLattice.exe"
$work = Join-Path $root ([guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory "$work/$name" -Force
Copy-Item "$app/*" "$work/$name" -Force -Recurse
$zip = "$work/$name.zip"
[IO.Compression.ZipFile]::CreateFromDirectory("$work/$name",$zip,[IO.Compression.CompressionLevel]::Optimal,$true)
[IO.Compression.ZipFile]::ExtractToDirectory($zip,"$work/verify")
foreach ($file in $files) {
    $target = Join-Path "$work/verify/$name" ([IO.Path]::GetRelativePath($app,$file.FullName))
    if ((Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw 'Archive mismatch' }
}
Assert-NormalLaunch "$work/verify/$name/DeskLattice.exe"
$ready = New-Item -ItemType Directory "$root/ready"
Copy-Item $zip $ready.FullName
"$((Get-FileHash $zip).Hash.ToLowerInvariant())  $name.zip" | Set-Content "$ready/SHA256SUMS.txt" -Encoding ascii
Write-Host "Verified $name.zip"
