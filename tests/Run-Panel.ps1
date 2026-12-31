param([string]$PreviewDirectory,[string]$UpdateFixtureDirectory)
$ErrorActionPreference='Stop'
$fx=Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$refs=@('WindowsBase','PresentationCore','PresentationFramework','UIAutomationTypes','UIAutomationProvider')|ForEach-Object {"/r:$fx\WPF\$_.dll"}
$exe=Join-Path ([IO.Path]::GetTempPath()) ('SkyPanelCheck-'+[guid]::NewGuid().ToString('N')+'.exe')
try{
    $promptResources=& "$PSScriptRoot\..\desktop\PromptResources.ps1"
    $more=@()
    if($UpdateFixtureDirectory){
        $source=(Resolve-Path -LiteralPath $UpdateFixtureDirectory).Path
        if(!$source.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase) -or
            !(Test-Path -LiteralPath "$source\SkydiveService.Update.exe") -or !(Test-Path -LiteralPath "$source\.updates\status.json")){
            throw 'The UI fixture needs an isolated install under TEMP.'
        }
        $exe=Join-Path $source (Split-Path -Leaf $exe)
        $more=@('/define:CHECK_UPDATES','/r:System.Web.Extensions.dll',
            "/resource:$PSScriptRoot\..\desktop\Panel.xaml,Panel.xaml","/resource:$PSScriptRoot\..\desktop\Flight.xaml,Flight.xaml",
            "$PSScriptRoot\..\desktop\Panel.cs","$PSScriptRoot\..\desktop\PanelUpdates.cs","$PSScriptRoot\UpdatePanelStates.cs")
    }
    & "$fx\csc.exe" /nologo /codepage:65001 /platform:x64 /target:exe /main:States "/out:$exe" /r:System.Xaml.dll $refs `
        $promptResources $more "$PSScriptRoot\PanelStates.cs"
    if($LASTEXITCODE -ne 0){throw 'Unable to build window fixture'}
    $options=@((Join-Path $PSScriptRoot '..\desktop\Panel.xaml'))
    if($PreviewDirectory){$options+=[IO.Directory]::CreateDirectory($PreviewDirectory).FullName}
    & $exe @options
    if($LASTEXITCODE -ne 0){throw 'Window checks failed'}
} finally{ if([IO.File]::Exists($exe)){[IO.File]::Delete($exe)} }
