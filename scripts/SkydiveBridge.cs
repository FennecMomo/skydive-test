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
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(int thread, ref ThreadFocus info);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint mode);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")] static extern bool PostMessage(IntPtr h, uint message, IntPtr vk, IntPtr data);
    [StructLayout(LayoutKind.Sequential)]
    struct ThreadFocus
    {
        internal int size, flags;
        internal IntPtr active, focus, capture, menu, moveSize, caret;
        internal int left, top, right, bottom;
    }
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
    internal static bool NeedsElevation()
    {
        var probe = new SkydiveBridge();
        try
        {
            probe.Bind();
            if (probe.existing == null) return false;
            var state = probe.Read();
            return !state.HasComposer && state.Stop == null;
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            if (e.NativeErrorCode != 5) throw;
            return true;
        }
        finally { if (probe.existing != null) probe.existing.Dispose(); }
    }

    Process existing;
    int pid;
    long birth;
    StreamWriter output;
    void Bind()
    {
        pid = Target();
        if (pid == 0) return;
        existing = Process.GetProcessById(pid);
        birth = existing.StartTime.ToFileTimeUtc();
    }
    bool Alive()
    {
        return existing != null && !existing.HasExited && existing.StartTime.ToFileTimeUtc() == birth;
    }
    void Send(string message) { output.WriteLine(message.Replace('\n', ' ').Replace('\r', ' ')); }

    sealed class Frame
    {
        internal IntPtr Host;
        internal AutomationElement Rest, Edit, Stop, Quit, Hide, Submit;
        internal IntPtr SubmitHost;
        internal bool Draft, Active, Menu, Ambiguous, Setup;
        internal string Notice, ActionName;
        internal AutomationElement ActionButton;
        internal IntPtr ActionHost, NoticeHost;
        internal bool HasComposer { get { return Rest != null || Edit != null; } }
        internal bool Working { get { return Stop != null || Active; } }
        internal bool Busy { get { return Draft || Working || Menu || Ambiguous || Setup || Notice != null || ActionButton != null; } }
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
                if ((id == "Title" || id == "WorkingTitle") && info.ControlType == ControlType.Text)
                {
                    string notice = Recovery.Classify(info.Name);
                    if (notice != null && (state.Notice != notice || state.NoticeHost != h))
                    {
                        if (state.Notice != null) state.Ambiguous = true;
                        state.Notice = notice;
                        state.NoticeHost = h;
                    }
                    if (info.Name == "Working" || info.Name == "正在工作") state.Active = true;
                }
                if (id == "Action" && info.ControlType == ControlType.Button)
                {
                    if (state.ActionButton != null) state.Ambiguous = true;
                    state.ActionButton = e;
                    state.ActionHost = h;
                    state.ActionName = info.Name;
                }
                if (info.ControlType == ControlType.Button && IsSubmit(id, info.Name))
                {
                    if (state.Submit != null) state.Ambiguous = true;
                    state.Submit = e;
                    state.SubmitHost = h;
                }
                if (id == "PageScroll" || id == "Next") state.Setup = true;
                if (id == "Stop" && info.ControlType == ControlType.Button) state.Stop = e;
                if (id == "WorkingTitle" || id == "Expand" || id == "Orb" || id == "StopHint") state.Active = true;
                if (id == "SavedDraft" && !String.IsNullOrEmpty(info.Name)) state.Draft = true;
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
                    if (Value(e).Current.Value.Length != 0) state.Draft = true;
                }
            }
        }
        return state;
    }
    bool Recover(Frame f, string action, Task<string> response, uint stamp)
    {
        if (f.ActionButton == null || f.ActionHost != f.NoticeHost || f.Ambiguous || f.Setup || f.Draft || f.Menu)
            return false;
        var next = Read();
        if (!Alive() || next.Ambiguous || next.Setup || next.Draft || next.Menu || next.ActionButton == null ||
            next.ActionHost != f.ActionHost || next.NoticeHost != f.NoticeHost || next.Notice != f.Notice ||
            Owner(next.ActionHost) != pid || !next.ActionButton.GetRuntimeId().SequenceEqual(f.ActionButton.GetRuntimeId()) ||
            Recovery.ActionFor(next.Notice, next.ActionName) != action || !next.ActionButton.Current.IsEnabled ||
            response.IsCompleted || CountdownWindow.LastInput() != stamp) return false;
        if (!Recovery.Invoke(next.ActionButton, pid, next.Notice, action)) return false;
        Send("recover " + action);
        return true;
    }
    internal static bool IsSubmit(string id, string name)
    {
        if (id == "Stop" || id == "Close" || id == "Rest" || id == "Action" || id == "Mic") return false;
        switch ((name ?? "").Trim().ToLowerInvariant())
        {
            case "send": case "submit": case "send message": case "submit instruction":
            case "发送": case "提交": case "发送消息": case "提交指令": return true;
            default: return false;
        }
    }
    static InvokePattern SendButton(Frame state)
    {
        object action;
        if (state.Submit == null || state.SubmitHost != state.Host ||
            !state.Submit.TryGetCurrentPattern(InvokePattern.Pattern, out action)) return null;
        return action as InvokePattern;
    }
    Frame WaitFor(Func<Frame, bool> condition, int milliseconds)
    {
        var timer = Stopwatch.StartNew();
        Frame state = new Frame();
        while (true)
        {
            try { state = Read(); if (condition(state) || !Alive()) return state; }
            catch (ElementNotAvailableException) { state = new Frame(); }
            if (timer.ElapsedMilliseconds >= milliseconds) return state;
            Thread.Sleep(100);
        }
    }
    bool Focused(Frame frame)
    {
        return frame.Edit != null && !frame.Ambiguous && !frame.Menu && frame.Edit.Current.IsEnabled &&
            frame.Edit.Current.HasKeyboardFocus && GetForegroundWindow() == frame.Host && Owner(frame.Host) == pid;
    }
    Frame Editor(Frame start)
    {
        if (start.Busy)
            throw new InvalidOperationException("检测到草稿、活动任务或打开的菜单，已保留。");
        if (start.Rest != null) Click(start.Rest);
        else if (start.Edit != null && !Focused(start)) start.Edit.SetFocus();
        var state = WaitFor(s => Focused(s) || s.Busy, 2200);
        if (state.Busy || !Focused(state))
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
    IntPtr FocusHandle(Frame state)
    {
        if (!Focused(state)) return IntPtr.Zero;
        int owner;
        var thread = GetWindowThreadProcessId(state.Host, out owner);
        var info = new ThreadFocus { size = Marshal.SizeOf(typeof(ThreadFocus)) };
        if (owner != pid || thread == 0 || !GetGUIThreadInfo(thread, ref info) || info.active != state.Host ||
            info.menu != IntPtr.Zero || info.focus == IntPtr.Zero || Owner(info.focus) != pid ||
            GetAncestor(info.focus, 2) != state.Host) return IntPtr.Zero;
        return info.focus;
    }
    bool Dispatch(Frame state, string prompt, Task<string> response)
    {
        if (state.Busy || !state.HasComposer) throw new InvalidOperationException("提交前窗口状态已变，未发送。");
        var pointer = System.Windows.Forms.Cursor.Position;
        // An already visible composer can accept UIA input without taking focus.
        // Never fall back to a global key in that case.
        bool background = state.Edit != null && !Focused(state) && SendButton(state) != null;
        var foreground = GetForegroundWindow();
        var editor = background ? state : Editor(state);
        uint stamp = background ? CountdownWindow.LastInput() : AfterFocus(editor, pointer);
        var editorId = editor.Edit.GetRuntimeId();
        var buttonId = background ? editor.Submit.GetRuntimeId() : null;
        if (response.IsCompleted) return false;
        var field = Value(editor.Edit);
        if (field.Current.IsReadOnly) throw new InvalidOperationException("输入框目前只读，未发送任务。");
        if (field.Current.Value.Length != 0) throw new InvalidOperationException("已有未发送草稿，未继续操作。");
        bool attempted = false;
        try
        {
            field.SetValue(prompt);
            Thread.Sleep(200);
            var ready = Read();
            var button = SendButton(ready);
            bool target = background
                ? button != null && buttonId.SequenceEqual(ready.Submit.GetRuntimeId()) && GetForegroundWindow() == foreground
                : Focused(ready);
            if (!target || !Alive() || ready.Edit == null || ready.Host != editor.Host || Owner(ready.Host) != pid ||
                ready.Working || ready.Notice != null || ready.ActionButton != null || ready.Ambiguous || ready.Menu || ready.Setup || !ready.Edit.Current.IsEnabled ||
                !editorId.SequenceEqual(ready.Edit.GetRuntimeId()) || Value(ready.Edit).Current.Value != prompt ||
                (ready.Submit != null && (ready.SubmitHost != ready.Host || !ready.Submit.Current.IsEnabled)) ||
                CountdownWindow.LastInput() != stamp || pointer != System.Windows.Forms.Cursor.Position)
                throw new InvalidOperationException("文本回读或焦点检查未通过，未发送任务。");
            if (response.IsCompleted) return false;
            IntPtr focus = button == null ? FocusHandle(ready) : IntPtr.Zero;
            if (CountdownWindow.LastInput() != stamp || new[] { 1, 2, 16, 17, 18, 91, 92 }.Any(k => GetAsyncKeyState(k) < 0))
                throw new InvalidOperationException("检测到键鼠输入，未发送。");
            Send("attempt " + (button != null ? background ? "invoke_background" : "invoke" :
                focus != IntPtr.Zero ? "post_message" : "enter"));
            attempted = true;
            if (button != null) button.Invoke();
            else if (focus != IntPtr.Zero)
            {
                // Only the verified foreground editor may receive VK_RETURN. Do not retry either message.
                if (FocusHandle(ready) != focus || CountdownWindow.LastInput() != stamp ||
                    !PostMessage(focus, 0x100, (IntPtr)13, (IntPtr)0x001C0001) ||
                    !PostMessage(focus, 0x101, (IntPtr)13, (IntPtr)0xC01C0001L))
                    throw new InvalidOperationException("未确认定向回车，保留现场，请勿重发。");
            }
            else Key(ready, 13, stamp);
            return true;
        }
        finally
        {
            // Never erase a changed draft, and never send a second Enter after an uncertain outcome.
            if (!attempted && Alive())
            {
                var current = Read();
                if (current.Host == editor.Host && current.Edit != null && !current.Working && !current.Ambiguous &&
                    editorId.SequenceEqual(current.Edit.GetRuntimeId()) && Value(current.Edit).Current.Value == prompt)
                    Value(current.Edit).SetValue("");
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
        if (state.Draft || state.Ambiguous || state.Menu || state.Setup || state.Notice != null || state.ActionButton != null)
        {
            Send("note 窗口含有草稿、额外输入框或菜单，未自动关闭。");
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
            Send("note Skydive 尚未恢复空闲，为保留当前任务未退出。");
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
        return existing.WaitForExit(5000) ? "quit" : "unconfirmed";
    }
    internal void Run(Request request, StreamReader input, StreamWriter writer)
    {
        output = writer;
        try
        {
            Bind();
            if (!Alive()) throw new InvalidOperationException("未检测到 Skydive。");
            Send("pid " + pid);
            var initial = WaitFor(s => s.HasComposer || s.Busy, request.check ? 800 : 4500);
            if (initial.Setup)
            {
                Send("setup Skydive 显示设置向导。请先在本机完成设置，再发送任务。本次未发送。");
                return;
            }
            if (initial.Notice != null) Send("notice " + initial.Notice);
            if (initial.Busy)
            {
                Send("busy " + (initial.Notice != null ? "已有其他任务的提示，未点击或提交。" :
                    initial.Draft ? "Skydive 有未发送的草稿，已保留。" : "Skydive 正在工作或菜单已打开，未接管。"));
                return;
            }
            if (!initial.HasComposer)
            {
                Send("error 未识别到 Skydive 的输入框。请检查首次设置、桌面状态和权限。");
                return;
            }
            if (request.check) { Send("ready 已识别空闲的 Skydive 输入控件，未发送任务。"); return; }
            Send("plan");
            if (input.ReadLine() != "go") return;
            var response = input.ReadLineAsync();
            if (response.IsCompleted) { Send("end untouched"); return; }
            if (System.Windows.Forms.Cursor.Position != new System.Drawing.Point(request.cursorX, request.cursorY))
                throw new InvalidOperationException("倒计时结束后鼠标位置发生变化，未发送任务。");
            if (!Dispatch(Read(), request.task, response)) { Send("end untouched"); return; }
            var timer = Stopwatch.StartNew();
            bool observed = false, acknowledged = false, working = false, returnedIdle = false;
            long idleSince = -1;
            uint idleStamp = 0;
            string notice = null;
            var recovery = new Recovery(request.retries, request.continues);
            uint inputStamp = CountdownWindow.LastInput();
            long restoredAt = -1;
            while (Alive() && timer.Elapsed.TotalSeconds < request.timeout + 3)
            {
                Frame current;
                try { current = Read(); }
                catch (ElementNotAvailableException) { Thread.Sleep(120); continue; }
                long now = timer.ElapsedMilliseconds;
                // WinUI can briefly recreate the composer between Working and a connection prompt.
                // A settled idle period or any fresh desktop input ends ownership of that turn.
                if (idleSince >= 0 && (now - idleSince >= 1100 || CountdownWindow.LastInput() != idleStamp))
                    returnedIdle = true;
                string action = recovery.Decide(current.Notice, current.ActionName, now);
                if (current.Notice != null && !response.IsCompleted)
                {
                    idleSince = -1;
                    if (current.Notice != notice)
                    {
                        notice = current.Notice;
                        Send("notice " + notice);
                    }
                    if (action != null)
                    {
                        bool invoked = false;
                        if (!returnedIdle && now < request.timeout * 1000L && (action == "retry" || action == "continue"))
                        {
                            try { invoked = Recover(current, action, response, inputStamp); }
                            catch (ElementNotAvailableException) { /* An uncertain invocation must not be repeated. */ }
                            catch (COMException) { }
                        }
                        if (!invoked)
                        {
                            Send("halt " + (action == "retry" || action == "continue" ? "changed" : action));
                            Send("end preserved");
                            return;
                        }
                        recovery.Mark(action, now);
                        restoredAt = now;
                    }
                    Thread.Sleep(180);
                    continue;
                }
                if (response.IsCompleted) break;
                inputStamp = CountdownWindow.LastInput();
                if (current.Draft && current.Edit != null && !current.Working && timer.ElapsedMilliseconds > 1500 &&
                    Value(current.Edit).Current.Value == request.task)
                {
                    Send("notice draft_returned");
                    Send("end preserved");
                    return;
                }
                if (current.Working)
                {
                    if (returnedIdle)
                    {
                        Send("note 窗口空闲后出现新的活动，已停止等待并保留新任务。");
                        Send("end preserved");
                        return;
                    }
                    idleSince = -1;
                    working = true;
                    if (current.Stop != null) observed = true;
                }
                else if (working && current.HasComposer && !current.Busy && (restoredAt < 0 || now - restoredAt > 1600))
                {
                    if (idleSince < 0)
                    {
                        idleSince = now;
                        idleStamp = CountdownWindow.LastInput();
                    }
                    observed = false;
                    if (!response.IsCompleted && timer.ElapsedMilliseconds - idleSince > (request.replyMode == "Title" ? 6500 : 3800))
                    {
                        Send("end stopped");
                        return;
                    }
                }
                if (!acknowledged && (working || (current.HasComposer && !current.Busy && timer.ElapsedMilliseconds > 600)))
                {
                    Send("sent");
                    acknowledged = true;
                }
                if (!acknowledged && now - Math.Max(0, restoredAt) > 12000)
                {
                    Send("note 未确认 Skydive 接受指令，请核对当前窗口，不要重复发送。");
                    Send("end unconfirmed");
                    return;
                }
                Thread.Sleep(acknowledged ? 380 : 120);
            }
            bool done = response.Status == TaskStatus.RanToCompletion && response.Result == "done";
            if (response.Status != TaskStatus.RanToCompletion || response.Result == "preserve" || response.Result == null)
            {
                Send("end preserved");
                return;
            }
            if (request.replyMode == "Title" || notice != null && !done)
            {
                // A committed result is already final. Never send Stop to a later task.
                if (!done) { Send("end preserved"); return; }
                WaitFor(f => !f.Working, 3000);
                observed = false;
            }
            Send("end " + Finish(done, observed, request.quit));
        }
        catch (Exception ex)
        {
            try { Send("error " + ex.Message); }
            catch (IOException) { }
        }
        finally { if (existing != null) existing.Dispose(); }
    }
}
