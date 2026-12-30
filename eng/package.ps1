[CmdletBinding()]
param(
    [ValidateSet('unsigned', 'signed')][string]$Mode = 'unsigned',
    [string]$ExpectedSigner,
    [ValidateSet('all', 'portable', 'finalize')][string]$Stage = 'all',
    [string]$OutputRoot,
    [string]$IsccPath
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Set-Location "$PSScriptRoot/.."
Add-Type -AssemblyName System.IO.Compression.FileSystem

$csprojXml = [xml](Get-Content 'src/DeskFlow/DeskFlow.csproj' -Raw)
$version = [string]$csprojXml.Project.PropertyGroup.Version
$root = if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    Join-Path $PWD "artifacts/$version"
} else {
    $OutputRoot
}
$app = Join-Path $root 'app'

if ($Mode -eq 'unsigned' -and $version -notmatch '-preview\.\d+$') {
    throw 'Stable releases require signing.'
}
if ($Mode -eq 'signed' -and [string]::IsNullOrWhiteSpace($ExpectedSigner)) {
    throw 'Missing approved signer subject.'
}

$suffix = if ($Mode -eq 'unsigned') { '-unsigned' } else { '' }
$portableBase = "DeskLattice-$version-win-x64-Portable$suffix"
$setupBase = "DeskLattice-$version-win-x64-Setup$suffix"

function ConvertTo-NumericVersion([string]$semVer) {
    if ($semVer -match '^(\d+)\.(\d+)\.(\d+)(?:-preview\.(\d+))?$') {
        $rev = if ($Matches[4]) { [int]$Matches[4] } else { 0 }
        return "$($Matches[1]).$($Matches[2]).$($Matches[3]).$rev"
    }
    throw "Unsupported version format for Windows PE metadata: $semVer"
}

function Assert-Signature([string]$filePath, [string]$expectedMode, [string]$signerSubject) {
    $sig = Get-AuthenticodeSignature -LiteralPath $filePath
    if ($expectedMode -eq 'signed') {
        if ($sig.Status -ne 'Valid' -or !$sig.TimeStamperCertificate -or $sig.SignerCertificate.Subject -cne $signerSubject) {
            throw "Rejected signature, timestamp or publisher for $(Split-Path $filePath -Leaf)"
        }
    } elseif ($sig.Status -ne 'NotSigned') {
        throw "Unexpected signature status ($($sig.Status)) for $(Split-Path $filePath -Leaf)"
    }
}

function Assert-NormalLaunch([string]$exe) {
    $proc = Start-Process -FilePath $exe -ArgumentList '--check-integrity' -PassThru -WindowStyle Hidden
    try {
        if (!$proc.WaitForExit(20000)) { throw 'Integrity probe timed out' }
        if ($proc.ExitCode -ne 0) {
            throw "Integrity gate failed (exit $($proc.ExitCode)) for $exe. No release. Build on a normal Windows runner."
        }
    } finally { $proc.Dispose() }
}

function Assert-MediaInit([string]$exe) {
    $proc = Start-Process -FilePath $exe -ArgumentList '--check-media' -PassThru -WindowStyle Hidden
    try {
        if (!$proc.WaitForExit(20000)) { throw 'Media probe timed out' }
        if ($proc.ExitCode -notin 0, 4) {
            throw "Media probe failed (exit $($proc.ExitCode)) for $exe."
        }
    } finally { $proc.Dispose() }
}

function Resolve-Iscc([string]$overridePath) {
    if (![string]::IsNullOrWhiteSpace($overridePath)) {
        if (!(Test-Path $overridePath)) { throw "Specified ISCC.exe not found: $overridePath" }
        return (Resolve-Path $overridePath).Path
    }
    $cmd = Get-Command 'iscc' -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidates = @(
        'D:\DeskLatticeBuilds\Tools\InnoSetup6\ISCC.exe',
        'C:\Program Files (x86)\Inno Setup 6\ISCC.exe',
        'C:\Program Files\Inno Setup 6\ISCC.exe',
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    )
    foreach ($p in $candidates) {
        if ($p -and (Test-Path $p)) { return $p }
    }
    throw 'Inno Setup 6 compiler (ISCC.exe) not found. Install Inno Setup 6 or pass -IsccPath.'
}

function Get-RelativePathCompat([string]$basePath, [string]$targetPath) {
    $baseNorm = [System.IO.Path]::GetFullPath($basePath).TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    $targetNorm = [System.IO.Path]::GetFullPath($targetPath)
    if ($targetNorm.StartsWith($baseNorm, [System.StringComparison]::OrdinalIgnoreCase)) {
        return $targetNorm.Substring($baseNorm.Length)
    }
    return [System.IO.Path]::GetFileName($targetNorm)
}

