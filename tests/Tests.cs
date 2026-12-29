using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Windows.Automation;

static class Tests
{
    const string Tag = "E3F2764C7A9E00DD";
    static readonly string Root = AppDomain.CurrentDomain.BaseDirectory;
    static readonly string Prompt = SkydiveTest.Prompt("测试中文 JSON", Tag, true, true);
    static readonly string Submission = Guid.NewGuid().ToString("D");
    static int count;
    static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
        count++;
    }
    [DllImport("winsqlite3.dll")] static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)] string name, out IntPtr db);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr value, IntPtr err);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);

    static void Execute(string profile, string sql)
    {
        string dir = Directory.CreateDirectory(Path.Combine(Root, "com.openai.skydive.test", profile)).FullName;
        IntPtr db;
        if (sqlite3_open16(Path.Combine(dir, "primary.sqlite3"), out db) != 0) throw new IOException("test DB");
        try
        {
            sql = "CREATE TABLE IF NOT EXISTS tasks(id INTEGER PRIMARY KEY, record BLOB NOT NULL);" + sql;
            if (sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0)
                throw new IOException("test SQL");
        }
        finally { sqlite3_close(db); }
    }
    static void Put(string profile, int id, string title, string state = "done", string reason = "success",
        string prompt = null, string submission = null, string source = "typed")
    {
        var row = new TaskRecord { id = id, title = title, state = state, reason = reason, request = prompt ?? Prompt,
            source = source, submission_id = submission ?? Submission };
        string record = new JavaScriptSerializer().Serialize(row).Replace("'", "''");
        Execute(profile, "INSERT OR REPLACE INTO tasks VALUES (" + id + ",CAST('" + record + "' AS BLOB))");
    }
    static void Store()
    {
        var r = new Result();
        Check(TaskTicket.Capture(Root, r) == null && r.taskStore == "missing", "empty root");
        string valid = "OK {\"label\":\"核对\",\"sum\":861} " + Tag;
        Put("a", 4, valid);
        Put("b", 8, valid);
        var t = TaskTicket.Capture(Root, r);
        Check(t != null && t.cursors.Count == 2, "capture");
        t.hash = TaskTicket.Digest(Prompt);
        t.tag = Tag;
        t.title = t.json = true;
        Check(!t.Poll(Root,r) && r.taskStore == "unmatched", "old results");
        Put("a", 5, valid, prompt: "other " + Tag);
        Check(!t.Poll(Root,r) && !r.sent, "different prompt with same marker");
        Put("b", 9, valid, "running", null);
        Check(!t.Poll(Root,r) && r.taskId == 9 && r.executionState == "running", "early title");
        foreach (string reason in new[]{"paused","user_takeover","failed","needs_input","cancelled","connection_error","usage_limit"})
        {
            Put("b", 9, valid, reason: reason);
            Check(!t.Poll(Root,r) && r.executionState == reason && !r.reportReceived, reason);
        }
        foreach (string text in new[]{"OK truncated", "OK " + Tag, "OK 实际结果 " + Tag, "OK \n " + Tag,
            "OK " + Tag + " " + Tag, "NO 原因 " + Tag, "OK abc " + Tag + "1", "other answer " + Tag})
        {
            Put("b",9,text);
            Check(!t.Poll(Root,r) && r.taskStore=="invalid_title", "bad title " + text);
        }
        foreach (string text in new[]{"{","true","{bad:2}","{\"a\":1,\"a\":2}","[{\"x\":\"1\",\"X\":\"2\"}]","{\"__type\":\"bad\"}"})
        {
            Put("b",9,"OK " + text + " " + Tag);
            Check(!t.Poll(Root,r) && r.taskStore=="invalid_json", "bad JSON " + text);
        }
        Put("b", 9, valid);
        Check(t.Poll(Root,r) && r.status=="passed" && r.reportSource=="task_title" && r.report.Contains("核对") &&
            new JavaScriptSerializer().Serialize(r.data).Contains("861"), "verified result");
        Put("b", 9, "NO 合计错误 " + Tag);
        r = new Result();
        Check(t.Poll(Root,r) && r.status=="failed" && r.report=="合计错误", "failure reason");
        Put("b", 9, "BLOCK 缺权限 " + Tag);
        r = new Result();
        Check(t.Poll(Root,r) && r.status=="blocked", "blocked");
        Put("a", 6, valid);
        r = new Result();
        Check(!t.Poll(Root,r) && r.taskStore=="ambiguous", "duplicate across profiles");
        Execute("a","DELETE FROM tasks WHERE id=6");
        Check(!t.Poll(Root,r) && r.taskStore=="ambiguous", "ambiguity sticky");
        Put("b", 9, valid, submission: Guid.NewGuid().ToString());
        r = new Result();
        Check(!t.Poll(Root,r) && r.taskStore=="ambiguous","replaced submission");
        var window = TaskTicket.Capture(Root,r);
        window.tag = Tag;
        window.hash = TaskTicket.Digest(Prompt);
        Put("a",7,"","running",null);
        r = new Result();
        window.Poll(Root,r);
        Check(r.executionState=="running","window active");
        r.Receive("步骤和结果","passed","window");
        Put("a",7,"");
        window.RefreshWindow(Root,r);
        Check(r.executionState=="completed" && r.report=="步骤和结果", "late window commit");
        string old = SkydiveTest.Prompt("demo", "AC232", false, false);
        Check(old.Contains("测试回传 AC232") && !Prompt.Contains("测试回传"), "prompt routing");
        Check(SkydiveBridge.IsSubmit("Submit","Send") && !SkydiveBridge.IsSubmit("Stop","Send") &&
            !SkydiveBridge.IsSubmit("unknown","Send feedback"),"exact submit button");
    }
    static void Log()
    {
        var r = new Result();
        var e = new Evidence {logPath=Path.Combine(Root,"Player.log"), logContains="步骤二 37.50"};
        File.WriteAllText(e.logPath,"步骤二 37.50\n");
        Check(e.Prepare(r), "log precondition");
        r.Receive("done","passed","window");
        File.AppendAllText(e.logPath,"步骤一 45.10\n");
        e.Verify(r);
        Check(r.verified == false && r.status=="unverified" && r.verdict=="passed", "ignore stale log match");
        File.AppendAllText(e.logPath,"步骤二 37.50\n");
        r.Receive("done","failed","window");
        e.Verify(r);
        Check(r.verified==true && r.status=="failed", "new evidence does not erase failure");
    }
    static void Prompts()
    {
        const string error = "connection_error", usage = "usage_warning";
        Check(Recovery.Classify("Couldn’t connect to Skydive")==error, "connection");
        Check(Recovery.Classify("Usage, Paused · 40% of weekly limit left")==usage, "weekly warning");
        Check(Recovery.Classify("用量，已暂停 · 剩余 15%")==usage, "localized warning");
        foreach (var title in new[]{"Usage, Paused · 0% of weekly limit left", "用量，已暂停，剩余0%", "Usage limit reached"})
            Check(Recovery.Classify(title)=="usage_limit" && Recovery.ActionFor(Recovery.Classify(title),"Continue")==null, title);
        Check(Recovery.ActionFor(Recovery.Classify("Usage, Paused · Buy credits"),"Continue")==null, "paid");
        Check(Recovery.ActionFor(usage,"Upgrade")==null && Recovery.ActionFor(usage,"Retry")==null &&
              Recovery.ActionFor(null,"Continue")==null && Recovery.ActionFor(error,"Continue")==null, "unrelated actions");
        var p = new Recovery(1,1);
        Check(p.Decide(error,"Retry",0)==null && p.Decide(error,"Retry",420)=="retry","stable prompt");
        p.Mark("retry",420);
        Check(p.Decide(error,"Retry",2000)==null && p.Decide(error,"Retry",5500)=="unchanged_prompt","one click");
        p.Decide(null,null,6500);
        p.Decide(error,"重试",7200);
        Check(p.Decide(error,"重试",8000)=="limit", "retry budget");
        p.Decide(usage,"继续",8200);
        Check(p.Decide(usage,"继续",8700)=="continue","separate budgets");
        p.Mark("continue",8700);
        p.Decide(null,null,9000);
        p.Decide(usage,"Resume",11000);
        Check(p.Decide(usage,"Resume",12500)=="limit","continue budget");
        var disabled = new Recovery(0,0);
        disabled.Decide(usage,"Continue",0);
        Check(disabled.Decide(usage,"Continue",500)=="limit", "opt out");
        var r = new Result {lastNotice="connection_error",executionState="paused",taskId=44,sent=true};
        r.MissingReport();
        Check(r.status=="paused" && r.accepted, "transient warning does not mask database state");
        r = new Result {lastNotice="usage_limit",recoveryStop="manual"};
        r.MissingReport();
        Check(r.status=="usage_limit" && !r.accepted, "blocked by quota");
        r = new Result {lastNotice="draft_returned"};
        r.MissingReport();
        Check(r.status=="draft_returned" && !r.accepted, "draft");
    }
    static void Async()
    {
        var r = new Result();
        var j = RunJournal.Start(Root, r, false);
        var q = RunJournal.Lookup(Root, Root, r.runId,"wait",0);
        Check(q.result.status=="wait_timeout" && q.result.phase=="starting", "wait does not cancel");
        r.ticket = TaskTicket.Capture(Root, r);
        r.ticket.tag = Tag;
        r.ticket.hash = TaskTicket.Digest(Prompt);
        r.ticket.title = true;
        r.verification = "pending";
        j.started--;
        j.Save(Root,"dispatching");
        q = RunJournal.Lookup(Root, Root, r.runId,"result",0);
        Check(q.result.status=="interrupted" && q.result.sendAttempted, "process exit");
        Put("b",10,"OK 已完成 "+Tag);
        q = RunJournal.Lookup(Root, Root, r.runId,"result",0);
        Check(q.result.phase=="interrupted" && q.result.report=="已完成" && q.result.status=="unverified",
            "interrupted receipt with pending evidence");
        r.Receive("长文本回传","blocked","window");
        r.cleanup="hidden";
        j.Save(Root,"finished");
        q = RunJournal.Lookup(Root, Root, r.runId,"result",0);
        Check(q.result.report=="长文本回传" && q.result.status=="blocked", "final result");
        var a = File.ReadAllBytes(Path.Combine(Root,r.runId+".bin"));
        Check(!Encoding.UTF8.GetString(a).Contains("长文本回传"), "private receipt");
        bool refused = false;
        try { RunJournal.Lookup(Root, Root, "../other","result",0); }
        catch (ArgumentException) { refused=true; }
        Check(refused, "invalid id");
    }

    sealed class Fixture : Form
    {
        protected override bool ShowWithoutActivation { get { return true; } }
    }
    static void UI()
    {
        string title = "Skydive fixture " + Guid.NewGuid().ToString("N").Substring(0,8);
        var ready = new ManualResetEvent(false);
        var box = new CheckBox {Text="已完成",AutoSize=true,Top=32};
        var field = new TextBox {Text="before",ReadOnly=true};
        var form = new Fixture {Text=title,ShowInTaskbar=false,Width=320,Height=130,StartPosition=FormStartPosition.Manual,Left=50,Top=50};
        var button = new Button {Name="Action",Text="Retry",Left=150,Top=20,Width=120};
        int clicks = 0;
        button.Click += delegate { Interlocked.Increment(ref clicks); };
        form.Controls.AddRange(new Control[]{box,field,button});
        form.Shown += delegate { ready.Set(); };
        var ui = new Thread(new ThreadStart(delegate { Application.Run(form); }));
        ui.SetApartmentState(ApartmentState.STA);
        ui.IsBackground = true;
        ui.Start();
        try
        {
            Check(ready.WaitOne(3000),"start fixture");
            var e = new Evidence {window=title,control="已完成",state="checked",targetPid=Process.GetCurrentProcess().Id,expectedText="after"};
            var r = new Result();
            Check(e.Prepare(r), "unique target");
            form.Invoke(new Action(delegate { box.Checked=true; field.Text="after"; }));
            r.Receive("done","passed","window");
            e.Verify(r);
            Check(r.verified==true, "UI text and checkbox " + r.verification);
            Check(!e.Prepare(r) && r.status=="precondition_matched", "no-op blocked");
            var uiButton = AutomationElement.FromHandle((IntPtr)form.Invoke(new Func<IntPtr>(()=>button.Handle)));
            int pid = Process.GetCurrentProcess().Id;
            Check(!Recovery.Invoke(uiButton,pid+1,"connection_error","retry"),"wrong process");
            Check(Recovery.Invoke(uiButton,pid,"connection_error","retry") && SpinWait.SpinUntil(()=>clicks==1,1000),
                "invoke Retry " + uiButton.Current.AutomationId);
            form.Invoke(new Action(delegate { button.Text="Continue"; }));
            Check(!Recovery.Invoke(uiButton,pid,"connection_error","retry"), "changed button");
            Check(Recovery.Invoke(uiButton,pid,"usage_warning","continue") && SpinWait.SpinUntil(()=>clicks==2,1000), "invoke Continue");
            form.Invoke(new Action(delegate { button.Enabled=false; }));
            Check(!Recovery.Invoke(uiButton,pid,"usage_warning","continue"),"disabled button");
            form.Invoke(new Action(delegate { button.Enabled=true; button.Text="Upgrade"; }));
            Check(!Recovery.Invoke(uiButton,pid,"usage_warning","continue") && clicks==2,"skip Upgrade");
            form.Invoke(new Action(delegate { form.Text=title+" changed"; }));
            Check(!e.Bind(),"window change");
        }
        finally { if (form.IsHandleCreated) form.BeginInvoke(new Action(form.Close)); ui.Join(3000); }
    }
    public static int Main(string[] args)
    {
        try
        {
            Store();
            Prompts();
            Async();
            Log();
            if (args.Length > 0 && args[0]=="True") UI();
            Console.WriteLine("PASS " + count + " checks");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
