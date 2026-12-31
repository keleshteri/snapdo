<#
.SYNOPSIS
    Builds SnapDo for release: runs the tests, publishes one self-contained SnapDo.exe
    per runtime, zips it into artifacts\SnapDo-<version>-<runtime>.zip and builds the installer
    artifacts\SnapDo-<version>-<runtime>-setup.exe (with Inno Setup, if installed). Every file gets a
    .sha256, and with the release key (SNAPDO_UPDATE_KEY) a .sha256.sig that SnapDo's updater checks.

.EXAMPLE
    .\build\publish.ps1                      # version from Directory.Build.props, win-x64
    .\build\publish.ps1 -Version 0.6.1       # a specific version
    .\build\publish.ps1 -Runtime win-x64,win-arm64 -SkipTests
    .\build\publish.ps1 -CertificatePath C:\keys\snapdo.pfx   # code-signed (password in SNAPDO_SIGN_PASSWORD)
    .\build\publish.ps1 -NoInstaller                          # zips only
    .\build\publish.ps1 -NoVoice                              # without voice input (no Rust needed)

    Voice input needs tinyasr.dll, which build\tinyasr.ps1 builds with Rust (https://rustup.rs) for each runtime.

    The installer needs Inno Setup 6.3 or later (winget install JRSoftware.InnoSetup). Without it the
    installer is skipped with a warning, unless -RequireInstaller is given (the release workflow does).

    Code signing is optional. It happens when a certificate is given with -CertificatePath (a .pfx file) or
    -CertificateThumbprint (one in your certificate store), or through the SNAPDO_SIGN_PFX and
    SNAPDO_SIGN_PASSWORD environment variables (how the GitHub release workflow passes it).
    Without one, the exe is built unsigned, as before.

    Works in Windows PowerShell 5.1 and PowerShell 7 (the GitHub release workflow uses it too).
#>
[CmdletBinding()]
param(
    # e.g. 0.6.0 or 0.7.0-beta.1. Default: <VersionPrefix> in Directory.Build.props.
    [string]$Version,
    [string[]]$Runtime = @('win-x64'),
    [switch]$SkipTests,
    # Code signing (optional): a .pfx file, or the thumbprint of a certificate in your store.
    [string]$CertificatePath = $env:SNAPDO_SIGN_PFX,
    [string]$CertificateThumbprint,
    [string]$TimestampUrl = 'http://timestamp.digicert.com',
    [switch]$NoInstaller,
    [switch]$RequireInstaller,
    # Build without voice input (tinyasr.dll needs Rust). By default its absence stops the build.
    [switch]$NoVoice,
    # Fail unless the checksums can be signed with the release key (the release workflow, for tagged releases).
    [switch]$RequireUpdateSignature
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'

# dotnet may not be on PATH in older shells.
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (-not (Test-Path $dotnet)) { throw 'The .NET SDK was not found. Install it from https://dot.net.' }

# Arguments go in as plain strings: PowerShell 7 would split a bare -p:Name=value in two.
function Invoke-Dotnet([string[]]$Arguments) {
    & $dotnet $Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($Arguments[0]) failed (exit code $LASTEXITCODE)." }
}

if (-not $Version) {
    [xml]$props = Get-Content (Join-Path $root 'Directory.Build.props') -Raw
    $Version = ($props.Project.PropertyGroup | Where-Object { $_.VersionPrefix } | Select-Object -First 1).VersionPrefix
}
# -Runtime may arrive as one 'a,b' string (powershell -File) or as a list.
$Runtime = @($Runtime -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })
$Version = $Version.TrimStart('v')
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') {
    throw "Version '$Version' is not like 1.2.3 or 1.2.3-beta.1."
}

# signtool.exe comes with the Windows SDK (installed on GitHub's Windows runners).
function Find-SignTool {
    $found = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($found) { return $found.Source }
    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    $arch = if ([Environment]::Is64BitOperatingSystem) { 'x64' } else { 'x86' }
    $tool = Get-ChildItem $kits -Filter signtool.exe -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.Directory.Name -eq $arch } | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $tool) { throw 'Code signing needs signtool.exe from the Windows SDK (winget install Microsoft.WindowsSDK.10.0.26100).' }
    return $tool.FullName
}

function Invoke-Sign([string]$File) {
    $signArgs = @('sign', '/fd', 'SHA256', '/tr', $TimestampUrl, '/td', 'SHA256', '/d', 'SnapDo')
    if ($CertificateThumbprint) {
        $signArgs += @('/sha1', $CertificateThumbprint)
    } else {
        $signArgs += @('/f', $CertificatePath)
        if ($env:SNAPDO_SIGN_PASSWORD) { $signArgs += @('/p', $env:SNAPDO_SIGN_PASSWORD) }
    }
    & $script:signtool @signArgs $File | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Signing $File failed (exit code $LASTEXITCODE)." }
    & $script:signtool verify /pa $File | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "The signature on $File doesn't verify." }
}

