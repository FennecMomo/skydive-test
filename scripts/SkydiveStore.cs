using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

// Only the unelevated controller reads the local task store. The worker never receives a DB path.
sealed class SkydiveStore : IDisposable
{
    const string Lib = "winsqlite3.dll";
    const int ReadOnly = 1, Row = 100, Done = 101;
    [DllImport(Lib)] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Lib)] static extern int sqlite3_db_readonly(IntPtr db, string name);
    [DllImport(Lib)] static extern int sqlite3_close(IntPtr db);
    [DllImport(Lib)] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int n, out IntPtr stmt, IntPtr tail);
    [DllImport(Lib)] static extern int sqlite3_bind_text(IntPtr stmt, int index, byte[] value, int length, IntPtr destructor);
    [DllImport(Lib)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Lib)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Lib)] static extern long sqlite3_column_int64(IntPtr stmt, int i);
    [DllImport(Lib)] static extern IntPtr sqlite3_column_text(IntPtr stmt, int i);
    [DllImport(Lib)] static extern int sqlite3_column_bytes(IntPtr stmt, int i);
    static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    IntPtr db;

    static void Check(int rc)
    {
        if (rc != 0) throw new IOException("任务库读取失败，SQLite " + rc);
    }
    internal SkydiveStore(string file)
    {
        try
        {
            Check(sqlite3_open_v2(Utf8.GetBytes(file + "\0"), out db, ReadOnly, IntPtr.Zero));
            if (sqlite3_db_readonly(db, "main") != 1) throw new IOException("未能只读打开任务库。");
        }
        catch { Dispose(); throw; }
    }
    public void Dispose()
    {
        if (db != IntPtr.Zero) sqlite3_close(db);
        db = IntPtr.Zero;
    }
    void Query(string sql, string value, Action<IntPtr> read)
    {
        IntPtr s;
        Check(sqlite3_prepare_v2(db, Utf8.GetBytes(sql + "\0"), -1, out s, IntPtr.Zero));
        try
        {
            if (value != null)
            {
                var bytes = Utf8.GetBytes(value);
                Check(sqlite3_bind_text(s, 1, bytes, bytes.Length, new IntPtr(-1)));
            }
            int rc;
            while ((rc = sqlite3_step(s)) == Row) read(s);
            if (rc != Done) Check(rc);
        }
        finally { sqlite3_finalize(s); }
    }
    internal long Snapshot()
    {
        long last = -1;
        Query("SELECT coalesce(max(id),0), json_valid('{}') FROM (SELECT id, record FROM tasks)", null,
            s => last = sqlite3_column_int64(s, 0));
        if (last < 0) throw new InvalidDataException();
        return last;
    }
    internal IEnumerable<TaskRecord> Find(long after, string tag)
    {
        var rows = new List<TaskRecord>();
        Query("SELECT id, record FROM tasks WHERE id > " + after.ToString(CultureInfo.InvariantCulture) +
              " AND instr(CAST(record AS TEXT),?1)>0 LIMIT 3", tag, s =>
        {
            var text = sqlite3_column_text(s, 1);
            int n = sqlite3_column_bytes(s, 1);
            if (text == IntPtr.Zero || n <= 0 || n > 1048576) throw new InvalidDataException();
            var data = new byte[n];
            Marshal.Copy(text, data, 0, n);
            var row = new JavaScriptSerializer().Deserialize<TaskRecord>(Utf8.GetString(data));
            if (row == null || row.id != sqlite3_column_int64(s, 0)) throw new InvalidDataException();
            rows.Add(row);
        });
        if (rows.Count > 2) throw new InvalidDataException();
        return rows;
    }
    internal bool ValidJson(string text)
    {
        bool valid = false;
        Query(@"SELECT CASE WHEN json_valid(?1) THEN json_type(?1) IN ('array','object')
                AND NOT EXISTS (SELECT 1 FROM json_tree(?1) WHERE typeof(key)='text'
                  GROUP BY parent, key COLLATE NOCASE HAVING count(*)>1 OR key='__type')
                ELSE 0 END", text, s => valid = sqlite3_column_int64(s, 0) == 1);
        return valid;
    }
}

sealed class TaskRecord
{
    public long id { get; set; }
    public string request { get; set; }
    public string submission_id { get; set; }
    public string title { get; set; }
    public string state { get; set; }
    public string reason { get; set; }
    public string source { get; set; }
}

