<#
.SYNOPSIS
Installs or updates eThang Agent from its GitHub release.

.DESCRIPTION
Downloads the latest release archive, verifies its published SHA-256 checksum, and installs it
to %LOCALAPPDATA%\Programs\eThangAgent. Adds that directory to the user PATH and creates a
Start Menu shortcut. Does nothing when the installed version is already current.

.PARAMETER Version
The version to install instead of the latest release.

.PARAMETER Source
Install from a local archive or an extracted directory instead of downloading. Needs -Version.

.PARAMETER InstallDir
Where to install. Defaults to %LOCALAPPDATA%\Programs\eThangAgent.

.PARAMETER NoPath
Leave the user PATH alone.

.PARAMETER NoShortcut
Do not create the Start Menu shortcut.

.EXAMPLE
irm https://raw.githubusercontent.com/eThang-Org/ethang-agent/master/install.ps1 | iex
#>
[CmdletBinding()]
param(
    [string] $Version,
    [string] $Source,
    [string] $InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\eThangAgent'),
    [switch] $NoPath,
    [switch] $NoShortcut
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$Repository = 'eThang-Org/ethang-agent'
$LauncherName = 'ethang-agent.exe'
$DesktopName = 'eThangAgent.Desktop.exe'
$ShortcutName = 'eThang Agent.lnk'

function Get-ReleaseVersion {
    $headers = @{ 'User-Agent' = 'ethang-agent-install'; 'Accept' = 'application/vnd.github+json' }
    if ($env:GITHUB_TOKEN) {
        $headers['Authorization'] = "Bearer $($env:GITHUB_TOKEN)"
    }
    $release = Invoke-RestMethod -Uri "https://api.github.com/repos/$Repository/releases/latest" -Headers $headers
    $tag = [string] $release.tag_name
    if (-not $tag) {
        throw 'the latest release carries no tag.'
    }
    return $tag.TrimStart('v')
}

function Format-Version {
    param([string] $Text)

    $head = ($Text -split '\+')[0].Trim()
    $parsed = [version] '0.0'
    if (-not [version]::TryParse($head, [ref] $parsed)) {
        return $null
    }
    if ($parsed.Build -lt 0) {
        return "$($parsed.Major).$($parsed.Minor).0"
    }
    return "$($parsed.Major).$($parsed.Minor).$($parsed.Build)"
}

function Get-LauncherVersion {
    param([string] $Directory)

    $launcher = Join-Path $Directory $LauncherName
    if (-not (Test-Path -LiteralPath $launcher -PathType Leaf)) {
        return $null
    }
    try {
        $reported = (& $launcher --version 2>$null | Out-String).Trim()
    } catch {
        $reported = $null
    }
    if ($LASTEXITCODE -ne 0) {
        $reported = $null
    }
    if ($reported -and $reported -match '^\d+\.\d+') {
        return (Format-Version -Text $reported)
    }
    $info = (Get-Item -LiteralPath $launcher).VersionInfo
    foreach ($candidate in @($info.ProductVersion, $info.FileVersion)) {
        if ($candidate -and $candidate -match '^\d+\.\d+') {
            return (Format-Version -Text $candidate)
        }
    }
    return $null
}

function Merge-UserPath {
    param([AllowNull()][string] $Current, [string] $Entry)

    $wanted = $Entry.Trim().TrimEnd('\')
    if (-not $Current) {
        return $Entry
    }
    $entries = @($Current -split ';' | Where-Object { $_ -ne '' })
    foreach ($existing in $entries) {
        if ($existing.Trim().TrimEnd('\') -ieq $wanted) {
            return $null
        }
    }
    return (@($entries) + $Entry) -join ';'
}

function Set-UserPathEntry {
    [CmdletBinding(SupportsShouldProcess)]
    [OutputType([bool])]
    param([string] $Entry)

    $current = [Environment]::GetEnvironmentVariable('Path', 'User')
    $merged = Merge-UserPath -Current $current -Entry $Entry
    if ($null -eq $merged) {
        return $false
    }
    if (-not $PSCmdlet.ShouldProcess($Entry, 'Add to the user PATH')) {
        return $false
    }
    [Environment]::SetEnvironmentVariable('Path', $merged, 'User')
    return $true
}

function Send-EnvironmentChange {
    try {
        if (-not ('Ethang.NativeMethods' -as [type])) {
            Add-Type -Namespace 'Ethang' -Name 'NativeMethods' -MemberDefinition @'
[DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);
'@
        }
        $result = [UIntPtr]::Zero
        $null = [Ethang.NativeMethods]::SendMessageTimeout([IntPtr] 0xffff, 0x001A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref] $result)
    } catch {
        Write-Verbose "the environment change was not broadcast: $($_.Exception.Message)"
    }
}

function New-StartMenuShortcut {
    [CmdletBinding(SupportsShouldProcess)]
    param([string] $Path, [string] $Target, [string] $Icon, [string] $Description)

    if (-not $PSCmdlet.ShouldProcess($Path, 'Create the Start Menu shortcut')) {
        return
    }
    $shell = New-Object -ComObject WScript.Shell
    try {
        $shortcut = $shell.CreateShortcut($Path)
        $shortcut.TargetPath = $Target
        $shortcut.WorkingDirectory = Split-Path -Parent $Target
        $shortcut.IconLocation = "$Icon,0"
        $shortcut.Description = $Description
        $shortcut.Save()
    } finally {
        $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
    }
}

function Get-RunningInstallProcess {
    param([string] $Directory)

    $prefix = $Directory.TrimEnd('\') + '\'
    $found = @()
    foreach ($process in Get-Process -ErrorAction SilentlyContinue) {
        try {
            $path = $process.Path
        } catch {
            continue
        }
        if ($path -and $path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
            $found += $process
        }
    }
    return $found
}

function Expand-Release {
    param([string] $SourcePath, [string] $Staging)

    if (Test-Path -LiteralPath $SourcePath -PathType Container) {
        Copy-Item -Path (Join-Path $SourcePath '*') -Destination $Staging -Recurse -Force
    } else {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::ExtractToDirectory($SourcePath, $Staging)
    }
}

function Install-Directory {
    param([string] $Staging, [string] $Destination)

    $target = $Destination.TrimEnd('\')
    $previous = $target + '.previous'
    if (Test-Path -LiteralPath $previous) {
        Remove-Item -LiteralPath $previous -Recurse -Force
    }
    $hadPrevious = Test-Path -LiteralPath $target
    if ($hadPrevious) {
        Move-Item -LiteralPath $target -Destination $previous
    }
    try {
        Move-Item -LiteralPath $Staging -Destination $target
    } catch {
        if ($hadPrevious -and (Test-Path -LiteralPath $previous) -and -not (Test-Path -LiteralPath $target)) {
            Move-Item -LiteralPath $previous -Destination $target
        }
        throw
    }
    if ($hadPrevious) {
        Remove-Item -LiteralPath $previous -Recurse -Force -ErrorAction SilentlyContinue
    }
}

function Get-Sha256 {
    param([string] $Path)

    $algorithm = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($Path)
    try {
        $bytes = $algorithm.ComputeHash($stream)
    } finally {
        $stream.Dispose()
        $algorithm.Dispose()
    }
    return ([BitConverter]::ToString($bytes) -replace '-', '').ToLowerInvariant()
}

function Save-ReleaseArchive {
    param([string] $TargetVersion, [string] $Destination)

    $name = "eThangAgent-$TargetVersion-win-x64.zip"
    $base = "https://github.com/$Repository/releases/download/v$TargetVersion"
    $archive = Join-Path $Destination $name
    $checksumFile = Join-Path $Destination "$name.sha256"
    Invoke-WebRequest -Uri "$base/$name" -OutFile $archive -UseBasicParsing
    Invoke-WebRequest -Uri "$base/$name.sha256" -OutFile $checksumFile -UseBasicParsing
    $expected = ((Get-Content -LiteralPath $checksumFile -Raw).Trim() -split '\s+')[0]
    $actual = Get-Sha256 -Path $archive
    if ($expected -ine $actual) {
        throw "the downloaded archive does not match its published checksum (expected $expected, got $actual)."
    }
    return $archive
}

function Install-EThangAgent {
    param([string] $TargetVersion, [string] $SourcePath, [string] $Destination, [switch] $SkipPath, [switch] $SkipShortcut)

    $target = [IO.Path]::GetFullPath($Destination).TrimEnd('\')
    $installed = Get-LauncherVersion -Directory $target
    if ($installed) {
        $installedVersion = [version] $installed
        $wantedVersion = [version] $TargetVersion
        if ($installedVersion -eq $wantedVersion) {
            Write-Output "eThang Agent $installed is already installed at $target."
            Complete-Installation -Destination $target -SkipPath:$SkipPath -SkipShortcut:$SkipShortcut
            return
        }
        if ($installedVersion -gt $wantedVersion) {
            Write-Output "eThang Agent $installed is newer than $TargetVersion; nothing to do."
            Complete-Installation -Destination $target -SkipPath:$SkipPath -SkipShortcut:$SkipShortcut
            return
        }
    }

    $running = @(Get-RunningInstallProcess -Directory $target)
    if ($running.Count -gt 0) {
        $pids = ($running | ForEach-Object { $_.Id }) -join ', '
        throw "eThang Agent is running from $target (pid $pids); close it and run this again."
    }

    $parent = Split-Path -Parent $target
    if ($parent -and -not (Test-Path -LiteralPath $parent)) {
        $null = New-Item -ItemType Directory -Path $parent -Force
    }
    $work = "$target.installing-" + [Guid]::NewGuid().ToString('N')
    $null = New-Item -ItemType Directory -Path $work -Force
    try {
        $staging = Join-Path $work 'staging'
        $null = New-Item -ItemType Directory -Path $staging
        if ($SourcePath) {
            $archive = $SourcePath
        } else {
            Write-Output "Downloading eThang Agent $TargetVersion..."
            $archive = Save-ReleaseArchive -TargetVersion $TargetVersion -Destination $work
        }
        Expand-Release -SourcePath $archive -Staging $staging
        if (-not (Test-Path -LiteralPath (Join-Path $staging $LauncherName) -PathType Leaf)) {
            throw 'the release archive carries no ethang-agent.exe.'
        }
        Install-Directory -Staging $staging -Destination $target
    } finally {
        Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
    }

    $action = if ($installed) { 'Updated' } else { 'Installed' }
    Write-Output "$action eThang Agent $TargetVersion at $target."
    Complete-Installation -Destination $target -SkipPath:$SkipPath -SkipShortcut:$SkipShortcut
}

function Complete-Installation {
    param([string] $Destination, [switch] $SkipPath, [switch] $SkipShortcut)

    if (-not $SkipPath) {
        if (Set-UserPathEntry -Entry $Destination) {
            Send-EnvironmentChange
            Write-Output "Added $Destination to your PATH. Open a new terminal to use 'ethang-agent'."
        }
    }

    if (-not $SkipShortcut) {
        $desktop = Join-Path $Destination $DesktopName
        if (Test-Path -LiteralPath $desktop -PathType Leaf) {
            $programs = [Environment]::GetFolderPath('Programs')
            $shortcut = Join-Path $programs $ShortcutName
            New-StartMenuShortcut -Path $shortcut -Target $desktop -Icon $desktop -Description 'eThang Agent'
            Write-Output "Start Menu shortcut: $shortcut"
        }
    }
}

if ($MyInvocation.InvocationName -ne '.') {
    try {
        if ($Source -and -not $Version) {
            throw '-Source needs -Version: the version the source carries.'
        }
        $target = if ($Version) { $Version.TrimStart('v') } else { Get-ReleaseVersion }
        $parsed = [version] '0.0'
        if (-not [version]::TryParse($target, [ref] $parsed)) {
            throw "'$target' is not a version."
        }
        Install-EThangAgent -TargetVersion $target -SourcePath $Source -Destination $InstallDir -SkipPath:$NoPath -SkipShortcut:$NoShortcut
    } catch {
        Write-Error $_.Exception.Message -ErrorAction Continue
        exit 1
    }
}
