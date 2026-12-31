using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

sealed class Prompt
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h,int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr h, ref Monitor data);
    [DllImport("user32.dll")] static extern IntPtr GetWindowLongPtrW(IntPtr h,int index);
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtrW(IntPtr h,int index,IntPtr value);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor,int type,out uint x,out uint y);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int cx,int cy,uint flags);
    [StructLayout(LayoutKind.Sequential)] struct Rect32 { public int left,top,right,bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Monitor { public int size; public Rect32 bounds,work; public int primary; }

    internal readonly Window View;
    internal readonly Button Allow,Deny;
    readonly Canvas bubble;
    readonly Ellipse dot1,dot2;
    readonly ScaleTransform pop;
    readonly TranslateTransform drift;
    internal readonly DragonCels Art = new DragonCels();
    readonly Stopwatch clock=new Stopwatch();
    readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Render);
    readonly bool preview;
    bool armed,closed,reduced;
    bool? choice;
    double elapsed,chosenAt;
    internal int ExitCode {get;private set;}
    T Get<T>(string name) where T:class {return (T)View.FindName(name);}
    internal Prompt(bool demo)
    {
        preview=demo;
        ExitCode=preview?0:20;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Prompt.xaml"))
            View=(Window)XamlReader.Load(stream);
        Get<Canvas>("Stage").Children.Insert(0,Art);
        Allow=Get<Button>("Allow");Deny=Get<Button>("Deny");
        bubble=Get<Canvas>("Bubble");dot1=Get<Ellipse>("Dot1");dot2=Get<Ellipse>("Dot2");
        pop=Get<ScaleTransform>("Pop");drift=Get<TranslateTransform>("Float");
        Allow.Click+=delegate{Decide(true);};
        Deny.Click+=delegate{Decide(false);};
        View.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape)Decide(false);};
        View.Closed+=delegate{closed=true;timer.Stop();};
        Enable(false);
    }
    void Enable(bool ready)
    {
        armed=ready;
        bubble.IsHitTestVisible=ready;
        Allow.IsEnabled=Deny.IsEnabled=ready;
    }
    internal void Decide(bool yes)
    {
        if(closed || choice.HasValue || (yes && !armed))return;
        chosenAt=clock.IsRunning?clock.Elapsed.TotalSeconds:elapsed;
        choice=yes && chosenAt<(preview?18:120);
        Enable(false);
        if(reduced){Finish();return;}
        timer.Interval=TimeSpan.FromMilliseconds(25);
        Advance(chosenAt,true,false);
    }
    void Finish()
    {
        if(!preview && choice==true)ExitCode=10;
        View.Close();
    }
    void Frame(double t,double since)
    {
        Art.Draw(choice.HasValue?since:t,choice);
        double fade=1-DragonCels.Step(since,.065,.305);
        double appear=DragonCels.Step(t,3.325,3.59);
        double bump=.026*(1-DragonCels.Step(Math.Abs(t-3.585),0,.14))-.013*(1-DragonCels.Step(Math.Abs(t-3.731),0,.10));
        pop.ScaleX=pop.ScaleY=Math.Max(.001,(.32+.68*appear+bump)*fade);
        bubble.Opacity=Math.Min(1,appear*2)*fade;
        drift.Y=1+.9*Math.Sin((t-3.02)*2.8);
        dot1.Opacity=DragonCels.Step(t,3.12,3.27)*fade;
        dot2.Opacity=DragonCels.Step(t,3.245,3.40)*fade;
    }
    void Place()
    {
        var mon=MonitorFromWindow(GetForegroundWindow(),2);
        var info=new Monitor{size=Marshal.SizeOf(typeof(Monitor))};
        uint dpi,unused;
        if(!GetMonitorInfo(mon,ref info))return;
        if(GetDpiForMonitor(mon,0,out dpi,out unused)!=0)dpi=96;
        var rect=info.work;
        double scale=Math.Min(dpi/96.0,Math.Min((rect.right-rect.left-12)/384.0,(rect.bottom-rect.top-8)/432.0));
        int w=(int)Math.Round(384*scale),h=(int)Math.Round(432*scale);
        var hwnd=new WindowInteropHelper(View).EnsureHandle();
        var flags=GetWindowLongPtrW(hwnd,-20);
        SetWindowLongPtrW(hwnd,-20,new IntPtr(flags.ToInt64()|0x08000000|0x80));
        HwndSource.FromHwnd(hwnd).AddHook(HitTest);
        SetWindowPos(hwnd,new IntPtr(-1),rect.right-w-(int)(6*scale),rect.bottom-h,w,h,0x10);
    }
    IntPtr HitTest(IntPtr hwnd,int msg,IntPtr w,IntPtr l,ref bool handled)
    {
        if(msg==0x84){
            long pos=l.ToInt64();
            var pt=new Point((short)pos,(short)(pos>>16));
            if(!armed || (Allow.InputHitTest(Allow.PointFromScreen(pt))==null && Deny.InputHitTest(Deny.PointFromScreen(pt))==null)){
                handled=true; return new IntPtr(-1);
            }
        }
        return IntPtr.Zero;
    }
    internal void Advance(double time,bool animate,bool disconnected)
    {
        if(closed)return;
        if(disconnected){View.Close();return;}
        elapsed=time;reduced=!animate;
        if(!choice.HasValue && time>=(preview?18:120)){Decide(false);return;}
        if(choice.HasValue){
            double since=time-chosenAt;
            if(reduced || since>=(choice.Value?DragonCels.HappyEnd:DragonCels.QuietEnd)){Finish();return;}
            Frame(time,since);
            return;
        }
        if(animate || !armed)Frame(animate?time:4,0);
        bool ready=time>=(animate?DragonCels.Ready:.5);
        if(ready!=armed)Enable(ready);
    }
    internal void Start(Process parent)
    {
        Place();
        bool animate=SystemParameters.ClientAreaAnimation;
        Advance(0,animate,false);
        View.Show();
        clock.Start();
        timer.Interval=TimeSpan.FromMilliseconds(25);
        timer.Tick+=delegate{
            Advance(clock.Elapsed.TotalSeconds,animate,parent!=null&&parent.HasExited);
            if(armed)timer.Interval=TimeSpan.FromMilliseconds(animate?55:350);
        };
        timer.Start();
    }
    [STAThread] static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        bool preview=args.Length==0 || (args.Length==1 && args[0]=="--preview");
        int id;
        Process parent=null;
        try{
            if(!preview){
                if(args.Length!=2||args[0]!="--request"||!Int32.TryParse(args[1],out id))return 2;
                parent=Process.GetProcessById(id);
            }
            var app=new Application();
            var prompt=new Prompt(preview);
            prompt.Start(parent);
            app.Run();
            return prompt.ExitCode;
        } catch(Exception){return 2;}
        finally{if(parent!=null)parent.Dispose();}
    }
}
