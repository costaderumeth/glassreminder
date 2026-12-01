# Builds single-file "GlassReminders-Setup.exe" installer + uninstaller for Glass Reminders.
# Uses only Windows' built-in .NET Framework 4 compiler (csc.exe) — no external tools required.
param(
    [switch]$SkipAppBuild
)

$ErrorActionPreference = 'Stop'
$instDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $instDir
$fw      = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf     = Join-Path $fw 'WPF'
$csc     = Join-Path $fw 'csc.exe'
$ico     = Join-Path $rootDir 'src\app.ico'

if (-not $SkipAppBuild) {
    Write-Host "1/3 Building Glass Reminders.exe..."
    & (Join-Path $rootDir 'build.ps1')
}

$exePath = Join-Path $rootDir 'Glass Reminders.exe'
if (-not (Test-Path $exePath)) { throw "Missing $exePath" }

Write-Host "2/3 Packaging clean payload.zip (excluding personal data.json)..."
$stage = Join-Path $env:TEMP 'gr-installer-stage'
$zipPath = Join-Path $env:TEMP 'gr-installer-payload.zip'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
New-Item -ItemType Directory -Path $stage | Out-Null
New-Item -ItemType Directory -Path (Join-Path $stage 'integrations') | Out-Null

Copy-Item $exePath (Join-Path $stage 'Glass Reminders.exe')
Copy-Item (Join-Path $rootDir 'README.md') (Join-Path $stage 'README.md')
Copy-Item (Join-Path $rootDir 'integrations\glass_reminders_blender.py') (Join-Path $stage 'integrations\glass_reminders_blender.py')

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zipPath, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host "3/3 Compiling single-file GlassReminders-Setup.exe..."
$outSetup = Join-Path $instDir 'GlassReminders-Setup.exe'
$rootSetup = Join-Path $rootDir 'GlassReminders-Setup.exe'

& $csc /nologo /target:winexe /optimize+ /platform:anycpu `
    "/win32icon:$ico" `
    "/resource:$zipPath,GlassReminders.payload.zip" `
    "/out:$outSetup" `
    "/r:$wpf\PresentationFramework.dll" `
    "/r:$wpf\PresentationCore.dll" `
    "/r:$wpf\WindowsBase.dll" `
    "/r:$fw\System.Xaml.dll" `
    /r:System.Windows.Forms.dll `
    /r:System.IO.Compression.dll `
    (Join-Path $instDir 'Setup.cs')

if ($LASTEXITCODE -ne 0) { throw "Setup compiler failed" }

Copy-Item $outSetup $rootSetup -Force
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $zipPath -Force -ErrorAction SilentlyContinue

$kb = [math]::Round((Get-Item $outSetup).Length / 1KB, 1)
Write-Host "Built installer ($kb KB):"
Write-Host "  $outSetup"
Write-Host "  $rootSetup"
