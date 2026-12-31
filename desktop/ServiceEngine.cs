using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32;

// The service owns this unprivileged STA and its report channel. Only the
// visible authorization button can start the existing narrow elevated helper.
sealed partial class SkydiveSession
{
    sealed class Command
    {
        public string cmd, id, verdict, text, receipt;
        public int minutes,panelPid;
        public Request request;
    }
    static readonly JavaScriptSerializer Wire = new JavaScriptSerializer();
    static string activeId, lastAuthorization="closed";
    static bool quitEngine;
    static SkydiveTest.Link shared;
    static DateTime? sharedExpiry;
    static bool granting, revoke;
    static string reasonText;
    static int daemon;
    static long daemonBirth;
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h,out int id);
    static readonly Stopwatch idle = Stopwatch.StartNew();
    static void Publish(object obj)
    {
        try { Console.WriteLine(Wire.Serialize(obj)); Console.Out.Flush(); }
        catch (IOException) { ServiceCancelled = quitEngine = true; }
    }
    static void StateChanged()
    {
        string state = granting ? "confirming" : shared==null ? "closed" : activeId==null ? "authorized" : "busy";
        if (state == lastAuthorization) return;
        lastAuthorization = state;
        Publish(new { @event="session",session=state,reason=reasonText,
            expires=sharedExpiry.HasValue ? sharedExpiry.Value.ToLocalTime().ToString("o") : null,
            expiryMs=sharedExpiry.HasValue ? new DateTimeOffset(sharedExpiry.Value).ToUnixTimeMilliseconds() : 0 });
    }
    static void Progress(Result r)
    {
        if (r.phase == "finished") return;
        Publish(new { @event = "phase", id = r.runId, stage = r.phase,
            progress = new { r.replyWindow, r.replyMode, r.skydivePid, r.taskId, r.executionState, r.taskStore,
                r.waitReason, r.sendAttempted, r.sent, r.accepted, r.retryCount, r.continueCount, r.lastNotice,
                r.reconnectAttempts, r.launchMethod, r.guideSteps, r.sendMode } });
    }
    static void Revoke(string why)
    {
        revoke=true;
        reasonText=why;
        if (activeId!=null) { ServiceCancelled=true; return; }
        if (shared!=null) { shared.Dispose(); shared=null; }
        sharedExpiry=null;
        lastAuthorization=null;
        StateChanged();
    }
    static async void Grant(Command cmd)
    {
        if (granting || shared!=null || activeId!=null) {lastAuthorization=null;StateChanged();return;}
        int pid;
        GetWindowThreadProcessId(GetForegroundWindow(),out pid);
        string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"SkydivePanel.exe");
        if (pid!=cmd.panelPid || !String.Equals(SkydiveBridge.ImagePath(pid),path,StringComparison.OrdinalIgnoreCase)
            || cmd.minutes<5 || cmd.minutes>480 || SkydiveBridge.Birth(daemon)!=daemonBirth)
        {
            Revoke("请在前台管理窗口点击授权。"); return;
        }
        var pending = new SkydiveTest.Link();
        granting=true;
        revoke=false;
        reasonText=null;
        StateChanged();
        try
        {
            await Task.Run(delegate {pending.Open(true,cmd.minutes);});
            if (!revoke && !quitEngine && pending.IsAlive && SkydiveBridge.Birth(daemon)==daemonBirth)
            {
                shared=pending;
                pending=null;
                sharedExpiry=DateTime.UtcNow.AddMinutes(cmd.minutes);
            }
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            reasonText=ex.NativeErrorCode==1223 ? "已取消 Windows 确认，未获得授权。" : "Windows 未能启动助手，错误码 "+ex.NativeErrorCode;
        }
        catch (Exception ex) { reasonText="授权助手未就绪。"+ex.Message; }
        finally
        {
            if (pending!=null) pending.Dispose();
            granting=false;
            StateChanged();
        }
    }
    static void CheckLifetime()
    {
        if (SkydiveBridge.Birth(daemon)!=daemonBirth) {quitEngine=true;Revoke("服务已退出。");return;}
        if (shared!=null && (!shared.IsAlive || DateTime.UtcNow>=sharedExpiry))
            Revoke(DateTime.UtcNow>=sharedExpiry?"授权已到期。":"授权助手已退出。");
    }
    static void CommandReceived(Command cmd)
    {
        idle.Restart();
        if (cmd == null || cmd.cmd == "exit")
        {
            ServiceCancelled = quitEngine = true;
            Revoke("服务已退出。");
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
        if (cmd.cmd == "grant") { Grant(cmd); return; }
        if (cmd.cmd == "end") { Revoke("已结束授权。"); return; }
        bool check = cmd.cmd == "probe";
        if (!check && cmd.cmd != "run") return;
        var req = check ? new Request {check=true,timeout=10,countdown=6,reconnect=1} : cmd.request;
        req.runId = check ? Guid.NewGuid().ToString("N") : cmd.id;
        CheckLifetime();
        if(quitEngine)return;
        var helper = shared;
        Result result = new Result { runId = req.runId };
        var watch = Stopwatch.StartNew();
        activeId = req.runId;
        ServiceCancelled = false;
        try
        {
            if (granting || helper!=null && !helper.IsAlive)
                result.status = "needs_authorization";
            else
            {
                if (!check) StateChanged();
                result = SkydiveTest.Perform(req, helper, Progress);
            }
            SkydiveTest.Complete(result, false, watch);
        }
        catch (Exception e) { result.Note(e.Message); }
        finally
        {
            activeId = null;
            if (revoke && shared!=null) Revoke(reasonText);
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
        daemonBirth=SkydiveBridge.Birth(daemon);
        ServiceReport.ShowPage = delegate(string id) { Publish(new { @event="request_page", id=id }); };
        using (var root = new Control())
        using (var pulse = new System.Windows.Forms.Timer { Interval = 600 })
        {
            root.CreateControl();
            var handle = root.Handle;
            SystemEvents.SessionSwitch += delegate(object sender,SessionSwitchEventArgs e) {
                if (e.Reason==SessionSwitchReason.SessionLock || e.Reason==SessionSwitchReason.SessionLogoff)
                {
                    ServiceCancelled=true;
                    if (root.IsHandleCreated) root.BeginInvoke(new Action(delegate{Revoke("锁屏或注销已结束授权。");}));
                }
            };
            pulse.Tick += delegate
            {
                StateChanged();
                CheckLifetime();
                if (activeId == null && !granting && shared == null && (quitEngine || idle.Elapsed.TotalSeconds > 90)) Application.ExitThread();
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
