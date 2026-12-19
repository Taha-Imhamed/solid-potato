# Builds the setup program and the updater:
#   installer\Output\MultiKeyDashboard-Setup-<version>.exe
#   installer\Output\MultiKeyDashboard-Updater.exe   (for people who already have the app)
#   installer\Output\latest.json                     (what the updater reads from the release)
#
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1
#
# Needs the .NET 8 (or newer) SDK and Inno Setup 6 (winget install JRSoftware.InnoSetup).

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'MultiKeyDashboard.csproj'
$publish = Join-Path $PSScriptRoot 'publish'
$expectedPublish = [IO.Path]::GetFullPath((Join-Path $root 'installer\publish'))
if ([IO.Path]::GetFullPath($publish) -ne $expectedPublish -or
    -not $expectedPublish.StartsWith([IO.Path]::GetFullPath($root) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The publish folder must be inside this project.'
}

# Version from the project file.
[xml]$csproj = Get-Content $project
$version = ($csproj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version
if (-not $version) { $version = '1.0.0' }
Write-Host "Building MultiKey Dashboard $version" -ForegroundColor Cyan

# 1. Publish self-contained files (no .NET install needed on the target PC).
# Keep native dependencies loose so ONNX Runtime and hardware monitoring DLLs
# are included reliably across SDK versions. Inno Setup packages the whole folder.
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }
foreach ($native in @('onnxruntime.dll', 'onnxruntime_providers_shared.dll', 'KernelTraceControl.dll', 'msdia140.dll')) {
    if (-not (Get-ChildItem -LiteralPath $publish -Recurse -Filter $native)) {
        throw "The published app is missing a required native dependency: $native"
    }
}
Get-ChildItem $publish -Include *.pdb, *.xml -Recurse | Remove-Item -Force
# The setup downloads interception.dll from the official release, so never ship a local copy.
Remove-Item (Join-Path $publish 'interception.dll') -ErrorAction SilentlyContinue

# 2. Compile the setup program.
$iscc = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 was not found. Install it with: winget install JRSoftware.InnoSetup' }

& $iscc "/DAppVersion=$version" (Join-Path $PSScriptRoot 'MultiKeyDashboard.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed.' }

& $iscc "/DAppVersion=$version" (Join-Path $PSScriptRoot 'Updater.iss')
if ($LASTEXITCODE -ne 0) { throw 'Inno Setup failed on the updater.' }

$output = Join-Path $PSScriptRoot 'Output'
& (Join-Path $PSScriptRoot 'manifest.ps1') -Dir $output -Version $version
Write-Host "Setup program: $(Join-Path $output "MultiKeyDashboard-Setup-$version.exe")" -ForegroundColor Green
Write-Host "Updater:       $(Join-Path $output 'MultiKeyDashboard-Updater.exe')" -ForegroundColor Green
