<#
.SYNOPSIS
  Gets a PC ready to build and run Windslop from source, then runs it.

.DESCRIPTION
  Checks for what Windslop needs: Windows 10 or 11, the .NET 10 SDK (to build) and Microsoft's WebView2 Runtime
  (for the app window). For anything missing it says so and asks before installing it with winget. Nothing is
  installed without a "y". People who use a release download do not need this script: the download carries .NET
  itself, and the app offers the WebView2 download when it is missing.

.PARAMETER CheckOnly
  Only report what is there and what is missing. Install nothing, build nothing.

.PARAMETER Cli
  After the build, run the command-line setup check instead of opening the app window.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\setup.ps1
#>
[CmdletBinding()]
param([switch]$CheckOnly, [switch]$Cli)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

function Say($state, $text) { Write-Host ('  [{0}] ' -f $state).PadRight(12) -NoNewline; Write-Host $text }

function Test-DotNetSdk {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { return $false }
    return [bool](& dotnet --list-sdks | Where-Object { $_ -match '^10\.' })
}

function Get-WebView2Version {
    $client = 'Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    foreach ($key in "HKLM:\SOFTWARE\WOW6432Node\$client", "HKLM:\SOFTWARE\$client", "HKCU:\SOFTWARE\$client") {
        $version = (Get-ItemProperty -Path $key -Name pv -ErrorAction SilentlyContinue).pv
        if ($version -and $version -ne '0.0.0.0') { return $version }
    }
    return $null
}

# Asks before it installs anything. Returns $true when the package is there afterwards.
function Install-WithWinget($name, $id, $manual) {
    if ($CheckOnly) { return $false }
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        Write-Host "    winget is not available on this PC. Install $name by hand: $manual"
        return $false
    }
    $answer = Read-Host "    Install $name now with winget? It downloads from Microsoft. [y/N]"
    if ($answer -notmatch '^(y|yes)$') {
        Write-Host "    Skipped. To install it yourself: $manual"
        return $false
    }
    # Out-Host keeps winget's own lines out of this function's answer.
    & winget install --id $id --exact --source winget --accept-source-agreements --accept-package-agreements | Out-Host
    return $LASTEXITCODE -eq 0
}

Write-Host 'Windslop setup: what this PC has, and what is missing'
Write-Host ''
$missing = @()

if ($env:OS -ne 'Windows_NT' -or [Environment]::OSVersion.Version.Major -lt 10) {
    Say 'needed' 'Windows 10 or 11. Windslop reads Windows logs and settings, so it runs nowhere else.'
    exit 3
}
Say 'ok' ("Windows (build {0})" -f [Environment]::OSVersion.Version.Build)

if (Test-DotNetSdk) {
    Say 'ok' '.NET 10 SDK'
} else {
    Say 'needed' '.NET 10 SDK, to build Windslop from source.'
    if (Install-WithWinget '.NET 10 SDK' 'Microsoft.DotNet.SDK.10' 'https://dotnet.microsoft.com/download/dotnet/10.0') {
        # A new install is not on the path of this window yet.
        $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
    }
    if (-not (Test-DotNetSdk)) { $missing += '.NET 10 SDK' }
}

$webview = Get-WebView2Version
if ($webview) {
    Say 'ok' "Microsoft Edge WebView2 Runtime ($webview)"
} else {
    Say 'needed' 'Microsoft Edge WebView2 Runtime, to draw the app window. The command-line scan works without it.'
    $null = Install-WithWinget 'the WebView2 Runtime' 'Microsoft.EdgeWebView2Runtime' 'https://developer.microsoft.com/microsoft-edge/webview2/'
    if (-not (Get-WebView2Version)) { $missing += 'WebView2 Runtime' }
}

Write-Host ''
if ($CheckOnly) {
    if ($missing.Count -gt 0) { Write-Host ('Missing: ' + ($missing -join ', ') + '.'); exit 3 }
    Write-Host 'Everything Windslop needs is here.'
    exit 0
}
if ($missing -contains '.NET 10 SDK') {
    Write-Host 'Windslop cannot be built without the .NET 10 SDK. Install it and run this script again.'
    exit 3
}

Write-Host 'Building Windslop...'
& dotnet build (Join-Path $repo 'Windslop.sln') --configuration Release --nologo --verbosity quiet
if ($LASTEXITCODE -ne 0) { Write-Host 'The build failed. The messages above say why.'; exit 1 }

if ($Cli -or ($missing -contains 'WebView2 Runtime')) {
    if ($missing -contains 'WebView2 Runtime') { Write-Host 'The app window needs the WebView2 Runtime, so this is the command-line check instead.' }
    & dotnet run --project (Join-Path $repo 'src\Windslop.Cli') --configuration Release --no-build -- --setup
    Write-Host ''
    Write-Host 'To scan: dotnet run --project src\Windslop.Cli --configuration Release --no-build -- --out scan.json'
    exit 0
}

Write-Host 'Starting Windslop. The first start shows the welcome steps and the terms before it scans anything.'
& dotnet run --project (Join-Path $repo 'src\Windslop.App') --configuration Release --no-build
