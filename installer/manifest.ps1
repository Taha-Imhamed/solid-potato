# Writes latest.json next to the setup program; the updater reads it from the newest GitHub release.
# Run it on the final (signed, if signing is on) setup file, because it records the file's SHA-256.
param(
    [Parameter(Mandatory)] [string] $Dir,
    [Parameter(Mandatory)] [string] $Version,
    [string] $Repo = 'Taha-Imhamed/solid-potato'
)
$ErrorActionPreference = 'Stop'
$name = "MultiKeyDashboard-Setup-$Version.exe"
$setup = Join-Path $Dir $name
if (-not (Test-Path -LiteralPath $setup)) { throw "Not found: $setup" }
$manifest = [ordered]@{
    version = $Version
    file    = $name
    url     = "https://github.com/$Repo/releases/download/v$Version/$name"
    sha256  = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash.ToLowerInvariant()
    notes   = "https://github.com/$Repo/releases/tag/v$Version"
}
$manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Dir 'latest.json') -Encoding ascii
Write-Host "latest.json: $Version $($manifest.sha256)"
