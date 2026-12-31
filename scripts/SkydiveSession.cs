using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

// The visible window and request clients are always unprivileged. The Windows
// helper sees only a private link to its original parent, never this endpoint.
sealed partial class SkydiveSession : TestWindow
{
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out int pid);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out int pid);
    static readonly UTF8Encoding Encoding = new UTF8Encoding(false, true);
    static readonly int Self = Process.GetCurrentProcess().Id;
    static readonly int Desktop = Process.GetCurrentProcess().SessionId;
    static readonly string Shell = SkydiveBridge.ImagePath(ProcessParent(Self));
    static SkydiveSession active;
    Result current;
    internal static void SetCurrent(Result result)
    {
        if (active != null) active.current = result;
    }
    static int ProcessParent(int id)
    {
        using (var p = new ManagementObject("Win32_Process.Handle='" + id + "'"))
            return Convert.ToInt32(p["ParentProcessId"]);
    }
    static string Endpoint(int owner)
    {
        Guid thread;
        if (owner <= 0 || SkydiveBridge.Birth(owner) == 0) throw new IOException("找不到会话所属进程。");
        string scope = Guid.TryParse(Environment.GetEnvironmentVariable("CODEX_THREAD_ID"), out thread) ?
            thread.ToString("N") : "console";
        return "SkydiveTest.local.v3." + WindowsIdentity.GetCurrent().User.Value + "." + Desktop + "." + owner + "." + scope;
    }
    // This marker is diagnostic only. It cannot grant, discover or restore a session.
    static string LastStatePath(int owner)
    {
        Guid thread;
        string key = Guid.TryParse(Environment.GetEnvironmentVariable("CODEX_THREAD_ID"), out thread) ?
            thread.ToString("N") : "console-" + owner;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SkydiveTest", "Sessions", key + ".state");
    }
    void Remember(string code)
    {
        if (address == null) return;
        try
        {
            string path = LastStatePath(owner);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, code, Encoding);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    internal static void DescribeClosed(int owner, Result r)
    {
        try
        {
            var file = new FileInfo(LastStatePath(owner));
            if (!file.Exists || file.Length > 80) return;
            switch (File.ReadAllText(file.FullName, Encoding))
            {
                case "command": r.Note("上次通过 -CloseSession 结束授权。"); break;
                case "user": r.Note("上次通过窗口结束会话。"); break;
                case "expired": r.Note("上次授权已到期。"); break;
                case "waiting_expired": r.Note("上次等待确认超时。"); break;
                case "locked": r.Note("上次因锁屏或注销结束授权。"); break;
                case "owner_exit": r.Note("上次所属 Codex 或 PowerShell 进程已退出。"); break;
                case "shutdown": r.Note("上次窗口随系统或应用退出。"); break;
                case "open": case "authorized": case "helper_exit":
                    r.Note("上次未记录正常退出，当前作用域内没有可连接的会话。"); break;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
    // In Codex the launcher shell is a direct child of the same Codex process.
    // For a standalone console only that exact PowerShell session can be used.
    static bool Peer(int id, int owner, bool client)
    {
        if (id <= 0 || id == Self || String.IsNullOrEmpty(Shell)) return false;
        using (var process = Process.GetProcessById(id)) if (process.SessionId != Desktop) return false;
        string path = SkydiveBridge.ImagePath(id);
        if (!path.StartsWith(Path.Combine(Path.GetTempPath(), "SkydiveTest-"), StringComparison.OrdinalIgnoreCase) ||
            !String.Equals(Path.GetFileName(path), "SkydiveTest.exe", StringComparison.OrdinalIgnoreCase)) return false;
        int shell = ProcessParent(id);
        if (!String.Equals(SkydiveBridge.ImagePath(shell), Shell, StringComparison.OrdinalIgnoreCase)) return false;
        if (!client || shell == owner) return true;
        // Allow the launcher, one explicit pwsh -File, and the async shell. Each
        // intermediate process must be a live, older instance of the same shell.
        for (int i = 0; i < 3; i++)
        {
            int parent = ProcessParent(shell);
            if (parent == owner) return true;
            long parentBirth = SkydiveBridge.Birth(parent);
            if (parentBirth == 0 || parentBirth > SkydiveBridge.Birth(shell) ||
                !String.Equals(SkydiveBridge.ImagePath(parent), Shell, StringComparison.OrdinalIgnoreCase)) break;
            shell = parent;
        }
        return false;
    }
    static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 262144, RecursionLimit = 32 }; }
    static string MutexName(string name) { return @"Local\" + name; }
    internal static bool TrySend(Request req, out Result result)
    {
        result = new Result();
        string name = Endpoint(req.owner);
        Mutex existing;
        if (!Mutex.TryOpenExisting(MutexName(name), out existing)) return false;
        existing.Dispose();
        using (var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
        {
            pipe.Connect(4000);
            int remote;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out remote) || !Peer(remote, req.owner, false))
                throw new IOException("未能核对本次会话窗口，未提交。");
            using (var output = new StreamWriter(pipe, Encoding, 4096, true) { AutoFlush = true })
            using (var input = new StreamReader(pipe, Encoding, false, 4096, true))
            {
                bool task = req.action == "test" && !req.check;
                try
                {
                    output.WriteLine(Serializer().Serialize(req));
                    var read = input.ReadLineAsync();
                    int timeout = task ? req.timeout + Math.Max(req.timeout, req.reconnect) +
                        req.countdown * 2 + req.reconnect + 240 : 40;
                    if (!read.Wait(TimeSpan.FromSeconds(timeout)) || read.Result == null)
                        throw new IOException("会话没有返回结果。");
                    var reply = Serializer().Deserialize<Result>(read.Result);
                    if (reply == null || reply.sessionPid != remote) throw new IOException("会话回传标识不符。");
                    result = reply;
                }
                catch
                {
                    if (task)
                    {
                        result.sendAttempted = true;
                        result.cleanup = "unconfirmed";
                        result.Note("与窗口失去联系，暂不能排除已发送的可能。请勿重发。");
                    }
                    throw;
                }
            }
        }
        return true;
    }
    internal static Result ShowSession(Request req)
    {
        if (req.minutes < 5 || req.minutes > 480) throw new ArgumentException("会话时长超出范围。");
        string name = Endpoint(req.owner);
        bool fresh;
        using (var mutex = new Mutex(true, MutexName(name), out fresh))
        {
            if (!fresh) return new Result { status = "busy" };
            try
            {
                using (var window = new SkydiveSession(req, name))
                {
                    active = window;
                    Application.Run(window);
                }
                return new Result { status = "closed" };
            }
            finally { active = null; mutex.ReleaseMutex(); }
        }
    }

    readonly int owner, minutes;
    readonly long ownerBirth;
    readonly string address;
    readonly Label title, info, limit;
    readonly Button permit, end;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
    readonly Stopwatch age = Stopwatch.StartNew();
    readonly DateTime waitingUntil = DateTime.UtcNow.AddHours(12);
    DateTime? expires;
    SkydiveTest.Link link;
    volatile bool closing;
    bool processing, authorizing;
    Task<string> clientLoss;
    NamedPipeServerStream listener;
    string reason, closeReason;

    bool Expired
    {
        get
        {
            return expires.HasValue ? (DateTime.UtcNow >= expires.Value || age.Elapsed.TotalMinutes >= minutes) :
                DateTime.UtcNow >= waitingUntil;
        }
    }
    internal static bool AbortRequested
    {
        get
        {
            if (ServiceCancelled) return true;
            var w = active;
            return w != null && (w.closing || w.Expired || (w.clientLoss != null && w.clientLoss.IsCompleted));
        }
    }
    internal static bool EndRequested
    {
        get { return ServiceCancelled || active != null && (active.closing || active.Expired); }
    }
    internal static bool ServiceCancelled;
    string State
    {
        get
        {
            if (closing) return "closed";
            if (authorizing) return "confirming";
            if (processing) return "busy";
            return link != null && link.IsAlive ? "authorized" : "waiting_confirmation";
        }
    }
    internal SkydiveSession(Request req, string name) : base(525, 307, false)
    {
        address = name;
        owner = req.owner;
        ownerBirth = SkydiveBridge.Birth(owner);
        minutes = req.minutes;
        Text = "Skydive 测试会话";
        ShowIcon = false;
        MinimizeBox = true;
        var header = Add(new Label(), "SKYDIVE     /     本机桌面测试", 24, 19, 467, 25, 14, true);
        header.ForeColor = Blue;
        title = Add(new Label(), "", 22, 50, 481, 39, 25, true);
        info = Add(new Label(), "", 24, 104, 477, 83, 16, false);
        limit = Add(new Label(), "", 24, 195, 477, 30, 14, false);
        limit.ForeColor = Color.FromArgb(74, 94, 120);
        permit = ActionButton("授权测试助手", 24, 237, 225, Blue, Color.White, Approve);
        end = ActionButton("关闭窗口", 267, 237, 233, Color.FromArgb(228, 235, 244), Ink, delegate { End("user"); });
        // A stray Enter from a full-screen app must not invoke elevation.
        ActiveControl = end;
        RefreshLabels();
        timer.Tick += Tick;
    }
    internal void RefreshLabels()
    {
        if (link == null)
        {
            if (address == null)
            {
                title.Text = authorizing ? "等待 Windows 确认" : "授权本机队列";
                info.Text = reason ?? "同一 Windows 用户的多个 Agent 将共用测试助手。\r\n仅操作官方浮窗。授权后，队列会在倒计时后执行。\r\n请核对 Windows 提示中的 SkydiveTest.exe。";
                limit.Text = "有效期 " + minutes + " 分钟，锁屏或注销时结束。";
                permit.Enabled = !authorizing && !processing;
                permit.Text = "授权测试助手";
                end.Text = "关闭窗口";
                return;
            }
            title.Text = authorizing ? "等待 Windows 确认" : "准备好后再授权";
            info.Text = reason ?? "点击授权后，请在 Windows 提示中核对 SkydiveTest.exe。\r\n助手只操作官方浮窗，被测软件保留原有权限。\r\n授权本身不会启动测试。";
            limit.Text = "授权后有效 " + (minutes % 60 == 0 ? minutes / 60 + " 小时" : minutes + " 分钟") + "。仅限当前会话，可随时结束。";
            permit.Text = "授权测试助手";
            permit.Enabled = !authorizing && !processing;
            end.Text = "关闭窗口";
        }
        else
        {
            title.Text = processing ? "测试进行中" : "已授权，可继续测试";
            info.Text = "测试结束后可继续复用授权。右上角 × 只最小化。\r\n断开 ToDesk 不影响会话，锁屏或注销会结束授权。\r\n如需立即停止，请点“结束授权”。";
            limit.Text = "授权到期时间 " + expires.Value.ToLocalTime().ToString("MM 月 dd 日 HH:mm");
            permit.Text = "最小化";
            permit.Enabled = true;
            end.Text = "结束授权";
        }
    }
    async void Approve(object sender, EventArgs e)
    {
        if (closing || authorizing) return;
        if (link != null) { WindowState = FormWindowState.Minimized; return; }
        if (processing || Expired || GetForegroundWindow() != Handle || ownerBirth == 0 || SkydiveBridge.Birth(owner) != ownerBirth) return;
        authorizing = true;
        reason = null;
        RefreshLabels();
        Refresh();
        var candidate = new SkydiveTest.Link();
        try
        {
            // Sole privilege request. No command-line flag or pipe message invokes it.
            await Task.Run(delegate { candidate.Open(true, minutes); });
            if (!closing && !Expired)
            {
                link = candidate;
                candidate = null;
                age.Restart();
                expires = DateTime.UtcNow.AddMinutes(minutes);
                Remember("authorized");
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            reason = ex.NativeErrorCode == 1223 ? "Windows 未完成确认。助手没有获得权限，不会自动再次弹窗。需要时请手动重试。" :
                "Windows 未能启动助手。错误码 " + ex.NativeErrorCode + "。没有发送任务。";
        }
        catch (Exception ex) { reason = "助手连接失败，未发送任务。" + ex.Message; }
        finally
        {
            if (candidate != null) candidate.Dispose();
            authorizing = false;
            if (!closing)
            {
                RefreshLabels();
                if (link != null)
                {
                    ActiveControl = permit;
                    WindowState = FormWindowState.Minimized;
                }
            }
        }
    }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Remember("open");
        SystemEvents.SessionSwitch += Switched;
        timer.Start();
        if (address != null) Listen();
    }
    void End(string code)
    {
        if (!closing) closeReason = code;
        closing = true;
        Close();
    }
    void Switched(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock || e.Reason == SessionSwitchReason.SessionLogoff)
        {
            if (!closing) closeReason = "locked";
            closing = true;
            if (IsHandleCreated) BeginInvoke(new Action(Close));
        }
    }
    void Tick(object sender, EventArgs e)
    {
        if (closing) { Close(); return; }
        if (Expired) { End(expires.HasValue ? "expired" : "waiting_expired"); return; }
        if (ownerBirth == 0 || SkydiveBridge.Birth(owner) != ownerBirth) { End("owner_exit"); return; }
        if (link != null && !processing && !link.IsAlive)
        {
            link.Dispose();
            link = null;
            expires = null;
            Remember("helper_exit");
            reason = "助手已经退出。没有自动重发任务或再次请求权限。需要继续时请手动确认。";
            RefreshLabels();
        }
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!closing && e.CloseReason == CloseReason.UserClosing && link != null && link.IsAlive)
        {
            e.Cancel = true;
            WindowState = FormWindowState.Minimized;
            return;
        }
        if (closeReason == null) closeReason = e.CloseReason == CloseReason.UserClosing ? "user" : "shutdown";
        closing = true;
        if (processing || authorizing)
        {
            e.Cancel = true;
            title.Text = "正在结束本次会话";
            return;
        }
        timer.Stop();
        Remember(closeReason);
        SystemEvents.SessionSwitch -= Switched;
        if (listener != null) listener.Dispose();
        if (link != null) { link.Dispose(); link = null; }
        base.OnFormClosing(e);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            if (link != null) link.Dispose();
            if (listener != null) listener.Dispose();
        }
        base.Dispose(disposing);
    }

    async void Listen()
    {
        int delay = 250;
        while (!closing)
        {
            try
            {
                listener = new NamedPipeServerStream(address, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous, 4096, 4096, SkydiveTest.LocalAcl());
                await listener.WaitForConnectionAsync();
                var pipe = listener;
                listener = null;
                delay = 250;
                Serve(pipe);
                continue;
            }
            catch (Exception)
            {
                if (listener != null) { listener.Dispose(); listener = null; }
                if (closing) return;
            }
            // A transient listener failure must not revoke the independent helper.
            await Task.Delay(delay);
            delay = Math.Min(4000, delay * 2);
        }
    }
    async void Serve(NamedPipeServerStream pipe)
    {
        using (pipe)
        {
            try
            {
                await Task.Yield();
                int id;
                if (closing || !GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out id) || !Peer(id, owner, true)) return;
                using (var output = new StreamWriter(pipe, Encoding, 4096, true) { AutoFlush = true })
                using (var input = new StreamReader(pipe, Encoding, false, 4096, true))
                {
                    var line = input.ReadLineAsync();
                    if (await Task.WhenAny(line, Task.Delay(3000)) != line || line.Result == null ||
                        line.Result.Length > 131072) return;
                    var req = Serializer().Deserialize<Request>(line.Result);
                    if (req == null || req.owner != owner || ownerBirth == 0 || SkydiveBridge.Birth(owner) != ownerBirth) return;
                    var result = new Result();
                    var watch = Stopwatch.StartNew();
                    if (req.action == "close") { closeReason = "command"; closing = true; result.status = "closed"; }
                    else if (req.action == "status")
                    {
                        result.status = State;
                        if (current != null)
                        {
                            result.runId = current.runId;
                            result.replyWindow = current.replyWindow;
                            result.phase = current.phase;
                            result.waitReason = current.waitReason;
                            result.sent = current.sent;
                            result.sendAttempted = current.sendAttempted;
                            result.taskId = current.taskId;
                            result.executionState = current.executionState;
                            result.reconnectAttempts = current.reconnectAttempts;
                        }
                    }
                    else if (req.action != "test") return;
                    else if (processing || authorizing || closing || Expired) { result.status = "busy"; }
                    else if (link == null || !link.IsAlive)
                    {
                        if (req.check) SkydiveBridge.Probe(result);
                        else result.status = "needs_authorization";
                        if (result.status == "needs_authorization")
                            result.detail = reason ?? "等待已有的「Skydive 测试会话」窗口确认。未发送任务。";
                    }
                    else
                    {
                        processing = true;
                        clientLoss = input.ReadLineAsync();
                        try
                        {
                            RefreshLabels();
                            result = SkydiveTest.Perform(req, link);
                        }
                        finally
                        {
                            processing = false;
                            clientLoss = null;
                            RefreshLabels();
                        }
                    }
                    result.sessionPid = Self;
                    result.session = State;
                    result.helperPid = link == null ? 0 : link.Pid;
                    result.expires = expires.HasValue ? expires.Value.ToLocalTime().ToString("o") : null;
                    if (req.action == "status" && reason != null) result.Note(reason);
                    if (result.journal != null) SkydiveTest.Complete(result, req.quit, watch);
                    output.WriteLine(Serializer().Serialize(result));
                }
            }
            catch (Exception) { /* Invalid or disconnected client. No retry of this request. */ }
            finally { if (closing && !processing && !authorizing && IsHandleCreated) BeginInvoke(new Action(Close)); }
        }
    }
}
