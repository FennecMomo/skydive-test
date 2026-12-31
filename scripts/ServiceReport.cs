using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// The standalone script has a form. The service has a task-bound in-memory
// receiver. Both are pumped by the controller's STA until a single verdict.
interface IReportChannel : IDisposable
{
    bool Armed { get; set; }
    bool Visible { get; }
    bool IsDisposed { get; }
    string Verdict { get; }
    string Report { get; }
    string Source { get; }
    void Hide();
    void WaitForReconnect();
}

sealed class ServiceReport : IReportChannel
{
    internal static ServiceReport Current { get; private set; }
    internal static Action<string> ShowPage;
    readonly string runId;
    Shortcut shortcut;
    public bool Armed { get; set; }
    public bool Visible { get; private set; }
    public bool IsDisposed { get; private set; }
    public string Verdict { get; private set; }
    public string Report { get; private set; }
    public string Source { get {return "service";} }
    internal ServiceReport(string id)
    {
        if (Current != null) throw new InvalidOperationException("已有任务正在接收回传。");
        runId=id;
        Current=this;
        Visible=true;
    }
    internal bool EnableShortcut()
    {
        if (ShowPage==null || IsDisposed) return false;
        try { shortcut=new Shortcut(this); }
        catch(System.ComponentModel.Win32Exception) { return false; }
        return shortcut.Registered;
    }
    internal bool Accept(string id, string status, string text)
    {
        if (!Armed || Current!=this || !Visible || IsDisposed || id!=runId || Verdict!=null ||
            (status!="passed" && status!="failed" && status!="blocked") ||
            String.IsNullOrWhiteSpace(text) || text.Length>24000 || text.Contains("\0")) return false;
        Verdict=status;
        Report=text.Trim();
        Hide();
        return true;
    }
    public void WaitForReconnect(){ if(Visible && !IsDisposed) Armed=true; }
    public void Hide(){Armed=false;Visible=false;}
    public void Dispose()
    {
        Hide();
        IsDisposed=true;
        if (Current==this) Current=null;
        if (shortcut!=null) {shortcut.Dispose();shortcut=null;}
    }
    // A message-only handle has no surface, focus, taskbar entry or keyboard hook.
    sealed class Shortcut : NativeWindow, IDisposable
    {
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h,int id,uint modifiers,uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr h,int id);
        readonly ServiceReport sink;
        internal readonly bool Registered;
        public Shortcut(ServiceReport report)
        {
            sink=report;
            CreateHandle(new CreateParams {Parent=new IntPtr(-3)});
            Registered=RegisterHotKey(Handle,1,0x4007,(uint)Keys.F9);
        }
        protected override void WndProc(ref Message m)
        {
            if(m.Msg==0x312 && m.WParam.ToInt32()==1 && Registered && sink.Armed && sink.Visible && Current==sink)
            {
                var open=ShowPage;
                if(open!=null) open(sink.runId);
                return;
            }
            base.WndProc(ref m);
        }
        public void Dispose()
        {
            if(Registered) UnregisterHotKey(Handle,1);
            DestroyHandle();
        }
    }
}
