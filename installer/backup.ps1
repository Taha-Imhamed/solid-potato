# Called by the setup program before it updates an existing install.
# Zips the user's MultiKey Dashboard data (settings, keys, sounds, icons and module data) into
# <data>\backups\before-update-<from>-to-<to>-<time>.zip, checks the zip, and keeps the newest 5.
# Exit code 0 = backed up (or nothing to back up); anything else = the backup failed.
param(
    [Parameter(Mandatory)] [string] $Data,
    [string] $From = 'old',
    [string] $To = 'new'
)
$ErrorActionPreference = 'Stop'
try {
    if (-not (Test-Path -LiteralPath $Data)) { exit 0 }

    # Downloaded tools and logs can be fetched again; backups are not backed up into themselves.
    $skip = @('backups', 'tools', 'cache', 'Cache', 'EBWebView', 'WebView2')
    $items = @(Get-ChildItem -LiteralPath $Data -Force | Where-Object {
        ($skip -notcontains $_.Name) -and ($_.Extension -ne '.log') -and ($_.Name -notlike '*.tmp')
    })
    if ($items.Count -eq 0) { exit 0 }

    $dest = Join-Path $Data 'backups'
    New-Item -ItemType Directory -Force -Path $dest | Out-Null
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $zip = Join-Path $dest ("before-update-{0}-to-{1}-{2}.zip" -f $From, $To, $stamp)

    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $archive = [System.IO.Compression.ZipFile]::Open($zip, [System.IO.Compression.ZipArchiveMode]::Create)
    $count = 0
    try {
        foreach ($item in $items) {
            $files = if ($item.PSIsContainer) { Get-ChildItem -LiteralPath $item.FullName -Recurse -File -Force } else { @($item) }
            foreach ($file in $files) {
                $relative = $file.FullName.Substring($Data.TrimEnd('\').Length + 1)
                [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                    $archive, $file.FullName, $relative.Replace('\', '/'),
                    [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
                $count++
            }
        }
    } finally {
        $archive.Dispose()
    }

    # Check the zip opens and holds every file before the update goes ahead.
    $check = [System.IO.Compression.ZipFile]::OpenRead($zip)
    try { if ($check.Entries.Count -ne $count) { throw "The backup has $($check.Entries.Count) of $count files." } }
    finally { $check.Dispose() }

    Get-ChildItem -LiteralPath $dest -Filter 'before-update-*.zip' |
        Sort-Object LastWriteTime -Descending | Select-Object -Skip 5 | Remove-Item -Force
    Write-Output "Backed up $count files to $zip"
    exit 0
} catch {
    Write-Error $_
    exit 1
}
