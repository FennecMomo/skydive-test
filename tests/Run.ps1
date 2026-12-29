# No real Skydive task is sent. -UI also shows a small, non-activating test window.
param([switch]$UI)
$ErrorActionPreference = 'Stop'
$root = Join-Path ([IO.Path]::GetTempPath()) ('SkydiveTests-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($root)
try {
    $exe = Join-Path $root Tests.exe
    & (Join-Path $PSScriptRoot '..\scripts\Build-SkydiveHelper.ps1') -OutputPath $exe -Test
    & $exe $UI.IsPresent
    if ($LASTEXITCODE -ne 0) { throw 'Skydive tests failed.' }
} finally {
    if ((Resolve-Path -LiteralPath $root).Path -eq $root) {
        Get-ChildItem -LiteralPath $root -Recurse -Force | Sort-Object { $_.FullName.Length } -Descending |
            ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force }
        Remove-Item -LiteralPath $root
    }
}
