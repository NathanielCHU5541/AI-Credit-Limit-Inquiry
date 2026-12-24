param(
    [switch]$Autostart
)

$ErrorActionPreference = 'Stop'
$rootDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcExe = Join-Path $rootDir 'QuotaGlass.exe'

if (-not (Test-Path -LiteralPath $srcExe)) {
    $buildScript = Join-Path $rootDir 'build.ps1'
    if (Test-Path -LiteralPath $buildScript) {
        Write-Host 'QuotaGlass.exe not found locally — compiling from source...'
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $buildScript
    } else {
        throw 'QuotaGlass.exe not found in the current directory.'
    }
}

# Stop existing QuotaGlass instance if running (never touches Codex or Antigravity)
Get-Process -Name QuotaGlass -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 400

$installDir = Join-Path $env:LOCALAPPDATA 'Programs\QuotaGlass'
$destExe = Join-Path $installDir 'QuotaGlass.exe'
New-Item -ItemType Directory -Path $installDir -Force | Out-Null
Copy-Item -LiteralPath $srcExe -Destination $destExe -Force

# Create Desktop shortcut with embedded app icon
$shell = New-Object -ComObject WScript.Shell
$desktop = [Environment]::GetFolderPath('Desktop')
$lnkPath = Join-Path $desktop 'QuotaGlass.lnk'
$lnk = $shell.CreateShortcut($lnkPath)
$lnk.TargetPath = $destExe
$lnk.WorkingDirectory = $installDir
$lnk.Description = 'QuotaGlass - Frosted Glass AI Quota HUD'
$lnk.IconLocation = "$destExe,0"
$lnk.Save()

if ($Autostart) {
    Set-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'QuotaGlass' -Value "`"$destExe`""
    Write-Host 'Enabled Windows logon autostart.'
}

Write-Host ''
Write-Host "Installed: $destExe"
Write-Host "Shortcut : $lnkPath"
Write-Host 'Double-click QuotaGlass on your Desktop to launch!'
