param(
    [string]$Version = 'v1.0.0'
)

$ErrorActionPreference = 'Stop'
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $scriptDir

# Ensure icon and binary are freshly built
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $rootDir 'build.ps1')

$distDir = Join-Path $rootDir 'dist'
$stageDir = Join-Path $distDir "QuotaGlass-$Version-windows-x64"
$zipPath = Join-Path $distDir "QuotaGlass-$Version-windows-x64.zip"
$shaPath = Join-Path $distDir 'SHA256SUMS.txt'

if (Test-Path -LiteralPath $stageDir) { Remove-Item -LiteralPath $stageDir -Recurse -Force }
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

$filesToInclude = @(
    'QuotaGlass.exe',
    'install.ps1',
    'uninstall.ps1',
    'README.md',
    'LICENSE'
)
foreach ($f in $filesToInclude) {
    Copy-Item -LiteralPath (Join-Path $rootDir $f) -Destination (Join-Path $stageDir $f) -Force
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item -LiteralPath $stageDir -Recurse -Force

$zipHash = (Get-FileHash -Algorithm SHA256 -LiteralPath $zipPath).Hash.ToLowerInvariant()
$exeHash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $rootDir 'QuotaGlass.exe')).Hash.ToLowerInvariant()
$sums = @(
    "$zipHash  QuotaGlass-$Version-windows-x64.zip",
    "$exeHash  QuotaGlass.exe"
) -join "`n"
[System.IO.File]::WriteAllText($shaPath, $sums + "`n", (New-Object System.Text.UTF8Encoding($false)))

Write-Output "Release ZIP : $zipPath ($((Get-Item $zipPath).Length) bytes)"
Write-Output "SHA256SUMS  : $shaPath"
Write-Output $sums
