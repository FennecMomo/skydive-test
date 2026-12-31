# Skydive Service

**同一台 Windows 电脑上的多个 Agent 共用一个桌面测试队列。** 服务在用户登录桌面常驻。Codex 或其他 MCP 客户端提交任务后立即获得编号，随后可查询、等待和领取结果。服务按队列顺序串行操作 Skydive。管理窗口提供任务详情、排序、取消、执行历史、授权和设置。

**0.5.2** 普通弹窗沿用管理窗口样式。可选的 GPT 桌宠使用 40 张透明原画展示白龙娘的登场、轻拍、眨眼和两种退场。主程序、托盘及 `--version` 显示版本，支持 GitHub Releases 和 ResourceManager 软件更新中心。保留三种投送方式、共享授权和程序内回传。查询授权使用 `skydive_status`，查询任务使用外层 `taskId`。

## 安装和启动

适用于 Windows x64、PowerShell 7 和已完成[官方 Skydive 设置](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows)的交互式桌面。使用 Skydive 会消耗账号用量。管理服务和 MCP 以普通用户身份运行，无需安装系统服务。

1. 完整解压 `SkydiveService.Update-0.5.2.0-win-x64.zip`，在解压目录用普通权限 PowerShell 7 运行 `./Install.ps1`。从旧版升级时先等队列和授权结束并关闭管理窗口。只想看动画可以直接双击 `SkydivePrompt.exe`。
2. 安装位置为 `%LOCALAPPDATA%\Programs\SkydiveService`。安装器注册 Codex 的 `skydive` MCP 和全局 `skydive-test` 技能，添加开始菜单入口，默认启动托盘。使用 `-NoCodex` 可跳过 Codex 配置，`-NoStart` 暂不启动。登录自启动需自行在设置中开启。
3. 用开始菜单 **Skydive Service** 或双击 `SkydiveService.exe` 打开管理窗口。关闭管理窗口不结束服务。托盘支持暂停、恢复和退出。暂停只阻止新任务开始，执行中的任务请单独取消。
4. 新开 Codex 对话，使用 `$skydive-test`。其他 MCP 客户端可将服务器配置为 `SkydiveService.exe --mcp`，使用标准输入输出通信。

### 版本与自动更新

点击左侧 **版本更新** 查看安装版本、上次检查、下载进度和错误信息。可选择自动安装、下载后提醒、仅提醒或暂停。手动检查只查询版本，发现新版后可下载并选择安装并重开。安装前会校验发布签名、清单、版本和包内文件。自动安装等待队列、授权和管理窗口空闲，保留当前用户的队列数据库和配置。调度核心相同的版本热切换组件，核心有变化时会自动重启调度进程，已有 MCP 连接后续请求会重新连接。

