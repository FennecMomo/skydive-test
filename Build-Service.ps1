#requires -Version 7.2
[CmdletBinding()]
param(
    [switch]$Offline,
    [string]$SigningKeyName='FennecMomo.SkydiveService.Release.v1',
    [switch]$Fixture,
    [string]$FixtureVersion,
    [string]$FixtureDirectory,
    [switch]$FixtureCoreChange
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Build with x64 PowerShell on Windows.' }
$oldPath=$env:Path
$oldTarget=$env:CARGO_TARGET_DIR
$stage=Join-Path ([IO.Path]::GetTempPath()) ('SkydivePackage-'+[guid]::NewGuid().ToString('N'))
. "$PSScriptRoot\desktop\Release.ps1"
$version=& "$PSScriptRoot\desktop\Version.ps1"
$dist=Join-Path $PSScriptRoot 'dist'
$profile='release'
if($Fixture){
    if(!$FixtureDirectory -or !$FixtureVersion -or $SigningKeyName -notlike 'Skydive.Test.*'){throw 'A private test output path, fixture version and separate test key are required.'}
    $dist=[IO.Path]::GetFullPath($FixtureDirectory)
    if(!$dist.StartsWith([IO.Path]::GetTempPath(),[StringComparison]::OrdinalIgnoreCase)){throw 'Test packages must remain in a temporary directory.'}
    $profile='debug'
    $version=([version]$FixtureVersion).ToString(4)
}elseif($FixtureVersion -or $FixtureDirectory -or $FixtureCoreChange -or $SigningKeyName -like 'Skydive.Test.*'){throw 'Fixture options cannot be used for a release.'}
$archive=Join-Path $dist "SkydiveService.Update-$version-win-x64.zip"
$draft=Join-Path $dist ([guid]::NewGuid().ToString('N')+'.tmp')
try {
    if (!(Get-Command cargo -ErrorAction Ignore)) { $env:Path="$HOME\.cargo\bin;$env:Path" }
    if (!(Get-Command dlltool -ErrorAction Ignore)) {
        $tools=Get-ChildItem "$env:LOCALAPPDATA\Programs\RustBinutils-*\bin\dlltool.exe" -ErrorAction Ignore | Sort-Object FullName -Descending | Select-Object -First 1
        if ($tools) { $env:Path="$($tools.DirectoryName);$env:Path" }
    }
    $env:CARGO_TARGET_DIR=Join-Path $PSScriptRoot 'service\target'
    $flags=@('build','--locked','--manifest-path',(Join-Path $PSScriptRoot 'service\Cargo.toml'))
    if(!$Fixture){$flags+='--release'}
    if ($Offline) { $flags+='--offline' }
    & cargo @flags
    if ($LASTEXITCODE -ne 0) { throw 'Rust build failed.' }
    $null=[IO.Directory]::CreateDirectory($dist)
    $null=[IO.Directory]::CreateDirectory($stage)
    Copy-Item -LiteralPath (Join-Path $env:CARGO_TARGET_DIR "$profile\skydive-service.exe") -Destination (Join-Path $stage 'SkydiveService.exe')
    & "$PSScriptRoot\desktop\Stamp-Service.ps1" -Path "$stage\SkydiveService.exe" -Version $version
    $key=Open-ReleaseKey $SigningKeyName
    & (Join-Path $PSScriptRoot 'desktop\Build-Desktop.ps1') -OutputDirectory $stage -Version $version -PublicKey (Get-ReleasePublic $key) -Fixture:$Fixture
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'desktop\Install.ps1') -Destination $stage
    foreach($file in 'README.md','SKILL.md','agents','scripts','docs'){
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $stage -Recurse
    }
    $null=[IO.Directory]::CreateDirectory((Join-Path $stage 'tests'))
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'tests\验证记录.md') -Destination (Join-Path $stage 'tests')
    $kind=if($FixtureCoreChange){'debug-other'}else{$profile}
    Write-ReleaseManifest $stage $version (Get-SchedulerRevision $PSScriptRoot $kind) $key
    # Verify the production stdio entry point without starting the scheduler or touching the desktop.
    $hello='{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}' | & (Join-Path $stage 'SkydiveService.exe') --mcp | ConvertFrom-Json
    if ($hello.result.tools.Count -ne 7) { throw 'Invalid MCP catalogue.' }
    $expected=if($version.EndsWith('.0')){$version.Substring(0,$version.Length-2)}else{$version}
    $reported=(& "$stage\SkydiveService.exe" --version |Out-String).Trim()
    if($LASTEXITCODE -ne 0 -or $reported -ne $expected){throw "Bad runtime version $reported"}
    $check=(& "$stage\SkydiveService.Update.exe" --verify-folder|Out-String).Trim()
    if($LASTEXITCODE -ne 0 -or $check -ne $version){throw "Folder verification failed $check"}
    [IO.Compression.ZipFile]::CreateFromDirectory($stage,$draft)
    $check=(& "$stage\SkydiveService.Update.exe" --verify-package $draft|Out-String).Trim()
    if($LASTEXITCODE -ne 0 -or $check -ne $version){throw "Package verification failed $check"}
    [IO.File]::Move($draft,$archive,$true)
    Get-FileHash -LiteralPath $archive
} finally {
    if($key){$key.Dispose()}
    $env:Path=$oldPath
    $env:CARGO_TARGET_DIR=$oldTarget
    if([IO.File]::Exists($draft)){[IO.File]::Delete($draft)}
    if([IO.Directory]::Exists($stage) -and [IO.Path]::GetFullPath($stage).StartsWith([IO.Path]::GetTempPath()) -and (Split-Path $stage -Leaf) -match '^SkydivePackage-[0-9a-f]{32}$'){
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
