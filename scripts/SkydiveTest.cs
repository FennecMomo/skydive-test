using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

sealed class Request
{
    public string task { get; set; }
    public string action { get; set; }
    public string runId { get; set; }
    public int minutes { get; set; }
    public int owner { get; set; }
    public int reconnect { get; set; }
    public bool check { get; set; }
    public bool quit { get; set; }
    public int countdown { get; set; }
    public int timeout { get; set; }
    public int cursorX { get; set; }
    public int cursorY { get; set; }
}
sealed class Result
{
    public string runId = Guid.NewGuid().ToString("N");
    public string status = "error", report, detail, cleanup = "untouched";
    public bool sendAttempted, sent;
    public int skydivePid, reconnectAttempts, sessionPid, helperPid;
    public string session = "closed", expires;
    public double elapsedSeconds;
    public void Note(string text)
    {
        if (!String.IsNullOrWhiteSpace(text)) detail = String.IsNullOrEmpty(detail) ? text : detail + " " + text;
    }
}

static class SkydiveTest
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr ctx);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(IntPtr pipe, out int pid);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out int pid);
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static string PipeName(string runId) { return "SkydiveTest-" + runId; }
    internal static string Prompt(string task, string code)
    {
        return "请实际操作界面并核对结果，测试范围如下。" +
            task.Trim().Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ') +
            "。仅使用指定软件和本地回传窗口。不要改代码、执行命令、对外发送消息或操作无关数据。遇到权限请求、真实交易或破坏性操作就停下并报告受阻。" +
            "结束时务必找到本机窗口「测试回传 " + code + "」（如被遮挡用 Alt+Tab 切换），在大文本框中写实际步骤、观测值、问题和未测项。" +
            "按实际结论点击「通过并回传」「失败并回传」或「受阻并回传」中的一个。不能只在浮层回复。点击后立即停止，助手会结束本次操作并关闭浮窗。";
    }
    static void Pump(int delay)
    {
        Application.DoEvents();
        Thread.Sleep(delay);
    }
    internal static bool Warn(int seconds, Result result)
    {
        using (var notice = new CountdownWindow(seconds))
        {
            notice.Begin();
            while (notice.Visible)
            {
                Pump(40);
                if (SkydiveSession.AbortRequested) { notice.Close(); break; }
                notice.Tick();
            }
            if (notice.Ready) return true;
            result.status = "cancelled";
            result.Note(notice.Reason);
            return false;
        }
    }
    static bool Admin()
    {
        return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    }
    // Only the window opened by the user can request elevation. The narrow worker
    // has one private pipe, accepts no paths or shell commands and exits on EOF.
    internal static PipeSecurity LocalAcl()
    {
        var acl = new PipeSecurity();
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,
            PipeAccessRights.FullControl, AccessControlType.Allow));
        return acl;
    }
    internal static void Validate(Request req)
    {
        Guid token;
        if (req == null || !Guid.TryParseExact(req.runId, "N", out token) ||
            req.reconnect < 1 || req.reconnect > 600 || req.timeout < 1 || req.timeout > 86400 ||
            req.countdown < 3 || req.countdown > 30 ||
            (!req.check && (String.IsNullOrWhiteSpace(req.task) || req.task.Length > 16000 || req.task.Contains("\0"))))
            throw new ArgumentException("无效的测试参数。");
    }
    static int Worker(string id, int parent, int minutes)
    {
        Guid parsed;
        if (!Guid.TryParseExact(id, "N", out parsed) || minutes < 1 || minutes > 480) return 2;
        using (var pipe = new NamedPipeClientStream(".", PipeName(id), PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
        {
            pipe.Connect(8000);
            int server;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out server) ||
                server != parent || !String.Equals(SkydiveBridge.ImagePath(server), Application.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                return 3;
            var life = Stopwatch.StartNew();
            var parentBirth = SkydiveBridge.Birth(parent);
            if (parentBirth == 0) return 3;
            // A blocked UI Automation call must not silently keep a privileged process alive.
            using (var guard = new System.Threading.Timer(delegate {
                if (life.Elapsed.TotalMinutes >= minutes || SkydiveBridge.Birth(parent) != parentBirth)
                    Environment.Exit(4);
            }, null, 1000, 1000))
            using (var output = new StreamWriter(pipe, Utf8, 4096, true) { AutoFlush = true })
            using (var input = new StreamReader(pipe, Utf8, false, 4096, true))
            {
                output.WriteLine("connected");
                string line;
                SkydiveBridge.Submission prior = null;
                while ((line = input.ReadLine()) != null)
                {
                    var request = Json.Deserialize<Request>(line);
                    Validate(request);
                    if (life.Elapsed.TotalMinutes >= minutes) return 4;
                    var response = input.ReadLineAsync();
                    var bridge = new SkydiveBridge { TimedOut = prior };
                    bridge.Run(request, request.runId.Substring(0, 5).ToUpperInvariant(), response, output);
                    // Keep at most the last unreported submission in this worker's memory.
                    // It cannot be supplied by a request, persisted, or reused after close.
                    string end = response.GetAwaiter().GetResult();
                    if (end == null) break;
                    if (end != "next" && end != "cancel" && end != "done" && end != "timeout" && end != "lost") return 5;
                    if (bridge.Submitted != null) prior = end == "timeout" || end == "lost" ? bridge.Submitted : null;
                }
            }
        }
        return 0;
    }

    internal sealed class Link : IDisposable
    {
        NamedPipeServerStream pipe;
        StreamReader input;
        StreamWriter output;
        Process child;
        long birth;
        internal int Pid { get { return child == null ? 0 : child.Id; } }
        internal bool IsAlive
        {
            get { return pipe != null && pipe.IsConnected && birth != 0 && SkydiveBridge.Birth(Pid) == birth; }
        }
        internal void Open(bool elevate, int minutes)
        {
            string id = Guid.NewGuid().ToString("N");
            pipe = new NamedPipeServerStream(PipeName(id), PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, LocalAcl());
            var pending = pipe.BeginWaitForConnection(null, null);
            var psi = new ProcessStartInfo(Application.ExecutablePath, "--skydive-worker " + id + " " +
                Process.GetCurrentProcess().Id + " " + minutes)
            {
                UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory
            };
            if (elevate) psi.Verb = "runas";
            child = Process.Start(psi);
            if (child == null) throw new IOException("未能启动本次助手。");
            var clock = Stopwatch.StartNew();
            while (!pending.IsCompleted && clock.Elapsed.TotalSeconds < 12) Pump(40);
            if (!pending.IsCompleted) throw new IOException("助手未能及时连接，未发送任务。");
            pipe.EndWaitForConnection(pending);
            int client;
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out client) || client != child.Id ||
                !String.Equals(SkydiveBridge.ImagePath(client), Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) ||
                (birth = SkydiveBridge.Birth(client)) == 0)
                throw new IOException("无法核对本次助手进程。");
            output = new StreamWriter(pipe, Utf8, 4096, true) { AutoFlush = true };
            input = new StreamReader(pipe, Utf8, false, 4096, true);
            var hello = input.ReadLineAsync();
            while (!hello.IsCompleted && clock.Elapsed.TotalSeconds < 14) Pump(30);
            if (!hello.IsCompleted || hello.GetAwaiter().GetResult() != "connected")
                throw new IOException("助手握手失败。");
        }
        internal void Execute(Request req, Result result, ReportWindow form)
        {
            Validate(req);
            if (!IsAlive) throw new IOException("助手会话已结束。");
            try
            {
                output.WriteLine(Json.Serialize(req));
                Exchange(req, result, form, input, output);
            }
            catch
            {
                if (!req.check)
                {
                    result.sendAttempted = true;
                    result.cleanup = "unconfirmed";
                    result.Note("通信中断，未能排除任务已发送的可能，请勿重发。");
                }
                Dispose();
                throw;
            }
        }
        public void Dispose()
        {
            if (pipe != null) { pipe.Dispose(); pipe = null; }
            if (child != null)
            {
                var timer = Stopwatch.StartNew();
                while (birth != 0 && SkydiveBridge.Birth(child.Id) == birth && timer.ElapsedMilliseconds < 1500) Thread.Sleep(35);
                child.Dispose();
                child = null;
            }
        }
    }
    static void Exchange(Request req, Result result, ReportWindow form, StreamReader input, StreamWriter output)
    {
        var clock = Stopwatch.StartNew();
        bool finishing = false;
        Task<string> message = input.ReadLineAsync();
        while (true)
        {
            Pump(50);
            if (!finishing && form != null)
            {
                if (form.Verdict != null)
                {
                    result.report = form.Report;
                    result.status = form.Verdict;
                    result.sent = true;
                    finishing = true;
                }
                else if (form.IsDisposed || !form.Visible || SkydiveSession.AbortRequested)
                {
                    result.status = "cancelled";
                    result.Note("回传窗口被关闭，未收到测试结论。");
                    finishing = true;
                }
                else if (result.sendAttempted && clock.Elapsed.TotalSeconds > req.timeout)
                {
                    result.status = "timeout";
                    result.Note("等待回传超时，未收到测试结论。");
                    finishing = true;
                }
                if (finishing)
                {
                    if (!form.IsDisposed) form.Hide();
                    output.WriteLine(result.status == "timeout" ? "timeout" : result.report == null ? "cancel" : "done");
                    clock.Restart();
                }
            }
            if (!message.IsCompleted)
            {
                if ((finishing || !result.sendAttempted) && clock.Elapsed.TotalSeconds > (finishing || req.check ? 30 : req.reconnect + 30))
                    throw new TimeoutException("助手没有及时响应。请先核对 Skydive 当前状态，不要重复发送。");
                continue;
            }
            string line = message.GetAwaiter().GetResult();
            if (line == null) throw new IOException("助手意外断开。请核对 Skydive 当前状态。");
            string[] parts = line.Split(new char[] {' '}, 2);
            string value = parts.Length > 1 ? parts[1] : null;
            if (parts[0] == "wake")
            {
                if (!finishing && !result.sendAttempted && !req.check && !SkydiveSession.AbortRequested && !SkydiveBridge.HasWindow())
                    StartWindow();
                message = input.ReadLineAsync();
                continue;
            }
            if (!finishing && (parts[0] == "ready" || parts[0] == "busy" || parts[0] == "setup" || parts[0] == "error" ||
                parts[0] == "end" || parts[0] == "disconnected"))
                output.WriteLine(parts[0] == "end" && result.sent ? "lost" : "next");
            switch (parts[0])
            {
                case "pid": result.skydivePid = Int32.Parse(value); break;
                case "retry": result.reconnectAttempts++; break;
                case "disconnected": if (!finishing) result.status = "disconnected"; result.Note(value); return;
                case "ready": result.status = "ready"; result.Note(value); return;
                case "setup": result.status = "setup_required"; result.Note(value); return;
                case "busy": result.status = "busy"; result.Note(value); return;
                case "attempt":
                    result.sendAttempted = true;
                    result.cleanup = "unconfirmed";
                    clock.Restart();
                    break;
                case "sent":
                    result.sent = true;
                    if (form != null) form.Armed = true;
                    break;
                case "note": result.Note(value); break;
                case "end":
                    result.cleanup = value;
                    if (!finishing && result.status == "error")
                    {
                        result.status = result.sent ? "no_report" : "error";
                        if (result.sent) result.Note("未收到本次测试回传。");
                    }
                    return;
                case "error": result.Note(value); return;
                default: throw new IOException("无法识别助手状态。");
            }
            message = input.ReadLineAsync();
        }
    }
    static void StartWindow()
    {
        Process.Start(new ProcessStartInfo("codex://skydive") { UseShellExecute = true, WindowStyle = ProcessWindowStyle.Hidden });
    }
    static bool EnsureWindow(Request req, Result result)
    {
        if (SkydiveBridge.HasWindow()) return true;
        StartWindow();
        var clock = Stopwatch.StartNew();
        int delay = 200;
        while (clock.Elapsed.TotalSeconds < req.reconnect)
        {
            if (SkydiveSession.AbortRequested) { result.status = "cancelled"; return false; }
            if (SkydiveBridge.HasWindow()) return true;
            var until = Math.Min(req.reconnect * 1000, clock.ElapsedMilliseconds + delay);
            while (clock.ElapsedMilliseconds < until && !SkydiveSession.AbortRequested) Pump(50);
            delay = Math.Min(delay * 2, 3000);
            result.reconnectAttempts++;
        }
        result.status = "disconnected";
        result.Note("等待 Skydive 浮窗恢复超时，未发送任务。");
        return false;
    }
    static void Run(Request req, Result result, Link session)
    {
        if (!Environment.UserInteractive) throw new InvalidOperationException("需要已登录且已解锁的交互桌面。");
        Validate(req);
        if (req.check)
        {
            if (session == null || !SkydiveBridge.HasWindow()) SkydiveBridge.Probe(result);
            else session.Execute(req, result, null);
            return;
        }

        // With no authorized session the ordinary path may work. Never elevate
        // automatically, including when the app is hidden or starts mid-test.
        if (session == null && SkydiveBridge.HasWindow())
        {
            SkydiveBridge.Probe(result);
            if (result.status != "ready") return;
            result.status = "error";
        }
        if (!Warn(req.countdown, result) || SkydiveSession.AbortRequested) { result.status = "cancelled"; return; }
        var cursor = Cursor.Position;
        req.cursorX = cursor.X;
        req.cursorY = cursor.Y;
        if (!EnsureWindow(req, result)) return;
        if (session == null)
        {
            SkydiveBridge.Probe(result);
            if (result.status != "ready") return;
            result.status = "error";
        }
        if (SkydiveSession.AbortRequested) { result.status = "cancelled"; return; }
        using (var form = new ReportWindow(result.runId.Substring(0, 5).ToUpperInvariant()))
        using (var once = session == null ? new Link() : null)
        {
            form.Show();
            form.Refresh();
            if (once != null) once.Open(false, Math.Min(480, Math.Max(5, (req.timeout + req.reconnect + 120) / 60 + 1)));
            (session ?? once).Execute(req, result, form);
        }
    }
    internal static Result Perform(Request req, Link link)
    {
        var result = new Result();
        bool fresh;
        using (var mutex = new Mutex(true, @"Local\Codex.SkydiveTest.Desktop", out fresh))
        {
            if (!fresh) { result.status = "busy"; result.Note("本桌面已有一项 Skydive 测试在运行。"); }
            else
            {
                try
                {
                    req.runId = result.runId;
                    Run(req, result, link);
                }
                catch (Exception e) { result.Note(e.Message); }
                finally { mutex.ReleaseMutex(); }
            }
        }
        return result;
    }
    [STAThread]
    internal static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        if (args.Length == 4 && args[0] == "--skydive-worker")
        {
            try { return Worker(args[1], Int32.Parse(args[2]), Int32.Parse(args[3])); }
            catch { return 2; }
        }
        Console.InputEncoding = Console.OutputEncoding = Utf8;
        Application.EnableVisualStyles();
        var result = new Result();
        var watch = Stopwatch.StartNew();
        string expectedCleanup = "hidden";
        try
        {
            if (Admin()) throw new InvalidOperationException("请用普通权限运行脚本。只有会话窗口能请求单独授权。");
            var request = Json.Deserialize<Request>(Console.In.ReadToEnd());
            if (request.quit) expectedCleanup = "quit";
            if (request.action == "window") result = SkydiveSession.ShowSession(request);
            else if (!SkydiveSession.TrySend(request, out result))
            {
                if (request.action == "status" || request.action == "close") result.status = "closed";
                else result = Perform(request, null);
            }
        }
        catch (Exception e) { if (result == null) result = new Result(); result.Note(e.Message); }
        result.elapsedSeconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
        if (result.report != null && result.cleanup != expectedCleanup)
            result.Note(expectedCleanup == "quit" ? "未确认 Skydive 进程按要求退出。" : "未确认浮窗已收起且后台仍在运行。");
        Console.WriteLine(Json.Serialize(result));
        return result.status == "ready" || result.status == "not_running" || result.status == "hidden" ||
            result.status == "closed" || result.status == "waiting_confirmation" || result.status == "authorized" ||
            (result.status == "passed" && result.cleanup == expectedCleanup) ? 0 : 1;
    }
}