// Keep only a digest of the prompt and per-profile cursors. Never choose the newest account by mtime.
sealed class TaskTicket
{
    public Dictionary<string, long> cursors = new Dictionary<string, long>();
    public string hash, tag, profile, submission;
    public long rowId;
    public bool title, json;
    internal static string Root
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "skydive", "tasks"); }
    }
    internal static string Digest(string value)
    {
        using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(value)));
    }
    static bool Regular(string p) { return (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0; }
    static IEnumerable<string> Files(string root)
    {
        if (!Directory.Exists(root) || !Regular(root)) yield break;
        foreach (string app in Directory.GetDirectories(root, "com.openai.skydive.*").Where(Regular))
        foreach (string dir in Directory.GetDirectories(app).Where(Regular))
        {
            string file = Path.Combine(dir, "primary.sqlite3");
            if (File.Exists(file) && Regular(file)) yield return file;
        }
    }
    internal static TaskTicket Capture(string root, Result result)
    {
        try
        {
            var ticket = new TaskTicket();
            foreach (var file in Files(root))
                using (var store = new SkydiveStore(file)) ticket.cursors.Add(Digest(file), store.Snapshot());
            result.taskStore = ticket.cursors.Count == 0 ? "missing" : "ready";
            return ticket.cursors.Count > 0 ? ticket : null;
        }
        catch (Exception) { result.taskStore = "unavailable"; return null; }
    }
    internal void Match(string key, TaskRecord row)
    {
        Guid id;
        if (row.source != "typed" || !Guid.TryParseExact(row.submission_id, "D", out id) || id == Guid.Empty ||
            (rowId != 0 && (row.id != rowId || profile != key || submission != row.submission_id)))
            throw new InvalidDataException("无法唯一关联本次任务。");
        rowId = row.id;
        profile = key;
        submission = row.submission_id;
    }
    // A task may be visible before its final title has been committed. Poll until the UI settles.
    internal bool Poll(string root, Result r)
    {
        if (r.taskStore == "ambiguous") return false;
        try
        {
            TaskRecord hit = null;
            string matchedFile = null;
            foreach (var file in Files(root))
            {
                string key = Digest(file);
                long start;
                if (!cursors.TryGetValue(key, out start)) continue;
                using (var store = new SkydiveStore(file))
                {
                    if (store.Snapshot() < start) throw new InvalidDataException();
                    foreach (var row in store.Find(start, tag))
                    {
                        if (row.request == null || Digest(row.request) != hash) continue;
                        if (hit != null) throw new InvalidDataException();
                        Match(key, row);
                        hit = row;
                        matchedFile = file;
                    }
                }
            }
            if (hit == null)
            {
                r.taskStore = rowId == 0 ? "unmatched" : "missing_record";
                return false;
            }
            r.taskStore = "matched";
            r.taskId = hit.id;
            r.sent = true;
            r.executionState = State(hit);
            if (!title || r.executionState != "completed") return false;
            string body, verdict;
            if (!Decode(hit.title, out body, out verdict)) { r.taskStore = "invalid_title"; return false; }
            if (json && verdict == "passed")
            {
                r.taskStore = "invalid_json";
                using (var store = new SkydiveStore(matchedFile))
                    if (!store.ValidJson(body)) return false;
                r.data = new JavaScriptSerializer { RecursionLimit = 24 }.DeserializeObject(body);
            }
            r.taskStore = "matched";
            r.Receive(body, verdict, "task_title");
            return true;
        }
        catch (InvalidDataException) { r.taskStore = "ambiguous"; }
        catch (Exception) { if (r.taskStore != "invalid_json") r.taskStore = "unavailable"; }
        return false;
    }
    internal void RefreshWindow(string root, Result result)
    {
        // The form can close before the task's last database transaction. Do not lose its report.
        if (title) return;
        for (int i = 0; i < 6; i++)
        {
            Poll(root, result);
            if (result.executionState != "running" && result.executionState != "accepted_ui") break;
            System.Threading.Thread.Sleep(200);
        }
        if (result.executionState == "running" && (result.cleanup == "hidden" || result.cleanup == "quit"))
            result.executionState = "reported";
    }
    internal static string State(TaskRecord row)
    {
        foreach (var s in new[] {row.reason, row.state})
        {
            switch (s)
            {
                case "user_takeover": return "user_takeover";
                case "cancelled": case "canceled": case "stopped": return "cancelled";
                case "failed": case "error": case "interrupted": return "failed";
                case "needs_input": case "waiting_for_input": return "needs_input";
                case "usage_limit_reached": case "workspace_member_usage_limit_reached":
                case "workspace_owner_usage_limit_reached": return "usage_limit";
                case "disconnected": return "connection_error";
                case "paused": case "usage_limit": case "connection_error": return s;
            }
        }
        if (row.state != "done") return "running";
        return String.IsNullOrEmpty(row.reason) || row.reason == "success" ? "completed" : "unknown";
    }
    internal bool Decode(string value, out string body, out string verdict)
    {
        body = verdict = null;
        if (String.IsNullOrEmpty(value) || value.Length > 8192 || !value.EndsWith(" " + tag, StringComparison.Ordinal) ||
            value.Any(c => Char.IsControl(c) || Char.GetUnicodeCategory(c) == UnicodeCategory.LineSeparator ||
                Char.GetUnicodeCategory(c) == UnicodeCategory.ParagraphSeparator || (c >= '\u202a' && c <= '\u202e'))) return false;
        int i = value.IndexOf(' ');
        if (i <= 0 || value.Length <= tag.Length + i + 2) return false;
        switch (value.Substring(0, i))
        {
            case "OK": verdict = "passed"; break;
            case "NO": verdict = "failed"; break;
            case "BLOCK": verdict = "blocked"; break;
            default: return false;
        }
        body = value.Substring(i + 1, value.Length - tag.Length - i - 2);
        return body.Trim() == body && !body.Contains(tag) && body != "实际结果" && body != "原因" && body != "<结果>";
    }
}
