<#
.SYNOPSIS
  Installs a Windslop setup program for all users, runs the installed app's own setup check, updates it over
  itself, and uninstalls it again. Fails if any of that goes wrong or leaves something behind.

.DESCRIPTION
  Made for a build server, where a real install is harmless: CI runs it on every pull request, and the Release
  workflow runs it on the setup program it is about to publish, so a release that does not install is never published.

  It needs administrator rights and it REMOVES Windslop when it is done. Do not run it on a PC where you use
  Windslop installed for all users.

.PARAMETER Setup
  The setup program to test, such as dist\Windslop-0.2.0-win-x64-setup.exe.

.EXAMPLE
  pwsh scripts/test-installer.ps1 -Setup (Get-ChildItem dist/*-x64-setup.exe).FullName
#>
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Setup)

$ErrorActionPreference = 'Stop'
$Setup = (Resolve-Path $Setup).Path
$app = Join-Path $env:ProgramFiles 'Windslop'
$entry = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{0485C70A-F5CD-49B6-8709-8859D128AB3B}_is1'
$shortcut = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Windslop.lnk'

$admin = (New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $admin) { throw 'This test installs for all users, so it needs administrator rights. It is meant for a build server.' }
if (Test-Path $entry) { throw 'Windslop is already installed for all users on this PC. This test would remove it, so it stops here.' }

function Invoke-Setup($file, $arguments) {
    $run = Start-Process $file -ArgumentList $arguments -PassThru
    if (-not $run.WaitForExit(300000)) { $run.Kill(); throw "$file did not finish." }
    if ($run.ExitCode -ne 0) { throw "$file exited with code $($run.ExitCode)." }
}

# For all users: the app goes to Program Files, where only an administrator can change it.
Invoke-Setup $Setup '/ALLUSERS /VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
foreach ($file in 'Windslop.exe', 'Windslop.Cli.exe', 'unins000.exe', 'wwwroot\updates.js', 'TERMS.md') {
    if (-not (Test-Path (Join-Path $app $file))) { throw "$file was not installed." }
}
if (-not (Test-Path $shortcut)) { throw 'The Start menu shortcut is missing.' }
$installed = Get-ItemProperty $entry
"Installed: $($installed.DisplayName) $($installed.DisplayVersion) in $($installed.InstallLocation)"

& (Join-Path $app 'Windslop.Cli.exe') --setup
if ($LASTEXITCODE -ne 0) { throw "The installed scan helper exited with code $LASTEXITCODE." }

# An update is the same setup program run over the installed copy. It must not make a second copy.
Invoke-Setup $Setup '/SILENT /NORESTART'
if ((Get-ItemProperty $entry).InstallLocation.TrimEnd('\') -ne $app) { throw 'The update went to another folder.' }

Invoke-Setup (Join-Path $app 'unins000.exe') '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
Start-Sleep -Seconds 3
if (Test-Path (Join-Path $app 'Windslop.exe')) { throw 'Uninstalling left the app behind.' }
if (Test-Path $entry) { throw 'Uninstalling left its entry in the list of installed apps.' }
if (Test-Path $shortcut) { throw 'Uninstalling left the Start menu shortcut.' }
'The setup program installs, runs, updates and uninstalls.'
