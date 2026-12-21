#Requires -Version 5.1
<#
.SYNOPSIS
    install.ps1 - install the Harbor CLI from a GitHub Release archive.

.DESCRIPTION
    Downloads the NativeAOT zip published by the release workflow
    (harbor-<rid>.zip with Harbor.App.Cli.exe and providers\ beside it),
    verifies it against the release SHA256SUMS.txt, and installs it into
    the install directory (default: %LOCALAPPDATA%\Programs\Harbor) plus a
    harbor.cmd shim next to the binary. The install directory is added to
    the User PATH idempotently unless -NoPath is given. No administrator
    rights are needed and no .NET runtime is required. User configuration
    (for example %USERPROFILE%\.harbor) is never touched.

    One-liner (latest release):

        irm https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.ps1 | iex

    Pinned release, downloaded to a file first:

        Invoke-WebRequest https://raw.githubusercontent.com/refusedguy/Harbor-Harness/dev/dist/install.ps1 -OutFile .\install.ps1
        powershell -ExecutionPolicy Bypass -File .\install.ps1 -Tag v0.8.0

.PARAMETER Tag
    Release tag, e.g. v0.8.0 (default: latest release). Alias: -Version.
    Environment fallback: HARBOR_TAG.

.PARAMETER Repo
    GitHub repo as OWNER/NAME (default: refusedguy/Harbor-Harness).
    Environment fallback: HARBOR_REPO.

.PARAMETER Rid
    Runtime id: win-x64 or win-arm64 (default: detected from the OS
    architecture). Environment fallback: HARBOR_RID.

.PARAMETER InstallDir
    Install directory (default: %LOCALAPPDATA%\Programs\Harbor).

.PARAMETER ArchivePath
    Install from a local harbor-<rid>.zip instead of downloading. The
    matching SHA256SUMS.txt beside the archive (or -Sha256SumsPath) is
    still required unless -NoChecksum is given. Useful for CI smoke tests
    and offline installs.

.PARAMETER Sha256SumsPath
    Path to the SHA256SUMS.txt to verify against (default: SHA256SUMS.txt
    beside -ArchivePath, or the one downloaded from the release).

.PARAMETER BaseUrl
    Override the release download base URL (for example a local mirror).
    Takes precedence over -Tag.

.PARAMETER NoPath
    Do not add the install directory to the User PATH (or the current
    session PATH).

.PARAMETER NoChecksum
    Skip SHA256SUMS.txt verification (not recommended). A checksum
    mismatch otherwise fails closed and nothing is installed.

.PARAMETER SkipSmoke
    Skip the post-install `Harbor.App.Cli.exe --version` smoke run.

.EXAMPLE
    .\install.ps1 -Tag v0.8.0
    Installs harbor-win-x64.zip (or win-arm64) from release v0.8.0.

.EXAMPLE
    .\install.ps1 -ArchivePath .\harbor-win-x64.zip -InstallDir D:\Tools\Harbor -NoPath
    Installs a local archive without touching PATH.

.NOTES
    Compatible with Windows PowerShell 5.1 and PowerShell 7. The Windows
    counterpart of dist/install.sh.
#>
[CmdletBinding()]
param(
    [Alias('Version')]
    [string]$Tag,
    [string]$Repo,
    [string]$Rid,
    [string]$InstallDir,
    [string]$ArchivePath,
    [string]$Sha256SumsPath,
    [string]$BaseUrl,
    [switch]$NoPath,
    [switch]$NoChecksum,
    [switch]$SkipSmoke
)

function Get-DefaultRid {
    $archText = $null
    try {
        $archText = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    }
    catch {
        $archText = $env:PROCESSOR_ARCHITECTURE
    }
    $archKey = ''
    if ($archText) { $archKey = ([string]$archText).ToLowerInvariant() }
    switch ($archKey) {
        { $_ -in 'x64', 'amd64' } { return 'win-x64' }
        { $_ -in 'arm64', 'aarch64' } { return 'win-arm64' }
        default {
            throw "install.ps1: unsupported Windows architecture '$archText' (published archives: win-x64, win-arm64; override with -Rid)"
        }
    }
}