function Assert-AppDirectoryLayout([string]$appDir) {
    $exe = Join-Path $appDir 'DeskLattice.exe'
    if (!(Test-Path $exe)) { throw "Missing $exe" }
    Assert-Signature $exe $Mode $ExpectedSigner

    $actualVer = (Get-Item $exe).VersionInfo.ProductVersion.Split('+')[0]
    if ($actualVer -ne $version) { throw "Stale app version: expected $version, got $actualVer" }

    $rootFiles = @(Get-ChildItem -Path $appDir -Force -File)
    $allowedRoot = @('DeskLattice.exe', 'LICENSE', '使用说明.txt')
    foreach ($rf in $rootFiles) {
        if ($allowedRoot -notcontains $rf.Name) {
            throw "Unexpected file in root publish directory: $($rf.Name)"
        }
    }
    foreach ($req in $allowedRoot) {
        if (!(Test-Path (Join-Path $appDir $req))) { throw "Missing required root file: $req" }
    }

    $rootDirs = @(Get-ChildItem -Path $appDir -Force -Directory)
    if ($rootDirs.Count -ne 1 -or $rootDirs[0].Name -cne 'licenses') {
        $dirNames = ($rootDirs | ForEach-Object { $_.Name }) -join ', '
        throw "Publish root must contain only the 'licenses' folder, found: $dirNames"
    }

    $licFiles = @(Get-ChildItem -Path (Join-Path $appDir 'licenses') -Recurse -Force -File)
    if ($licFiles.Count -lt 2) { throw 'Missing runtime license files in licenses/' }
    foreach ($lf in $licFiles) {
        if ($lf.Extension -notin '.txt', '.TXT') {
            throw "Unexpected file in licenses/: $($lf.Name)"
        }
    }
    foreach ($reqLic in 'LICENSE-microsoft.netcore.app.txt', 'LICENSE-microsoft.windowsdesktop.app.txt') {
        if (!(Test-Path (Join-Path $appDir "licenses/$reqLic"))) {
            throw "Missing required runtime license: licenses/$reqLic"
        }
    }
}

$work = Join-Path $root 'packaging'
$ready = Join-Path $root 'ready'
$setupStaging = Join-Path $root 'setup-unsigned'
$null = New-Item -ItemType Directory -Path $work, $ready -Force

$portableZipReady = Join-Path $ready "$portableBase.zip"
$setupExeStaging = Join-Path $setupStaging "$setupBase.exe"
$setupExeReady = Join-Path $ready "$setupBase.exe"

Assert-AppDirectoryLayout $app
$appFiles = @(Get-ChildItem -Path $app -Recurse -Force -File)
$appExeHash = (Get-FileHash -LiteralPath (Join-Path $app 'DeskLattice.exe') -Algorithm SHA256).Hash