- 默认由服务检查 [GitHub Releases](https://github.com/FennecMomo/skydive-test/releases)，启动后按需检查，正常间隔 6 小时。只有推送 Git 提交不会产生发行版。
- 选择 **ResourceManager** 时，填写软件所在的服务器身份、软件资源编号和准确的资源名称。使用“软件”分类的 ZIP 资源，Git 项目、旧 Skill 和本机服务器绑定号不能替代它。ResourceManager 1.19.0 及以上可管理更新。登记成功后停止独立的 GitHub 定时检查，ResourceManager 暂时离线时仍保留原托管。可在安装时给 `Install.ps1` 传 `-ResourceManagerServerIdentity` 和 `-ResourceManagerItemId`，名称默认 `Skydive Service`。

发布和回退细节见[版本更新说明](docs/版本更新.md)。

### 管理授权

普通权限可以读取官方浮窗时直接使用。若任务停在“等待授权”，在主程序左下角 **测试授权** 页选择本次时长，点击 **授权测试助手**，本人核对 Windows 提示中的 `SkydiveTest.exe`。托盘和 `--authorize` 只打开该页，不直接申请 UAC。授权由后台持有，同一 Windows 用户的多个 Agent 可共用。关闭主窗口或单个对话不会结束授权。高权限助手只操作官方浮窗，不接收脚本命令或日志路径。

默认授权 240 分钟，可设 5–480 分钟。主程序与托盘菜单会显示剩余时间。任务结束后可在 **管理授权** 页主动结束。锁屏、注销、到期、助手或服务退出也会结束授权。升级时先等队列清空、授权结束，再运行安装器。

当前服务运行期间，授权页显示最近一次授权提示及时间。`skydive_status` 中对应字段是 `authorizationMessage` 和 `authorizationMessageAt`（Unix 毫秒）。执行器意外断开时会标明进程编号。如果有正在运行的任务，服务暂停调度，保留原记录并等待人工核对，不会自动重发或重新提权。

### 选择指令投送方式

打开 **设置 → 指令投送**，选好方式后点击 **保存设置**。没有投送偏好时默认弹窗询问，保留明确保存的模式。默认勾选“显示 GPT 桌宠并转述操作消息”。设置在下一项任务开始时生效。

| 方式 | 何时投送 |
| --- | --- |
| 弹窗请求允许（`Ask`） | 未勾选桌宠时弹出普通确认框。勾选后白龙娘从当前屏幕工作区右下角爬出，拍两下屏幕，问“可以借我用一下电脑吗？”。只有点击“允许”才会继续。选择“不允许”、关闭或 120 秒未答复，都会取消本条任务。 |
| 倒计时提示（`Countdown`） | 默认连续空闲 6 秒，范围 1–120 秒。可选 3、6、10、30 秒。键鼠输入会重新计时，可点“取消本次测试”。 |
| 鼠标空闲时插入（`Idle`） | 静默等待连续空闲，默认 6 秒，范围 1–600 秒。键盘或鼠标操作都会重新计时。超过设定时间加 180 秒仍未空闲时，取消本次投送。 |

**预览投送提示** 可查看当前选择。解压目录中运行 `./SkydivePrompt.exe --preview` 可在允许后观看示例消息，用 `--plain-preview` 查看普通弹窗。预览不创建任务、不授予权限。关闭 Windows 动画时直接显示气泡，并短暂禁用按钮以防误触。

启用桌宠时，允许后保留原窗口，隐藏按钮并让鼠标穿透。倒计时或空闲模式在通过投送检查后才显示桌宠。助手在任务提示词里请求 Skydive 用“【播报】”开头简述进度，不要求额外操作。仅尝试转述官方浮窗通过 UI Automation 暴露的可见播报及工作标题，不隐藏官方提示，不读取加密历史。消息可能缺失或延迟。收不到播报时显示“服务状态”。气泡文字只作显示，不写入报告或充当完成依据。任务结束时再退场。关闭桌宠选项同时取消额外播报提示词。

操作消息可使用 `【播报】[思考]我在核对读数。`。桌宠识别专注、思考、疑惑、发现、开心、受阻和等待，隐藏标签，只显示正文。未标注时使用本地关键词判断，优先检查失败、否定和疑问。待机时持续轻微呼吸、偏头、眨眼和抬翼。新播报到达时从当前姿势经中间帧接入新动作。关闭 Windows 动画时保留静态显示。动作只影响显示，不决定任务结果。允许后预览会自动展示六个带有示例播报的表情。

“允许”只对本条指令有效，Windows 授权由主程序单独管理。**官方 Skydive 执行任务时仍与用户共享当前桌面。** 可以暂停调度以免下一条任务启动。

### 自动唤起和引导

轮到任务后，优先复用可见浮窗。进程未启动或浮窗隐藏时，先用 `codex://skydive` 唤起，打不开时再尝试 Windows 应用包的 Skydive 入口。仅在投送前尝试启动，绝不因此重发任务。只读探测不会启动 Skydive 或推进引导。

助手仅在确认官方进程和页面后调用已识别的介绍、下一步或跳过按钮。遇到登录、屏幕权限、快捷键选择、购买或未知页面时会停下。若返回 `setup_required`，请本人完成相应步骤，核对是否已投送，再恢复调度。结果中的 `launchMethod` 和 `guideSteps` 可用于核对启动路径与导航次数。

服务使用 Windows UI Automation 写入并回读指令。有可用的输入框和发送按钮时可在后台调用。其他情况下可能需要切换焦点，依次尝试可用的发送按钮、定向回车或经过焦点检查的前台按键。若发送前发生输入或焦点改变，会等待稳定。仅在未写入或已核对草稿恢复原文，且尚未尝试发送时，允许再准备一次。一旦尝试发送就不会重发。

普通收尾只调用可用的关闭按钮。如果浮窗已空闲且必须悬停才能显示按钮，服务会保留浮窗并记录 `cleanup=idle_visible`，后续任务可以继续。遇到未处理草稿或无法确认收尾时保留现场。

### 结果怎样进入正确的会话

- `Service` 适合长报告。服务按当前任务接收，投送时不显示回传窗。等操作完成后，Skydive 通过临时快捷键 **Ctrl+Alt+Shift+F9** 打开主程序的“任务回传”页，核对 8 位编号，填写实际结果并选择通过、失败或受阻。若组合键已占用，指令会改为从开始菜单打开 Skydive Service，再点“任务回传”。只在本次任务期间尝试注册快捷键，不安装键盘钩子。
- 回传页自动绑定当前运行记录，用户不用选择会话。管理窗口不提供任意会话写入。服务核对完整任务编号、执行状态和接收确认，拒绝空报告、重复提交及过期任务。断线进入被动等待时，仍能在原任务时限内回传。关闭主程序后可重新打开，未提交的编辑内容不会落盘。
- `Title` 适合短文本和 JSON，服务从官方本地任务记录只读取回带本次标记的结果，无需打开管理页面。`Auto` 有可读任务库时用标题，否则用程序内回传。服务收到旧版 `Window` 参数时，按 `Service` 处理。独立脚本的 `Window` 模式仍保留兼容窗口。

## MCP 工具

| 工具 | 主要行为 |
|---|---|
| `skydive_status` | 查看服务、授权、暂停和排队数量。传 `refresh=true` 可只读探测 Skydive，传 `newSession=true` 可领取独立会话令牌 |
| `skydive_submit` | 传 `task`、`requestId`、可选 `project`，立即返回 `taskId`、`queuePosition` 和 `tasksAhead` |
| `skydive_task_status` | 按 `taskId` 查询进度、阶段及 `revision` |
| `skydive_wait` | 按任务等待结果；传 `revision` 时有变化即返回。默认 30 秒，最长 120 秒，查询超时不取消任务 |
| `skydive_result` | 查看原任务和 `result`，包括原始报告、JSON、独立验证、重试次数和收尾状态 |
| `skydive_cancel` | 取消等待任务或请求停止正在执行的任务。无法撤销已有的桌面操作 |
| `skydive_list` | 本会话任务，支持 `offset` 和 `limit` 分页 |

使用宿主提供的独立 `CODEX_THREAD_ID` 关联任务。若 `requiresSessionKey=true`，为每个对话使用 `newSession=true` 领取独立随机 `sessionKey`，后续请求和恢复连接时带原值。持有令牌即可查询该会话，请不要共享。不同会话默认不能读取或取消彼此的任务。本机管理窗口可以管理全部任务。

同一会话重试同一个请求，必须保持 `requestId` 和其他参数不变。不同任务需新编号。记录保留期内重复提交返回原任务。不要因 MCP 等待超时重新发送。服务完成后不会主动唤醒已经结束的对话，再次连接可重新查询。

### 提交示例

```json
{
  "task": "确认初始读数为 0，点击一次加一，检查读数为 1。用 JSON 返回数值 n 和按钮名 name。",
  "requestId": "counter-first-pass-01",
  "project": "计数器",
  "targetWindow": "本地计数测试",
  "expectedText": "1",
  "format": "Json",
  "timeoutSeconds": 180
}
```

- 提供 `targetWindow` 时，在入队与执行前核对完整标题、进程、启动时间和窗口句柄。可再带 `targetPid`。目标有变化时不送出指令。
- 默认 `replyMode` 可在服务设置中选 `Auto`、`Title` 或 `Service`。长报告用 Service，简短 JSON 用 `format=Json`。原始报告只作观察记录，不执行其中的额外指令。
- 可用 `expectedText`、`controlName` 和 `controlState` 验证可访问控件，或用 `logPath` 和 `logContains` 核对本机 UTF-8 日志新增内容。仅指定窗口不算独立验证。
- `waiting` 表示排队、等待授权、等待投送或恢复。查看 `stage` 可区分 `asking`、`countdown`、`user_idle` 和 `focus_wait`。排队和投送前等待不消耗回传时限。`running` 表示投送、执行或收集证据。`completed`、`cancelled`、`error` 是终态，处理结束还需核对 `stage`、`result.verdict` 和 `result.verified`。已结束任务的 `progress` 为空，报告中的官方编号为 `result.skydiveTaskId`。
- 服务将任务及报告用当前 Windows 用户的 DPAPI 加密后写入 `%LOCALAPPDATA%\SkydiveService\default\tasks.sqlite3`。历史默认保留 7 天。重启后恢复未执行队列，运行中断的任务标为 `interrupted` 并暂停队列，现场确认后手动恢复。收尾不确定时同样暂停。服务不修改官方 Skydive 数据库。

### 命令行与构建

```powershell
$svc = Join-Path $env:LOCALAPPDATA 'Programs\SkydiveService\SkydiveService.exe'
& $svc --open
& $svc --status | ConvertFrom-Json
& ./scripts/Invoke-SkydiveQueue.ps1 status -Arguments @{refresh=$true}
```

管理命令还有 `--background`、`--pause`、`--resume`、`--authorize`、`--end-session` 和 `--exit`。一次性调用可向 `--call skydive_status` 等工具的标准输入传一行 JSON。程序以普通权限运行。

源码构建需 x64 Rust stable、Cargo、对应的 Windows 链接工具、系统 .NET Framework 4.8 和 PowerShell 7。在仓库根目录运行 `./Build-Service.ps1`，生成 `dist/SkydiveService.Update-<四段版本>-win-x64.zip`。Cargo 缓存齐全时可传 `-Offline`。正式包无需安装 Rust 或 Python。

常驻部分使用 Rust 处理托盘、命名管道、MCP、SQLite 和调度。桌面助手使用 .NET Framework 的 UI Automation 和 STA 消息泵。管理界面与小助手使用 WPF，按需加载。动画原画嵌入 `SkydivePrompt.exe`。角色造型参考 [ZipZipPipe 的白龙娘设定](https://xn--pssy23gqgbz2d718b.com/works/gpt202610170004.html)，序列帧为项目单独生成。执行器没有任务和授权时空闲 90 秒退出。服务的长报告写入主程序，兼容脚本保留 WinForms 回传窗口。管理界面视觉参考 [Arke](https://github.com/Koimsurai/Arke)。

在 `service` 下用 `cargo test --locked` 和 `cargo build --locked` 验证与构建调试版。然后从仓库根目录运行 `python tests/service_smoke.py`，以三个独立 MCP 客户端和模拟助手检查排队及恢复。测试不接管桌面。

## 独立脚本兼容入口

下文是原有 PowerShell 脚本用法。它有独立的会话和记录，不参加服务队列。仅在未使用服务或明确选择独立模式时使用，不要重复提交同一任务。详见[独立脚本指引](docs/独立脚本.md)。

**让 Codex 把一条测试指令交给 Skydive，实际操作 Windows 软件，把观察结果带回当前对话。**

> 用 `$skydive-test` 测试已打开的购物车。把笔记本数量加到 3，移除签字笔，再点重新计算。每一步都核对合计，标出第一个错误。

在一次本地演示中，签字笔已经从列表消失，合计却还包含它的价格。Skydive 在点击“重新计算”之前就记录了这笔 **¥7.60** 的差额。

| 操作 | 预期合计 | 界面合计 | 结论 |
|---|---:|---:|---|
| 初始状态 | ¥20.10 | ¥20.10 | 通过 |
| 笔记本增加到 2 本 | ¥32.60 | ¥32.60 | 通过 |
| 笔记本增加到 3 本 | ¥45.10 | ¥45.10 | 通过 |
| 移除 2 支签字笔 | ¥37.50 | **¥45.10** | **失败** |
| 重新计算 | ¥37.50 | ¥37.50 | 恢复正常 |

这是一个预置缺陷的本地测试用例。报告中的五个金额和最终随机核对码均与程序日志一致。示例购物车不随技能安装。

### 独立模式安装

适用于 Windows x64、PowerShell 7 和带有 .NET Framework 4.x 编译器的交互式桌面。先在 ChatGPT 桌面应用里完成 [Skydive 设置](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows)，确认可以用键盘发送任务。

在普通权限的 PowerShell 7 中使用 Git 安装到当前用户的全局技能目录。

```powershell
$base = if ($env:CODEX_HOME) { $env:CODEX_HOME } else { Join-Path $HOME '.codex' }
$skill = Join-Path $base 'skills\skydive-test'
git clone https://github.com/FennecMomo/skydive-test.git "$skill"
& (Join-Path $skill 'scripts\Invoke-SkydiveTest.ps1') -Check
```

如果目录已存在，先核对已有内容。也可以下载仓库 ZIP，将包含 `SKILL.md` 的目录命名为 `skydive-test`，放到同一位置。打开新的 Codex 对话，输入 `$skydive-test` 即可使用。

## 测试时会发生什么

1. **置顶提醒**。屏幕中央默认倒计时 6 秒。移动鼠标或按键会重新计时，也可以点击取消。
2. **发送指令**。脚本唤起 Skydive，核对进程、窗口和输入框，写入并回读指令。优先调用同一面板的 UI Automation 发送按钮，没有可用按钮时尝试向已核实的焦点窗口定向发送回车。不能定位子窗口时仍需通过前台检查才会使用模拟按键。选择一种方式后不会再用另一种方式重发。
3. **实际操作**。Skydive 会看到当前屏幕，并使用鼠标和键盘。请提前收好敏感窗口，尽量使用模拟数据，避免并行操作桌面。
4. **回传与收尾**。默认在本次编号对应的窗口填写详细报告，也可以把短结果写入任务标题。助手收到报告后尝试收起浮窗，保留后台。遇到其他任务、草稿或未解决的提示时保留现场。

## 何时需要授权

先运行 `-Check`。返回 `ready` 时可以直接发送任务。若返回 `needs_authorization`，请在同一个 PowerShell 窗口运行以下命令。

```powershell
$run = Join-Path $skill 'scripts\Invoke-SkydiveTest.ps1'
& $run -OpenSession
```

打开「Skydive 测试会话」后，只有你点击「授权测试助手」才会弹出 Windows 权限提示。请核对程序名为 `SkydiveTest.exe` 后亲自确认。可以提前查看[会话代码](scripts/SkydiveSession.cs)和[浮窗操作代码](scripts/SkydiveBridge.cs)。PowerShell 和被测软件保持原有权限。

用 `& $run -SessionStatus` 查看状态。显示 `authorized` 后再运行 `& $run -Check`，确认控件可用。读取任务库和状态本身不需要管理员授权。部分 Windows 环境中，普通进程能找到 Skydive 窗口，但看不到输入框；这种情况下自动填写任务需要单独授权助手。

**同一段授权可以连续测试。** 单次测试完成、失败、断线或取消，都不需要关闭授权。已授权窗口右上角 × 只会最小化。只有需要结束授权时才点“结束授权”或运行 `& $run -CloseSession`。锁屏、注销、到期或所属进程退出也会结束授权。默认有效期 240 分钟，从授权成功开始计算。结束后可用 `-SessionStatus` 查看上次记录的原因，诊断文件仅含状态代码，不能恢复任何权限。

授权限当前 Windows 用户、登录桌面和原 Codex 会话。手工使用时保留原 PowerShell 窗口。每次任务仍有置顶倒计时；移动鼠标或按键会重新计时。`-Async` 也会在同一桌面操作。另见[同机独立桌面备选方案](docs/同机独立桌面方案.md)，本版未安装或启用虚拟机。

## 命令行

```powershell
$run = Join-Path $skill 'scripts\Invoke-SkydiveTest.ps1'
& $run -Check
& $run -Task '在已打开的本地计数器中点击两次加一，记录每次读数，预期为 1 和 2。'
```

| 参数 | 用途 |
|---|---|
| `-Check` | 查询窗口状态，不发送任务、不启动共享、不请求授权 |
| `-OpenSession`、`-SessionStatus`、`-CloseSession` | 分别用于打开、查询或结束本次测试会话 |
| `-SessionMinutes` | 配合 `-OpenSession` 设置授权有效期，默认 240 分钟，可选 5–480 分钟 |
| `-Task` 或 `-TaskFile` | 传入文字或 UTF-8 文本文件，二选一 |
| `-ReplyMode Window` | 默认方式，使用单独回传窗口，适合多步骤长报告 |
| `-ReplyMode Title` | 仅用本机任务标题回传短结果，无法读库时不发送 |
| `-ReplyMode Auto` | 发送前能读库就用标题，否则用窗口。选定后不切换 |
| `-Format Json` | 使用标题，要求通过时返回单行 JSON 对象或数组。失败、受阻可用短文字 |
| `-MaxRetries` / `-MaxContinues` | 本次连接重试和额度提醒继续的独立上限，各默认 2，范围 0–5，0 表示关闭该项 |
| `-WindowTitle` / `-TargetPid` | 按完整标题和可选进程号绑定唯一可见窗口，配合下列检查 |
| `-ExpectedText` | 核对该窗口可见控件的名称或值是否与期望文本完全一致 |
| `-ControlName` / `-ControlState` | 按可访问名称核对唯一控件的状态 |
| `-LogPath` / `-LogContains` | 在指定的已有 UTF-8 日志中只检查本次新追加的内容 |
| `-Async` | 启动后台助手，返回本机 `runId`。Skydive 仍使用当前交互桌面 |
| `-Status` / `-Result` / `-Wait` | 用异步任务的 `runId` 查看状态、读取报告或等待结束 |
| `-CountdownSeconds` | 置顶提醒时长，默认 6 秒，可选 1–120 秒 |
| `-TimeoutSeconds` | 自允许提交起计算的总回传等待时长，默认 600 秒；配合 `-Wait` 只限制该次查询 |
| `-ReconnectSeconds` | 主动重新识别 Skydive 浮窗的时限，默认 60 秒，可选 1–600 秒，不缩短已发送任务的回传期限 |
| `-ReportPath` | 另存为新 JSON 文件，保留已有文件 |
| `-Quit` | 正常回传后彻底退出 Skydive。下次启动可能再次出现设置向导 |

### 手动重连后继续回传

窗口模式会先创建本次的“测试回传 XXXXX”，再唤起 Skydive。若自动唤起失败，可以手动打开 Skydive；启动等待使用 `-ReconnectSeconds` 和 `-TimeoutSeconds` 中较长的一项。等待期间发现手动输入时，提交前会再次提醒。尚未发送时回传按钮不可用。已有其他任务、用户草稿、必须完成设置或未获得必要授权时会明确停止。

允许提交后，原窗口和已填文字会保留到收到报告、主动关闭回传窗口、授权会话结束或等待超时。遇到连接错误、指令退回草稿、助手断开或重试用完时，手动重连后仍可在同一个窗口回传。**不要重新下发可能已执行的指令。** 原任务能否继续执行仍由 Skydive 决定。

使用异步任务的 `-Status <runId>`，或在授权会话中使用 `-SessionStatus`。查看 `replyWindow` 确认编号，`phase=waiting_launch` 表示等待浮窗启动，`phase=waiting_reconnect` 表示已转为被动等待。此时不会再按发送、操作新进程或自动关闭重连后的浮窗。`lateReport=true` 表示已接到延迟回传。`cleanup=preserved` 表示保留了现场，即使有报告也可能返回非零退出码，需读取 JSON。

### 短结果与异步查询

以下示例假定已有测试计数器，初值为 0，读数由可访问控件显示。

```powershell
$job = & $run -Task '只点击一次加一，核对读数为 1。用 JSON 返回数值 n 和按钮名 name。' `
    -WindowTitle '本地计数测试' -ExpectedText '1' -Format Json -Async | ConvertFrom-Json
& $run -Status $job.runId
& $run -Wait $job.runId -TimeoutSeconds 90
& $run -Result $job.runId
```

`queued` 只表示后台助手已创建本地记录。等待超时 `wait_timeout` 不会取消后台任务，继续查询同一个编号即可。需要另存报告时，在任务完成后给 `-Result` 加 `-ReportPath`。查询不会重新发送、点击提示或接管桌面。若后台助手意外结束，查询会尝试补取已匹配的标题，不能还原未写入的窗口报告、独立验证或清理动作。

标题通道依赖当前 Windows 客户端的内部存储格式。助手用系统自带的 `winsqlite3.dll` 只读查询用户目录下 `.codex/skydive/tasks` 中的任务库。它记录各库发送前的最大编号，用完整指令的摘要、随机标记和提交编号核对新增记录。不读取其他任务的回答来补缺。标记截断、记录冲突、任务暂停或 JSON 格式错误都不能通过。标题可能留在 Skydive 历史记录里，请只返回简短、非敏感内容。长报告沿用窗口模式。

异步任务的查询记录用 Windows 当前用户的数据保护功能加密，保存在 `%LOCALAPPDATA%\SkydiveTest\Runs`。记录包含报告及匹配凭据，不另外保存原指令或整份日志。启动新异步任务时清理超过 7 天的记录。显式指定的 `-ReportPath` 输出普通 JSON，请自行选择保存位置。

### Retry 和额度提醒

既有草稿、已有提示和其他任务会阻止接管。发送后仅对本次官方浮窗中匹配的连接错误与 Retry、额度暂停与 Continue 或 Resume 执行有限恢复。每次点击前复查按钮、进程和输入活动。同一未消失的提示只调用一次，不再次输入任务。额度已耗尽、购买、升级、权限确认和不明按钮留给用户。重试与继续会消耗正常的账号用量，仍受本次超时限制。

查看 `retryCount`、`continueCount`、`lastNotice`、`recoveryStop` 判断是否尝试过恢复。最后一次提示可能已经解除，以最终状态和实际报告为准。若业务操作不适合自动恢复，可传 `-MaxRetries 0 -MaxContinues 0`。

### 独立核对

控件状态支持 `enabled`、`disabled`、`checked`、`unchecked`、`selected`、`unselected`、`expanded`、`collapsed`、`readonly`、`editable`。助手在发送前复查窗口，如果预期界面条件已经满足，返回 `precondition_matched` 并停止。操作后按同一进程、句柄和窗口标题核对最终状态。控件需要支持相应的 UI Automation 模式。

Unity 自绘界面可指定 `-LogPath 'D:\Demo\Player.log' -LogContains 'StepCompleted=12'`。选择本次操作特有的标记。脚本只查发送后追加的内容，不修改日志。日志被截断、前后衔接不一致、追加超过 4 MiB 或未在核验时限内写入时，可能无法核验。组合使用时所有条件都要满足。最终状态不能证明每个中间步骤均正确。

### 如何判断结果

下方是前述购物车案例的精简示例。

```json
{
  "status": "failed",
  "report": "移除签字笔后合计仍为 ¥45.10，预期 ¥37.50，相差 ¥7.60。重新计算后恢复。",
  "sent": true,
  "cleanup": "hidden"
}
```

- `sendAttempted` 表示已尝试发送。`sent` 可以来自浮窗状态变化。`accepted` 要求匹配到任务记录或实际报告。只要尝试过发送，都应先核对原任务，避免重复执行。
- `executionState` 是执行阶段或任务库状态，`taskStore` 记录匹配情况。`reportSource` 为 `window` 或 `task_title`，`report` 保留回传文本，结构化结果另见 `data`。
- `verdict` 是回传的原始结论。`verified` 表示独立检查是否满足，未执行检查为 null。若回传通过但独立检查没有确认，`status` 为 `unverified`。独立检查不会把失败改成通过。
- `status` 为 `passed`、`failed`、`blocked` 时有业务结论。即使进程退出码非零，也应先读取 JSON。上例说明软件用例失败，回传正常。
- `busy`、`setup_required`、`draft_returned`、`paused`、`user_takeover`、`connection_error`、`usage_limit`、`timeout`、`no_report`、`error` 等都不能作为通过依据。请结合 `detail` 判断是否需要人工处理。
- 断线或超时后，助手不会自动重发任务。遇到 `disconnected` 或 `unavailable` 时，用 `-Check` 复查。若 `sendAttempted` 为真，先核对现场和报告。若助手识别出上次未回传的原始草稿，请从已确认的进度下发一条新指令。详见[断线后的处理说明](docs/独立脚本.md#发送任务)。
- `cleanup: hidden` 表示浮窗已收起，`idle_visible` 表示空闲浮窗仍可见，`quit` 表示已确认退出。其他值请结合现场核对。
- 同一桌面一次只执行一个任务。窗口控件会随客户端版本变化。若检测失败，先执行 `-Check` 并确认 Skydive 已完成设置。

### 开发验证

`& ./tests/Run.ps1` 使用临时任务库、日志和异步记录，不发送 Skydive 任务。加 `-UI` 会短暂显示独立测试窗口，核对 UI Automation 读数、状态和提示按钮。见[验证记录与待测项](tests/验证记录.md)。

这是独立的社区技能。使用 Skydive 需要有相应访问权限的账号，运行时会消耗该账号的用量。