function Invoke-Download {
    param([string]$Url, [string]$OutFile)
    $splat = @{ Uri = $Url; OutFile = $OutFile }
    # Windows PowerShell 5.1 needs the basic parser on hosts without the
    # IE engine; PowerShell 7 accepts the switch too, but only add it
    # where the live cmdlet actually has the parameter.
    $cmd = Get-Command Invoke-WebRequest -ErrorAction Stop
    if ($cmd.Parameters.ContainsKey('UseBasicParsing')) {
        $splat['UseBasicParsing'] = $true
    }
    try {
        Invoke-WebRequest @splat
    }
    catch {
        throw "install.ps1: could not download $Url ($($_.Exception.Message))"
    }
}

function Assert-Checksum {
    param([string]$File, [string]$SumsFile, [string]$AssetName)
    $expected = $null
    foreach ($line in (Get-Content -LiteralPath $SumsFile)) {
        if ($line -match '^([0-9a-fA-F]{64})[ \t]+\*?(.+?)\s*$') {
            $name = [System.IO.Path]::GetFileName($Matches[2].Trim())
            if ($name -eq $AssetName) {
                $expected = $Matches[1].ToLowerInvariant()
                break
            }
        }
    }
    if (-not $expected) {
        throw "install.ps1: $AssetName is not listed in SHA256SUMS.txt; refusing to install unverified (pass -NoChecksum to skip)"
    }
    $actual = (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -ne $expected) {
        throw "install.ps1: checksum mismatch for $AssetName`n  expected: $expected`n  actual:   $actual"
    }
}

