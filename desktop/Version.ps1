$ErrorActionPreference = 'Stop'
$line = Get-Content -LiteralPath "$PSScriptRoot\..\service\Cargo.toml" | Where-Object { $_ -match '^version\s*=' } | Select-Object -First 1
if($line -notmatch '^version\s*=\s*"(\d+\.\d+\.\d+)"$'){throw 'Expected a stable Cargo version.'}
$v=[version]($Matches[1]+'.0')
if([Math]::Max([Math]::Max($v.Major,$v.Minor),$v.Build) -gt 65535){throw 'Version exceeds PE bounds'}
$v.ToString(4)
