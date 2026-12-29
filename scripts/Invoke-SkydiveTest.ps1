[CmdletBinding(DefaultParameterSetName = 'Text')]
param(
    [Parameter(Mandatory, Position = 0, ParameterSetName = 'Text')]
    [ValidateNotNullOrEmpty()][string]$Task,
    [Parameter(Mandatory, ParameterSetName = 'File')]
    [string]$TaskFile,
    [Parameter(Mandatory, ParameterSetName = 'Check')]
    [switch]$Check,
    [Parameter(ParameterSetName = 'Text')]
    [Parameter(ParameterSetName = 'File')]
    [switch]$Async,
    [Parameter(Mandatory, ParameterSetName = 'Status')]
    [ValidatePattern('^[a-fA-F0-9]{32}$')][string]$Status,
    [Parameter(Mandatory, ParameterSetName = 'Result')]
    [ValidatePattern('^[a-fA-F0-9]{32}$')][string]$Result,
    [Parameter(Mandatory, ParameterSetName = 'Wait')]
    [ValidatePattern('^[a-fA-F0-9]{32}$')][string]$Wait,
    [Parameter(Mandatory, ParameterSetName = 'Worker', DontShow)]
    [switch]$RunWorker,
    [ValidateSet('Window','Title','Auto')][string]$ReplyMode = 'Window',
    [ValidateSet('Text','Json')][string]$Format = 'Text',
    [ValidateNotNullOrEmpty()][string]$WindowTitle,
    [ValidateRange(1,2147483647)][int]$TargetPid,
    [ValidateNotNullOrEmpty()][string]$ExpectedText,
    [ValidateNotNullOrEmpty()][string]$ControlName,
    [ValidateSet('enabled','disabled','checked','unchecked','selected','unselected','expanded','collapsed','readonly','editable')]
    [string]$ControlState,
    [ValidateNotNullOrEmpty()][string]$LogPath,
    [ValidateNotNullOrEmpty()][string]$LogContains,
    [ValidateRange(1, 86400)][int]$TimeoutSeconds = 600,
    [ValidateRange(0,5)][int]$MaxRetries = 2,
    [ValidateRange(0,5)][int]$MaxContinues = 2,
    [ValidateRange(3, 30)][int]$CountdownSeconds = 6,
    [switch]$Quit,
    [string]$ReportPath
)
$ErrorActionPreference = 'Stop'
# The helper returns the full JSON report for failed and blocked tests as well.
$PSNativeCommandUseErrorActionPreference = $false
if ($env:OS -ne 'Windows_NT') { throw 'Skydive for Windows is required.' }
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$mode = $PSCmdlet.ParameterSetName
$lookup = $mode -in 'Status','Result','Wait'
if ($TaskFile) { $Task = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $TaskFile).Path, $utf8) }
if ($mode -in 'Text','File' -and [string]::IsNullOrWhiteSpace($Task)) { throw 'Provide a test target and steps.' }
if ($Task -and $Task.Contains([char]0)) { throw 'NUL is not valid in a test instruction.' }
if ($Format -eq 'Json' -and $PSBoundParameters.ContainsKey('ReplyMode') -and $ReplyMode -eq 'Window') {
    throw 'JSON requires task title replies. Use -ReplyMode Title.'
}
if ([bool]$ControlName -ne [bool]$ControlState) { throw 'Use -ControlName with -ControlState.' }
if ([bool]$LogPath -ne [bool]$LogContains) { throw 'Use -LogPath with -LogContains.' }
if (($TargetPid -or $ExpectedText -or $ControlName) -and !$WindowTitle) { throw 'Provide -WindowTitle for UI checks.' }
if ($WindowTitle -and !($ExpectedText -or $ControlName -or $LogPath)) { throw 'Provide a UI or log expectation.' }
$evidence = @{ targetPid = $TargetPid }
if ($WindowTitle) { $evidence.window = $WindowTitle }
if ($ExpectedText) { $evidence.expectedText = $ExpectedText }
if ($ControlName) { $evidence.control = $ControlName; $evidence.state = $ControlState.ToLowerInvariant() }
if ($LogPath) {
    $evidence.logPath = (Get-Item -LiteralPath $LogPath).FullName
    $evidence.logContains = $LogContains
}
if ($ReportPath -and $Async) { throw 'Save the completed report with -Result <runId> -ReportPath <file>.' }
if ($ReportPath) {
    $ReportPath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ReportPath)
    if (Test-Path -LiteralPath $ReportPath) { throw 'Choose a new report path. Existing reports are preserved.' }
    if (-not [IO.Directory]::Exists([IO.Path]::GetDirectoryName($ReportPath))) { throw 'Report folder does not exist.' }
}

