<#
.SYNOPSIS
    Builds SnapDo for release: runs the tests, publishes one self-contained SnapDo.exe
    per runtime, and zips it into artifacts\SnapDo-<version>-<runtime>.zip.

.EXAMPLE
    .\build\publish.ps1                      # version from Directory.Build.props, win-x64
    .\build\publish.ps1 -Version 0.6.1       # a specific version
    .\build\publish.ps1 -Runtime win-x64,win-arm64 -SkipTests
    .\build\publish.ps1 -CertificatePath C:\keys\snapdo.pfx   # code-signed (password in SNAPDO_SIGN_PASSWORD)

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
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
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

$sign = [bool]($CertificatePath -or $CertificateThumbprint)
if ($CertificatePath -and -not (Test-Path $CertificatePath)) { throw "Certificate '$CertificatePath' not found." }
if ($sign) { $signtool = Find-SignTool }

Write-Host "SnapDo $Version$(if ($sign) { ' (code-signed)' } else { ' (not code-signed)' })" -ForegroundColor Cyan
New-Item -ItemType Directory -Force $artifacts | Out-Null

if (-not $SkipTests) {
    Write-Host 'Running tests...' -ForegroundColor Cyan
    Invoke-Dotnet @('test', (Join-Path $root 'SnapDo.slnx'), '-c', 'Release', "-p:Version=$Version", '--nologo')
}

$results = foreach ($rid in $Runtime) {
    Write-Host "Publishing $rid..." -ForegroundColor Cyan
    $out = Join-Path $artifacts "publish\$rid"
    if (Test-Path $out) { Remove-Item -Recurse -Force $out }

    Invoke-Dotnet @('publish', (Join-Path $root 'src\SnapDo.App\SnapDo.App.csproj'),
        '-c', 'Release', '-r', $rid, '-o', $out, '--nologo',
        '-p:PublishSingleFile=true', "-p:Version=$Version")

    $exe = Join-Path $out 'SnapDo.exe'
    if (-not (Test-Path $exe)) { throw "Publish finished but $exe is missing." }
    if ($sign) {
        Write-Host "Signing $rid..." -ForegroundColor Cyan
        Invoke-Sign $exe
    }

    $zip = Join-Path $artifacts "SnapDo-$Version-$rid.zip"
    if (Test-Path $zip) { Remove-Item -Force $zip }
    Compress-Archive -Path $exe -DestinationPath $zip

    $hash = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    Set-Content -Path "$zip.sha256" -Value "$hash  $(Split-Path -Leaf $zip)" -Encoding ascii

    [pscustomobject]@{
        Runtime = $rid
        Zip     = $zip
        SizeMB  = [math]::Round((Get-Item $zip).Length / 1MB, 1)
        Signed  = $sign
        SHA256  = $hash
    }
}

Write-Host ''
Write-Host 'Done:' -ForegroundColor Green
$results | Format-Table -AutoSize | Out-String | Write-Host