if ($Stage -in 'all', 'portable') {
    # 1. Verify single-file DeskLattice.exe before archiving
    Assert-NormalLaunch (Join-Path $app 'DeskLattice.exe')
    Assert-MediaInit (Join-Path $app 'DeskLattice.exe')

    # 2. Build & verify Portable single-file ZIP
    $zipWork = Join-Path $work ([guid]::NewGuid().ToString('N'))
    $stageFolder = Join-Path $zipWork $portableBase
    $null = New-Item -ItemType Directory -Path $stageFolder -Force
    Copy-Item -Path "$app\*" -Destination $stageFolder -Recurse -Force

    $zipTemp = Join-Path $zipWork "$portableBase.zip"
    [System.IO.Compression.ZipFile]::CreateFromDirectory($stageFolder, $zipTemp, [System.IO.Compression.CompressionLevel]::Optimal, $true)
    [System.IO.Compression.ZipFile]::ExtractToDirectory($zipTemp, (Join-Path $zipWork 'verify'))

    foreach ($file in $appFiles) {
        $rel = Get-RelativePathCompat $app $file.FullName
        $target = Join-Path (Join-Path $zipWork "verify\$portableBase") $rel
        if (!(Test-Path $target)) { throw "Missing file in verified archive: $rel" }
        if ((Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) {
            throw "Archive hash mismatch: $rel"
        }
    }
    Assert-NormalLaunch (Join-Path $zipWork "verify\$portableBase\DeskLattice.exe")
    Copy-Item -LiteralPath $zipTemp -Destination $portableZipReady -Force

    # 3. Compile Setup installer with Inno Setup 6
    $iscc = Resolve-Iscc $IsccPath
    $numVer = ConvertTo-NumericVersion $version
    $null = New-Item -ItemType Directory -Path $setupStaging -Force
    $issPath = Join-Path $PWD 'eng\DeskLattice.iss'
    $iconPath = Join-Path $PWD 'src\DeskFlow\DeskFlow.ico'
    $licPath = Join-Path $PWD 'LICENSE'

    & $iscc /Qp `
        "/DAppVersion=$version" `
        "/DAppVersionNumeric=$numVer" `
        "/DSourceDir=$app" `
        "/DOutputDir=$setupStaging" `
        "/DOutputBaseFilename=$setupBase" `
        "/DIconFile=$iconPath" `
        "/DLicenseFile=$licPath" `
        $issPath
    if ($LASTEXITCODE -ne 0) { throw "ISCC.exe failed ($LASTEXITCODE)" }
    if (!(Test-Path $setupExeStaging)) { throw "Missing compiled installer: $setupExeStaging" }

    Write-Host "Built Portable ZIP and Setup EXE ($($appFiles.Count) clean app files)."
}

if ($Stage -in 'all', 'finalize') {
    if (!(Test-Path $portableZipReady)) { throw "Missing verified portable archive at $portableZipReady" }
    $setupCandidate = if ($Stage -eq 'finalize' -and (Test-Path $setupExeReady)) {
        $setupExeReady
    } else {
        $setupExeStaging
    }
    if (!(Test-Path $setupCandidate)) { throw "Missing setup executable at $setupCandidate" }

    Assert-Signature $setupCandidate $Mode $ExpectedSigner
    $setupVer = (Get-Item $setupCandidate).VersionInfo.ProductVersion.Split('+')[0].Trim()
    if ($setupVer -ne $version) { throw "Stale installer version: expected $version, got $setupVer" }

    # 4. End-to-end silent install -> hash & integrity verification -> clean silent uninstall
    # /VERIFYSTAGE avoids touching HKCU Uninstall or any live running desktop session during automated packaging checks.
    $installVerifyDir = Join-Path $work ("setup-verify-" + [guid]::NewGuid().ToString('N'))
    $uninstaller = Join-Path $installVerifyDir 'unins000.exe'
    try {
        $instProc = Start-Process -FilePath $setupCandidate `
            -ArgumentList "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP- /NOICONS /VERIFYSTAGE /DIR=`"$installVerifyDir`"" `
            -PassThru
        try {
            if (!$instProc.WaitForExit(60000)) { throw 'Silent installer verification timed out' }
            if ($instProc.ExitCode -ne 0) { throw "Silent installer verification failed (exit $($instProc.ExitCode))" }
        } finally { $instProc.Dispose() }

        $installedExe = Join-Path $installVerifyDir 'DeskLattice.exe'
        if (!(Test-Path $installedExe)) { throw 'Installer did not deploy DeskLattice.exe' }
        if ((Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash -ne $appExeHash) {
            throw 'Installed DeskLattice.exe hash does not match published single-file binary'
        }
        foreach ($req in 'LICENSE', '使用说明.txt', 'licenses\LICENSE-microsoft.netcore.app.txt', 'licenses\LICENSE-microsoft.windowsdesktop.app.txt') {
            if (!(Test-Path (Join-Path $installVerifyDir $req))) {
                throw "Installer did not deploy required file: $req"
            }
        }
        Assert-NormalLaunch $installedExe
        Assert-MediaInit $installedExe
    } finally {
        if (Test-Path $uninstaller) {
            $unProc = Start-Process -FilePath $uninstaller `
                -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /VERIFYSTAGE' `
                -PassThru
            try { $null = $unProc.WaitForExit(60000) } finally { $unProc.Dispose() }
        }
    }

    if (Test-Path (Join-Path $installVerifyDir 'DeskLattice.exe')) {
        throw 'Silent uninstaller left DeskLattice.exe behind'
    }
    if (Test-Path $installVerifyDir) { Remove-Item -Recurse -Force $installVerifyDir -ErrorAction SilentlyContinue }

    if ($setupCandidate -ne $setupExeReady) {
        Copy-Item -LiteralPath $setupCandidate -Destination $setupExeReady -Force
    }

    # 5. Generate SHA256SUMS.txt covering both Setup EXE and Portable ZIP
    $sumLines = @(
        "$((Get-FileHash -LiteralPath $setupExeReady -Algorithm SHA256).Hash.ToLowerInvariant())  $setupBase.exe",
        "$((Get-FileHash -LiteralPath $portableZipReady -Algorithm SHA256).Hash.ToLowerInvariant())  $portableBase.zip"
    )
    $sumLines | Set-Content (Join-Path $ready 'SHA256SUMS.txt') -Encoding ascii
    Write-Host "Verified release artifacts in $ready"
    $sumLines | ForEach-Object { Write-Host "  $_" }
}
