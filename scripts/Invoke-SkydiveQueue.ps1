#requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position=0)]
    [ValidateSet('status','submit','task_status','result','list','wait','cancel')]
    [string]$Operation,
    [hashtable]$Arguments=@{},
    [string]$SessionKey
)
$ErrorActionPreference='Stop'
$exe=Join-Path $env:LOCALAPPDATA 'Programs\SkydiveService\SkydiveService.exe'
if (!(Test-Path -LiteralPath $exe)){throw '尚未安装 Skydive Service。请运行发行包的 Install.ps1。'}
$payload=$Arguments.Clone()
if($SessionKey){$payload.sessionKey=$SessionKey}
$psi=[Diagnostics.ProcessStartInfo]::new($exe)
$psi.UseShellExecute=$false
$psi.CreateNoWindow=$true
$psi.RedirectStandardInput=$psi.RedirectStandardOutput=$psi.RedirectStandardError=$true
$utf=[Text.UTF8Encoding]::new($false)
$psi.StandardInputEncoding=$psi.StandardOutputEncoding=$psi.StandardErrorEncoding=$utf
$psi.ArgumentList.Add('--call')
$psi.ArgumentList.Add("skydive_$($Operation.ToLowerInvariant())")
$process=[Diagnostics.Process]::Start($psi)
try{
    $process.StandardInput.WriteLine(($payload|ConvertTo-Json -Depth 10 -Compress))
    $process.StandardInput.Close()
    $output=$process.StandardOutput.ReadToEndAsync()
    $errorText=$process.StandardError.ReadToEndAsync()
    $process.WaitForExit()
    if($process.ExitCode -ne 0){throw $errorText.Result.Trim()}
    $output.Result | ConvertFrom-Json -AsHashtable
}finally{$process.Dispose()}
