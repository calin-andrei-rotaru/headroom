# Builds Headroom.exe with the compiler that ships with Windows. Nothing to download.
param([switch]$Test, [switch]$Bench)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
if (-not (Test-Path "$net\csc.exe")) { $net = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319" } # 32-bit Windows
$wpf = "$net\WPF"
$meta = "$env:WINDIR\System32\WinMetadata"
$facade = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\System.Runtime" -Recurse -Filter System.Runtime.dll | Select-Object -First 1).FullName

# App icon: a simple headset
$ico = Join-Path $root 'Headroom.ico'
if (-not (Test-Path $ico)) {
    Add-Type -AssemblyName System.Drawing
    $bmp = New-Object Drawing.Bitmap 256, 256
    $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'
    $c = [Drawing.ColorTranslator]::FromHtml('#DC2626')
    $pen = New-Object Drawing.Pen $c, 26; $fill = New-Object Drawing.SolidBrush $c
    $g.DrawArc($pen, 44, 34, 168, 190, 180, 180)
    $g.FillEllipse($fill, 20, 116, 66, 104); $g.FillEllipse($fill, 170, 116, 66, 104)
    $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $png = $ms.ToArray()
    $w = New-Object IO.BinaryWriter ([IO.File]::Create($ico))
    $w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]1); $w.Write([uint32]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$png.Length); $w.Write([uint32]22); $w.Write($png); $w.Close()
}

$refs = "$wpf\PresentationFramework.dll", "$wpf\PresentationCore.dll", "$wpf\WindowsBase.dll", "$wpf\UIAutomationTypes.dll",
    "$net\System.Xaml.dll", "$net\System.Web.Extensions.dll", "$net\System.IO.Compression.dll", "$net\System.Runtime.WindowsRuntime.dll", $facade,
    "$meta\Windows.Media.winmd", "$meta\Windows.Foundation.winmd" | ForEach-Object { "/r:$_" }
$common = @('/nologo', '/optimize+', '/platform:anycpu', '/warn:4', "/res:$root\src\MainWindow.xaml,MainWindow.xaml", "/res:$root\src\rnnoise.bin,rnnoise.bin", "/res:$root\third-party\VBCABLE_Driver_Pack46.zip,vbcable.zip") + $refs
$lib = Get-ChildItem "$root\src\*.cs" | Where-Object Name -ne 'Program.cs' | ForEach-Object FullName

& "$net\csc.exe" @common /target:winexe "/win32icon:$ico" "/out:$root\Headroom.exe" $lib "$root\src\Program.cs"
if ($LASTEXITCODE) { throw 'Build failed' }
if ($Test) {
    & "$net\csc.exe" @common /target:exe "/out:$root\tests\Tests.exe" $lib "$root\tests\Tests.cs"
    if ($LASTEXITCODE) { throw 'Test build failed' }
    & "$root\tests\Tests.exe"
    if ($LASTEXITCODE) { throw 'Tests failed' }
}
if ($Bench) {
    & "$net\csc.exe" /nologo /optimize+ /platform:anycpu "/out:$root\tests\Bench.exe" "/r:$wpf\System.Speech.dll" "$root\tests\Bench.cs" "$root\src\Dsp.cs" "$root\src\Rnn.cs" "/res:$root\src\rnnoise.bin,rnnoise.bin"
    if ($LASTEXITCODE) { throw 'Benchmark build failed' }
    & "$root\tests\Bench.exe"
}
"Built $root\Headroom.exe ($([int]((Get-Item "$root\Headroom.exe").Length/1KB)) KB)"
