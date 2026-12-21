[CmdletBinding(DefaultParameterSetName = 'Text')]
param(
    [Parameter(Mandatory, Position = 0, ParameterSetName = 'Text')]
    [ValidateNotNullOrEmpty()][string]$Task,
    [Parameter(Mandatory, ParameterSetName = 'File')]
    [string]$TaskFile,
    [Parameter(Mandatory, ParameterSetName = 'Check')]
    [switch]$Check,
    [Parameter(Mandatory, ParameterSetName = 'Open')]
    [switch]$OpenSession,
    [Parameter(Mandatory, ParameterSetName = 'Status')]
    [switch]$SessionStatus,
    [Parameter(Mandatory, ParameterSetName = 'Close')]
    [switch]$CloseSession,
    [Parameter(Mandatory, ParameterSetName = 'Window', DontShow)]
    [switch]$SessionWindow,
    [Parameter(Mandatory, ParameterSetName = 'Window', DontShow)]
    [int]$OwnerProcessId,
    [Parameter(ParameterSetName = 'Window')]
    [Parameter(ParameterSetName = 'Open')]
    [ValidateRange(5,480)][int]$SessionMinutes = 240,
    [ValidateRange(1,600)][int]$ReconnectSeconds = 60,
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
$isTask = $PSCmdlet.ParameterSetName -in 'Text','File'
if ($isTask -and [string]::IsNullOrWhiteSpace($Task)) { throw 'Provide a test target and steps.' }
if ($Task -and $Task.Contains([char]0)) { throw 'NUL is not valid in a test instruction.' }
if ($ReportPath) {
    $ReportPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportPath)
    if (Test-Path -LiteralPath $ReportPath) { throw 'Choose a new report path. Existing reports are preserved.' }
    if (-not [IO.Directory]::Exists([IO.Path]::GetDirectoryName($ReportPath))) { throw 'Report folder does not exist.' }
}

if ($Task -and $Task.Length -gt 16000) { throw 'Keep each test under 16000 characters.' }
if ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Launch the client from a normal PowerShell window. Only the narrow UI helper may request permission.'
}
if (-not $SessionWindow) {
    $parentProcess = (Get-Process -Id $PID).Parent
    $OwnerProcessId = if ($env:CODEX_THREAD_ID -and $parentProcess.ProcessName -eq 'codex') { $parentProcess.Id } else { $PID }
}
if ($OpenSession) {
    # Leave the ordinary window available for a later ToDesk connection. A check
    # never requests permission, even if the previous session has already expired.
    $current = & $PSCommandPath -SessionStatus | ConvertFrom-Json
    if ($current.status -eq 'closed') {
        $arguments = '-NoLogo -NoProfile -NonInteractive -File "' + $PSCommandPath + '" -SessionWindow -OwnerProcessId ' + $OwnerProcessId + ' -SessionMinutes ' + $SessionMinutes
        $windowShell = Start-Process -FilePath (Join-Path $PSHOME 'pwsh.exe') -WindowStyle Hidden -ArgumentList $arguments -PassThru
        $watch = [Diagnostics.Stopwatch]::StartNew()
        do {
            Start-Sleep -Milliseconds 350
            $current = & $PSCommandPath -SessionStatus | ConvertFrom-Json
        } while ($current.status -eq 'closed' -and -not $windowShell.HasExited -and $watch.Elapsed.TotalSeconds -lt 12)
        if ($current.status -eq 'closed') { throw 'The local session window did not start. No Windows approval was requested.' }
    }
    $current | ConvertTo-Json -Compress
    return
}
$action = if ($SessionWindow) { 'window' } elseif ($SessionStatus) { 'status' } elseif ($CloseSession) { 'close' } else { 'test' }
# Compile locally for the installed Windows .NET Framework. No service or plugin installation.
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$tempDir = Join-Path ([IO.Path]::GetTempPath()) ('SkydiveTest-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($tempDir)
$exe = Join-Path $tempDir 'SkydiveTest.exe'
$oldConsoleEncoding = [Console]::OutputEncoding
$oldOutputEncoding = $OutputEncoding
try {
    $sources = @('SkydiveTest.cs','SkydiveWindows.cs','SkydiveBridge.cs','SkydiveSession.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    $messages = & $compiler /nologo /codepage:65001 /platform:x64 /target:exe /optimize+ "/out:$exe" "/r:$framework\WPF\UIAutomationClient.dll" "/r:$framework\WPF\UIAutomationTypes.dll" "/r:$framework\WPF\WindowsBase.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Management.dll $sources
    if ($LASTEXITCODE -ne 0) { throw ($messages -join [Environment]::NewLine) }
    $OutputEncoding = [Console]::OutputEncoding = $utf8
    $request = @{ action = $action; owner = $OwnerProcessId; minutes = $SessionMinutes; reconnect = $ReconnectSeconds; task = $Task; check = [bool]$Check; countdown = $CountdownSeconds; timeout = $TimeoutSeconds; quit = [bool]$Quit }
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
    for ($attempt = 0; $attempt -lt 12 -and [IO.File]::Exists($exe); $attempt++) {
        try { [IO.File]::Delete($exe) }
        catch [IO.IOException] { Start-Sleep -Milliseconds 150 }
        catch [UnauthorizedAccessException] { Start-Sleep -Milliseconds 150 }
    }
    if ([IO.Directory]::Exists($tempDir) -and [IO.Directory]::GetFileSystemEntries($tempDir).Length -eq 0) {
        [IO.Directory]::Delete($tempDir, $false)
    }
}
exit $exitCode