# ISCC.exe, Inno Setup's compiler: per-user or machine-wide install of version 6 or 7.
function Find-Iscc {
    $found = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($found) { return $found.Source }
    foreach ($base in @("$env:LOCALAPPDATA\Programs", ${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
        foreach ($name in @('Inno Setup 7', 'Inno Setup 6')) {
            if ($base -and (Test-Path (Join-Path $base "$name\ISCC.exe"))) { return Join-Path $base "$name\ISCC.exe" }
        }
    }
    return $null
}

function Write-Checksum([string]$File) {
    $hash = (Get-FileHash $File -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path "$File.sha256" -Value "$hash  $(Split-Path -Leaf $File)" -Encoding ascii
    return $hash
}

$iscc = $null
if (-not $NoInstaller) {
    $iscc = Find-Iscc
    if (-not $iscc) {
        if ($RequireInstaller) { throw 'Inno Setup (ISCC.exe) was not found. Install it: winget install JRSoftware.InnoSetup' }
        Write-Warning 'Inno Setup was not found, so no installer is built (winget install JRSoftware.InnoSetup).'
    }
}
if ($RequireUpdateSignature -and -not $env:SNAPDO_UPDATE_KEY) {
    throw 'SNAPDO_UPDATE_KEY (the release key) is not set, so the update checksums could not be signed.'
}

$sign = [bool]($CertificatePath -or $CertificateThumbprint)
if ($CertificatePath -and -not (Test-Path $CertificatePath)) { throw "Certificate '$CertificatePath' not found." }
if ($sign) { $signtool = Find-SignTool }

Write-Host "SnapDo $Version$(if ($sign) { ' (code-signed)' } else { ' (not code-signed)' })" -ForegroundColor Cyan
New-Item -ItemType Directory -Force $artifacts | Out-Null

if (-not $SkipTests) {
    Write-Host 'Running tests...' -ForegroundColor Cyan
    Invoke-Dotnet @('test', (Join-Path $root 'SnapDo.slnx'), '-c', 'Release', "-p:Version=$Version", '--nologo')
}

if (-not $NoVoice) {
    Write-Host 'Building the speech library (tinyasr)...' -ForegroundColor Cyan
    & (Join-Path $PSScriptRoot 'tinyasr.ps1') -Runtime $Runtime
}

$results = foreach ($rid in $Runtime) {
    Write-Host "Publishing $rid..." -ForegroundColor Cyan
    $voiceDll = Join-Path $artifacts "native\$rid\tinyasr.dll"
    if (-not $NoVoice -and -not (Test-Path $voiceDll)) {
        throw "tinyasr.dll for $rid is missing (build\tinyasr.ps1)."
    }
    $out = Join-Path $artifacts "publish\$rid"
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }

    Invoke-Dotnet @('publish', (Join-Path $root 'apps\desktop\SnapDo.App.csproj'),
        '-c', 'Release', '-r', $rid, '-o', $out, '--nologo',
        '-p:PublishSingleFile=true', "-p:Version=$Version", "-p:IncludeVoice=$(-not $NoVoice)")

    $exe = Join-Path $out 'SnapDo.exe'
    if (-not (Test-Path $exe)) { throw "Publish finished but $exe is missing." }
    if ($sign) {
        Write-Host "Signing $rid..." -ForegroundColor Cyan
        Invoke-Sign $exe
    }

    $zip = Join-Path $artifacts "SnapDo-$Version-$rid.zip"
    if (Test-Path $zip) { Remove-Item -Force $zip }
    # The licence texts of the third-party code inside SnapDo.exe travel with it.
    $notices = Join-Path $root 'THIRD-PARTY-NOTICES.txt'
    Compress-Archive -Path $exe, $notices -DestinationPath $zip

    $hash = Write-Checksum $zip

    $setup = $null
    if ($iscc) {
        Write-Host "Building the $rid installer..." -ForegroundColor Cyan
        $numeric = ($Version -split '[-+]')[0] + '.0'
        & $iscc '/Q' "/DAppVersion=$Version" "/DNumericVersion=$numeric" "/DRuntime=$rid" "/DSourceExe=$exe" "/DNotices=$notices" "/DOutputDir=$artifacts" `
            (Join-Path $root 'installer\SnapDo.iss') | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed for $rid (exit code $LASTEXITCODE)." }
        $setup = Join-Path $artifacts "SnapDo-$Version-$rid-setup.exe"
        if (-not (Test-Path $setup)) { throw "Inno Setup finished but $setup is missing." }
        if ($sign) { Invoke-Sign $setup }
        Write-Checksum $setup | Out-Null
    }

    [pscustomobject]@{
        Runtime   = $rid
        Zip       = Split-Path -Leaf $zip
        SizeMB    = [math]::Round((Get-Item $zip).Length / 1MB, 1)
        Installer = if ($setup) { Split-Path -Leaf $setup } else { '-' }
        Signed    = $sign
        SHA256    = $hash
    }
}

# The browser extension, ready to upload to the Chrome Web Store and Microsoft Edge Add-ons.
Write-Host 'Packing the browser extension...' -ForegroundColor Cyan
$extensionZip = Join-Path $artifacts "SnapDo-$Version-browser-extension.zip"
Invoke-Dotnet @('run', (Join-Path $root 'build\pack-extension.cs'), '--', (Join-Path $root 'apps\extension\src'), $extensionZip)
Write-Checksum $extensionZip | Out-Null

# The updater only installs a release whose checksum is signed with SnapDo's release key.
if ($env:SNAPDO_UPDATE_KEY) {
    Write-Host 'Signing the checksums with the release key...' -ForegroundColor Cyan
    Invoke-Dotnet @('run', (Join-Path $root 'build\sign-release.cs'), '--', $artifacts, $Version)
} else {
    Write-Warning 'SNAPDO_UPDATE_KEY is not set: checksums are not signed, so installed copies will not accept this build as an update.'
}

Write-Host ''
Write-Host 'Done:' -ForegroundColor Green
$results | Format-Table -AutoSize | Out-String | Write-Host
