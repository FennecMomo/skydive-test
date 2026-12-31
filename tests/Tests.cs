using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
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
    // Replay the worker protocol without asking Skydive to operate the desktop.
    static void DelayedReply(string transitions, bool cancel)
    {
        var r = new Result { replyMode = "Window" };
        var req = new Request { runId=r.runId, timeout=3, reconnect=1, evidence=new Evidence(), replyMode="Window" };
        bool useJournal = transitions.Contains("connection_error");
        if (useJournal) r.journal = RunJournal.Start(Root,r,false);
        using (var form = new ReportWindow(SkydiveTest.Code(req)))
        using (var timer = new System.Windows.Forms.Timer {Interval=750})
        using (var input = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("plan\nattempt post_message\n"+transitions))))
        using (var stream = new MemoryStream())
        using (var output = new StreamWriter(stream,new UTF8Encoding(false)){AutoFlush=true})
        {
            form.Show();
            var original = form.Handle;
            r.replyWindow = form.Text;
            form.Notes.Text = "重连前";
            bool same = false;
            bool statusOk = false;
            timer.Tick += delegate {
                timer.Stop();
                same = form.Visible && form.Armed && form.Handle == original && form.Notes.Text=="重连前";
                if (useJournal)
                {
                    var status = RunJournal.Lookup(Root,Root,r.runId,"status",0).result;
                    statusOk = status.status=="running" && status.phase=="waiting_reconnect" &&
                        status.replyWindow==form.Text && status.waitReason=="connection_error";
                }
                if (cancel) form.Close();
                else { form.Notes.AppendText("和重连后"); form.Submit("passed"); }
            };
            timer.Start();
            try { SkydiveTest.Exchange(req,r,form,input,output); }
            catch (IOException) { if (transitions != "" || !r.reportReceived) throw; }
            Check(same,"lost original report window after "+transitions);
            Check(cancel ? r.status=="cancelled" : r.report=="重连前和重连后" && r.status=="passed","late report");
            Check(Encoding.UTF8.GetString(stream.ToArray()).Replace("\r","")=="go\n"+
                (transitions=="" ? "" : (cancel?"cancel":"done")+"\n"),"no duplicate send");
            Check(cancel || r.lateReport && r.cleanup=="preserved", "no cleanup on a replacement process");
            if (useJournal)
            {
                Check(statusOk,"reconnect observable during wait");
                SkydiveTest.Complete(r,false,Stopwatch.StartNew());
                var query = RunJournal.Lookup(Root,Root,r.runId,"result",0).result;
                Check(query.lateReport && query.report=="重连前和重连后" && query.phase=="finished","receipt after reconnect");
            }
        }
    }
    static void LaunchRecovery()
    {
        var r = new Result();
        var req = new Request { runId=r.runId, timeout=4, reconnect=1 };
        bool launched=false;
        Check(SkydiveTest.EnsureWindow(req,r,null,()=>true,delegate{throw new Exception("unexpected launch");}) &&
            r.launchMethod=="existing","reuse visible");
        Check(SkydiveTest.EnsureWindow(req,r,null,()=>launched,delegate {throw new IOException();},delegate {launched=true;}) &&
            r.launchMethod=="package","fallback activation");
        Check(SkydiveBridge.MayAdvance("Skip","Try it",false),"skip tutorial");
        Check(SkydiveBridge.MayAdvance("下一步","欢迎使用 Skydive",false),"localized intro");
        Check(!SkydiveBridge.MayAdvance("Continue","Sign in to Skydive",false),"login");
        Check(!SkydiveBridge.MayAdvance("Allow","Skydive",false),"permission");
        Check(!SkydiveBridge.MayAdvance("Next","Unknown",false),"unknown page");
        Check(!SkydiveBridge.MayAdvance("Skip","Skydive",true),"permission controls");
        Check(!SkydiveBridge.MayAdvance("Agree","Skydive",false),"agreement");
        using (var form = new ReportWindow(SkydiveTest.Code(req)))
        {
            form.Show();
            IntPtr h = form.Handle;
            int launches=0;
            var watch=Stopwatch.StartNew();
            bool ready = SkydiveTest.EnsureWindow(req,r,form,()=>watch.ElapsedMilliseconds>1650,
                delegate { launches++; throw new IOException("simulated launch error"); });
            Check(ready && launches==1 && form.Visible && h==form.Handle && !form.Armed, "manual launch");
            Check(!r.sendAttempted && r.phase=="waiting_launch", "pre-dispatch wait");
            r.sendAttempted=true;
            r.replyClock.Start();
            req.timeout=1;
            SkydiveTest.WaitForLateReport(req,r,form);
            Check(r.status=="timeout" && !r.reportReceived && r.replyClock.ElapsedMilliseconds<1600,"bounded waiting");
        }
    }
    static string previews;
    static void Save(Form f,string key)
    {
        if(previews==null)return;
        using(var b=new System.Drawing.Bitmap(f.Width,f.Height))
        {
            f.DrawToBitmap(b,new System.Drawing.Rectangle(0,0,b.Width,b.Height));
            b.Save(Path.Combine(previews,key+".png"),System.Drawing.Imaging.ImageFormat.Png);
        }
    }
    static void Exercise(Form f,string key)
    {
        var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        Save(f,key);
        int i=0;
        foreach(var b in f.Controls.OfType<Button>())
        {
            var type=b.GetType();
            Action<string,EventArgs> fire=(name,e)=>type.GetMethod(name,flags).Invoke(b,new object[]{e});
            fire("OnMouseEnter",EventArgs.Empty);
            Save(f,key+"Hover"+i);
            fire("OnMouseDown",new MouseEventArgs(MouseButtons.Left,1,5,5,0));
            Save(f,key+"Down"+i);
            fire("OnMouseLeave",EventArgs.Empty);
            fire("OnMouseUp",new MouseEventArgs(MouseButtons.Left,1,-10,-10,0));
            Save(f,key+"Restored"+i);
            Check(!f.IsDisposed && f.Visible,"canceled press");
            i++;
        }
    }
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    static void TestShortcut()
    {
        string id=Guid.NewGuid().ToString("N"),opened=null;
        ServiceReport.ShowPage=delegate(string key){opened=key;};
        try
        {
            using(var sink=new ServiceReport(id))
            {
                if (!sink.EnableShortcut()){Console.WriteLine("Hotkey occupied: fallback to Start menu");return;}
                var field=typeof(ServiceReport).GetField("shortcut",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
                var native=(NativeWindow)field.GetValue(sink);
                // Send a notification to our test's message-only handle; never inject keyboard input.
                SendMessage(native.Handle,0x312,(IntPtr)1,IntPtr.Zero);
                Check(opened==null,"shortcut ignored before submission");
                sink.Armed=true;
                SendMessage(native.Handle,0x312,(IntPtr)1,IntPtr.Zero);
                Check(opened==id,"open page for this run only");
            }
            using(var next=new ServiceReport(Guid.NewGuid().ToString("N")))
                Check(next.EnableShortcut(),"shortcut released after task");
        }
        finally {ServiceReport.ShowPage=null;}
    }
    static void ServiceChannel()
    {
        var r=new Result {replyMode="Service"};
        var req=new Request{runId=r.runId,task="测试",replyMode="Service",timeout=3,evidence=new Evidence()};
        string p=SkydiveTest.Prompt(req,SkydiveTest.Code(req));
        Check(p.Contains("任务回传")&&!p.Contains("Alt+Tab")&&!p.Contains("F9"),"in-app fallback");
        req.shortcut=true;
        Check(SkydiveTest.Prompt(req,SkydiveTest.Code(req)).Contains("Ctrl+Alt+Shift+F9"),"shortcut available");
        int windows=Application.OpenForms.Count;
        using(var sink=new ServiceReport(r.runId))
        using(var timer=new System.Windows.Forms.Timer{Interval=480})
        using(var input=new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes("plan\nattempt enter\nsent\nend preserved\n"))))
        using(var output=new StreamWriter(new MemoryStream()))
        {
            Check(!sink.Accept(r.runId,"passed","early"),"no pre-dispatch report");
            timer.Tick+=delegate{
                timer.Stop();
                Check(Application.OpenForms.Count==windows,"no report window created");
                Check(!sink.Accept(Guid.NewGuid().ToString("N"),"passed","wrong"),"wrong job");
                Check(!sink.Accept(r.runId,"passed"," "),"empty body");
                Check(sink.Accept(r.runId,"failed","读数 2\n预期 3"),"service report");
                Check(!sink.Accept(r.runId,"passed","duplicate"),"duplicate");
            };
            timer.Start();
            SkydiveTest.Exchange(req,r,sink,input,output);
            Check(r.reportSource=="service" && r.report=="读数 2\n预期 3" && r.status=="failed" && r.lateReport,"in-app reconnect");
        }
        Check(ServiceReport.Current==null,"released");
        using(var next=new ServiceReport(Guid.NewGuid().ToString("N")){Armed=true})
            Check(!next.Accept(r.runId,"passed","late"),"previous job cannot report");
    }
    static void SendingModes()
    {
        var req=new Request{runId=Guid.NewGuid().ToString("N"),task="fixture",timeout=3,countdown=1,reconnect=1};
        foreach(string mode in new[]{null,"Countdown","Idle","Ask"}){
            req.sendMode=mode;req.idleSeconds=6;
            SkydiveTest.Validate(req);
        }
        foreach(int seconds in new[]{0,601,-1}){
            req.sendMode="Idle";req.idleSeconds=seconds;
            bool invalid=false;
            try{SkydiveTest.Validate(req);}catch(ArgumentException){invalid=true;}
            Check(invalid,"reject invalid idle duration");
        }
        req.sendMode="Immediate";
        bool unknown=false;
        try{SkydiveTest.Validate(req);}catch(ArgumentException){unknown=true;}
        Check(unknown,"reject unknown sending mode");
        try{
            SkydiveSession.ServiceCancelled=true;
            req.sendMode="Idle";req.idleSeconds=600;
            var result=new Result();
            Check(!SkydiveTest.Permit(req,result) && result.phase=="user_idle" && !result.sendAttempted,"cancel idle wait");
        }finally{SkydiveSession.ServiceCancelled=false;}
        var completed=new Result{cleanup="idle_visible",status="passed",report="OK"};
        SkydiveTest.Complete(completed,false,Stopwatch.StartNew());
        Check(completed.detail==null,"idle floating composer is safe");
        SkydiveTest.Complete(completed,true,Stopwatch.StartNew());
        Check(completed.detail!=null,"visible composer did not quit");
    }
    static void Reminder()
    {
        // Simulate a changed Windows input timestamp without generating any input.
        using (var notice = new CountdownWindow(3))
        {
            var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var last = typeof(CountdownWindow).GetField("last",flags);
            var quiet = (Stopwatch)typeof(CountdownWindow).GetField("quiet",flags).GetValue(notice);
            notice.Begin();
            Exercise(notice,"reminder");
            Thread.Sleep(270);
            last.SetValue(notice,unchecked(CountdownWindow.LastInput()-1));
            notice.Tick();
            Check(quiet.ElapsedMilliseconds<200 && !notice.Ready && notice.Visible, "idle counter resets on input");
            notice.Controls.OfType<Button>().Single().PerformClick();
            Check(!notice.Visible && !notice.Ready,"cancel countdown");
        }
        using(var f=new ReportWindow("3D27A"))
        {
            f.Show();Save(f,"reportDisabled");f.Armed=true;
            f.Notes.Text="第一步，初始读数为 0。\r\n第二步，点击加一后读数为 1，符合预期。";
            Exercise(f,"report");
            f.WaitForReconnect();Save(f,"reportReconnect");
            f.Close();
        }
    }
    static void SessionLifetime()
    {
        // A private test window and non-elevated child exercise the real lifetime
        // logic. No authorization button, UAC or Skydive task is invoked.
        var req = new Request {owner=Process.GetCurrentProcess().Id,minutes=5};
        string key = Guid.NewGuid().ToString("N");
        string original = Environment.GetEnvironmentVariable("CODEX_THREAD_ID");
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SkydiveTest","Sessions",key+".state");
        Environment.SetEnvironmentVariable("CODEX_THREAD_ID",key);
        try
        {
            using (var child = new SkydiveTest.Link())
            using (var s = new SkydiveSession(req, "Fixture-"+key))
            {
                s.Show();
                Application.DoEvents();
                child.Open(false,5);
                var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                typeof(SkydiveSession).GetField("link", flags).SetValue(s,child);
                typeof(SkydiveSession).GetField("expires", flags).SetValue(s, DateTime.UtcNow.AddMinutes(5));
                s.RefreshLabels();
                int pid = child.Pid;
                s.Close();
                Application.DoEvents();
                Check(!s.IsDisposed && s.WindowState==FormWindowState.Minimized && child.IsAlive,"X minimizes");
                for (int i=0;i<2;i++)
                {
                    var probe = new Request {task="fixture", timeout=2, countdown=3, reconnect=1,
                        evidence=new Evidence {window="missing-"+key, expectedText="missing"}};
                    // Keep the fixture entirely local. Failed preflight cannot write to the worker.
                    Result reply = SkydiveTest.Perform(probe,child);
                    Check(reply.status=="target_changed" && !reply.sendAttempted && child.IsAlive && child.Pid==pid,
                        "preflight failure retains the original helper");
                }
                // Disconnect a waiting local listener. The independent helper must survive.
                var listener = typeof(SkydiveSession).GetField("listener", flags);
                ((IDisposable)listener.GetValue(s)).Dispose();
                var timer=Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds<1400) { Application.DoEvents(); Thread.Sleep(30); }
                Check(!s.IsDisposed && child.IsAlive && child.Pid==pid && listener.GetValue(s)!=null,
                    "listener reconnect keeps original helper");
                s.WindowState=FormWindowState.Normal;
                Application.DoEvents();
                foreach (Control c in s.Controls) if(c.Text=="结束授权") { ((Button)c).PerformClick(); break; }
                Application.DoEvents();
                Check(s.IsDisposed && !child.IsAlive,"explicit session end");
                var r = new Result();
                SkydiveSession.DescribeClosed(req.owner,r);
                Check(r.detail!=null && r.detail.Contains("通过窗口"),"close diagnostic");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("CODEX_THREAD_ID", original);
            if (File.Exists(path)) File.Delete(path);
        }
    }
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 4 && args[0]=="--skydive-worker") return SkydiveTest.Main(args);
        try
        {
            if(args.Length>1)previews=args[1];
            Store();
            Prompts();
            SendingModes();
            Check(SkydiveBridge.VisibleSpeech("Text","【播报】我在核对读数。")=="我在核对读数。","visible narration");
            Check(SkydiveBridge.VisibleSpeech("Text","任意文本")==null&&SkydiveBridge.VisibleSpeech("WorkingTitle","Working")==null,"skip unrelated labels");
            var petReq=new Request{task="测试",showPet=true,replyMode="Title"};
            Check(SkydiveTest.Prompt(petReq,Tag).Contains("【播报】"),"pet narration");
            petReq.showPet=false;
            Check(!SkydiveTest.Prompt(petReq,Tag).Contains("【播报】"),"no narration without pet");
            Async();
            Log();
            if (args.Length > 0 && args[0]=="True")
            {
                DelayedReply("sent\nnotice connection_error\nend preserved\n",false);
                DelayedReply("notice draft_returned\nend preserved\n",false);
                DelayedReply("error simulated worker error\n",false);
                DelayedReply("sent\nretry\ndisconnected lost\n",false);
                DelayedReply("sent\nend stopped\n",true);
                DelayedReply("",false);
                LaunchRecovery();
                TestShortcut();
                ServiceChannel();
                Reminder();
                SessionLifetime();
#if SERVICE
                SkydiveSession.CheckSharedLifetime(Check);
#endif
                UI();
            }
            Console.WriteLine("PASS " + count + " checks");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
#if SERVICE
// Exercise the service lifetime with a private ordinary worker. Do not call Grant or UAC.
sealed partial class SkydiveSession
{
    internal static void CheckSharedLifetime(Action<bool,string> check)
    {
        var oldOutput=Console.Out;
        var events=new StringWriter();
        var before=Application.OpenForms.Count;
        try
        {
            Console.SetOut(events);
            daemon=Self;daemonBirth=SkydiveBridge.Birth(daemon);
            foreach(bool expire in new[]{false,true})
            {
                revoke=ServiceCancelled=false;
                shared=new SkydiveTest.Link();
                shared.Open(false,5);
                sharedExpiry=DateTime.UtcNow.AddMinutes(5);
                int pid=shared.Pid;
                StateChanged();
                check(lastAuthorization=="authorized" && shared.IsAlive && Application.OpenForms.Count==before,"headless authorization");
                activeId=Guid.NewGuid().ToString("N");
                StateChanged();CheckLifetime();
                check(lastAuthorization=="busy" && shared.Pid==pid,"shared helper running");
                activeId=null;
                StateChanged();CheckLifetime();
                check(lastAuthorization=="authorized" && shared.Pid==pid && shared.IsAlive,"helper survives task");
                if(expire) { sharedExpiry=DateTime.UtcNow.AddSeconds(-1);CheckLifetime(); }
                else CommandReceived(new Command{cmd="end"});
                check(lastAuthorization=="closed" && shared==null && !sharedExpiry.HasValue,"service revokes helper");
                check(reasonText.Contains(expire?"到期":"已结束"),"reason retained");
            }
            check(events.ToString().Contains("expiryMs") && Application.OpenForms.Count==before,"no standalone service window");
        }
        finally
        {
            if(shared!=null)shared.Dispose();
            shared=null;sharedExpiry=null;activeId=null;
            ServiceCancelled=revoke=false;
            Console.SetOut(oldOutput);
        }
    }
}
#endif
