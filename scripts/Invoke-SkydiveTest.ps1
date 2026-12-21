[CmdletBinding(DefaultParameterSetName = 'Text')]
param(
    [Parameter(Mandatory, Position = 0, ParameterSetName = 'Text')]
    [ValidateNotNullOrEmpty()][string]$Task,
    [Parameter(Mandatory, ParameterSetName = 'File')]
    [string]$TaskFile,
    [Parameter(Mandatory, ParameterSetName = 'Check')]
    [switch]$Check,
    [ValidateRange(1, 86400)][int]$TimeoutSeconds = 600,
    [ValidateRange(3, 30)][int]$CountdownSeconds = 6,
    [switch]$Quit,
    [string]$ReportPath
)
$ErrorActionPreference = 'Stop'
# The helper returns the full JSON report for failed and blocked tests as well.
$PSNativeCommandUseErrorActionPreference = $false
if ($env:OS -ne 'Windows_NT') { throw 'Skydive for Windows is required.' }
$utf8 = [Text.UTF8Encoding]::new($false, $true)
if ($TaskFile) { $Task = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $TaskFile).Path, $utf8) }
if (-not $Check -and [string]::IsNullOrWhiteSpace($Task)) { throw 'Provide a test target and steps.' }
if ($Task -and $Task.Contains([char]0)) { throw 'NUL is not valid in a test instruction.' }
if ($ReportPath) {
    $ReportPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportPath)
    if (Test-Path -LiteralPath $ReportPath) { throw 'Choose a new report path. Existing reports are preserved.' }
    if (-not [IO.Directory]::Exists([IO.Path]::GetDirectoryName($ReportPath))) { throw 'Report folder does not exist.' }
}

# Compile locally for the installed Windows .NET Framework. No service or plugin installation.
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$tempDir = Join-Path ([IO.Path]::GetTempPath()) ('SkydiveTest-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($tempDir)
$exe = Join-Path $tempDir 'SkydiveTest.exe'
$oldConsoleEncoding = [Console]::OutputEncoding
$oldOutputEncoding = $OutputEncoding
try {
    $sources = @('SkydiveTest.cs','SkydiveWindows.cs','SkydiveBridge.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    $messages = & $compiler /nologo /codepage:65001 /platform:x64 /target:exe /optimize+ "/out:$exe" "/r:$framework\WPF\UIAutomationClient.dll" "/r:$framework\WPF\UIAutomationTypes.dll" "/r:$framework\WPF\WindowsBase.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll $sources
    if ($LASTEXITCODE -ne 0) { throw ($messages -join [Environment]::NewLine) }
    $OutputEncoding = [Console]::OutputEncoding = $utf8
    $request = @{ task = $Task; check = [bool]$Check; countdown = $CountdownSeconds; timeout = $TimeoutSeconds; quit = [bool]$Quit }
    $raw = ($request | ConvertTo-Json -Compress) | & $exe
    $exitCode = $LASTEXITCODE
    if (-not $raw) { throw "SkydiveTest returned no report ($exitCode)." }
    $text = $raw -join [Environment]::NewLine
    $null = $text | ConvertFrom-Json
    Write-Output $text
    if ($ReportPath) {
        $file = [IO.File]::Open($ReportPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try {
            $data = $utf8.GetBytes($text)
            $file.Write($data, 0, $data.Length)
        } finally { $file.Dispose() }
    }
} finally {
    [Console]::OutputEncoding = $oldConsoleEncoding
    $OutputEncoding = $oldOutputEncoding
    if ([IO.File]::Exists($exe)) { [IO.File]::Delete($exe) }
    if ([IO.Directory]::Exists($tempDir) -and [IO.Directory]::GetFileSystemEntries($tempDir).Length -eq 0) {
        [IO.Directory]::Delete($tempDir, $false)
    }
}
exit $exitCode
