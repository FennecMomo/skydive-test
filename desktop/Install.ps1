#requires -Version 7.2
[CmdletBinding()]
param(
    [switch]$NoCodex,[switch]$NoStart,[switch]$NoShortcut,
    [string]$ResourceManagerServerIdentity,[string]$ResourceManagerItemId,
    [string]$ResourceName='Skydive Service'
)
$ErrorActionPreference='Stop'
if (!$IsWindows -or ![Environment]::Is64BitProcess) {throw '请在 Windows x64 的 PowerShell 7 中安装。'}
if ([Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){
    throw '请用普通权限安装，仅桌面助手在你点击授权后按需请求权限。'
}
if([bool]$ResourceManagerServerIdentity -ne [bool]$ResourceManagerItemId){throw '请同时指定服务器身份和软件资源编号。'}
$dest=Join-Path $env:LOCALAPPDATA 'Programs\SkydiveService'
$exe=Join-Path $dest 'SkydiveService.exe'
$updater=Join-Path $dest 'SkydiveService.Update.exe'
$homeDir=Join-Path $dest '.updates'
$codexHome=if ($env:CODEX_HOME){$env:CODEX_HOME}else{Join-Path $HOME '.codex'}
$skill=Join-Path $codexHome 'skills\skydive-test'
$cfg=Join-Path $codexHome 'config.toml'
$files=@('SkydiveService.exe','SkydiveTest.exe','SkydivePanel.exe','SkydivePrompt.exe','SkydiveService.Update.exe','Skydive.ico','release.json','release.sig')
foreach($file in $files){if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot $file) -PathType Leaf)){throw "请解压完整发布包，缺少 $file"}}
if ($dest -eq $PSScriptRoot){throw '请从另一个完整解压目录运行安装脚本。'}
$check=if(Test-Path -LiteralPath $updater){
    & $updater --verify-candidate $PSScriptRoot |Out-String
}else{
    & "$PSScriptRoot\SkydiveService.Update.exe" --verify-folder |Out-String
}
$manifest=Get-Content -LiteralPath "$PSScriptRoot\release.json" -Raw |ConvertFrom-Json
if($LASTEXITCODE -ne 0 -or $check.Trim() -ne $manifest.version){throw "签名或版本校验失败。$check"}
if(!$NoCodex){
    $null=Get-Command codex -ErrorAction Stop
    $existing=(& codex mcp list --json |ConvertFrom-Json)|Where-Object name -eq 'skydive'
    if($LASTEXITCODE -ne 0){throw '无法检查 Codex MCP 配置。'}
    if($existing -and ($existing.transport.command -ne $exe -or ($existing.transport.args -join ' ') -ne '--mcp')){
        throw '已有同名 MCP 指向其他程序，已保留原配置。'
    }
}
$null=[IO.Directory]::CreateDirectory($homeDir)
$backup=[IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('SkydiveInstall-'+[guid]::NewGuid().ToString('N')))).FullName
$changed=[System.Collections.Generic.List[object]]::new()
$swapId=[guid]::NewGuid().ToString('N')
$roster=Join-Path $homeDir "mapped-$swapId.json"
$gate=$null
$oldRunning=$false
$deployed=$false
function Install-ServiceFile([string]$src,[string]$to) {
    $null=[IO.Directory]::CreateDirectory((Split-Path $to -Parent))
    $exists=Test-Path -LiteralPath $to -PathType Leaf
    if($exists){
        if((Get-FileHash -LiteralPath $src).Hash -eq (Get-FileHash -LiteralPath $to).Hash){return}
        Copy-Item -LiteralPath $to -Destination (Join-Path $backup $changed.Count)
    }
    $aside="$to.swap-$swapId.old"
    $temp="$to.swap-$swapId.new"
    $changed.Add([pscustomobject]@{path=$to;previous=$aside;existed=$exists})
    try{
        [IO.File]::Copy($src,$temp,$false)
        if((Get-FileHash -LiteralPath $src).Hash -ne (Get-FileHash -LiteralPath $temp).Hash){throw "复制校验失败 $to"}
        if($exists){[IO.File]::Move($to,$aside)}
        [IO.File]::Move($temp,$to)
    }finally{if([IO.File]::Exists($temp)){[IO.File]::Delete($temp)}}
}
function Start-Installed {
    $null=Start-Process -FilePath $exe -ArgumentList '--background' -WindowStyle Hidden
    for($i=0;$i -lt 32;$i++){
        Start-Sleep -Milliseconds 200
        $reply=& $exe --status 2>$null |ConvertFrom-Json
        if($reply.service -eq 'online'){return $reply}
    }
    throw '无法确认服务已启动。'
}
try{
    $gate=[IO.File]::Open("$homeDir\swap.lock",[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $lease=[IO.File]::Open("$homeDir\agent.lock",[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $lease.Dispose()
    if(Test-Path -LiteralPath $exe){
        if(Test-Path -LiteralPath $updater){
            $state=& $exe --update-prepare | ConvertFrom-Json
            if(!$state -or $state.busy){throw '请先关闭管理窗口，等任务及授权结束后再安装。'}
            if(!$state.offline){$null=& $exe --update-stop |ConvertFrom-Json;$oldRunning=$true}
        }else{
            $state=& $exe --status 2>$null | ConvertFrom-Json
            if($state){
                if($state.running -or $state.waiting -or $state.session -ne 'closed'){throw '请先处理队列并结束当前授权，再更新服务。'}
                $null=& $exe --exit|ConvertFrom-Json
                $oldRunning=$true
            }
        }
        if($oldRunning){
            Wait-Process -Id $state.pid -Timeout 8 -ErrorAction SilentlyContinue
            if(Get-Process -Id $state.pid -ErrorAction Ignore){throw '服务还在运行，本次未替换文件。'}
        }
    }
    $peers=@(foreach($p in Get-Process -Name SkydiveService -ErrorAction Ignore){
        if($p.Path -eq $exe -and !$p.HasExited){@{pid=$p.Id;birth=$p.StartTime.ToFileTimeUtc();server=$false}}
    })
    if($peers.Count){@{peers=$peers}|ConvertTo-Json -Depth 5 -Compress|Set-Content -LiteralPath $roster -Encoding utf8}
    foreach($file in $files){Install-ServiceFile (Join-Path $PSScriptRoot $file) (Join-Path $dest $file)}
    if(!$NoCodex){
        foreach($f in $manifest.files | Where-Object {$_.path -match '^(agents/|scripts/|SKILL\.md$)'}){
            Install-ServiceFile (Join-Path $PSScriptRoot $f.path) (Join-Path $skill $f.path)
        }
        [IO.File]::WriteAllText("$backup\skill.path",$skill)
        Install-ServiceFile "$backup\skill.path" "$homeDir\skill.path"
        if(!$existing){
            if(Test-Path -LiteralPath $cfg){Copy-Item -LiteralPath $cfg -Destination (Join-Path $backup 'config.toml')}
            & codex mcp add skydive -- $exe --mcp
            if($LASTEXITCODE -ne 0){throw '注册 Codex MCP 失败。'}
        }
    }
    $ok=& $updater --init | ConvertFrom-Json
    if(!$ok.success){throw "更新组件初始化失败。$($ok.error)"}
    $deployed=$true
    $gate.Dispose()
    if(!$NoShortcut){
        $shortcut=Join-Path ([Environment]::GetFolderPath('Programs')) 'Skydive Service.lnk'
        $link=(New-Object -ComObject WScript.Shell).CreateShortcut($shortcut)
        $link.TargetPath=$exe;$link.Arguments='--open';$link.WorkingDirectory=$dest;$link.IconLocation=(Join-Path $dest 'Skydive.ico');$link.Save()
    }
    if($ResourceManagerServerIdentity){
        $reply=@{command='save';source='rm';policy='automatic';serverIdentity=$ResourceManagerServerIdentity;itemId=$ResourceManagerItemId;resourceName=$ResourceName}|ConvertTo-Json -Compress|& $updater --manage|ConvertFrom-Json
        if(!$reply.success){throw "已安装，ResourceManager 登记未完成。$($reply.error)"}
    }
    if(!$NoStart){Start-Installed}
    Write-Host "已安装 Skydive Service $($manifest.version)  $exe"
} catch {
    if(!$deployed){
        for($i=$changed.Count-1;$i -ge 0;$i--){
            $row=$changed[$i]
            if([IO.File]::Exists($row.previous)){[IO.File]::Move($row.previous,$row.path,$true)}
            elseif(!$row.existed -and [IO.File]::Exists($row.path)){[IO.File]::Delete($row.path)}
        }
        if($gate){$gate.Dispose()}
        if($oldRunning){$null=Start-Installed}
    }
    throw
} finally {
    if($gate){$gate.Dispose()}
    if($deployed){
        foreach($row in $changed){
            if([IO.File]::Exists($row.previous)){
                try{[IO.File]::Delete($row.previous)}catch [IO.IOException],[UnauthorizedAccessException]{
                    Write-Verbose "旧进程仍在引用 $($row.previous)"
                }
            }
        }
    }
    if([IO.File]::Exists("$backup\skill.path")){[IO.File]::Delete("$backup\skill.path")}
    if((Get-ChildItem -LiteralPath $backup -Force).Count) {
        $changed |ConvertTo-Json|Set-Content -LiteralPath "$backup\files.json" -Encoding utf8
        Write-Host "更新前的文件保存在 $backup"
    }else{[IO.Directory]::Delete($backup,$false)}
}
