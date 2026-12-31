param([Parameter(Mandatory)][string]$OutputPath, [switch]$Test, [switch]$Service, [string]$VersionSource)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$sources = @('SkydiveTest.cs','SkydiveWindows.cs','SkydiveBridge.cs','SkydiveStore.cs',
    'SkydiveEvidence.cs','SkydiveRuns.cs','SkydiveRecovery.cs','SkydiveSession.cs','ServiceReport.cs','Companion.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
if ($VersionSource) { $sources += $VersionSource }
if ($Test) {
    $sources += '/main:Tests'
    $sources += Join-Path $PSScriptRoot '..\tests\Tests.cs'
}
if ($Service) {
    $sources += '/define:SERVICE'
    $sources += Join-Path $PSScriptRoot '..\desktop\ServiceEngine.cs'
}
$messages = & $compiler /nologo /codepage:65001 /platform:x64 /target:exe /optimize+ "/out:$OutputPath" `
    "/r:$framework\WPF\UIAutomationClient.dll" "/r:$framework\WPF\UIAutomationTypes.dll" "/r:$framework\WPF\WindowsBase.dll" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Management.dll /r:System.Security.dll $sources
if ($LASTEXITCODE -ne 0) { throw ($messages -join [Environment]::NewLine) }
