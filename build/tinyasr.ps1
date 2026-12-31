<#
.SYNOPSIS
    Builds tinyasr.dll (on-device speech recognition for SnapDo's voice input) from a pinned commit of
    https://github.com/dkaraush/tinyasr (Apache-2.0) into artifacts\native\<runtime>\tinyasr.dll.
    SnapDo.exe embeds that file; without it SnapDo builds and runs, but voice input says it isn't included.

.EXAMPLE
    .\build\tinyasr.ps1                          # win-x64
    .\build\tinyasr.ps1 -Runtime win-x64,win-arm64

    Needs Rust (https://rustup.rs) with the MSVC toolchain; the arm64 target is added when missing.
    The commit here and the model files in libs\core\Voice\VoiceModels.cs must come from the same tinyasr version:
    change them together.

    Works in Windows PowerShell 5.1 and PowerShell 7.
#>
[CmdletBinding()]
param(
    [string[]]$Runtime = @('win-x64'),
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$Commit = 'c2e03f26442ab2e4b9e14c3919a85eede2f86d84'
$root = Split-Path -Parent $PSScriptRoot
$source = Join-Path $root 'artifacts\tinyasr-src'
$Runtime = @($Runtime -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })

$cargo = (Get-Command cargo -ErrorAction SilentlyContinue).Source
if (-not $cargo) { $cargo = Join-Path $env:USERPROFILE '.cargo\bin\cargo.exe' }
if (-not (Test-Path $cargo)) { throw 'Voice input needs Rust to build tinyasr.dll. Install it from https://rustup.rs.' }
$rustup = Join-Path (Split-Path $cargo) 'rustup.exe'

# git writes progress to stderr; in Windows PowerShell that is an error record, so judge by exit code only.
function Invoke-Git([string[]]$Arguments) {
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    & git $Arguments 2>&1 | Out-Host
    $ErrorActionPreference = $previous
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments[0]) failed (exit code $LASTEXITCODE)." }
}

# The source at exactly $Commit (a shallow fetch of that one commit).
$head = if (Test-Path (Join-Path $source '.git')) { (& git -C $source rev-parse HEAD 2>$null) } else { $null }
if ($head -ne $Commit) {
    if (Test-Path $source) { Remove-Item -Recurse -Force $source }
    New-Item -ItemType Directory -Force $source | Out-Null
    Invoke-Git @('-C', $source, 'init', '-q')
    Invoke-Git @('-C', $source, 'fetch', '-q', '--depth', '1', 'https://github.com/dkaraush/tinyasr', $Commit)
    Invoke-Git @('-C', $source, 'checkout', '-q', 'FETCH_HEAD')
}

$targets = @{ 'win-x64' = 'x86_64-pc-windows-msvc'; 'win-arm64' = 'aarch64-pc-windows-msvc' }
foreach ($rid in $Runtime) {
    $target = $targets[$rid]
    if (-not $target) { throw "No tinyasr build for runtime '$rid' (use win-x64 or win-arm64)." }
    $out = Join-Path $root "artifacts\native\$rid\tinyasr.dll"
    $stamp = "$out.commit"
    if (-not $Force -and (Test-Path $out) -and (Test-Path $stamp) -and ((Get-Content $stamp -Raw).Trim() -eq $Commit)) {
        Write-Host "tinyasr.dll for $rid is up to date."
        continue
    }
    if (Test-Path $rustup) {
        & $rustup target add $target | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "rustup target add $target failed." }
    }
    Write-Host "Building tinyasr.dll for $rid..."
    Push-Location $source
    try {
        & $cargo rustc --release --lib --features c-api --crate-type cdylib --target $target | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Building tinyasr for $rid failed (exit code $LASTEXITCODE)." }
    }
    finally {
        Pop-Location
    }
    New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
    Copy-Item (Join-Path $source "target\$target\release\tinyasr.dll") $out -Force
    Set-Content -Path $stamp -Value $Commit -Encoding ascii
    Write-Host "tinyasr.dll for ${rid}: $out"
}
