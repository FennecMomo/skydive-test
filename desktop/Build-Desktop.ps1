[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory, [string]$Version, [string]$PublicKey, [switch]$Fixture)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$dest=[IO.Directory]::CreateDirectory($OutputDirectory).FullName
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
if (!$Version) { $Version= & "$PSScriptRoot\Version.ps1" }
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$') {throw 'Invalid binary version'}
$stamp=Join-Path $dest 'AssemblyInfo.cs'
@"
using System.Reflection;
[assembly: AssemblyTitle("Skydive Service")]
[assembly: AssemblyProduct("Skydive Service")]
[assembly: AssemblyVersion("$Version")]
[assembly: AssemblyFileVersion("$Version")]
[assembly: AssemblyInformationalVersion("$Version")]
"@ |Set-Content -LiteralPath $stamp -Encoding utf8
& (Join-Path $root 'scripts\Build-SkydiveHelper.ps1') -OutputPath (Join-Path $dest 'SkydiveTest.exe') -Service -VersionSource $stamp

# Original folded wing icon; encode the high resolution PNG as an ICO entry.
Add-Type -AssemblyName System.Drawing
$bmp=[Drawing.Bitmap]::new(128,128)
$g=[Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode='AntiAlias'
$paper=[Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.Rectangle]::new(0,0,128,128),[Drawing.Color]::FromArgb(255,171,97),[Drawing.Color]::FromArgb(222,77,37),70.0)
$shadow=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(159,54,25))
$highlight=[Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(255,222,176))
function Paint-Wing($Brush, [int[]]$Points) {
    $list=for($i=0;$i -lt $Points.Count;$i+=2){ [Drawing.Point]::new($Points[$i],$Points[$i+1]) }
    $g.FillPolygon($Brush,[Drawing.Point[]]$list)
}
Paint-Wing $shadow 4,39,123,12,59,116,45,72
Paint-Wing $paper 4,39,123,12,45,72
Paint-Wing $highlight 45,72,123,12,60,69,59,116
Paint-Wing $paper 60,69,123,12,104,103
$mem=[IO.MemoryStream]::new()
$bmp.Save($mem,[Drawing.Imaging.ImageFormat]::Png)
$writer=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $dest 'Skydive.ico')))
try {
    $writer.Write([byte[]]@(0,0,1,0,1,0,128,128,0,0,1,0,32,0))
    $writer.Write([int]$mem.Length);$writer.Write([int]22);$writer.Write($mem.ToArray())
}finally{$writer.Dispose();$mem.Dispose();$highlight.Dispose();$shadow.Dispose();$paper.Dispose();$g.Dispose();$bmp.Dispose()}

$refs=@("WindowsBase","PresentationCore","PresentationFramework")|ForEach-Object {"/r:$fx\WPF\$_.dll"}
$resources=@("Panel.xaml","Flight.xaml")|ForEach-Object {"/resource:$PSScriptRoot\$_,$_"}
& "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ /target:winexe "/win32icon:$dest\Skydive.ico" "/out:$dest\SkydivePanel.exe" /r:System.Xaml.dll /r:System.Web.Extensions.dll $refs $resources $stamp "$PSScriptRoot\Panel.cs" "$PSScriptRoot\PanelUpdates.cs"
if($LASTEXITCODE -ne 0){throw 'Cannot build SkydivePanel.exe.'}
$promptResources=& "$PSScriptRoot\PromptResources.ps1"
& "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ /target:winexe "/win32icon:$dest\Skydive.ico" "/out:$dest\SkydivePrompt.exe" /r:System.Xaml.dll $refs $stamp $promptResources
if($LASTEXITCODE -ne 0){throw 'Cannot build SkydivePrompt.exe.'}
if($PublicKey){
    $pub=Join-Path $dest 'release.pub'
    [IO.File]::WriteAllText($pub,$PublicKey,[Text.Encoding]::ASCII)
    $flags=@()
    if($Fixture){$flags+='/define:UPDATE_FIXTURE'}
    $sources=(Get-ChildItem -LiteralPath "$PSScriptRoot\Update" -File -Filter '*.cs').FullName
    & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /optimize+ /target:winexe /nowarn:0649 "/out:$dest\SkydiveService.Update.exe" "/win32icon:$dest\Skydive.ico" "/resource:$pub,release.pub" /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:System.IO.Compression.dll $flags $stamp $sources
    if($LASTEXITCODE -ne 0){throw 'Cannot build SkydiveService.Update.exe.'}
    [IO.File]::Delete($pub)
}
[IO.File]::Delete($stamp)
