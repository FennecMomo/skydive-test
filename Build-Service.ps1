#requires -Version 7.2
[CmdletBinding()]
param([switch]$Offline)
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Build with x64 PowerShell on Windows.' }
$oldPath=$env:Path
$oldTarget=$env:CARGO_TARGET_DIR
$stage=Join-Path ([IO.Path]::GetTempPath()) ('SkydivePackage-'+[guid]::NewGuid().ToString('N'))
$dist=Join-Path $PSScriptRoot 'dist'
$archive=Join-Path $dist 'SkydiveService-win-x64.zip'
$draft=Join-Path $dist ([guid]::NewGuid().ToString('N')+'.tmp')
try {
    if (!(Get-Command cargo -ErrorAction Ignore)) { $env:Path="$HOME\.cargo\bin;$env:Path" }
    if (!(Get-Command dlltool -ErrorAction Ignore)) {
        $tools=Get-ChildItem "$env:LOCALAPPDATA\Programs\RustBinutils-*\bin\dlltool.exe" -ErrorAction Ignore | Sort-Object FullName -Descending | Select-Object -First 1
        if ($tools) { $env:Path="$($tools.DirectoryName);$env:Path" }
    }
    $env:CARGO_TARGET_DIR=Join-Path $PSScriptRoot 'service\target'
    $flags=@('build','--release','--locked','--manifest-path',(Join-Path $PSScriptRoot 'service\Cargo.toml'))
    if ($Offline) { $flags+='--offline' }
    & cargo @flags
    if ($LASTEXITCODE -ne 0) { throw 'Rust build failed.' }
    $null=[IO.Directory]::CreateDirectory($dist)
    $null=[IO.Directory]::CreateDirectory($stage)
    Copy-Item -LiteralPath (Join-Path $env:CARGO_TARGET_DIR 'release\skydive-service.exe') -Destination (Join-Path $stage 'SkydiveService.exe')
    & (Join-Path $PSScriptRoot 'desktop\Build-Desktop.ps1') -OutputDirectory $stage
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'desktop\Install.ps1') -Destination $stage
    foreach($file in 'README.md','SKILL.md','agents','scripts','docs'){
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $stage -Recurse
    }
    $null=[IO.Directory]::CreateDirectory((Join-Path $stage 'tests'))
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'tests\验证记录.md') -Destination (Join-Path $stage 'tests')
    # Verify the production stdio entry point without starting the scheduler or touching the desktop.
    $hello='{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}' | & (Join-Path $stage 'SkydiveService.exe') --mcp | ConvertFrom-Json
    if ($hello.result.tools.Count -ne 7) { throw 'Invalid MCP catalogue.' }
    [IO.Compression.ZipFile]::CreateFromDirectory($stage,$draft)
    [IO.File]::Move($draft,$archive,$true)
    Get-FileHash -LiteralPath $archive
} finally {
    $env:Path=$oldPath
    $env:CARGO_TARGET_DIR=$oldTarget
    if([IO.File]::Exists($draft)){[IO.File]::Delete($draft)}
    if([IO.Directory]::Exists($stage) -and [IO.Path]::GetFullPath($stage).StartsWith([IO.Path]::GetTempPath()) -and (Split-Path $stage -Leaf) -match '^SkydivePackage-[0-9a-f]{32}$'){
        Remove-Item -LiteralPath $stage -Recurse -Force
    }
}
