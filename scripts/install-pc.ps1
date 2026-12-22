<#
.SYNOPSIS
  Sets up a Windows PC for PocketPC: installs or updates Sunshine (the streaming server), installs the
  PocketPC companion to C:\Program Files\PocketPC, and allows it through the firewall on PRIVATE (home)
  networks only.

.DESCRIPTION
  Run from PowerShell:
      powershell -ExecutionPolicy Bypass -File .\install-pc.ps1

  Put PocketPC.exe (and SHA256SUMS.txt) next to this script: both are in the "PocketPC-Windows" download from the
  project's Releases page. Or pass -CompanionExe <path>. If neither exists and you have the .NET 10 SDK plus the
  source code, the script builds it.

  What it does:
    - Sunshine: installs it, or updates it when it's older than 2026.906.222525 (older versions let unpaired or
      disabled devices in). If it can't, it says so in red at the end.
    - PocketPC.exe: checks it against SHA256SUMS.txt, and installs it to C:\Program Files\PocketPC, a folder only
      administrators can change. That's what makes "Run as administrator" safe: PocketPC refuses it from a folder
      normal programs can change.
    - An older install in %LOCALAPPDATA%\Programs\PocketPC is moved: the old copy is removed, the Start menu
      shortcut, "Start with Windows" and the firewall rules point to the new one. Settings and paired phones
      (%LOCALAPPDATA%\PocketPC) stay as they are.

  Nothing is opened to the internet: no router port forwarding, no UPnP.

  -SelfTest checks the script's own helpers and exits; it needs no administrator rights and changes nothing.
#>
param(
    [string]$CompanionExe,
    [switch]$SelfTest,

    # Filled in when the script starts itself again as administrator: the account that ran it (the administrator who
    # answers Windows' prompt may be another account). Its Start menu, "Start with Windows" and old install are moved.
    [string]$ForUserSid,
    [string]$ForUserLocalAppData,
    [string]$ForUserAppData
)

$ErrorActionPreference = 'Stop'
$CompanionPort = 47880
$MinimumSunshine = '2026.906.222525'
$SunshineReleases = 'https://github.com/LizardByte/Sunshine/releases'

function Write-Step($text) { Write-Host "`n==> $text" -ForegroundColor Cyan }
function Write-Ok($text) { Write-Host "    $text" -ForegroundColor Green }
function Write-Warn($text) { Write-Host "    $text" -ForegroundColor Yellow }
function Write-Bad($text) { Write-Host "    $text" -ForegroundColor Red }

# --- Helpers (no side effects; -SelfTest checks them) ------------------------------------------

# "2026.906.222525", "v2026.906.222525-abc" or "Sunshine 2026.906.222525" -> [version]; $null without one.
function ConvertTo-SunshineVersion([string]$Text) {
    if ($Text -and $Text -match '(\d{1,9})\.(\d{1,9})\.(\d{1,9})') {
        return [version]::new([int]$Matches[1], [int]$Matches[2], [int]$Matches[3])
    }
    return $null
}

function Test-SunshineVersionOk($Version) {
    if ($null -eq $Version) { return $false }
    return $Version -ge (ConvertTo-SunshineVersion $MinimumSunshine)
}

# SHA256SUMS.txt ("<hex>  <name>" or "<hex> *<name>", as sha256sum writes it) -> @{ name = hex }.
function Read-Sha256Sums([string]$Path) {
    $sums = @{}
    foreach ($line in Get-Content -LiteralPath $Path) {
        if ($line -match '^\s*([0-9a-fA-F]{64})\s+\*?(.+?)\s*$') {
            $sums[$Matches[2]] = $Matches[1].ToLowerInvariant()
        }
    }
    return $sums
}