function Test-PathEntry {
    param([string]$PathValue, [string]$Dir)
    if (-not $PathValue) { return $false }
    $target = $Dir.Trim().TrimEnd([char[]]'\').TrimEnd([char[]]'/').ToLowerInvariant()
    foreach ($entry in $PathValue.Split(';')) {
        $e = $entry.Trim().Trim([char]'"').TrimEnd([char[]]'\').TrimEnd([char[]]'/').ToLowerInvariant()
        if ($e -eq $target) { return $true }
    }
    return $false
}

function Add-ToUserPath {
    param([string]$Dir)
    $userPath = [System.Environment]::GetEnvironmentVariable('Path', 'User')
    if (Test-PathEntry $userPath $Dir) { return $false }
    if ($userPath) {
        $newPath = $userPath.TrimEnd(';') + ';' + $Dir
    }
    else {
        $newPath = $Dir
    }
    [System.Environment]::SetEnvironmentVariable('Path', $newPath, 'User')
    return $true
}

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try {
    [System.Net.ServicePointManager]::SecurityProtocol = [System.Net.ServicePointManager]::SecurityProtocol -bor [System.Net.SecurityProtocolType]::Tls12
}
catch {
    # PowerShell 7/.NET does not gate TLS 1.2 through this switch.
}

if (-not $Repo) {
    if ($env:HARBOR_REPO) { $Repo = $env:HARBOR_REPO } else { $Repo = 'refusedguy/Harbor-Harness' }
}
if ($Repo -notmatch '^[A-Za-z0-9_.\-]+/[A-Za-z0-9_.\-]+$') {
    throw "install.ps1: -Repo must be OWNER/NAME, got '$Repo'"
}
if (-not $Rid -and $env:HARBOR_RID) { $Rid = $env:HARBOR_RID }
if (-not $Tag -and $env:HARBOR_TAG) { $Tag = $env:HARBOR_TAG }
if ($Tag -and $Tag -notmatch '^[A-Za-z0-9._\-]+$') {
    throw "install.ps1: -Tag must be a plain release tag such as v0.8.0, got '$Tag'"
}

if (-not $InstallDir) {
    $InstallDir = Join-Path ([System.Environment]::GetFolderPath('LocalApplicationData')) 'Programs\Harbor'
}
$InstallDir = [System.IO.Path]::GetFullPath($InstallDir)
if (Test-Path -LiteralPath $InstallDir -PathType Leaf) {
    throw "install.ps1: -InstallDir '$InstallDir' exists as a file"
}

$workDir = $null
$stagingRoot = $null
$backup = $null
$hadExisting = $false
try {
    if ($ArchivePath) {
        $archive = [System.IO.Path]::GetFullPath($ArchivePath)
        if (-not (Test-Path -LiteralPath $archive -PathType Leaf)) {
            throw "install.ps1: -ArchivePath '$ArchivePath' does not exist"
        }
        if ([System.IO.Path]::GetExtension($archive) -ne '.zip') {
            throw "install.ps1: -ArchivePath must be a .zip release archive, got '$archive' (use -BaseUrl for tar.gz mirrors)"
        }
        $asset = [System.IO.Path]::GetFileName($archive)
        if (-not $Rid) {
            if ($asset -match '^harbor-(win-(?:x64|arm64))\.zip$') {
                $Rid = $Matches[1]
            }
            else {
                $Rid = Get-DefaultRid
            }
        }
        if (-not $Sha256SumsPath) {
            $candidate = Join-Path ([System.IO.Path]::GetDirectoryName($archive)) 'SHA256SUMS.txt'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { $Sha256SumsPath = $candidate }
        }
    }
    else {
        if (-not $Rid) { $Rid = Get-DefaultRid }
        $asset = "harbor-$Rid.zip"
        if ($BaseUrl) {
            $base = $BaseUrl.TrimEnd('/')
        }
        elseif ($Tag) {
            $base = "https://github.com/$Repo/releases/download/$Tag"
        }
        else {
            $base = "https://github.com/$Repo/releases/latest/download"
        }
        $workDir = Join-Path ([System.IO.Path]::GetTempPath()) ('harbor-install-' + [System.Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Force $workDir | Out-Null
        $archive = Join-Path $workDir $asset
        Write-Host "harbor install: $Repo $(if ($Tag) { $Tag } else { 'latest' }) $asset"
        Write-Host "harbor install: $base/$asset"
        Invoke-Download "$base/$asset" $archive
        if (-not $NoChecksum) {
            $Sha256SumsPath = Join-Path $workDir 'SHA256SUMS.txt'
            Invoke-Download "$base/SHA256SUMS.txt" $Sha256SumsPath
        }
    }

    if ($Rid -notin @('win-x64', 'win-arm64')) {
        throw "install.ps1: unsupported -Rid '$Rid' (published Windows archives: win-x64, win-arm64)"
    }

    if ($NoChecksum) {
        Write-Warning 'install.ps1: skipping checksum verification (-NoChecksum)'
    }
    else {
        if (-not $Sha256SumsPath -or -not (Test-Path -LiteralPath $Sha256SumsPath -PathType Leaf)) {
            throw "install.ps1: no SHA256SUMS.txt available for $asset; refusing to install unverified (pass -NoChecksum to skip, or -Sha256SumsPath)"
        }
        Write-Host "harbor install: verifying $asset against SHA256SUMS.txt"
        Assert-Checksum $archive $Sha256SumsPath $asset
        Write-Host 'harbor install: checksum ok'
    }

    $parent = [System.IO.Path]::GetDirectoryName($InstallDir)
    New-Item -ItemType Directory -Force $parent | Out-Null
    $stagingRoot = Join-Path $parent ('.harbor-staging-' + [System.Guid]::NewGuid().ToString('N'))
    Expand-Archive -Path $archive -DestinationPath $stagingRoot -Force

    $srcDir = $stagingRoot
    if (-not (Test-Path -LiteralPath (Join-Path $srcDir 'Harbor.App.Cli.exe') -PathType Leaf)) {
        $dirs = @(Get-ChildItem -LiteralPath $stagingRoot -Directory)
        if ($dirs.Count -eq 1 -and (Test-Path -LiteralPath (Join-Path $dirs[0].FullName 'Harbor.App.Cli.exe') -PathType Leaf)) {
            $srcDir = $dirs[0].FullName
        }
        else {
            throw "install.ps1: archive $asset does not contain Harbor.App.Cli.exe"
        }
    }

    $backup = Join-Path $parent ('.harbor-backup-' + [System.Guid]::NewGuid().ToString('N'))
    $hadExisting = Test-Path -LiteralPath $InstallDir
    if ($hadExisting) {
        Move-Item -LiteralPath $InstallDir -Destination $backup
    }
    try {
        Move-Item -LiteralPath $srcDir -Destination $InstallDir
    }
    catch {
        if ($hadExisting -and (Test-Path -LiteralPath $backup)) {
            Move-Item -LiteralPath $backup -Destination $InstallDir
            $backup = $null
        }
        throw "install.ps1: failed to move staged install into place ($($_.Exception.Message))"
    }
    $installedExe = Join-Path $InstallDir 'Harbor.App.Cli.exe'

    try {
        $shim = Join-Path $InstallDir 'harbor.cmd'
        $shimBody = "@echo off`r`nrem Generated by Harbor dist/install.ps1 - do not edit.`r`n`"%~dp0Harbor.App.Cli.exe`" %*`r`n"
        Set-Content -LiteralPath $shim -Value $shimBody -Encoding Ascii -NoNewline
    }
    catch {
        $note = if ($backup) { " (previous install kept at $backup)" } else { '' }
        throw "install.ps1: failed to write harbor.cmd shim$note ($($_.Exception.Message))"
    }

    if (-not $NoPath) {
        if (Add-ToUserPath $InstallDir) {
            Write-Host "harbor install: added $InstallDir to the User PATH"
        }
        else {
            Write-Host "harbor install: $InstallDir is already on the User PATH"
        }
        if (-not (Test-PathEntry $env:Path $InstallDir)) {
            if ($env:Path) { $env:Path = $env:Path.TrimEnd(';') + ';' + $InstallDir } else { $env:Path = $InstallDir }
        }
    }

    if (-not $SkipSmoke) {
        try {
            $smokeOut = & $installedExe --version 2>&1 | Out-String
            if ($LASTEXITCODE -ne 0) {
                Write-Warning "install.ps1: smoke run failed (exit $LASTEXITCODE): $($smokeOut.Trim())"
            }
            else {
                Write-Host "harbor install: smoke ok: $($smokeOut.Trim())"
            }
        }
        catch {
            Write-Warning "install.ps1: smoke run failed: $($_.Exception.Message)"
        }
    }

    if ($hadExisting -and $backup -and (Test-Path -LiteralPath $backup)) {
        try {
            Remove-Item -LiteralPath $backup -Recurse -Force
        }
        catch {
            Write-Warning "install.ps1: could not remove previous install backup at $backup ($($_.Exception.Message)); delete it manually"
        }
        $backup = $null
    }

    Write-Host "harbor install: done: $InstallDir"
    Write-Host 'harbor install: open a new terminal, then run: harbor --version'
}
catch {
    $msg = $_.Exception.Message
    if ($msg -notlike 'install.ps1:*') { $msg = "install.ps1: $msg" }
    throw $msg
}
finally {
    if ($workDir -and (Test-Path -LiteralPath $workDir)) {
        Remove-Item -LiteralPath $workDir -Recurse -Force -ErrorAction SilentlyContinue
    }
    if ($stagingRoot -and (Test-Path -LiteralPath $stagingRoot)) {
        Remove-Item -LiteralPath $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
