# Skydive Test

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

## 安装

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
| `-CountdownSeconds` | 置顶提醒时长，默认 6 秒，可选 3–30 秒 |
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
- 断线或超时后，助手不会自动重发任务。遇到 `disconnected` 或 `unavailable` 时，用 `-Check` 复查。若 `sendAttempted` 为真，先核对现场和报告。若助手识别出上次未回传的原始草稿，请从已确认的进度下发一条新指令。详见[断线后的处理说明](SKILL.md#发送任务)。
- `cleanup: hidden` 表示浮窗已收起，`cleanup: quit` 表示已确认退出。其他值请结合现场状态核对。
- 同一桌面一次只执行一个任务。窗口控件会随客户端版本变化。若检测失败，先执行 `-Check` 并确认 Skydive 已完成设置。

### 开发验证

`& ./tests/Run.ps1` 使用临时任务库、日志和异步记录，不发送 Skydive 任务。加 `-UI` 会短暂显示独立测试窗口，核对 UI Automation 读数、状态和提示按钮。见[验证记录与待测项](tests/验证记录.md)。

这是独立的社区技能。使用 Skydive 需要有相应访问权限的账号，运行时会消耗该账号的用量。
