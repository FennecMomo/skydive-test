using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Opt-in async receipts. Do not persist the original instruction, log contents or UI selectors.
sealed class RunJournal
{
    public int pid;
    public long started;
    public Result result;
    public TaskTicket ticket;
    public bool quit;
    internal string directory;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    internal static string Root
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkydiveTest", "Runs"); }
    }
    static string PathFor(string root, string id)
    {
        Guid guid;
        if (!Guid.TryParseExact(id, "N", out guid)) throw new ArgumentException("无效的 runId。");
        return Path.Combine(root, guid.ToString("N") + ".bin");
    }
    internal static RunJournal Start(string root, Result r, bool quit)
    {
        Directory.CreateDirectory(root);
        foreach (var file in Directory.GetFiles(root, "*.bin"))
        {
            Guid old;
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out old)) continue;
            try { if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-7)) File.Delete(file); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        using (var process = Process.GetCurrentProcess())
        {
            var journal = new RunJournal {directory = root, result = r, quit = quit, pid = process.Id, started = process.StartTime.ToFileTimeUtc()};
            journal.Save(root, "starting", true);
            return journal;
        }
    }
    internal void Save(string root, string phase, bool first = false)
    {
        result.phase = phase;
        ticket = result.ticket;
        string dest = PathFor(root, result.runId);
        string temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var plain = Encoding.UTF8.GetBytes(Json.Serialize(this));
        byte[] blob = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
        try
        {
            File.WriteAllBytes(temp, blob);
            if (first) File.Move(temp, dest);
            else File.Replace(temp, dest, null);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    static RunJournal Read(string root, string id)
    {
        using (var file = File.Open(PathFor(root, id), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
        {
            if (file.Length > 2097152) throw new InvalidDataException();
            var bytes = new BinaryReader(file).ReadBytes((int)file.Length);
            byte[] data = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            var journal = Json.Deserialize<RunJournal>(Encoding.UTF8.GetString(data));
            if (!String.Equals(journal.result.runId, id, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
            return journal;
        }
    }
    bool Alive()
    {
        try
        {
            using (var p = Process.GetProcessById(pid)) return !p.HasExited && p.StartTime.ToFileTimeUtc() == started;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }
    internal static RunJournal Lookup(string root, string storeRoot, string id, string action, int seconds)
    {
        var timer = Stopwatch.StartNew();
        RunJournal entry;
        while (true)
        {
            entry = Read(root, id);
            var r = entry.result;
            if (r.phase == "finished") break;
            if (!entry.Alive())
            {
                // A final atomic replace can race the process exit.
                entry = Read(root, id);
                r = entry.result;
                if (r.phase == "finished") break;
                if (r.phase == "dispatching") r.sendAttempted = true;
                r.phase = "interrupted";
                if (!r.reportReceived) r.status = "interrupted";
                r.Note("后台助手已退出，未确认收尾。不要自动重发。");
                break;
            }
            if (action != "wait" || timer.Elapsed.TotalSeconds >= seconds)
            {
                r.status = action == "wait" ? "wait_timeout" : "running";
                return entry;
            }
            Thread.Sleep(250);
        }
        var result = entry.result;
        if (action != "status" && result.sendAttempted && !result.reportReceived && entry.ticket != null &&
            result.status != "cancelled" && result.taskStore != "ambiguous" &&
            entry.ticket.Poll(storeRoot, result))
        {
            result.Note("已从本次任务标题补取报告，未重新执行或操作桌面。");
        }
        if (result.verification != null && result.verified != true && result.status == "passed")
            result.status = "unverified";
        return entry;
    }
}
