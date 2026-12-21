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
2. **发送指令**。脚本唤起 Skydive，通过 Windows UI Automation 定位输入框，核对草稿、文本和焦点后发送。已有任务、用户草稿或打开的菜单会阻止接管。
3. **实际操作**。Skydive 会看到当前屏幕，并使用鼠标和键盘。请提前收好敏感窗口，尽量使用模拟数据，避免并行操作桌面。
4. **回传与收尾**。Skydive 在本次编号对应的窗口中填写步骤与结果，选择通过、失败或受阻。助手收到回传后停止本次操作并收起浮窗，保留后台。Codex 读取 JSON 后汇报。

## 何时需要授权

先运行 `-Check`。返回 `ready` 时可以直接发送任务。若返回 `needs_authorization`，请在同一个 PowerShell 窗口运行以下命令。

```powershell
$run = Join-Path $skill 'scripts\Invoke-SkydiveTest.ps1'
& $run -OpenSession
```

打开「Skydive 测试会话」后，只有你点击「授权测试助手」才会弹出 Windows 权限提示。请核对程序名为 `SkydiveTest.exe` 后亲自确认。可以提前查看[会话代码](scripts/SkydiveSession.cs)和[浮窗操作代码](scripts/SkydiveBridge.cs)。PowerShell 和被测软件保持原有权限。

用 `& $run -SessionStatus` 查看状态。显示 `authorized` 后再运行 `& $run -Check`，确认控件可用。授权可在同一会话中复用，每次任务仍有倒计时。测试结束后运行 `& $run -CloseSession`，再查状态应为 `closed`。锁屏也会结束会话。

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
| `-CountdownSeconds` | 置顶提醒时长，默认 6 秒，可选 3–30 秒 |
| `-TimeoutSeconds` | 等待回传的时长，默认 600 秒 |
| `-ReconnectSeconds` | 每次等待连接恢复的时长，默认 60 秒，可选 1–600 秒 |
| `-ReportPath` | 另存为新 JSON 文件，保留已有文件 |
| `-Quit` | 正常回传后彻底退出 Skydive。下次启动可能再次出现设置向导 |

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

- `passed`、`failed`、`blocked` 表示收到测试结论。即使进程退出码非零，也应先读取 JSON。上例说明软件用例失败，回传正常。
- `busy`、`setup_required`、`cancelled`、`timeout`、`no_report`、`error` 不能作为通过依据。检查 `detail` 和 `sendAttempted`，避免重复发送。
- 断线或超时后，助手不会自动重发任务。遇到 `disconnected` 或 `unavailable` 时，用 `-Check` 复查。若 `sendAttempted` 为真，先核对现场和报告。若助手识别出上次未回传的原始草稿，请从已确认的进度下发一条新指令。详见[断线后的处理说明](SKILL.md#发送任务)。
- `cleanup: hidden` 表示浮窗已收起，`cleanup: quit` 表示已确认退出。其他值请结合现场状态核对。
- 同一桌面一次只执行一个任务。窗口控件会随客户端版本变化。若检测失败，先执行 `-Check` 并确认 Skydive 已完成设置。

这是独立的社区技能，仓库只包含测试助手及其使用说明。使用 Skydive 需要有相应访问权限的账号，运行时会消耗该账号的用量。
