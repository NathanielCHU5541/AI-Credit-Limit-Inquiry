param(
    [switch]$RemoveData
)

$ErrorActionPreference = 'Stop'

Get-Process -Name QuotaGlass -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\QuotaGlass'
if (Test-Path -LiteralPath $installDir) {
    Remove-Item -LiteralPath $installDir -Recurse -Force
    Write-Host "Removed: $installDir"
}

$desktop = [Environment]::GetFolderPath('Desktop')
foreach ($name in @('QuotaGlass.lnk')) {
    $p = Join-Path $desktop $name
    if (Test-Path -LiteralPath $p) {
        Remove-Item -LiteralPath $p -Force
        Write-Host "Removed shortcut: $p"
    }
}

Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'QuotaGlass' -ErrorAction SilentlyContinue

if ($RemoveData) {
    $dataDir = Join-Path $env:USERPROFILE '.quota-glass'
    if (Test-Path -LiteralPath $dataDir) {
        Remove-Item -LiteralPath $dataDir -Recurse -Force
        Write-Host "Removed user data: $dataDir"
    }
}

Write-Host 'QuotaGlass has been uninstalled.'
