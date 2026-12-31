<#
.SYNOPSIS
    Compares the browser extension (apps\extension\src) with the one in the last release.

.DESCRIPTION
    The extension has its own version, in apps\extension\src\manifest.json. Bump it whenever a file in
    apps\extension\src changes, and only then: the stores take a new version as an update to review.
    Fails if the files changed but the version didn't, or if the version went down.
    Prints and, on GitHub Actions, outputs:
        changed=true|false   whether this commit's extension differs from the last release's
        version=x.y.z        this commit's extension version
        previous=vX.Y.Z      the release it was compared with
    Compares committed files (HEAD), not uncommitted changes.

.EXAMPLE
    .\build\extension-version.ps1
#>
[CmdletBinding()]
param(
    # The release to compare with. Default: the newest vX.Y.Z tag before this commit.
    [string]$Against
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    function Invoke-Git {
        $out = & git @args
        if ($LASTEXITCODE -ne 0) { throw "git $($args -join ' ') failed (exit code $LASTEXITCODE)." }
        return $out
    }
    function Get-Version([string]$Json) {
        $v = ($Json | ConvertFrom-Json).version
        if ($v -notmatch '^\d+(\.\d+){0,3}$') { throw "Extension version '$v' is not like 1.2.3." }
        return $v
    }
    # Where the extension lived in a commit: apps/extension/src since v0.15, extension/ before.
    function Find-ExtensionPath([string]$Commit) {
        foreach ($path in @('apps/extension/src', 'extension')) {
            if (Invoke-Git ls-tree -d --name-only $Commit -- $path) { return $path }
        }
        return $null
    }

    $head = Invoke-Git rev-parse HEAD
    $current = 'apps/extension/src'
    $version = Get-Version ((Invoke-Git show "HEAD:$current/manifest.json") -join "`n")

    if (-not $Against) {
        $Against = Invoke-Git tag --list 'v*.*.*' --sort=-v:refname --merged HEAD |
            Where-Object { (Invoke-Git rev-parse "$_^{commit}") -ne $head } | Select-Object -First 1
    }
    $changed = $true
    if (-not $Against) {
        Write-Host "No earlier release: extension $version is new."
    } else {
        $oldPath = Find-ExtensionPath $Against
        if (-not $oldPath) {
            Write-Host "$Against had no extension: extension $version is new."
        } else {
            $oldVersion = Get-Version ((Invoke-Git show "${Against}:$oldPath/manifest.json") -join "`n")
            $changed = (Invoke-Git rev-parse "${Against}:$oldPath") -ne (Invoke-Git rev-parse "HEAD:$current")
            if (-not $changed) {
                Write-Host "Extension unchanged since $Against (version $version)."
            } elseif ([version]$version -le [version]$oldVersion) {
                throw "The extension changed since $Against, but its version is $version (was $oldVersion). Bump ""version"" in apps/extension/src/manifest.json."
            } else {
                Write-Host "Extension changed since ${Against}: $oldVersion -> $version."
            }
        }
    }

    if ($env:GITHUB_OUTPUT) {
        "changed=$($changed.ToString().ToLowerInvariant())" | Out-File -Append -Encoding utf8 $env:GITHUB_OUTPUT
        "version=$version" | Out-File -Append -Encoding utf8 $env:GITHUB_OUTPUT
        "previous=$Against" | Out-File -Append -Encoding utf8 $env:GITHUB_OUTPUT
    }
} finally {
    Pop-Location
}
