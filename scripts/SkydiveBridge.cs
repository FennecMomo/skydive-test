using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

// The worker can operate only the native Skydive companion from the installed OpenAI package.
// It never runs the supplied task as code, accepts arbitrary keystrokes, or opens a report file.
sealed class SkydiveBridge
{
    delegate bool EnumWindow(IntPtr hwnd, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindow cb, IntPtr param);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder name, int length);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, KeyInput[] input, int size);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPackageFamilyName(IntPtr h, ref int size, StringBuilder name);

    // 64-bit INPUT contains an aligned union large enough for MOUSEINPUT.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct KeyInput
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public ushort vk;
        [FieldOffset(12)] public uint flags;
    }
    static int Owner(IntPtr h)
    {
        int pid;
        GetWindowThreadProcessId(h, out pid);
        return pid;
    }
    internal static string ImagePath(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return "";
        try
        {
            int n = 32768;
            var path = new StringBuilder(n);
            return QueryFullProcessImageName(h, 0, path, ref n) ? path.ToString() : "";
        }
        finally { CloseHandle(h); }
    }
    static bool Verified(int pid)
    {
        if (!ImagePath(pid).EndsWith(@"\app\resources\skydive\Skydive.exe", StringComparison.OrdinalIgnoreCase)) return false;
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            int n = 512;
            var family = new StringBuilder(n);
            return GetPackageFamilyName(h, ref n, family) == 0 && family.ToString() == "OpenAI.Codex_2p2nqsd0c76g0";
        }
        finally { CloseHandle(h); }
    }
    internal static int Target()
    {
        int session = Process.GetCurrentProcess().SessionId;
        var candidates = Process.GetProcessesByName("Skydive").Where(p => p.SessionId == session).ToArray();
        if (candidates.Length == 0) return 0;
        if (candidates.Length != 1 || !Verified(candidates[0].Id))
            throw new InvalidOperationException("无法唯一确认本桌面的 OpenAI Skydive 进程，未操作。");
        return candidates[0].Id;
    }
    static List<IntPtr> Hosts(int pid)
    {
        var hosts = new List<IntPtr>();
        if (pid != 0) EnumWindows(delegate(IntPtr h, IntPtr unused)
        {
            if (IsWindowVisible(h) && Owner(h) == pid)
            {
                var name = new StringBuilder(128);
                GetClassName(h, name, name.Capacity);
                if (name.ToString() == "WinUIDesktopWin32WindowClass") hosts.Add(h);
            }
            return true;
        }, IntPtr.Zero);
        return hosts;
    }
    internal static bool HasWindow() { return Hosts(Target()).Count != 0; }
    // Query only process identity. Framework Process.HasExited can request extra
    // rights and throw access denied for a healthy UIAccess application.
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr h, out long created, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    internal static long Birth(int id)
    {
        const int QueryLimitedInformation = 0x1000;
        const uint StillActive = 259;
        if (id <= 0) return 0;
        IntPtr h = OpenProcess(QueryLimitedInformation, false, id);
        if (h == IntPtr.Zero) return 0;
        try
        {
            long created, exited, kernel, user;
            uint code;
            return GetProcessTimes(h, out created, out exited, out kernel, out user) && exited == 0 &&
                GetExitCodeProcess(h, out code) && code == StillActive ? created : 0;
        }
        finally { CloseHandle(h); }
    }

    internal static void Probe(Result result)
    {
        var probe = new SkydiveBridge();
        probe.Bind();
        result.skydivePid = probe.pid;
        if (probe.pid == 0) { result.status = "not_running"; return; }
        if (!probe.Alive()) { result.status = "unavailable"; result.Note("未能确认当前进程的身份。"); return; }
        if (Hosts(probe.pid).Count == 0) { result.status = "hidden"; return; }
        try
        {
            var state = probe.WaitFor(f => f.HasComposer || f.Busy, 900);
            if (state.Setup) { result.status = "setup_required"; return; }
            if (state.Busy) { result.status = "busy"; result.Note(state.BusyDetail()); return; }
            if (state.HasComposer) { result.status = "ready"; return; }
            if (!probe.Alive() || Hosts(probe.pid).Count == 0) { result.status = "unavailable"; return; }
        }
        catch (UnauthorizedAccessException) { }
        catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 5) throw; }
        catch (COMException ex) { if (ex.ErrorCode != unchecked((int)0x80070005)) throw; }
        result.status = "needs_authorization";
        result.Note("已找到浮窗，普通权限暂时看不到操作控件。可用 -OpenSession 打开授权窗口。");
    }

    int pid;
    long birth;
    StreamWriter output;
    internal sealed class Submission
    {
        internal readonly int ProcessId;
        internal readonly long Birth;
        internal readonly string Code, Text;
        internal Submission(int process, long started, string code, string text)
        {
            ProcessId = process; Birth = started; Code = code; Text = text;
        }
        internal bool Matches(int process, long started, string text)
        {
            return ProcessId == process && Birth == started && started != 0 &&
                !String.IsNullOrEmpty(text) && String.Equals(text, Text, StringComparison.Ordinal);
        }
    }
    internal Submission TimedOut, Submitted;
    void Bind()
    {
        pid = Target();
        if (pid == 0) return;
        birth = Birth(pid);
        if (birth == 0 || !Verified(pid)) throw new InvalidOperationException("无法确认 Skydive 进程身份。");
    }
    bool Alive()
    {
        return birth != 0 && Birth(pid) == birth;
    }
    void Send(string message) { output.WriteLine(message.Replace('\n', ' ').Replace('\r', ' ')); }

    sealed class Frame
    {
        internal IntPtr Host;
        internal AutomationElement Rest, Edit, Stop, Quit, Hide;
        internal bool Draft, Active, Menu, Ambiguous, Setup;
        internal string DraftText;
        List<string> indicators;
        internal void ObserveIndicator(string id)
        {
            // Report only the fixed UI identifiers, never the text of a task or draft.
            if (id != "WorkingTitle" && id != "Expand" && id != "Orb" && id != "StopHint") return;
            Active = true;
            if (indicators == null) indicators = new List<string>();
            if (!indicators.Contains(id)) indicators.Add(id);
        }
        internal string BusyDetail()
        {
            var reasons = new List<string>();
            if (Draft) reasons.Add("有未发送的草稿，已保留");
            if (Menu) reasons.Add("可见菜单项");
            if (Ambiguous) reasons.Add("输入区域不唯一或草稿内容不一致");
            if (Setup) reasons.Add("设置向导可见");
            if (Stop != null) reasons.Add("可见停止按钮");
            if (Active) reasons.Add("可见浮窗标记" + (indicators == null ? "" : " " + String.Join("、", indicators)));
            if (reasons.Count == 0) return "";
            return "Skydive " + String.Join("，", reasons) + "。未接管。" +
                (Stop == null ? "未检测到停止按钮，无法据此确认任务正在执行。" : "");
        }
        internal bool HasComposer { get { return Rest != null || Edit != null; } }
        internal bool Working { get { return Stop != null || Active; } }
        internal bool Busy { get { return Draft || Working || Menu || Ambiguous || Setup; } }
    }
    static ValuePattern Value(AutomationElement edit) { return (ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern); }
    static void Click(AutomationElement item)
    {
        if (item == null || !item.Current.IsEnabled || item.Current.IsOffscreen)
            throw new InvalidOperationException("Skydive 控件已不可操作。");
        ((InvokePattern)item.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }
    Frame Read()
    {
        var state = new Frame();
        if (!Alive()) return state;
        foreach (var h in Hosts(pid))
        {
            var root = AutomationElement.FromHandle(h);
            if (root.Current.Name == "Set Up Skydive") state.Setup = true;
            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                var info = e.Current;
                if (info.IsOffscreen || info.ProcessId != pid) continue;
                string id = info.AutomationId;
                if (id == "PageScroll" || id == "Next") state.Setup = true;
                if (id == "Stop" && info.ControlType == ControlType.Button) state.Stop = e;
                state.ObserveIndicator(id);
                if (id == "SavedDraft" && !String.IsNullOrEmpty(info.Name))
                {
                    state.Draft = true;
                    if (state.DraftText != null && state.DraftText != info.Name) state.Ambiguous = true;
                    state.DraftText = info.Name;
                }
                if (id == "ContextOff" && info.ControlType == ControlType.MenuItem) state.Quit = e;
                if (id == "Close" && info.ControlType == ControlType.Button && info.Name == "Stop and hide composer") state.Hide = e;
                if (info.ControlType == ControlType.MenuItem) state.Menu = true;
                bool edit = id == "TaskText" && info.ControlType == ControlType.Edit;
                bool rest = id == "Rest" && info.ControlType == ControlType.Button;
                if (!edit && !rest) continue;
                if (state.HasComposer) state.Ambiguous = true;
                state.Host = h;
                if (rest) state.Rest = e;
                if (edit)
                {
                    state.Edit = e;
                    var text = Value(e).Current.Value;
                    if (text.Length != 0)
                    {
                        state.Draft = true;
                        if (state.DraftText != null && state.DraftText != text) state.Ambiguous = true;
                        state.DraftText = text;
                    }
                }
            }
        }
        return state;
    }
    Frame WaitFor(Func<Frame, bool> condition, int milliseconds)
    {
        var timer = Stopwatch.StartNew();
        Frame state = new Frame();
        while (true)
        {
            try { state = Read(); if (condition(state) || !Alive()) return state; }
            catch (ElementNotAvailableException) { state = new Frame(); }
            catch (COMException ex) { if (!Transient(ex)) throw; state = new Frame(); }
            if (timer.ElapsedMilliseconds >= milliseconds) return state;
            Thread.Sleep(100);
        }
    }
    bool Focused(Frame frame)
    {
        return frame.Edit != null && !frame.Ambiguous && !frame.Menu && frame.Edit.Current.IsEnabled &&
            frame.Edit.Current.HasKeyboardFocus && GetForegroundWindow() == frame.Host && Owner(frame.Host) == pid;
    }
    bool IsOwnDraft(Frame frame)
    {
        return TimedOut != null && frame.HasComposer && frame.Draft && !frame.Working &&
            !frame.Menu && !frame.Ambiguous && !frame.Setup &&
            TimedOut.Matches(pid, birth, frame.DraftText);
    }
    Frame Editor(Frame start, string previous = "")
    {
        if (start.Busy && (previous.Length == 0 || !IsOwnDraft(start)))
            throw new InvalidOperationException("检测到草稿、活动任务或打开的菜单，已保留。");
        if (start.Rest != null) Click(start.Rest);
        else if (start.Edit != null && !Focused(start)) start.Edit.SetFocus();
        var state = WaitFor(s => Focused(s) || (s.Busy && !IsOwnDraft(s)), 2200);
        if (!Focused(state) || (previous.Length != 0 && state.Host != start.Host) ||
            (state.Busy && (previous.Length == 0 || !IsOwnDraft(state))))
            throw new InvalidOperationException("输入框未取得焦点或含有草稿，未继续操作。");
        return state;
    }
    void Key(Frame state, ushort vk, uint stamp)
    {
        if (IntPtr.Size != 8 || !Alive() || !Focused(state) || CountdownWindow.LastInput() != stamp ||
            new int[] { 1, 2, 16, 17, 18, 91, 92 }.Any(k => GetAsyncKeyState(k) < 0))
            throw new InvalidOperationException("检测到键鼠输入、焦点变化或窗口已关闭，已停止。");
        uint ext = vk == 0x5D ? 1u : 0u;
        var keys = new KeyInput[] {
            new KeyInput { type = 1, vk = vk, flags = ext },
            new KeyInput { type = 1, vk = vk, flags = ext | 2u }
        };
        if (GetForegroundWindow() != state.Host || SendInput(2, keys, Marshal.SizeOf(typeof(KeyInput))) != 2)
            throw new InvalidOperationException("系统未确认按键，请核对输入框，不要重复发送。");
    }
    uint AfterFocus(Frame editor, System.Drawing.Point pointer)
    {
        // Activating a WinUI text box can itself generate an input event. Wait for a stable editor.
        Thread.Sleep(120);
        uint stamp = CountdownWindow.LastInput();
        Thread.Sleep(130);
        if (!Focused(editor) || pointer != System.Windows.Forms.Cursor.Position || CountdownWindow.LastInput() != stamp)
            throw new InvalidOperationException("输入框打开后焦点或键鼠状态改变，未继续操作。");
        return stamp;
    }
    bool Dispatch(Frame state, string prompt, Task<string> response)
    {
        var pointer = System.Windows.Forms.Cursor.Position;
        string previous = IsOwnDraft(state) ? TimedOut.Text : "";
        var editor = Editor(state, previous);
        uint stamp = AfterFocus(editor, pointer);
        if (response.IsCompleted) return false;
        var field = Value(editor.Edit);
        if (field.Current.IsReadOnly) throw new InvalidOperationException("输入框目前只读，未发送任务。");
        if (!String.Equals(field.Current.Value, previous, StringComparison.Ordinal))
            throw new InvalidOperationException("输入内容有变化，已保留，未继续操作。");
        bool attempted = false;
        try
        {
            field.SetValue(prompt);
            Thread.Sleep(200);
            var ready = Read();
            if (!Focused(ready) || ready.Host != editor.Host || ready.Working || ready.Setup || ready.Ambiguous || ready.Menu ||
                Value(ready.Edit).Current.Value != prompt || CountdownWindow.LastInput() != stamp)
                throw new InvalidOperationException("文本回读或焦点检查未通过，未发送任务。");
            if (response.IsCompleted) return false;
            Send("attempt");
            Key(ready, 13, stamp);
            attempted = true;
            return true;
        }
        finally
        {
            // Never erase a changed draft, and never send a second Enter after an uncertain outcome.
            if (!attempted && Alive())
            {
                var current = Read();
                if (current.Host == editor.Host && current.Edit != null && !current.Working &&
                    !current.Setup && !current.Menu && !current.Ambiguous && Value(current.Edit).Current.Value == prompt)
                    Value(current.Edit).SetValue(previous);
            }
        }
    }
    string HideComposer(Frame state)
    {
        // Skydive exposes its close button on hover only. Confirm the hit, then use UIA Invoke.
        // No mouse button or keyboard event is sent to an arbitrary screen coordinate.
        var bounds = (state.Edit ?? state.Rest).Current.BoundingRectangle;
        if (bounds.IsEmpty) return "unconfirmed";
        var point = new System.Drawing.Point((int)(bounds.X + bounds.Width / 2), (int)(bounds.Y + bounds.Height / 2));
        var original = System.Windows.Forms.Cursor.Position;
        if (Owner(WindowFromPoint(point)) != pid || GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0)
        {
            Send("note 浮窗被遮挡或鼠标按键仍处于按下状态，未收起。");
            return "preserved";
        }
        try
        {
            if (state.Hide == null) System.Windows.Forms.Cursor.Position = point;
            var hover = WaitFor(f => f.Hide != null || f.Busy, 1600);
            if (hover.Host != state.Host || hover.Busy || hover.Hide == null ||
                (state.Hide == null && System.Windows.Forms.Cursor.Position != point))
            {
                Send("note 未能安全识别收起按钮或窗口状态已改变。");
                return "preserved";
            }
            Click(hover.Hide);
        }
        finally
        {
            if (System.Windows.Forms.Cursor.Position == point && original != point)
                System.Windows.Forms.Cursor.Position = original;
        }
        var wait = Stopwatch.StartNew();
        while (Alive() && Hosts(pid).Count != 0 && wait.ElapsedMilliseconds < 3500) Thread.Sleep(100);
        if (!Alive()) return "quit";
        return Hosts(pid).Count == 0 ? "hidden" : "unconfirmed";
    }
    string Finish(bool completed, bool observedStop, bool quit)
    {
        if (!Alive()) return "quit";
        var state = Read();
        if (state.Draft || state.Ambiguous || state.Menu || state.Setup)
        {
            Send("note " + state.BusyDetail() + "窗口已保留。");
            return "preserved";
        }
        if (state.Stop != null && observedStop)
        {
            Click(state.Stop);
            state = WaitFor(f => f.Stop == null && !f.Active, 4500);
            if (!Alive()) return "quit";
            Thread.Sleep(450);
            state = Read();
        }
        if (state.Busy)
        {
            Send("note " + state.BusyDetail() + "窗口已保留。");
            return "preserved";
        }
        if (!state.HasComposer) return Hosts(pid).Count == 0 ? "hidden" : "unconfirmed";
        if (!completed && !observedStop) return "unconfirmed";
        if (!quit || !completed) return HideComposer(state);
        // Select the verified native Quit command, never close ChatGPT or terminate a process by name.
        var pointer = System.Windows.Forms.Cursor.Position;
        var editor = Editor(state);
        uint stamp = AfterFocus(editor, pointer);
        Key(editor, 0x5D, stamp);
        // VK_APPS itself advances GetLastInputInfo. Compare subsequent input to the key release.
        Thread.Sleep(90);
        stamp = CountdownWindow.LastInput();
        var menu = WaitFor(f => f.Quit != null, 1900);
        if (menu.Quit == null || menu.Draft || menu.Stop != null || menu.Ambiguous ||
            GetForegroundWindow() != editor.Host || CountdownWindow.LastInput() != stamp)
        {
            Send("note 退出菜单未出现、焦点改变或检测到新输入，已保留 Skydive。");
            return "preserved";
        }
        try { Click(menu.Quit); }
        catch (ElementNotAvailableException) { /* WinUI may destroy the menu during Invoke. */ }
        var exitWait = Stopwatch.StartNew();
        while (Alive() && exitWait.ElapsedMilliseconds < 5000) Thread.Sleep(100);
        return Alive() ? "unconfirmed" : "quit";
    }
    // Retry UI discovery before touching the editor. Once we emit "attempt",
    // recovery is observation-only and never crosses to another process.
    internal sealed class Recovery
    {
        readonly int limit;
        long since = -1, next;
        int delay;
        internal Recovery(int seconds) { limit = seconds * 1000; }
        internal bool Waiting { get { return since >= 0; } }
        internal bool Expired(long now) { return Waiting && now - since >= limit; }
        internal int SleepFor(long now)
        {
            if (!Waiting) return 0;
            return (int)Math.Max(0, Math.Min(200, Math.Min(next, since + limit) - now));
        }
        internal void Miss(long now)
        {
            if (!Waiting) { since = now; delay = 750; }
            next = now + delay;
            delay = Math.Min(6000, delay * 2);
        }
        internal void Reset() { since = -1; }
    }
    static bool Transient(COMException ex)
    {
        const int RpcDisconnected = unchecked((int)0x80010108);
        const int ServerUnavailable = unchecked((int)0x800706BA);
        const int ElementGone = unchecked((int)0x80040201);
        return ex.ErrorCode == RpcDisconnected || ex.ErrorCode == ServerUnavailable || ex.ErrorCode == ElementGone;
    }
    Frame Discover(Request request, Task<string> response)
    {
        var timer = Stopwatch.StartNew();
        var recovery = new Recovery(request.reconnect);
        int reported = 0;
        bool woke = false;
        while (!response.IsCompleted)
        {
            int sleep = recovery.SleepFor(timer.ElapsedMilliseconds);
            if (sleep > 0) { Thread.Sleep(sleep); continue; }
            if (recovery.Expired(timer.ElapsedMilliseconds)) break;
            if (recovery.Waiting) Send("retry");
            if (!Alive()) Bind();
            if (!woke && !request.check && recovery.Waiting && (!Alive() || Hosts(pid).Count == 0))
            {
                Send("wake");
                woke = true;
            }
            if (Alive())
            {
                if (pid != reported) { Send("pid " + pid); reported = pid; }
                var frame = WaitFor(s => response.IsCompleted || s.HasComposer || s.Busy, request.check ? 800 : 450);
                if (frame.HasComposer || frame.Busy)
                {
                    if (recovery.Waiting) Send("note 已重新识别 Skydive，尚未发送任务。");
                    return frame;
                }
            }
            if (request.check) break;
            if (!recovery.Waiting)
                Send("note 暂时无法读取浮窗，正在等待重连。");
            recovery.Miss(timer.ElapsedMilliseconds);
        }
        return null;
    }
    internal void Run(Request request, string code, Task<string> response, StreamWriter writer)
    {
        output = writer;
        try
        {
            var initial = Discover(request, response);
            if (response.IsCompleted) { Send("end untouched"); return; }
            if (initial == null)
            {
                Send("disconnected 无法读取 Skydive 控件，未发送任务。请检查桌面和连接状态。");
                return;
            }
            if (initial.Setup)
            {
                Send("setup Skydive 显示设置向导。请先在本机完成设置，再发送任务。本次未发送。");
                return;
            }
            if (IsOwnDraft(initial))
            {
                if (request.check)
                {
                    Send("ready 已识别本会话上次未回传的测试草稿，检查未改动内容。仅下一条不同的测试可以接续。");
                    return;
                }
                if (SkydiveTest.Prompt(request.task, TimedOut.Code) == TimedOut.Text)
                {
                    Send("busy 上一条测试未回传，未重复发送相同指令。请先查看现场，再从新的断点继续。");
                    return;
                }
                Send("note 识别到本会话未回传后恢复的原文，准备接续新的测试，不重发旧任务。");
            }
            else if (initial.Busy)
            {
                Send("busy " + initial.BusyDetail());
                return;
            }
            if (request.check) { Send("ready 已识别空闲的 Skydive 输入控件，未发送任务。"); return; }
            if (System.Windows.Forms.Cursor.Position != new System.Drawing.Point(request.cursorX, request.cursorY))
                throw new InvalidOperationException("倒计时结束后鼠标位置发生变化，未发送任务。");
            string prompt = SkydiveTest.Prompt(request.task, code);
            if (!Dispatch(initial, prompt, response)) { Send("end untouched"); return; }
            Submitted = new Submission(pid, birth, code, prompt);
            Observe(request, response);
        }
        catch (Exception ex)
        {
            try { Send("error " + ex.Message); }
            catch (IOException) { }
        }
    }

    void Observe(Request request, Task<string> response)
    {
        var timer = Stopwatch.StartNew();
        var recovery = new Recovery(request.reconnect);
        bool observed = false, acknowledged = false, working = false, returnedIdle = false;
        bool interrupted = false;
        while (!response.IsCompleted && timer.Elapsed.TotalSeconds < request.timeout + 3)
        {
            int sleep = recovery.SleepFor(timer.ElapsedMilliseconds);
            if (sleep > 0) { Thread.Sleep(sleep); continue; }
            if (recovery.Expired(timer.ElapsedMilliseconds))
            {
                Send("note 恢复等待已到期，未重发任务，也未接管其他窗口。");
                Send("end " + (returnedIdle ? "stopped" : "unconfirmed"));
                return;
            }
            if (recovery.Waiting) Send("retry");
            Frame current = null;
            if (Alive())
            {
                try { current = Read(); }
                catch (ElementNotAvailableException) { }
                catch (COMException ex) { if (!Transient(ex)) throw; }
            }
            if (current != null && current.Working)
            {
                if (returnedIdle)
                {
                    Send("note 窗口空闲后出现新的活动，保留新任务。");
                    Send("end preserved");
                    return;
                }
                if (recovery.Waiting) Send("note 已恢复对原 Skydive 进程的观察，没有重复发送。");
                recovery.Reset();
                working = true;
                if (current.Stop != null && !interrupted) observed = true;
            }
            else if (current == null || !current.HasComposer || working || timer.Elapsed.TotalSeconds >= 12)
            {
                if (working && current != null && current.HasComposer && !current.Busy) returnedIdle = true;
                if (!recovery.Waiting) Send("note 等待原连接恢复或本次回传，不重复提交。");
                interrupted = true;
                observed = false;
                recovery.Miss(timer.ElapsedMilliseconds);
            }
            if (!acknowledged && (working || (current != null && current.HasComposer && !current.Draft && timer.ElapsedMilliseconds > 600)))
            {
                Send("sent");
                acknowledged = true;
            }
            Thread.Sleep(acknowledged ? 350 : 120);
        }
        bool done = response.Status == TaskStatus.RanToCompletion && response.Result == "done";
        if (!Alive() || (interrupted && !done))
        {
            Send("note 无法确认任务归属，保留现场。");
            Send("end unconfirmed");
            return;
        }
        Send("end " + Finish(done, observed, request.quit));
    }
}
