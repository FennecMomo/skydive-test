using System;
using System.Diagnostics;
using System.IO;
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
    readonly Canvas bubble,knock;
    readonly ScaleTransform pop,blinkL,blinkR,hand,ring;
    readonly TranslateTransform climb,grip,reach,lidL,lidR,topR;
    readonly UIElement sleeveArt;
    readonly RotateTransform tilt,palm,wingL,wingR,tassel;
    readonly PathGeometry arm;
    readonly PathFigure sleeve;
    readonly BezierSegment left,right;
    readonly Stopwatch clock=new Stopwatch();
    readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Render);
    readonly bool preview;
    bool armed,settled;
    internal int ExitCode {get;private set;}
    T Get<T>(string name) where T:class {return (T)View.FindName(name);}
    internal Prompt(bool demo)
    {
        preview=demo;
        ExitCode=20;
        using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Prompt.xaml"))
            View=(Window)XamlReader.Load(stream);
        Allow=Get<Button>("Allow");Deny=Get<Button>("Deny");
        bubble=Get<Canvas>("Bubble"); knock=Get<Canvas>("Knock");
        climb=Get<TranslateTransform>("Climb");grip=Get<TranslateTransform>("GripRise");reach=Get<TranslateTransform>("Reach");
        pop=Get<ScaleTransform>("Pop"); blinkL=Get<ScaleTransform>("BlinkL");blinkR=Get<ScaleTransform>("BlinkR");
        hand=Get<ScaleTransform>("PalmScale"); ring=Get<ScaleTransform>("Ring");
        tilt=Get<RotateTransform>("Tilt");palm=Get<RotateTransform>("PalmAngle");
        wingL=Get<RotateTransform>("WingL");wingR=Get<RotateTransform>("WingR");tassel=Get<RotateTransform>("Tassel");
        Knot(Get<Canvas>("Flower"),1);
        Knot(Get<Canvas>("Brooch"),.4);
        sleeve=new PathFigure{ IsClosed=true };
        left=new BezierSegment();right=new BezierSegment();
        sleeve.Segments.Add(left);sleeve.Segments.Add(right);
        arm=new PathGeometry();arm.Figures.Add(sleeve);
        Get<System.Windows.Shapes.Path>("Arm").Data=arm;
        sleeveArt=Get<UIElement>("Arm");
        lidL=Get<TranslateTransform>("LidL");lidR=Get<TranslateTransform>("LidR");topR=Get<TranslateTransform>("TopR");
        Allow.Click+=delegate{Decide(true);};
        Deny.Click+=delegate{Decide(false);};
        View.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape)Decide(false);};
        View.Closed+=delegate{settled=true;timer.Stop();};
        Frame(0);
    }
    static void Knot(Canvas canvas,double scale)
    {
        canvas.RenderTransform=new ScaleTransform(scale,scale);
        var outline=new SolidColorBrush(Color.FromRgb(43,36,36));
        var loop=Geometry.Parse("M-18 -9 L-18 -37 C-18 -84 42 -85 44 -43 L44 -14 12 7");
        var face=Geometry.Parse("M-18 -9 L-18 -37 C-18 -84 42 -85 44 -43 L44 -14");
        foreach(bool stroke in new[]{true,false})
        for(int i=0;i<6;i++)
        {
            canvas.Children.Add(new System.Windows.Shapes.Path{Data=stroke?loop:face,
                Stroke=stroke?outline:Brushes.White,StrokeThickness=stroke?31:15,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                RenderTransform=new RotateTransform(60*i+12)});
        }
    }
    internal void Decide(bool yes)
    {
        if(settled || (yes&&!armed))return;
        settled=true;
        ExitCode=preview?0:yes?10:20;
        View.Close();
    }
    static double Step(double time,double a,double b)
    {
        double k=Math.Max(0,Math.Min(1,(time-a)/(b-a)));
        return k*k*(3-2*k);
    }
    static double Pulse(double t,double peak,double span){
        return 1-Step(Math.Abs(t-peak),0,span);
    }
    internal void Frame(double t)
    {
        // First hook both paws on the screen edge, then pull the torso up in two beats.
        double up=.66*Step(t,.24,.86)+.34*Step(t,.89,1.49);
        double rise=(1-up)*961 -24*Pulse(t,1.42,.25)+Math.Sin(t*3.1)*5;
        double tap=Pulse(t,1.97,.17)+Pulse(t,2.45,.17);
        double lift=Step(t,1.40,1.86)-Step(t,2.62,3.27);
        climb.Y=rise;
        grip.Y=98*(1-Step(t,.01,.29))+7*Pulse(t,.85,.2);
        tilt.Angle=-6.5*(1-up)+3*Pulse(t,.82,.41)-1.8*tap+1.2*Math.Sin(t*2.24);
        tassel.Angle=-tilt.Angle*1.6+6*Pulse(t,1.58,.38)-3*tap;
        wingL.Angle=10*(1-up)-7*Pulse(t,1.34,.47)+2*Math.Sin(t*3.3);
        wingR.Angle=-wingL.Angle;
        double blink=Math.Max(Pulse(t,.84,.104),Math.Max(Pulse(t,2.63,.106),Pulse(t%4.1,3.96,.113)));
        blinkL.ScaleY=blinkR.ScaleY=1-.977*blink;
        lidL.Y=lidR.Y=topR.Y=59*blink;
        double x=839+211*lift+23*Math.Sin(lift*Math.PI);
        double y=1201-241*lift+104*(1-Step(t,.13,.43))+14*Pulse(t,2.18,.21);
        double size=1+.05*lift+.34*tap;
        hand.ScaleX=size;hand.ScaleY=size*(1+.24*lift);
        palm.Angle=lift*(-30+16*tap);
        reach.X=x;reach.Y=y;
        // Follow the hand with a tapered sleeve; the arm rotates about the shoulder.
        sleeve.StartPoint=new Point(793,1203+rise);
        left.Point1=new Point(821,1188+rise);
        left.Point2=new Point(x-64,y+35);
        left.Point3=new Point(x-15,y+8);
        right.Point1=new Point(x+115*lift,y+90*lift);
        right.Point2=new Point(985,1265+rise);
        right.Point3=new Point(831,1258+rise);
        sleeveArt.Opacity=Step(lift,0,.18);
        double impact=t<2.409?t-1.93:t-2.41;
        double wave=Step(impact,0,.32);
        ring.ScaleX=ring.ScaleY=.82+wave*.65;
        knock.Opacity=impact<0 ? 0 : (1-wave)*Step(impact,0,.045);
        double appear=Step(t,2.57,2.86);
        pop.ScaleX=pop.ScaleY=.36+.64*appear+.039*Pulse(t,2.85,.16);
        bubble.Opacity=appear;
        armed=t>=3.01;
        bubble.IsHitTestVisible=armed;
        Allow.IsEnabled=Deny.IsEnabled=armed;
    }
    void Place()
    {
        var mon=MonitorFromWindow(GetForegroundWindow(),2);
        var info=new Monitor{size=Marshal.SizeOf(typeof(Monitor))};
        uint dpi,unused;
        if(!GetMonitorInfo(mon,ref info))return;
        if(GetDpiForMonitor(mon,0,out dpi,out unused)!=0)dpi=96;
        var rect=info.work;
        double scale=Math.Min(dpi/96.0,Math.Min((rect.right-rect.left-12)/384.0,(rect.bottom-rect.top-8)/416.0));
        int w=(int)Math.Round(384*scale),h=(int)Math.Round(416*scale);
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
    internal void Advance(double elapsed,bool animate,bool disconnected)
    {
        if (elapsed>=(preview?18:120) || disconnected) { Decide(false);return; }
        if (animate) Frame(elapsed);
        else if (!armed) Frame(elapsed<.5?2.99:3.5);
    }
    internal void Start(Process parent)
    {
        Place();
        bool animate=SystemParameters.ClientAreaAnimation;
        Advance(0,animate,false);
        View.Show();
        clock.Start();
        timer.Interval=TimeSpan.FromMilliseconds(20);
        timer.Tick+=delegate{
            var t=clock.Elapsed.TotalSeconds;
            Advance(t,animate,parent!=null&&parent.HasExited);
            if(t>3.2 || (!animate && armed))timer.Interval=TimeSpan.FromMilliseconds(animate?60:500);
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
