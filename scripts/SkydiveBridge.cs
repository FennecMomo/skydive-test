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
            if (state.Setup)
            {
                result.status = state.GuideButton == null && !state.GuidePage ? "needs_authorization" : "setup_required";
                result.Note(result.status == "needs_authorization" ? "当前权限无法读取引导控件。" : "检测到引导页，检查模式不会操作。");
                return;
            }
            if (state.Busy) { result.lastNotice = state.Notice; result.status = state.Notice ?? "busy"; result.Note(state.BusyDetail()); return; }
            if (state.HasComposer) { result.status = "ready"; return; }
            if (!probe.Alive() || Hosts(probe.pid).Count == 0) { result.status = "unavailable"; return; }
        }
        catch (UnauthorizedAccessException) { }
        catch (System.ComponentModel.Win32Exception ex) { if (ex.NativeErrorCode != 5) throw; }
        catch (COMException ex) { if (ex.ErrorCode != unchecked((int)0x80070005)) throw; }
        result.status = "needs_authorization";
        result.Note(result.Progress==null
            ? "已找到浮窗，普通权限暂时看不到操作控件。可用 -OpenSession 打开授权窗口。"
            : "普通权限无法读取浮窗，请在 Skydive Service 的测试授权页确认。");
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
        internal AutomationElement Rest, Edit, Stop, Quit, Hide, Submit;
        internal IntPtr SubmitHost;
        internal bool Draft, Active, Menu, Ambiguous, Setup;
        internal IntPtr GuideHost, HeadingHost;
        internal AutomationElement GuideButton;
        internal string GuideLabel, Heading;
        internal bool GuidePage, NeedsConsent;
        internal void SetupOn(IntPtr h)
        {
            if (GuideHost != IntPtr.Zero && GuideHost != h) Ambiguous = true;
            GuideHost = h;
            Setup = true;
        }
        internal string Notice, ActionName;
        internal AutomationElement ActionButton;
        internal IntPtr ActionHost, NoticeHost;
        internal string DraftText;
        internal string Spoken;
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
            if (Notice != null) reasons.Add(Notice);
            else if (ActionButton != null) reasons.Add("有待处理的提示");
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
        internal bool Busy { get { return Draft || Working || Menu || Ambiguous || Setup || Notice != null || ActionButton != null; } }
    }
    static ValuePattern Value(AutomationElement edit) { return (ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern); }
    static void Click(AutomationElement item)
    {
        if (item == null || !item.Current.IsEnabled || item.Current.IsOffscreen)
            throw new InvalidOperationException("Skydive 控件已不可操作。");
        ((InvokePattern)item.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
    }
    internal static string VisibleSpeech(string id,string text)
    {
        if(String.IsNullOrWhiteSpace(text)||text.Length>240)return null;
        string s=text.Trim();
        if(s.StartsWith("【播报】",StringComparison.Ordinal))s=s.Substring(4).Trim();
        else if(id!="WorkingTitle" && id!="AssistantMessage" && id!="ProgressMessage")return null;
        if(s.Length==0||s.Length>100||s=="Working"||s=="正在工作"||s.Contains("【播报】")||
            Recovery.Classify(s)!=null||s.Any(Char.IsControl))return null;
        return s;
    }
    Frame Read(bool captureSpeech=false)
    {
        var state = new Frame();
        if (!Alive()) return state;
        foreach (var h in Hosts(pid))
        {
            var root = AutomationElement.FromHandle(h);
            if (new[]{"Set Up Skydive","设置 Skydive","設定 Skydive"}.Contains(root.Current.Name)) state.SetupOn(h);
            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, Condition.TrueCondition))
            {
                var info = e.Current;
                if (info.IsOffscreen || info.ProcessId != pid) continue;
                string id = info.AutomationId;
                if (captureSpeech && info.ControlType==ControlType.Text && !info.IsPassword && id!="SavedDraft" && id!="TaskText"){
                    string speech=VisibleSpeech(id,info.Name);
                    if(speech!=null)state.Spoken=speech;
                }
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
                if (id == "PageScroll") { state.SetupOn(h); state.GuidePage = true; }
                if (id == "Heading" || id == "ShortcutHeading" || id == "TaskbarHeading" || id == "VoiceInstruction")
                {
                    // The feedback form also has a Heading. It is not an onboarding page.
                    if (state.HeadingHost != IntPtr.Zero && state.HeadingHost != h) state.Ambiguous = true;
                    state.HeadingHost = h;
                    state.Heading = info.Name;
                }
                if (id == "Next" && info.ControlType == ControlType.Button)
                {
                    state.SetupOn(h);
                    if (state.GuideButton != null) state.Ambiguous = true;
                    state.GuideButton = e;
                    state.GuideLabel = info.Name;
                }
                if (id == "Privacy" || id == "CaptureWaiting" || id == "ScreenAccess" ||
                    id == "ShortcutChoices" || id == "ControlSpace" || id == "ControlShiftSpace" || id == "ControlAltSpace" ||
                    info.IsPassword) state.NeedsConsent = true;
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
            !frame.Menu && !frame.Ambiguous && !frame.Setup && frame.Notice == null && frame.ActionButton == null &&
            TimedOut.Matches(pid, birth, frame.DraftText);
    }
    Frame Editor(Frame start, string previous = "")
    {
        if (start.Busy && (previous.Length == 0 || !IsOwnDraft(start)))
            throw new InvalidOperationException("检测到草稿、活动任务或打开的菜单，已保留。");
        if (start.Rest != null) Click(start.Rest);
        else if (start.Edit != null && !Focused(start)) start.Edit.SetFocus();
        var state = WaitFor(s => Focused(s) || (s.Busy && !IsOwnDraft(s)), 2200);
        if (!Focused(state) && !state.Busy && state.HasComposer && state.Host == start.Host)
            throw new FocusChangedException();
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
            throw new FocusChangedException();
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
    sealed class FocusChangedException : InvalidOperationException
    {
        internal FocusChangedException() : base("投送前输入或焦点改变，未发送任务。") {}
    }
    bool Dispatch(Frame state, string prompt, Task<string> response, uint expectedStamp, out bool retrySafe)
    {
        retrySafe = true;
        if (CountdownWindow.LastInput()!=expectedStamp) throw new FocusChangedException();
        string previous = IsOwnDraft(state) ? TimedOut.Text : "";
        if ((state.Busy && previous.Length == 0) || !state.HasComposer) throw new InvalidOperationException("提交前窗口状态已变，未发送。");
        var pointer = System.Windows.Forms.Cursor.Position;
        // An already visible composer can accept UIA input without taking focus.
        // Never fall back to a global key in that case.
        bool background = previous.Length == 0 && state.Edit != null && !Focused(state) && SendButton(state) != null;
        var foreground = GetForegroundWindow();
        var editor = background ? state : Editor(state, previous);
        uint stamp = background ? CountdownWindow.LastInput() : AfterFocus(editor, pointer);
        var editorId = editor.Edit.GetRuntimeId();
        var buttonId = background ? editor.Submit.GetRuntimeId() : null;
        if (response.IsCompleted) return false;
        var field = Value(editor.Edit);
        if (field.Current.IsReadOnly) throw new InvalidOperationException("输入框目前只读，未发送任务。");
        if (!String.Equals(field.Current.Value, previous, StringComparison.Ordinal))
            throw new InvalidOperationException("输入内容有变化，已保留，未继续操作。");
        bool attempted = false;
        try
        {
            retrySafe = false;
            field.SetValue(prompt);
            Thread.Sleep(200);
            var ready = Read();
            var button = SendButton(ready);
            bool target = background
                ? button != null && buttonId.SequenceEqual(ready.Submit.GetRuntimeId()) && GetForegroundWindow() == foreground
                : Focused(ready);
            if (!target || CountdownWindow.LastInput()!=stamp || pointer!=System.Windows.Forms.Cursor.Position)
                throw new FocusChangedException();
            if (!Alive() || ready.Edit == null || ready.Host != editor.Host || Owner(ready.Host) != pid ||
                ready.Working || ready.Notice != null || ready.ActionButton != null || ready.Ambiguous || ready.Menu || ready.Setup || !ready.Edit.Current.IsEnabled ||
                !editorId.SequenceEqual(ready.Edit.GetRuntimeId()) || Value(ready.Edit).Current.Value != prompt ||
                (ready.Submit != null && (ready.SubmitHost != ready.Host || !ready.Submit.Current.IsEnabled)) ||
                CountdownWindow.LastInput() != stamp || pointer != System.Windows.Forms.Cursor.Position)
                throw new InvalidOperationException("文本回读或焦点检查未通过，未发送任务。");
            if (response.IsCompleted) return false;
            IntPtr focus = button == null ? FocusHandle(ready) : IntPtr.Zero;
            if (CountdownWindow.LastInput() != stamp || new[] { 1, 2, 16, 17, 18, 91, 92 }.Any(k => GetAsyncKeyState(k) < 0))
                throw new FocusChangedException();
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
                    current.Notice == null && current.ActionButton == null &&
                    !current.Menu && !current.Setup && editorId.SequenceEqual(current.Edit.GetRuntimeId()) && Value(current.Edit).Current.Value == prompt)
                {
                    Value(current.Edit).SetValue(previous);
                    retrySafe = Value(current.Edit).Current.Value == previous;
                }
            }
        }
    }
    string HideComposer(Frame state)
    {
        // Some builds expose Close only on hover. Do not move the user's cursor to reveal it.
        var current=Read();
        if (current.Busy || current.Host!=state.Host || !current.HasComposer) return "preserved";
        if (current.Hide==null || !current.Hide.Current.IsEnabled)
        {
            Send("note 浮窗已空闲，关闭按钮未显示，已保留浮窗。");
            return "idle_visible";
        }
        Click(current.Hide);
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
    internal sealed class Reconnect
    {
        readonly int limit;
        long since = -1, next;
        int delay;
        internal Reconnect(int seconds) { limit = seconds * 1000; }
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
    internal static bool MayAdvance(string action, string heading, bool consent)
    {
        if (consent || String.IsNullOrWhiteSpace(action)) return false;
        string page = (heading ?? "").Trim().ToLowerInvariant();
        if (new[]{"sign in","sign-in","log in","permission","allow ","access","privacy","purchase","agree","subscription",
                  "recording","payment","account","terms","登录","授权","权限","隐私","允许","订阅","购买","同意",
                  "付款","帐号","账号","录制","条款"}.Any(page.Contains)) return false;
        switch (action.Trim().ToLowerInvariant())
        {
            case "skip": case "skip tutorial": case "skip for now": case "skip practice":
            case "跳过": case "跳过教程": case "跳过练习": case "暂时跳过": case "略過": return true;
            case "next": case "continue": case "got it": case "finish": case "done": case "get started":
            case "下一步": case "继续": case "知道了": case "完成": case "开始使用": case "繼續":
                return new[]{"skydive","practice","try it","press ","your first task","taskbar","keyboard shortcut","how to stop",
                    "快捷键","按下","任务栏","练习","试一试","新手引导","操作演示","停止操作"}.Any(page.Contains);
            default: return false;
        }
    }
    static bool CanAdvance(Frame f)
    {
        return f.Setup && f.GuideButton != null && (f.GuidePage || f.HeadingHost == f.GuideHost) &&
            (f.HeadingHost == IntPtr.Zero || f.HeadingHost == f.GuideHost) && !f.HasComposer && !f.Working && !f.Menu &&
            !f.Draft && !f.Ambiguous && f.Notice == null && f.ActionButton == null &&
            MayAdvance(f.GuideLabel, f.Heading, f.NeedsConsent) && f.GuideButton.Current.IsEnabled;
    }
    Frame Navigate(Frame f, Task<string> response)
    {
        var seen = new HashSet<string>();
        var stamp = CountdownWindow.LastInput();
        while (f.Setup && Alive() && !response.IsCompleted && seen.Count < 10)
        {
            if (!CanAdvance(f))
            {
                f = WaitFor(x => !x.Setup && x.HasComposer || CanAdvance(x) || response.IsCompleted, 1200);
                if (!CanAdvance(f)) break;
            }
            var key = f.Heading + "\n" + f.GuideLabel;
            if (!seen.Add(key)) break;
            var confirm = Read();
            if (!CanAdvance(confirm) || f.GuideHost != confirm.GuideHost || Owner(confirm.GuideHost) != pid ||
                confirm.Heading != f.Heading || confirm.GuideLabel != f.GuideLabel ||
                !confirm.GuideButton.GetRuntimeId().SequenceEqual(f.GuideButton.GetRuntimeId()) ||
                response.IsCompleted || CountdownWindow.LastInput() != stamp) return confirm;
            Click(confirm.GuideButton);
            Send("guide");
            Thread.Sleep(240);
            f = WaitFor(x => response.IsCompleted || x.HasComposer ||
                x.Setup && x.GuideButton != null && x.Heading + "\n" + x.GuideLabel != key, 2600);
        }
        return f;
    }
    Frame Discover(Request request, Task<string> response)
    {
        var timer = Stopwatch.StartNew();
        var recovery = new Reconnect(request.reconnect);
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
    internal void Run(Request request, string code, ref Task<string> response, StreamReader input, StreamWriter writer)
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
            if (initial.Setup && !request.check)
            {
                initial = Navigate(initial, response);
                if (response.IsCompleted) { Send("end untouched"); return; }
                if (!initial.Setup && !initial.HasComposer && !initial.Busy)
                {
                    Send("wake");
                    initial = Discover(request,response);
                    if (initial == null) { Send("disconnected 引导结束后没有找到输入框，未发送任务。"); return; }
                }
            }
            if (initial.Setup)
            {
                Send("setup Skydive 需要本人确认或当前引导页无法识别，已保留现场，未发送任务。");
                return;
            }
            if (initial.Notice != null) Send("notice " + initial.Notice);
            if (IsOwnDraft(initial))
            {
                if (request.check)
                {
                    Send("ready 已识别本会话上次未回传的测试草稿，检查未改动内容。仅下一条不同的测试可以接续。");
                    return;
                }
                if (SkydiveTest.Prompt(request, TimedOut.Code) == TimedOut.Text)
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
            Send("plan");
            if (response.GetAwaiter().GetResult() != "go") { Send("end untouched"); return; }
            response = input.ReadLineAsync();
            var pointer = new System.Drawing.Point(request.cursorX, request.cursorY);
            uint stamp = request.inputStamp;
            string priorSpeech=null;
            bool changed = System.Windows.Forms.Cursor.Position!=pointer || CountdownWindow.LastInput()!=stamp;
            string prompt = SkydiveTest.Prompt(request,code);
            var wait=Stopwatch.StartNew();
            for(int trial=0;;trial++)
            {
                if(changed)
                {
                    Send("focus_wait");
                    int quiet = request.sendMode=="Idle" ? request.idleSeconds : 2;
                    while(!CountdownWindow.IsIdle(quiet,out stamp))
                    {
                        if(response.IsCompleted){Send("end untouched");return;}
                        if(wait.Elapsed.TotalSeconds>quiet+30)throw new InvalidOperationException("用户仍在操作，未发送任务。");
                        Thread.Sleep(100);
                    }
                }
                if(response.IsCompleted){Send("end untouched");return;}
                bool retrySafe = false;
                try
                {
                    var target=Read(request.showPet);
                    priorSpeech=target.Spoken;
                    if(!Dispatch(target,prompt,response,stamp,out retrySafe)){Send("end untouched");return;}
                    break;
                }
                catch (FocusChangedException)
                {
                    // Do not risk replaying text that was submitted or changed by the user.
                    if (!retrySafe || trial>=1 || !Alive() || Read().Busy) throw;
                    changed=true;
                }
            }
            Submitted = new Submission(pid, birth, code, prompt);
            Observe(request, response,priorSpeech);
        }
        catch (Exception ex)
        {
            try { Send("error " + ex.Message); }
            catch (IOException) { }
        }
    }

    void Observe(Request request, Task<string> response,string previousSpeech)
    {
        var timer = Stopwatch.StartNew();
        bool observed = false, acknowledged = false, working = false, returnedIdle = false;
        long idleSince = -1;
        uint idleStamp = 0;
        string notice = null;
        var recovery = new Recovery(request.retries, request.continues);
        uint inputStamp = CountdownWindow.LastInput();
        long restoredAt = -1;
        var reconnect = new Reconnect(request.reconnect);
        bool interrupted = false;
        while (!response.IsCompleted && timer.Elapsed.TotalSeconds < request.timeout + 3)
        {
            int pause = reconnect.SleepFor(timer.ElapsedMilliseconds);
            if (pause > 0) { Thread.Sleep(pause); continue; }
            if (reconnect.Expired(timer.ElapsedMilliseconds)) { Send("end unconfirmed"); return; }
            if (reconnect.Waiting) Send("retry");
            Frame current = null;
            if (Alive())
            {
                try { current = Read(request.showPet); }
                catch (ElementNotAvailableException) { }
                catch (COMException ex) { if (!Transient(ex)) throw; }
            }
            if (current == null || (!current.HasComposer && !current.Busy))
            {
                if (!reconnect.Waiting) Send("note 等待原连接恢复或本次回传，不重复提交。");
                reconnect.Miss(timer.ElapsedMilliseconds);
                interrupted = true;
                observed = false;
                continue;
            }
            if (reconnect.Waiting) Send("note 已恢复对原进程的观察。");
            reconnect.Reset();
            long now = timer.ElapsedMilliseconds;
            // WinUI can briefly recreate the composer between Working and a connection prompt.
            // A settled idle period or any fresh desktop input ends ownership of that turn.
            if (idleSince >= 0 && (now - idleSince >= 1100 || CountdownWindow.LastInput() != idleStamp))
                returnedIdle = true;
            if(request.showPet && !returnedIdle && !response.IsCompleted && current.Working &&
               !current.Setup && !current.Ambiguous && !current.NeedsConsent && current.Notice==null &&
               current.Spoken!=null && current.Spoken!=previousSpeech && !request.task.Contains(current.Spoken)){
                previousSpeech=current.Spoken;
                Send("speech "+current.Spoken);
            }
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
                Submitted != null && Submitted.Matches(pid, birth, Value(current.Edit).Current.Value))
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
                if (!interrupted && current.Stop != null) observed = true;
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
        if (interrupted && !done || response.Status != TaskStatus.RanToCompletion || response.Result == "preserve" || response.Result == null)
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
}
