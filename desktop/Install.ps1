#requires -Version 7.2
[CmdletBinding()]
param([switch]$NoCodex,[switch]$NoStart)
$ErrorActionPreference='Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) {throw '请在 Windows x64 的 PowerShell 7 中安装。'}
if ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
    throw '请用普通权限安装，仅桌面助手在你点击授权后按需请求权限。'
}
$dest=Join-Path $env:LOCALAPPDATA 'Programs\SkydiveService'
$exe=Join-Path $dest 'SkydiveService.exe'
$codexHome=if ($env:CODEX_HOME){$env:CODEX_HOME}else{Join-Path $HOME '.codex'}
$skill=Join-Path $codexHome 'skills\skydive-test'
$cfg=Join-Path $codexHome 'config.toml'
$files=@('SkydiveService.exe','SkydiveTest.exe','SkydivePanel.exe','SkydivePrompt.exe','Skydive.ico')
foreach ($file in $files){if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot $file) -PathType Leaf)){throw "请先解压完整的发布包，缺少 $file"}}
if (!$NoCodex) {
    $null=Get-Command codex -ErrorAction Stop
    $existing=(& codex mcp list --json|ConvertFrom-Json)|Where-Object name -eq 'skydive'
    if ($LASTEXITCODE -ne 0){throw '无法检查 Codex MCP 配置。'}
    if ($existing -and ($existing.transport.command -ne $exe -or ($existing.transport.args -join ' ') -ne '--mcp')){
        throw '已有同名 MCP 指向其他程序，已保留原配置。'
    }
}
if ((Test-Path -LiteralPath $exe) -and (Get-Process SkydiveService -ErrorAction Ignore | Where-Object Path -eq $exe)){
    $state=& $exe --status |ConvertFrom-Json
    if (!$state -or $state.running -or $state.waiting -or $state.session -ne 'closed') {throw '请先处理队列并结束当前授权，再更新服务。'}
    $null=& $exe --exit |ConvertFrom-Json
    $null=Wait-Process -Id $state.pid -Timeout 6 -ErrorAction SilentlyContinue
}
$backup=Join-Path ([IO.Path]::GetTempPath()) ('SkydiveInstall-'+[guid]::NewGuid().ToString('N'))
$null=[IO.Directory]::CreateDirectory($backup)
$changed=[System.Collections.Generic.List[string]]::new()
function Install-ServiceFile([string]$src,[string]$to) {
    $null=[IO.Directory]::CreateDirectory((Split-Path $to -Parent))
    if(Test-Path -LiteralPath $to){
        if((Get-FileHash -LiteralPath $src).Hash -eq (Get-FileHash -LiteralPath $to).Hash){return}
        Copy-Item -LiteralPath $to -Destination (Join-Path $backup $changed.Count)
    }
    $changed.Add($to)
    Copy-Item -LiteralPath $src -Destination $to -Force
    if((Get-FileHash -LiteralPath $src).Hash -ne (Get-FileHash -LiteralPath $to).Hash){throw "文件校验失败 $to"}
}
try{
    foreach($file in $files){Install-ServiceFile (Join-Path $PSScriptRoot $file) (Join-Path $dest $file)}
    if (!$NoCodex) {
        foreach($dir in 'agents','scripts'){
            foreach($file in Get-ChildItem (Join-Path $PSScriptRoot $dir) -File){Install-ServiceFile $file.FullName (Join-Path $skill "$dir\$($file.Name)")}
        }
        Install-ServiceFile (Join-Path $PSScriptRoot 'SKILL.md') (Join-Path $skill 'SKILL.md')
        if(!$existing){
            if(Test-Path -LiteralPath $cfg){Copy-Item -LiteralPath $cfg -Destination (Join-Path $backup 'config.toml')}
            & codex mcp add skydive -- $exe --mcp
            if($LASTEXITCODE -ne 0){throw '注册 Codex MCP 失败。'}
        }
    }
    $shortcut=Join-Path ([Environment]::GetFolderPath('Programs')) 'Skydive Service.lnk'
    $link=(New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
    $link.TargetPath=$exe;$link.Arguments='--open';$link.WorkingDirectory=$dest;$link.IconLocation=(Join-Path $dest 'Skydive.ico');$link.Save()
    if(!$NoStart){
        $null=Start-Process -FilePath $exe -ArgumentList '--background' -WindowStyle Hidden
        Start-Sleep -Milliseconds 900
        $state=& $exe --status |ConvertFrom-Json
        if($state.service -ne 'online'){throw '无法确认服务已启动。'}
        $state
    }
    Write-Host "已安装 $exe"
    if((Get-ChildItem -LiteralPath $backup -Force).Count) {Write-Host "更新前的文件保存在 $backup"; $changed|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $backup 'files.json') -Encoding utf8}
    else{[IO.Directory]::Delete($backup,$false)}
}catch{
    Write-Warning "安装未完成。备份目录 $backup"
    $changed|ConvertTo-Json|Set-Content -LiteralPath (Join-Path $backup 'files.json') -Encoding utf8
    throw
}
