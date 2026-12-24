$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fw 'csc.exe'
$wpf = Join-Path $fw 'WPF'

if (-not (Test-Path -LiteralPath $csc)) {
    throw "Windows .NET Framework 4.x C# compiler not found at $csc"
}

$outExe = Join-Path $dir 'QuotaGlass.exe'
$src = Join-Path $dir 'QuotaGlass.cs'
$manifest = Join-Path $dir 'app.manifest'
$icon = Join-Path $dir 'QuotaGlass.ico'

if (-not (Test-Path -LiteralPath $icon)) {
    $iconScript = Join-Path $dir 'tools\make-icon.ps1'
    if (Test-Path -LiteralPath $iconScript) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $iconScript
    }
}

$cscArgs = @(
    '/nologo',
    '/target:winexe',
    '/optimize+',
    '/utf8output',
    "/win32manifest:$manifest",
    "/out:$outExe",
    "/r:$wpf\PresentationCore.dll",
    "/r:$wpf\PresentationFramework.dll",
    "/r:$wpf\WindowsBase.dll",
    "/r:$fw\System.Xaml.dll",
    "/r:$fw\System.Web.Extensions.dll",
    "/r:$fw\System.Windows.Forms.dll",
    "/r:$fw\System.Drawing.dll"
)

if (Test-Path -LiteralPath $icon) {
    $cscArgs += "/win32icon:$icon"
}

$cscArgs += $src

& $csc @cscArgs

if ($LASTEXITCODE -ne 0) {
    throw "csc failed with exit code $LASTEXITCODE"
}
$info = Get-Item -LiteralPath $outExe
Write-Output "Built: $($info.FullName) ($($info.Length) bytes)"
