using System;
using System.Text.RegularExpressions;
using System.Windows.Automation;

// Only the current submission can use an official, explicitly labelled recovery button.
// Keep one invocation per visible prompt. Never create a second submission.
sealed class Recovery
{
    readonly int maxRetries, maxContinues;
    int retries, continues;
    string visible;
    bool acted;
    long since, lastClick = -10000;

    internal Recovery(int retryLimit, int continueLimit)
    {
        maxRetries = retryLimit;
        maxContinues = continueLimit;
    }
    internal static string Classify(string title)
    {
        string s = (title ?? "").Trim().ToLowerInvariant().Replace('’', '\'');
        if (s.Length == 0) return null;
        if (s.Contains("upgrade") || s.Contains("purchase") || s.Contains("buy ") || s.Contains("pay ") ||
            s.Contains("credits") || s.Contains("charges") || s.Contains("billing") || s.Contains("订阅") ||
            s.Contains("付费") || s.Contains("升级") || s.Contains("购买") || s.Contains("扣费") || s.Contains("充值"))
            return "confirmation_required";
        if (s.Contains("usage limit reached") || s.Contains("limit exhausted") || s.Contains("weekly limit reached") ||
            s.Contains("out of usage") || s.Contains("no usage left") || s.Contains("hit your limit") ||
            s.Contains("额度不足") || s.Contains("已用尽") || s.Contains("达到用量上限") || s.Contains("额度已耗尽") ||
            Regex.IsMatch(s, @"(?<![\d.])0(?:\.0+)?\s*[%％]\s*(?:of (?:weekly |daily )?limit left|left|剩余)") ||
            Regex.IsMatch(s, @"(?:还剩|剩余)\s*0(?:\.0+)?\s*[%％]")) return "usage_limit";
        if (s.StartsWith("usage, paused", StringComparison.Ordinal) || s.StartsWith("usage paused", StringComparison.Ordinal) ||
            s.Contains("weekly limit left") && (s.Contains("paused") || s.StartsWith("usage")) ||
            (s.Contains("用量") || s.Contains("额度")) && s.Contains("暂停")) return "usage_warning";
        if (s.Contains("couldn't connect") || s.Contains("connection failed") || s.Contains("connection error") ||
            s.Contains("can't connect") || s.Contains("connection lost") || s.Contains("could not connect") ||
            s.Contains("unable to connect") || s.Contains("无法连接") || s.Contains("连接失败") ||
            s.Contains("连接已断开")) return "connection_error";
        return null;
    }
    internal static string ActionFor(string notice, string button)
    {
        switch ((button ?? "").Trim().ToLowerInvariant())
        {
            case "retry": case "try again": case "重试": case "重新尝试":
                return notice == "connection_error" ? "retry" : null;
            case "continue": case "resume": case "继续": case "恢复": case "繼續":
                return notice == "usage_warning" ? "continue" : null;
        }
        return null;
    }
    internal static bool Invoke(AutomationElement button, int pid, string notice, string action)
    {
        object pattern;
        var info = button.Current;
        if (info.ProcessId != pid || info.AutomationId != "Action" || info.ControlType != ControlType.Button ||
            info.IsOffscreen || !info.IsEnabled || action == null || ActionFor(notice, info.Name) != action ||
            !button.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)) return false;
        ((InvokePattern)pattern).Invoke();
        return true;
    }
    internal string Decide(string notice, string button, long now)
    {
        if (visible != notice)
        {
            visible = notice;
            since = now;
            acted = false;
        }
        if (notice == null) return null;
        if (acted) return now - lastClick > 5000 ? "unchanged_prompt" : null;
        if (now - since < 400 || now - lastClick < 1200) return null;
        string action = ActionFor(notice, button);
        if (action == null) return now - since > 2200 ? "manual" : null;
        if (action == "retry" && retries >= maxRetries || action == "continue" && continues >= maxContinues)
            return "limit";
        return action;
    }
    internal void Mark(string action, long now)
    {
        acted = true;
        lastClick = now;
        if (action == "retry") retries++; else continues++;
    }
}
