using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

// Evidence is collected by the caller. Neither expected values nor log paths go to Skydive.
sealed class Evidence
{
    public string window, expectedText, control, state, logPath, logContains;
    public int targetPid;
    public long boundHandle, boundBirth;

    IntPtr handle;
    int owner;
    long started;
    long offset;
    byte[] tail;

    internal bool Requested { get { return window != null || logPath != null; } }
    internal bool HasExpectation { get { return expectedText != null || control != null || logPath != null; } }
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder title, int length);
    delegate bool Visitor(IntPtr h, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumWindows(Visitor callback, IntPtr param);

    internal bool Bind()
    {
        int count = 0, pid = 0;
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr param)
        {
            if (!IsWindowVisible(h)) return true;
            var name = new StringBuilder(1024);
            GetWindowText(h, name, name.Capacity);
            if (name.ToString() != window) return true;
            int candidate;
            GetWindowThreadProcessId(h, out candidate);
            if (targetPid > 0 && candidate != targetPid) return true;
            count++;
            pid = candidate;
            found = h;
            return count == 1;
        }, IntPtr.Zero);
        if (count != 1 || IsIconic(found)) return false;
        using (var process = Process.GetProcessById(pid))
        {
            long birth = process.StartTime.ToFileTimeUtc();
            if (boundHandle != 0 && (found.ToInt64() != boundHandle || birth != boundBirth)) return false;
            if (handle != IntPtr.Zero) return handle == found && owner == pid && started == birth;
            handle = found;
            owner = pid;
            started = birth;
            return true;
        }
    }
    bool Matches()
    {
        var root = AutomationElement.FromHandle(handle);
        var visible = new AndCondition(
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
            new PropertyCondition(AutomationElement.IsPasswordProperty, false),
            new PropertyCondition(AutomationElement.ProcessIdProperty, owner));
        if (expectedText != null && root.FindFirst(TreeScope.Descendants, new AndCondition(visible, new OrCondition(
            new PropertyCondition(AutomationElement.NameProperty, expectedText),
            new PropertyCondition(ValuePattern.ValueProperty, expectedText)))) == null) return false;
        if (control == null) return true;
        var controls = root.FindAll(TreeScope.Descendants, new AndCondition(visible,
            new PropertyCondition(AutomationElement.NameProperty, control)));
        if (controls.Count != 1) return false;
        var el = controls[0];
        object p;
        switch (state)
        {
            case "enabled": case "disabled": return el.Current.IsEnabled == (state == "enabled");
            case "checked": case "unchecked":
                return el.TryGetCurrentPattern(TogglePattern.Pattern, out p) &&
                    ((TogglePattern)p).Current.ToggleState == (state == "checked" ? ToggleState.On : ToggleState.Off);
            case "selected": case "unselected":
                return el.TryGetCurrentPattern(SelectionItemPattern.Pattern, out p) &&
                    ((SelectionItemPattern)p).Current.IsSelected == (state == "selected");
            case "expanded": case "collapsed":
                return el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p) &&
                    ((ExpandCollapsePattern)p).Current.ExpandCollapseState ==
                        (state == "expanded" ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed);
            case "readonly": case "editable":
                return el.TryGetCurrentPattern(ValuePattern.Pattern, out p) &&
                    ((ValuePattern)p).Current.IsReadOnly == (state == "readonly") && (state == "readonly" || el.Current.IsEnabled);
            default: return false;
        }
    }
    FileStream OpenLog()
    {
        return new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }
    internal bool Prepare(Result result)
    {
        if (window != null)
        {
            if (!Bind())
            {
                result.status = "target_changed";
                result.Note("未找到唯一、可见且未最小化的指定窗口，未发送。");
                return false;
            }
            if ((expectedText != null || control != null) && Matches())
            {
                result.status = "precondition_matched";
                result.Note("操作前界面已符合预期，不能证明本次操作，未发送。");
                return false;
            }
        }
        if (logPath != null)
        {
            using (var file = OpenLog())
            {
                offset = file.Length;
                int length = (int)Math.Min(256, offset);
                file.Position = offset - length;
                tail = new BinaryReader(file).ReadBytes(length);
                if (tail.Length != length) throw new IOException("日志长度改变，未发送。");
            }
        }
        if (HasExpectation) result.verification = "pending";
        return true;
    }
    bool LogMatches()
    {
        using (var file = OpenLog())
        {
            long added = file.Length - offset;
            if (added <= 0 || added > 4194304) return false;
            file.Position = offset - tail.Length;
            var reader = new BinaryReader(file);
            if (!reader.ReadBytes(tail.Length).SequenceEqual(tail)) return false;
            var text = new UTF8Encoding(false, true).GetString(reader.ReadBytes((int)added));
            return text.Contains(logContains);
        }
    }
    internal void Verify(Result result)
    {
        bool ok = false;
        var clock = Stopwatch.StartNew();
        do
        {
            try
            {
                bool ui = window == null || (Bind() && Matches());
                bool log = logPath == null || LogMatches();
                result.verification = !ui ? "ui_not_observed" : !log ? "log_not_observed" : "matched";
                ok = ui && log;
                if (ok) break;
            }
            catch (Exception) { result.verification = "unavailable"; }
            Thread.Sleep(150);
        } while (clock.ElapsedMilliseconds < 2000);
        result.verified = ok;
        if (!ok)
        {
            if (result.status == "passed") result.status = "unverified";
            result.Note("未独立确认所要求的结果。保留原始回传，不判定通过。");
        }
    }
}