if ($RunWorker) {
    [Console]::InputEncoding = $utf8
    $payload = [Console]::In.ReadToEnd()
} elseif ($lookup) {
    $payload = @{ runId = (Get-Variable -Name $mode -ValueOnly); lookup = $mode.ToLowerInvariant(); timeout = $TimeoutSeconds } | ConvertTo-Json -Compress
} else {
    $request = @{ task = $Task; check = [bool]$Check; countdown = $CountdownSeconds; timeout = $TimeoutSeconds; quit = [bool]$Quit
        evidence = $evidence; retries = $MaxRetries; continues = $MaxContinues
        replyMode = [cultureinfo]::InvariantCulture.TextInfo.ToTitleCase($ReplyMode.ToLowerInvariant()); json = $Format -eq 'Json' }
    if ($Async) { $request.runId = [guid]::NewGuid().ToString('N') }
    $payload = $request | ConvertTo-Json -Compress
}

if ($Async) {
    # Only the script path and mode are on the command line. The task travels over stdin.
    $psi = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME 'pwsh.exe'))
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardInput = $psi.RedirectStandardOutput = $psi.RedirectStandardError = $true
    $psi.StandardInputEncoding = $utf8
    foreach ($arg in '-NoLogo','-NoProfile','-NonInteractive','-File',$PSCommandPath,'-RunWorker') {
        $psi.ArgumentList.Add($arg)
    }
    $child = [Diagnostics.Process]::Start($psi)
    try {
        $child.StandardInput.Write($payload)
        $child.StandardInput.Close()
        $receipt = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "SkydiveTest\Runs\$($request.runId).bin"
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (!(Test-Path -LiteralPath $receipt) -and !$child.HasExited -and $clock.Elapsed.TotalSeconds -lt 15) {
            Start-Sleep -Milliseconds 100
        }
        $ready = Test-Path -LiteralPath $receipt
        $statusText = if ($ready) { 'queued' } else { 'unconfirmed' }
        @{ runId = $request.runId; status = $statusText } | ConvertTo-Json -Compress
        if (!$ready) { exit 1 }
    } finally { $child.Dispose() }
    exit 0
}

# Compile locally for the installed Windows .NET Framework. No service or plugin installation.
$tempDir = Join-Path ([IO.Path]::GetTempPath()) ('SkydiveTest-' + [guid]::NewGuid().ToString('N'))
$null = [IO.Directory]::CreateDirectory($tempDir)
$exe = Join-Path $tempDir 'SkydiveTest.exe'
$oldConsoleEncoding = [Console]::OutputEncoding
$oldOutputEncoding = $OutputEncoding
try {
    & (Join-Path $PSScriptRoot 'Build-SkydiveHelper.ps1') -OutputPath $exe
    $OutputEncoding = [Console]::OutputEncoding = $utf8
    $raw = $payload | & $exe
    $exitCode = $LASTEXITCODE
    if ($RunWorker) { exit $exitCode }
    if (-not $raw) { throw "SkydiveTest returned no report ($exitCode)." }
    $text = $raw -join [Environment]::NewLine
    $null = $text | ConvertFrom-Json -AsHashtable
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
