using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

// The service owns this unprivileged STA and its report windows. Only the
// visible authorization button can start the existing narrow elevated helper.
sealed partial class SkydiveSession
{
    sealed class Command
    {
        public string cmd, id, verdict, text, receipt;
        public int minutes;
        public Request request;
    }
    static readonly JavaScriptSerializer Wire = new JavaScriptSerializer();
    static string activeId, lastAuthorization;
    static bool quitEngine;
    static int daemon;
    static readonly Stopwatch idle = Stopwatch.StartNew();
    static void Publish(object obj)
    {
        try { Console.WriteLine(Wire.Serialize(obj)); Console.Out.Flush(); }
        catch (IOException) { ServiceCancelled = quitEngine = true; }
    }
    static void StateChanged()
    {
        string state = active == null ? "closed" : active.State;
        if (state == lastAuthorization) return;
        lastAuthorization = state;
        Publish(new { @event = "session", session = state, expires = active != null && active.expires.HasValue ?
            active.expires.Value.ToLocalTime().ToString("o") : null });
    }
    static void Progress(Result r)
    {
        if (r.phase == "finished") return;
        Publish(new { @event = "phase", id = r.runId, stage = r.phase,
            progress = new { r.replyWindow, r.replyMode, r.skydivePid, r.taskId, r.executionState, r.taskStore,
                r.waitReason, r.sendAttempted, r.sent, r.accepted, r.retryCount, r.continueCount, r.lastNotice,
                r.reconnectAttempts, r.launchMethod, r.guideSteps } });
    }
    static void Authorize(int minutes)
    {
        if (active == null)
        {
            var s = new SkydiveSession(new Request {owner = daemon, minutes = minutes}, null);
            s.Text = "Skydive Service · 测试授权";
            s.FormClosed += delegate { active = null; StateChanged(); };
            active = s;
            s.Show();
        }
        if (active != null) { active.WindowState = FormWindowState.Normal; active.Activate(); }
        StateChanged();
    }
    static void CommandReceived(Command cmd)
    {
        idle.Restart();
        if (cmd == null || cmd.cmd == "exit")
        {
            ServiceCancelled = quitEngine = true;
            if (active != null) active.End("command");
            return;
        }
        if (cmd.cmd == "cancel" && activeId == cmd.id) ServiceCancelled = true;
        if (cmd.cmd == "reply")
        {
            var receiver=ServiceReport.Current;
            bool accepted=activeId==cmd.id && !AbortRequested && receiver!=null &&
                receiver.Accept(cmd.id,cmd.verdict,cmd.text);
            Publish(new { @event="receipt", id=cmd.id, receipt=cmd.receipt, accepted=accepted });
            return;
        }
        if (activeId != null || quitEngine) return;
        if (cmd.cmd == "authorize") { Authorize(cmd.minutes); return; }
        if (cmd.cmd == "end") { if (active != null) active.End("command"); StateChanged(); return; }
        bool check = cmd.cmd == "probe";
        if (!check && cmd.cmd != "run") return;
        var req = check ? new Request {check=true,timeout=10,countdown=6,reconnect=1} : cmd.request;
        req.runId = check ? Guid.NewGuid().ToString("N") : cmd.id;
        var session = active;
        var helper = session == null ? null : session.link;
        Result result = new Result { runId = req.runId };
        var watch = Stopwatch.StartNew();
        activeId = req.runId;
        ServiceCancelled = false;
        try
        {
            if (!check && session != null && (helper == null || !helper.IsAlive || session.closing || session.Expired))
                result.status = "needs_authorization";
            else
            {
                if (session != null) { session.processing = true; session.RefreshLabels(); }
                result = SkydiveTest.Perform(req, helper, Progress);
            }
            SkydiveTest.Complete(result, false, watch);
        }
        catch (Exception e) { result.Note(e.Message); }
        finally
        {
            if (session != null)
            {
                session.processing = false;
                if (!session.IsDisposed) session.RefreshLabels();
            }
            activeId = null;
            idle.Restart();
            StateChanged();
        }
        if (check) Publish(new { @event="probe", probe=result.status });
        else Publish(new { @event="result", id=req.runId, result=result });
    }
    internal static int RunEngine(int parent)
    {
        if (parent != ProcessParent(Self) || SkydiveBridge.Birth(parent) == 0) return 2;
        daemon = parent;
        ServiceReport.ShowPage = delegate(string id) { Publish(new { @event="request_page", id=id }); };
        using (var root = new Control())
        using (var pulse = new System.Windows.Forms.Timer { Interval = 600 })
        {
            root.CreateControl();
            var handle = root.Handle;
            pulse.Tick += delegate
            {
                StateChanged();
                if (activeId == null && active == null && (quitEngine || idle.Elapsed.TotalSeconds > 90)) Application.ExitThread();
            };
            pulse.Start();
            var reader = new Thread(new ThreadStart(delegate {
                try
                {
                    string line;
                    while ((line = Console.ReadLine()) != null)
                    {
                        var item = Wire.Deserialize<Command>(line);
                        root.BeginInvoke(new Action<Command>(CommandReceived), item);
                    }
                }
                catch (Exception) { }
                try { root.BeginInvoke(new Action(delegate { CommandReceived(null); })); }
                catch (InvalidOperationException) { }
            }));
            reader.IsBackground=true;
            reader.Start();
            StateChanged();
            Application.Run();
        }
        return 0;
    }
}
