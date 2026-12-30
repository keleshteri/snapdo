<#
.SYNOPSIS
    Writes the winget manifests for a published SnapDo release, so it can be installed with
    "winget install keleshteri.SnapDo". Output: artifacts\winget\manifests\k\keleshteri\SnapDo\<version>\

.DESCRIPTION
    The installers' SHA-256 comes from the release's .sha256 files: from the artifacts folder when they are
    there, otherwise downloaded from the GitHub release. Check the result with:
        winget validate --manifest artifacts\winget\manifests\k\keleshteri\SnapDo\<version>

    The first version goes to winget through a pull request to https://github.com/microsoft/winget-pkgs
    (copy the manifests folder into a fork, keeping the same path). After that the release workflow sends
    each new version itself, if the repository has a WINGET_TOKEN secret.

.EXAMPLE
    .\build\winget-manifest.ps1 -Version 0.14.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Version,
    [string]$Repository = 'keleshteri/snapdo'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$Version = $Version.TrimStart('v')
$id = 'keleshteri.SnapDo'
$manifestVersion = '1.12.0'
$releaseUrl = "https://github.com/$Repository/releases/download/v$Version"

# The installer's AppId (installer\SnapDo.iss) plus "_is1": how Windows lists an Inno Setup install.
$iss = Get-Content (Join-Path $root 'installer\SnapDo.iss') -Raw
if ($iss -notmatch 'AppId=\{\{([0-9A-F-]{36})\}') { throw 'AppId not found in installer\SnapDo.iss.' }
$productCode = "{$($Matches[1])}_is1"

function Get-InstallerHash([string]$Name) {
    $local = Join-Path $artifacts "$Name.sha256"
    $text = if (Test-Path $local) {
        Get-Content $local -Raw
    } else {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
        (New-Object Net.WebClient).DownloadString("$releaseUrl/$Name.sha256")
    }
    $hash = ($text.Trim() -split '\s+')[0]
    if ($hash -notmatch '^[0-9a-fA-F]{64}$') { throw "No SHA-256 in $Name.sha256." }
    return $hash.ToUpperInvariant()
}

$installers = foreach ($arch in @('x64', 'arm64')) {
    $name = "SnapDo-$Version-win-$arch-setup.exe"
    @"
- Architecture: $arch
  InstallerUrl: $releaseUrl/$name
  InstallerSha256: $(Get-InstallerHash $name)
"@
}

$out = Join-Path $artifacts "winget\manifests\k\keleshteri\SnapDo\$Version"
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $out | Out-Null

$files = @{
    "$id.yaml" = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.$manifestVersion.schema.json
PackageIdentifier: $id
PackageVersion: $Version
DefaultLocale: en-US
ManifestType: version
ManifestVersion: $manifestVersion
"@
    "$id.installer.yaml" = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.$manifestVersion.schema.json
PackageIdentifier: $id
PackageVersion: $Version
MinimumOSVersion: 10.0.17763.0
InstallerType: inno
Scope: user
InstallModes:
- interactive
- silent
UpgradeBehavior: install
ProductCode: '$productCode'
AppsAndFeaturesEntries:
- DisplayName: SnapDo
  Publisher: SnapDo
  ProductCode: '$productCode'
Installers:
$($installers -join "`n")
ManifestType: installer
ManifestVersion: $manifestVersion
"@
    "$id.locale.en-US.yaml" = @"
# yaml-language-server: `$schema=https://aka.ms/winget-manifest.defaultLocale.$manifestVersion.schema.json
PackageIdentifier: $id
PackageVersion: $Version
PackageLocale: en-US
Publisher: SnapDo
PublisherUrl: https://github.com/keleshteri
PublisherSupportUrl: https://github.com/$Repository/issues
PrivacyUrl: https://github.com/$Repository/blob/main/PRIVACY.md
Author: keleshteri
PackageName: SnapDo
PackageUrl: https://github.com/$Repository
License: Freeware
ShortDescription: Highlight text anywhere and press a hotkey to save it as a task.
Description: |-
  SnapDo is a small Windows tray app for quick tasks. Select text in any app or web page and press
  Ctrl+Alt+T to turn it into a task, with the app or page it came from. It adds due dates and reminders,
  search, backups, light and dark mode, a browser extension, a notification inbox and optional two-way
  ClickUp sync. Tasks are stored on your PC.
Moniker: snapdo
Tags:
- productivity
- tasks
- todo
- tray
- clipboard
ReleaseNotesUrl: https://github.com/$Repository/releases/tag/v$Version
ManifestType: defaultLocale
ManifestVersion: $manifestVersion
"@
}

# UTF-8 without a BOM, LF line endings: what winget-pkgs uses.
$utf8 = New-Object Text.UTF8Encoding $false
foreach ($file in $files.Keys) {
    $text = ($files[$file] -replace "`r`n", "`n").TrimEnd() + "`n"
    [IO.File]::WriteAllText((Join-Path $out $file), $text, $utf8)
}
Write-Host "winget manifests for $Version written to $out" -ForegroundColor Green
