# Builds "Glass Reminders.exe" using the C# compiler that ships with Windows (.NET Framework 4).
$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw   = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$wpf  = Join-Path $fw 'WPF'
$csc  = Join-Path $fw 'csc.exe'
$wm   = Join-Path $env:WINDIR 'System32\WinMetadata'   # Windows notification APIs
$ico  = Join-Path $here 'src\app.ico'
$rt   = Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Runtime.WindowsRuntime\v4.0_4.0.0.0__b77a5c561934e089\System.Runtime.WindowsRuntime.dll'

# Make the app icon once (gradient circle with a check mark).
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object System.Drawing.Bitmap 64, 64
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $rect = New-Object System.Drawing.Rectangle 0, 0, 64, 64
    $br = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255,150,200,255)), ([System.Drawing.Color]::FromArgb(255,125,110,255)), 45
    $g.FillEllipse($br, 2, 2, 60, 60)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::White), 6
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $g.DrawLines($pen, [System.Drawing.Point[]]@((New-Object System.Drawing.Point 18,33), (New-Object System.Drawing.Point 28,43), (New-Object System.Drawing.Point 46,22)))
    $g.Dispose()
    $icon = [System.Drawing.Icon]::FromHandle($bmp.GetHicon())
    $fs = [System.IO.File]::Create($ico); $icon.Save($fs); $fs.Close()
}

& $csc /nologo /target:winexe /optimize+ /platform:anycpu "/win32icon:$ico" "/out:$here\Glass Reminders.exe" `
    "/r:$wpf\PresentationFramework.dll" "/r:$wpf\PresentationCore.dll" "/r:$wpf\WindowsBase.dll" `
    "/r:$fw\System.Xaml.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Security.dll `
    "/r:$wm\Windows.UI.winmd" "/r:$wm\Windows.Foundation.winmd" "/r:$wm\Windows.ApplicationModel.winmd" "/r:$wm\Windows.Storage.winmd" "/r:$fw\System.Runtime.dll" "/r:$rt" `
    (Get-ChildItem "$here\src\*.cs" | ForEach-Object { $_.FullName })
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Write-Host "Built: $here\Glass Reminders.exe"
