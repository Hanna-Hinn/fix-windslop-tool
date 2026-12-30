<#
.SYNOPSIS
  The file edits and decisions of a release, so that the release workflows and a person do them the same way.

.DESCRIPTION
  This script changes two files, or answers a question. It never commits, pushes, tags or publishes anything.

  -Version 1.2.3   Prepares a release: sets <Version> in Directory.Build.props and turns the "Unreleased" part of
                   CHANGELOG.md into "1.2.3 - <date>", leaving an empty "Unreleased" above it.
                   Refuses a version that is not higher than the current one, and a release with no changes listed.

  -Version auto    The same, and the script works the number out from what is listed under "Unreleased":
                   anything Added, Changed, Deprecated or Removed raises the middle number (0.2.0 to 0.3.0),
                   fixes and security fixes alone raise the last one (0.2.0 to 0.2.1).
                   "patch", "minor" and "major" choose which number to raise. The first number is never raised
                   by "auto": that is a decision, so type "major" or the version itself.

  -Notes           Prints the part of CHANGELOG.md for the current version (or for -Version): the release notes.

  -NextTag         Prints the tag the current version should get, such as v1.2.3, or nothing when that version is
                   already tagged or is not higher than every tag in -ExistingTags.

  How a release goes, and which steps stay with a person, is in README.md under "Releases".

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -Version 0.2.0

.EXAMPLE
  pwsh scripts/release.ps1 -NextTag -ExistingTags (git tag --list 'v*')
#>
[CmdletBinding(DefaultParameterSetName = 'Prepare')]
param(
    [Parameter(ParameterSetName = 'Prepare', Mandatory = $true)]
    [Parameter(ParameterSetName = 'Notes')]
    [string]$Version,

    # The date in the changelog heading. Default: today.
    [Parameter(ParameterSetName = 'Prepare')][string]$Date = (Get-Date).ToString('yyyy-MM-dd'),

    [Parameter(ParameterSetName = 'Notes', Mandatory = $true)][switch]$Notes,

    [Parameter(ParameterSetName = 'NextTag', Mandatory = $true)][switch]$NextTag,
    [Parameter(ParameterSetName = 'NextTag')][AllowEmptyCollection()][AllowEmptyString()][string[]]$ExistingTags = @(),

    # The folder that holds Directory.Build.props and CHANGELOG.md. Default: this repository.
    [string]$Root = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
$versionForm = '^\d+\.\d+\.\d+$'
$propsPath = Join-Path $Root 'Directory.Build.props'
$changelogPath = Join-Path $Root 'CHANGELOG.md'

# Reads a text file and remembers how it was stored, so writing it back changes nothing but the text.
function Read-Text($path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $text = (New-Object Text.UTF8Encoding $false).GetString($bytes, $(if ($bom) { 3 } else { 0 }), $bytes.Length - $(if ($bom) { 3 } else { 0 }))
    [pscustomobject]@{ Text = $text -replace "`r`n", "`n"; Bom = $bom; Crlf = $text.Contains("`r`n") }
}

function Write-Text($path, $file, $text) {
    if ($file.Crlf) { $text = $text -replace "`n", "`r`n" }
    [IO.File]::WriteAllText($path, $text, (New-Object Text.UTF8Encoding $file.Bom))
}

function Get-CurrentVersion {
    $current = (Select-Xml -Path $propsPath -XPath '//Version').Node.InnerText
    if ($current -notmatch $versionForm) { throw "The version in Directory.Build.props ($current) is not of the form 1.2.3." }
    $current
}

# The lines under one "## " heading of the changelog, up to the next one. $null when there is no such heading.
function Get-Section($text, $headingPattern) {
    $match = [regex]::Match($text, "(?m)^## $headingPattern[^\n]*\n(?<body>(?:(?!^## ).*\n?)*)")
    if ($match.Success) { $match.Groups['body'].Value.Trim("`n") } else { $null }
}

if ($NextTag) {
    $current = Get-CurrentVersion
    # Tags may arrive one per item, or as one text with commas, spaces or line breaks between them.
    $released = @($ExistingTags | ForEach-Object { "$_" -split '[,\s]+' } | Where-Object { $_ -match '^v\d+\.\d+\.\d+$' } | ForEach-Object { [version]$_.Substring(1) })
    $newest = $released | Sort-Object -Descending | Select-Object -First 1
    if (-not $newest -or [version]$current -gt $newest) { "v$current" }
    return
}

if ($Notes) {
    if (-not $Version) { $Version = Get-CurrentVersion }
    if ($Version -notmatch $versionForm) { throw "The version ($Version) is not of the form 1.2.3." }
    $section = Get-Section (Read-Text $changelogPath).Text ([regex]::Escape($Version))
    if (-not $section) { throw "CHANGELOG.md has no part for version $Version." }
    $section
    return
}

$current = Get-CurrentVersion
$changelog = Read-Text $changelogPath
$unreleased = Get-Section $changelog.Text 'Unreleased'
if ($null -eq $unreleased) { throw 'CHANGELOG.md has no "## Unreleased" heading.' }
if ($unreleased -notmatch '(?m)^- \S') { throw 'Nothing is listed under "Unreleased" in CHANGELOG.md, so there is nothing to release.' }

if ($Version -in 'auto', 'patch', 'minor', 'major') {
    $part = $Version
    if ($part -eq 'auto') { $part = if ($unreleased -match '(?m)^### (Added|Changed|Deprecated|Removed)\s*$') { 'minor' } else { 'patch' } }
    $now = [version]$current
    $Version = switch ($part) {
        'major' { "$($now.Major + 1).0.0" }
        'minor' { "$($now.Major).$($now.Minor + 1).0" }
        default { "$($now.Major).$($now.Minor).$($now.Build + 1)" }
    }
}
if ($Version -notmatch $versionForm) { throw "The version ($Version) is not of the form 1.2.3, and is not auto, patch, minor or major." }
if ($Date -notmatch '^\d{4}-\d{2}-\d{2}$') { throw "The date ($Date) is not of the form 2026-12-31." }
if ([version]$Version -le [version]$current) { throw "Version $Version is not higher than the current version $current." }
if ($null -ne (Get-Section $changelog.Text ([regex]::Escape($Version)))) { throw "CHANGELOG.md already has a part for version $Version." }

$heading = [regex]'(?m)^## Unreleased[^\n]*\n(?:(?!^## ).*\n?)*'
$newChangelog = $heading.Replace($changelog.Text, "## Unreleased`n`n## $Version - $Date`n`n$unreleased`n`n", 1)

$props = Read-Text $propsPath
$versionTag = [regex]'<Version>[^<]*</Version>'
if ($versionTag.Matches($props.Text).Count -ne 1) { throw 'Directory.Build.props does not hold exactly one <Version>.' }
$newProps = $versionTag.Replace($props.Text, "<Version>$Version</Version>")

Write-Text $propsPath $props $newProps
Write-Text $changelogPath $changelog $newChangelog
Write-Host "Prepared version $Version (was $current), dated $Date. Changed: Directory.Build.props, CHANGELOG.md."