# $true when the file matches its line in the sums, $false when it doesn't, $null when it isn't listed.
function Test-FileAgainstSums([string]$File, [hashtable]$Sums) {
    $name = Split-Path -Leaf $File
    if (-not $Sums.ContainsKey($name)) { return $null }
    $actual = (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash.ToLowerInvariant()
    return ($actual -eq $Sums[$name])
}

# The "Start with Windows" value pointed at the new PocketPC.exe; $null when it isn't the old copy's.
function Get-MovedRunValue([string]$Value, [string]$OldExe, [string]$NewExe) {
    if (-not $Value -or -not $OldExe) { return $null }
    if ($Value.IndexOf($OldExe, [StringComparison]::OrdinalIgnoreCase) -lt 0) { return $null }
    $extra = ''
    if ($Value -match '--background') { $extra = ' --background' }
    return "`"$NewExe`"$extra"
}

function Get-InstallDir([string]$ProgramFiles) { return (Join-Path $ProgramFiles 'PocketPC') }

# The installed Sunshine's version: Windows' uninstall entry (what winget and the installer write), then sunshine.exe.
function Get-SunshineVersion([string]$Exe) {
    $keys = @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
              'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*')
    foreach ($key in $keys) {
        foreach ($entry in @(Get-ItemProperty -Path $key -ErrorAction SilentlyContinue)) {
            if ([string]$entry.DisplayName -like 'Sunshine*') {
                $version = ConvertTo-SunshineVersion ([string]$entry.DisplayVersion)
                if ($version) { return $version }
            }
        }
    }
    if ($Exe -and (Test-Path -LiteralPath $Exe)) {
        $info = (Get-Item -LiteralPath $Exe).VersionInfo
        foreach ($text in @($info.ProductVersion, $info.FileVersion)) {
            $version = ConvertTo-SunshineVersion ([string]$text)
            if ($version) { return $version }
        }
    }
    return $null
}

# --- Self-test ---------------------------------------------------------------------------------
if ($SelfTest) {
    $failures = 0
    function Assert-That([bool]$Condition, [string]$What) {
        if ($Condition) { Write-Host "  ok   $What" } else { Write-Host "  FAIL $What" -ForegroundColor Red; $script:failures++ }
    }

    Write-Host "PowerShell $($PSVersionTable.PSVersion): installer self-test"
    Assert-That ((ConvertTo-SunshineVersion '2026.906.222525') -eq [version]'2026.906.222525') 'reads a Sunshine version'
    Assert-That ((ConvertTo-SunshineVersion 'v2026.1015.183000-abc123') -eq [version]'2026.1015.183000') 'reads "v" and a suffix'
    Assert-That ($null -eq (ConvertTo-SunshineVersion 'nightly')) 'no version in the text'
    Assert-That ($null -eq (ConvertTo-SunshineVersion $null)) 'no text'
    Assert-That (Test-SunshineVersionOk (ConvertTo-SunshineVersion '2026.906.222525')) 'the minimum is new enough'
    Assert-That (Test-SunshineVersionOk (ConvertTo-SunshineVersion '2026.1201.90000')) 'a newer one is new enough'
    Assert-That (Test-SunshineVersionOk (ConvertTo-SunshineVersion '2027.101.1')) 'next year is new enough'
    Assert-That (-not (Test-SunshineVersionOk (ConvertTo-SunshineVersion '2026.906.222524'))) 'a second older is too old'
    Assert-That (-not (Test-SunshineVersionOk (ConvertTo-SunshineVersion '2026.516.143833'))) 'the first fix alone is too old'
    Assert-That (-not (Test-SunshineVersionOk (ConvertTo-SunshineVersion '0.23.1'))) '0.x is too old'
    Assert-That (-not (Test-SunshineVersionOk $null)) 'an unknown version is not enough'

    $tmp = Join-Path ([IO.Path]::GetTempPath()) ('pocketpc-selftest-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $tmp | Out-Null
    try {
        $exe = Join-Path $tmp 'PocketPC.exe'
        [IO.File]::WriteAllText($exe, 'hello')
        $hash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
        Assert-That ($hash -eq '2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824') 'SHA-256 of a known text'
        $sumsFile = Join-Path $tmp 'SHA256SUMS.txt'
        [IO.File]::WriteAllText($sumsFile, "$hash  PocketPC.exe`n$('0' * 64) *install-pc.ps1`n")
        $sums = Read-Sha256Sums $sumsFile
        Assert-That ($sums.Count -eq 2) 'reads both checksum formats'
        Assert-That ((Test-FileAgainstSums $exe $sums) -eq $true) 'an unchanged PocketPC.exe matches'
        [IO.File]::WriteAllText($exe, 'changed')
        Assert-That ((Test-FileAgainstSums $exe $sums) -eq $false) 'a changed PocketPC.exe does not match'
        $other = Join-Path $tmp 'Other.exe'
        [IO.File]::WriteAllText($other, 'x')
        Assert-That ($null -eq (Test-FileAgainstSums $other $sums)) 'a file that is not listed is reported as such'
    } finally {
        Remove-Item -LiteralPath $tmp -Recurse -Force
    }

    $old = 'C:\Users\me\AppData\Local\Programs\PocketPC\PocketPC.exe'
    $new = 'C:\Program Files\PocketPC\PocketPC.exe'
    Assert-That ((Get-MovedRunValue "`"$old`" --background" $old $new) -eq "`"$new`" --background") '"Start with Windows" moves to the new copy'
    Assert-That ((Get-MovedRunValue "`"$($old.ToUpperInvariant())`"" $old $new) -eq "`"$new`"") 'the old path in any case'
    Assert-That ($null -eq (Get-MovedRunValue '"C:\Other\app.exe" --background' $old $new)) 'other programs are left alone'
    Assert-That ($null -eq (Get-MovedRunValue $null $old $new)) 'nothing to move'
    Assert-That ((Get-InstallDir 'C:\Program Files') -eq 'C:\Program Files\PocketPC') 'installs to Program Files'

    if ($failures -gt 0) {
        Write-Host "$failures check(s) failed." -ForegroundColor Red
        exit 1
    }
    Write-Host 'Installer self-test passed.' -ForegroundColor Green
    exit 0
}

# --- Re-launch as administrator (needed for Sunshine, Program Files and firewall rules) ---------
$me = [Security.Principal.WindowsIdentity]::GetCurrent()
$isAdmin = ([Security.Principal.WindowsPrincipal]$me).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) {
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"",
        '-ForUserSid', $me.User.Value, '-ForUserLocalAppData', "`"$env:LOCALAPPDATA`"", '-ForUserAppData', "`"$env:APPDATA`"")
    if ($CompanionExe) { $argList += @('-CompanionExe', "`"$CompanionExe`"") }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
    exit
}
if (-not $ForUserSid) {
    $ForUserSid = $me.User.Value
    $ForUserLocalAppData = $env:LOCALAPPDATA
    $ForUserAppData = $env:APPDATA
}

$scriptDir = Split-Path -Parent $PSCommandPath
$repoRoot = Split-Path -Parent $scriptDir
$sunshineProblem = $null

# --- 1. Sunshine ------------------------------------------------------------------------------
Write-Step "Sunshine (streaming server, $MinimumSunshine or newer)"
$sunshineExe = Join-Path $env:ProgramFiles 'Sunshine\sunshine.exe'
$haveWinget = [bool](Get-Command winget -ErrorAction SilentlyContinue)
if (Test-Path -LiteralPath $sunshineExe) {
    $version = Get-SunshineVersion $sunshineExe
    if (Test-SunshineVersionOk $version) {
        Write-Ok "Already installed: version $version."
    } else {
        if ($version) {
            Write-Warn "Sunshine $version is too old: it lets an unpaired device start a stream and send input, and a disabled phone back in. Updating..."
        } else {
            Write-Warn "Couldn't read Sunshine's version. Updating to be sure..."
        }
        if ($haveWinget) {
            winget upgrade --id LizardByte.Sunshine --exact --accept-source-agreements --accept-package-agreements
            $version = Get-SunshineVersion $sunshineExe
        }
        if (Test-SunshineVersionOk $version) {
            Write-Ok "Updated: version $version."
        } elseif ($version) {
            $sunshineProblem = "Sunshine is still $version, older than $MinimumSunshine, and has known security holes. Download and install the latest Sunshine from $SunshineReleases, then run this script again."
        } else {
            $sunshineProblem = "PocketPC couldn't update Sunshine or read its version. Make sure it's $MinimumSunshine or newer (Sunshine's web page shows the version), or install the latest from $SunshineReleases."
        }
    }
} else {
    if (-not $haveWinget) {
        throw "winget is missing. Install ""App Installer"" from the Microsoft Store, or install Sunshine $MinimumSunshine or newer from $SunshineReleases, then run this script again."
    }
    winget install --id LizardByte.Sunshine --exact --accept-source-agreements --accept-package-agreements
    if (-not (Test-Path -LiteralPath $sunshineExe)) { throw 'Sunshine did not install correctly.' }
    $version = Get-SunshineVersion $sunshineExe
    if (Test-SunshineVersionOk $version) {
        Write-Ok "Installed version $version. Sunshine runs as a Windows service and starts with Windows."
    } else {
        $sunshineProblem = "winget installed Sunshine $version, older than $MinimumSunshine, which has known security holes. Install the latest from $SunshineReleases, then run this script again."
    }
}
if ($sunshineProblem) { Write-Bad $sunshineProblem }

# --- 1b. Virtual gamepad driver (for the phone's on-screen controller in games) ----------------
Write-Step 'Virtual gamepad driver (ViGEmBus)'
if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\ViGEmBus') {
    Write-Ok 'Already installed.'
} else {
    Write-Warn "Without it, the phone's on-screen controller does nothing in games (Sunshine needs it to create a virtual Xbox pad)."
    Write-Warn 'The desktop never uses a gamepad: for that, use the Touchpad in the Remote tab, or the controller in mouse mode.'
    $answer = Read-Host '    Install ViGEmBus now? (Y/n)'
    if ($answer -notmatch '^[nN]') {
        if ($haveWinget) {
            winget install --id ViGEm.ViGEmBus --exact --silent --accept-source-agreements --accept-package-agreements
        }
        if (Test-Path 'HKLM:\SYSTEM\CurrentControlSet\Services\ViGEmBus') {
            Write-Ok 'Installed. Restart the PC before using the on-screen controller in a game.'
        } else {
            Write-Warn "Didn't install. Install it later from Sunshine's web page (https://localhost:47990 -> Troubleshooting)."
        }
    } else {
        Write-Ok "Skipped. Install it later from Sunshine's web page (https://localhost:47990 -> Troubleshooting)."
    }
}

# --- 2. PocketPC companion --------------------------------------------------------------------
Write-Step 'PocketPC companion'
$builtFromSource = $false
if (-not $CompanionExe) {
    $candidate = Join-Path $scriptDir 'PocketPC.exe'
    if (Test-Path -LiteralPath $candidate) { $CompanionExe = $candidate }
}
if (-not $CompanionExe) {
    $project = Join-Path $repoRoot 'pc\src\PocketPC.Companion\PocketPC.Companion.csproj'
    if ((Test-Path $project) -and (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        Write-Ok 'Building PocketPC.exe from source (takes a minute)...'
        $out = Join-Path $env:TEMP 'PocketPC-build'
        dotnet publish $project -c Release -o $out | Out-Host
        $CompanionExe = Join-Path $out 'PocketPC.exe'
        $builtFromSource = $true
    } else {
        throw 'PocketPC.exe not found. Download "PocketPC-Windows" from the Releases page, put PocketPC.exe and SHA256SUMS.txt next to this script and run it again.'
    }
}

# The download's checksums: a damaged or changed PocketPC.exe is never installed.
if (-not $builtFromSource) {
    $sumsFile = Join-Path (Split-Path -Parent $CompanionExe) 'SHA256SUMS.txt'
    if (Test-Path -LiteralPath $sumsFile) {
        $match = Test-FileAgainstSums $CompanionExe (Read-Sha256Sums $sumsFile)
        if ($match -eq $true) {
            Write-Ok 'PocketPC.exe matches SHA256SUMS.txt.'
        } elseif ($match -eq $false) {
            throw 'PocketPC.exe does NOT match SHA256SUMS.txt: it was changed or damaged. Download both again from the Releases page.'
        } else {
            Write-Warn "SHA256SUMS.txt doesn't list $(Split-Path -Leaf $CompanionExe), so it wasn't checked."
        }
    } else {
        Write-Warn "No SHA256SUMS.txt next to PocketPC.exe, so it wasn't checked. Each release has one, and a build attestation (README: Verifying a download)."
    }
}

$installDir = Get-InstallDir $env:ProgramFiles
$installedExe = Join-Path $installDir 'PocketPC.exe'
$oldExes = @(@($ForUserLocalAppData, $env:LOCALAPPDATA) | Where-Object { $_ } | Select-Object -Unique |
    ForEach-Object { Join-Path $_ 'Programs\PocketPC\PocketPC.exe' })

Get-Process PocketPC -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500
New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Copy-Item -LiteralPath $CompanionExe -Destination $installedExe -Force
# Only administrators may change it: Program Files' own permissions, owned by Administrators.
icacls "$installDir" /reset /T /Q | Out-Null
icacls "$installDir" /setowner '*S-1-5-32-544' /T /Q | Out-Null
Write-Ok "Installed to $installedExe (only administrators can change it)."

# --- 2b. Move an older install out of %LOCALAPPDATA% ------------------------------------------
foreach ($oldExe in $oldExes) {
    if (Test-Path -LiteralPath $oldExe) {
        Remove-Item -LiteralPath $oldExe -Force
        $oldDir = Split-Path -Parent $oldExe
        if (-not (Get-ChildItem -LiteralPath $oldDir -Force)) { Remove-Item -LiteralPath $oldDir -Force }
        Write-Ok "Removed the old copy in $oldDir (any program could change it)."
    }
}

# Start menu: one shortcut for every user, in a folder only administrators can change.
foreach ($appData in @(@($ForUserAppData, $env:APPDATA) | Where-Object { $_ } | Select-Object -Unique)) {
    $oldShortcut = Join-Path $appData 'Microsoft\Windows\Start Menu\Programs\PocketPC.lnk'
    if (Test-Path -LiteralPath $oldShortcut) { Remove-Item -LiteralPath $oldShortcut -Force }
}
$startMenu = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\PocketPC.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($startMenu)
$shortcut.TargetPath = $installedExe
$shortcut.Description = 'PocketPC companion: play your PC on your phone'
$shortcut.Save()
Write-Ok 'Start menu shortcut created.'

# "Start with Windows" (the user's own Run entry, written by PocketPC's tray menu) now starts the new copy.
$runKey = "Registry::HKEY_USERS\$ForUserSid\Software\Microsoft\Windows\CurrentVersion\Run"
if (Test-Path -LiteralPath $runKey) {
    $current = (Get-ItemProperty -LiteralPath $runKey -Name PocketPC -ErrorAction SilentlyContinue).PocketPC
    foreach ($oldExe in $oldExes) {
        $moved = Get-MovedRunValue $current $oldExe $installedExe
        if ($moved) {
            Set-ItemProperty -LiteralPath $runKey -Name PocketPC -Value $moved
            Write-Ok '"Start with Windows" now starts the new copy.'
            break
        }
    }
}

# --- 3. Firewall: home network only -----------------------------------------------------------
Write-Step 'Firewall (home/private networks only)'
Get-NetFirewallRule -DisplayName 'PocketPC companion' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
# Rules Windows made for the old copy (when it asked "Allow access?"), which may include Public networks.
$oldRules = @(Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | Where-Object {
    $program = [Environment]::ExpandEnvironmentVariables([string]$_.Program)
    $oldExes -contains $program
})
foreach ($filter in $oldRules) {
    $filter | Get-NetFirewallRule -ErrorAction SilentlyContinue | Remove-NetFirewallRule
}
if ($oldRules.Count -gt 0) { Write-Ok "Removed $($oldRules.Count) firewall rule(s) for the old copy." }
New-NetFirewallRule -DisplayName 'PocketPC companion' -Direction Inbound -Action Allow `
    -Program $installedExe -Protocol TCP -LocalPort $CompanionPort -Profile Private | Out-Null
Write-Ok "Allowed TCP $CompanionPort for PocketPC on Private networks. Public networks stay blocked."

$public = Get-NetConnectionProfile | Where-Object { $_.NetworkCategory -eq 'Public' }
foreach ($net in $public) {
    Write-Warn "Your network '$($net.Name)' is set to Public, so phones can't connect on it."
    $answer = Read-Host "    Is '$($net.Name)' your own home network? Set it to Private? (y/N)"
    if ($answer -match '^[yY]') {
        Set-NetConnectionProfile -InterfaceIndex $net.InterfaceIndex -NetworkCategory Private
        Write-Ok "'$($net.Name)' is now Private."
    }
}

# --- 4. Start the companion (as the normal user, not as admin) --------------------------------
Write-Step 'Starting PocketPC'
Start-Process explorer.exe -ArgumentList "`"$installedExe`""
Write-Ok 'PocketPC is in the system tray. In its window:'
Write-Ok '  1. Finish the Sunshine step (one click on a fresh install).'
Write-Ok '  2. Click "Pair new phone..." and scan the QR code with the PocketPC app.'
if ($sunshineProblem) {
    Write-Host ''
    Write-Bad 'IMPORTANT:'
    Write-Bad $sunshineProblem
}
Write-Host ''
Read-Host 'Press Enter to close'
