param([string]$PreviewDirectory)
$ErrorActionPreference='Stop'
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$refs=@('WindowsBase','PresentationCore','PresentationFramework','UIAutomationTypes','UIAutomationProvider')|ForEach-Object {"/r:$fx\WPF\$_.dll"}
$exe=Join-Path ([IO.Path]::GetTempPath()) ('SkyPanelCheck-'+[guid]::NewGuid().ToString('N')+'.exe')
try{
    & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /target:exe /main:States "/out:$exe" /r:System.Xaml.dll $refs `
        "/resource:$PSScriptRoot\..\desktop\Prompt.xaml,Prompt.xaml" "$PSScriptRoot\..\desktop\Prompt.cs" "$PSScriptRoot\PanelStates.cs"
    if($LASTEXITCODE -ne 0){throw 'Unable to build window fixture'}
    $options=@((Join-Path $PSScriptRoot '..\desktop\Panel.xaml'))
    if($PreviewDirectory){$options+=[IO.Directory]::CreateDirectory($PreviewDirectory).FullName}
    & $exe @options
    if($LASTEXITCODE -ne 0){throw 'Window checks failed'}
} finally{ if([IO.File]::Exists($exe)){[IO.File]::Delete($exe)} }
