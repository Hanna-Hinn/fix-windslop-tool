<#
.SYNOPSIS
  Builds what people download: the setup program and the zip, with checksums.

.DESCRIPTION
  For each kind of PC (x64, ARM64) this builds the app with .NET included, checks that the result is complete, and
  writes into the "dist" folder:

    Windslop-<version>-win-<arch>-setup.exe   the installer (needs Inno Setup, see -GetInnoSetup)
    Windslop-<version>-win-<arch>.zip         the same files without an installer
    SHA256SUMS.txt                            a checksum for each file

  The release workflow runs this script, so a build on your PC and a release are made the same way.
  The version comes from Directory.Build.props.

.PARAMETER Runtime
  Which builds to make: win-x64, win-arm64, or both. Default: win-x64.

.PARAMETER GetInnoSetup
  When the Inno Setup compiler is not found, download it (a fixed version, checked against a fixed checksum) and
  unpack it into the ".tools" folder of this repository. Nothing is installed on the PC and no setting is changed.

.PARAMETER NoInstaller
  Build only the zip.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\package.ps1 -GetInnoSetup
#>
[CmdletBinding()]
param(
    [ValidateSet('win-x64', 'win-arm64')][string[]]$Runtime = @('win-x64'),
    [switch]$GetInnoSetup,
    [switch]$NoInstaller
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot

# The compiler that -GetInnoSetup fetches. To move to a newer one, change all three lines together.
$innoVersion = '7.1.1'
$innoUrl = 'https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/innosetup-7.1.1-x64.exe'
$innoSha256 = '8a5a6711c3766a6e5fb74f280ba0e3551e719ce94538d901fdbd1f8f9920b3f0'

# Every build must hold these, and must never hold a saved scan of a real PC.
$needed = 'Windslop.exe', 'Windslop.Cli.exe', 'wwwroot\index.html', 'wwwroot\app.js', 'wwwroot\guide.js', 'wwwroot\feedback.js', 'wwwroot\updates.js',
    'LICENSE.txt', 'THIRD-PARTY-NOTICES.md', 'TERMS.md', 'CODE_OF_CONDUCT.md', 'USING.md', 'AGENTS.md'

function Find-InnoSetup {
    if ($env:ISCC -and (Test-Path $env:ISCC)) { return $env:ISCC }
    $onPath = Get-Command iscc -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    $places = @((Join-Path $repo '.tools\innosetup'))
    foreach ($root in ${env:ProgramFiles(x86)}, $env:ProgramFiles, (Join-Path $env:LOCALAPPDATA 'Programs')) {
        if ($root -and (Test-Path $root)) { $places += @(Get-ChildItem $root -Directory -Filter 'Inno Setup*' -ErrorAction SilentlyContinue | ForEach-Object { $_.FullName }) }
    }
    foreach ($place in $places) {
        $compiler = Join-Path $place 'ISCC.exe'
        if (Test-Path $compiler) { return $compiler }
    }
    return $null
}

function Get-InnoSetup {
    $folder = Join-Path $repo '.tools\innosetup'
    $download = Join-Path $repo ".tools\innosetup-$innoVersion.exe"
    New-Item -ItemType Directory -Force (Join-Path $repo '.tools') | Out-Null
    Write-Host "Downloading Inno Setup $innoVersion..."
    Invoke-WebRequest -Uri $innoUrl -OutFile $download -UseBasicParsing
    $hash = (Get-FileHash $download -Algorithm SHA256).Hash.ToLower()
    if ($hash -ne $innoSha256) {
        Remove-Item $download
        throw "The Inno Setup download does not match its expected checksum ($hash). It was deleted."
    }
    # Portable mode: the files are unpacked into the folder and nothing is registered on the PC.
    $unpack = Start-Process $download -ArgumentList "/PORTABLE=1 /CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /NOICONS /DIR=`"$folder`"" -Wait -PassThru
    Remove-Item $download
    $compiler = Join-Path $folder 'ISCC.exe'
    if ($unpack.ExitCode -ne 0 -or -not (Test-Path $compiler)) { throw "Unpacking Inno Setup failed (exit code $($unpack.ExitCode))." }
    return $compiler
}

$version = (Select-Xml -Path (Join-Path $repo 'Directory.Build.props') -XPath '//Version').Node.InnerText
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "The version in Directory.Build.props ($version) is not of the form 1.2.3." }

$compiler = $null
if (-not $NoInstaller) {
    $compiler = Find-InnoSetup
    if (-not $compiler -and $GetInnoSetup) { $compiler = Get-InnoSetup }
    if (-not $compiler) {
        throw 'The Inno Setup compiler (ISCC.exe) was not found. Run this script with -GetInnoSetup to fetch it into the .tools folder, or with -NoInstaller to build only the zip.'
    }
    Write-Host "Inno Setup compiler: $compiler"
}

$dist = Join-Path $repo 'dist'
$publish = Join-Path $repo 'publish'
foreach ($folder in $dist, $publish) {
    if (Test-Path $folder) { Remove-Item -Recurse -Force $folder }
    New-Item -ItemType Directory -Force $folder | Out-Null
}

foreach ($rid in $Runtime) {
    $arch = $rid -replace '^win-', ''
    $name = "Windslop-$version-$rid"
    $folder = Join-Path $publish $name
    Write-Host "Building $name..."
    & dotnet publish (Join-Path $repo 'src\Windslop.App\Windslop.App.csproj') -c Release -r $rid --self-contained true -o $folder --nologo
    if ($LASTEXITCODE -ne 0) { throw "Building $rid failed." }

    foreach ($file in $needed) {
        if (-not (Test-Path (Join-Path $folder $file))) { throw "$file is missing from the $rid build." }
    }
    if (Test-Path (Join-Path $folder 'wwwroot\dev-scan.json')) { throw 'A saved scan must never ship.' }

    Compress-Archive -Path $folder -DestinationPath (Join-Path $dist "$name.zip")

    if ($compiler) {
        & $compiler /Qp "/DAppVersion=$version" "/DArch=$arch" "/DSourceDir=$folder" "/DOutputDir=$dist" (Join-Path $repo 'installer\Windslop.iss')
        if ($LASTEXITCODE -ne 0) { throw "Building the $rid installer failed." }
        if (-not (Test-Path (Join-Path $dist "$name-setup.exe"))) { throw "The $rid installer was not written." }
    }
}

$sums = Get-ChildItem $dist -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object Name | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name
}
# One line per file, Unix line ends, no byte order mark: the app reads this file when it checks a downloaded update.
[System.IO.File]::WriteAllText((Join-Path $dist 'SHA256SUMS.txt'), (($sums -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding $false))

Write-Host ''
Write-Host "Done. In ${dist}:"
Get-ChildItem $dist -File | Sort-Object Name | ForEach-Object { Write-Host ('  {0,8:N1} MB  {1}' -f ($_.Length / 1MB), $_.Name) }
