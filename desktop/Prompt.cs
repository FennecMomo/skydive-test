using System;
using System.Diagnostics;
using System.IO;
using System.Text;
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
    internal readonly DragonCels Art;
    readonly bool plain,keep;
    bool speaking;
    double startedTalking,voiceUntil,exitAt;
    string mood="专注";
    double reactedAt;
    int example=-1;
    static readonly string[] Examples={
        "[思考]我在核对计算器的读数。",
        "[疑惑]这里还有一个窗口？",
        "[受阻]没找到刚才的按钮。",
        "[等待]等一下，界面还在加载。",
        "[发现]找到结果了，是 42。",
        "[开心]和预期一致！"
    };
    string fallback="正在准备…";
    internal Action Granted;
    internal bool Speaking {get{return speaking;}}
    readonly Stopwatch clock=new Stopwatch();
    readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Render);
    readonly bool preview;
    bool armed,closed,reduced;
    bool? choice;
    double elapsed,chosenAt;
    internal int ExitCode {get;private set;}
    T Get<T>(string name) where T:class {return (T)View.FindName(name);}
    internal Prompt(bool demo,bool normal=false,bool companion=false)
    {
        preview=demo;plain=normal;keep=companion;
        ExitCode=preview?0:20;
        if(plain){
            // The plain dialog consumes the same implicit Button template as the dashboard.
            var xml=new System.Xml.XmlDocument{XmlResolver=null};
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("MainTheme.xaml"))xml.Load(stream);
            string theme=xml.GetElementsByTagName("Window.Resources")[0].InnerXml;
            using(var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("PlainPrompt.xaml")))
                View=(Window)XamlReader.Parse(reader.ReadToEnd().Replace("<!--PanelTheme-->",theme));
        }else{
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Prompt.xaml"))
                View=(Window)XamlReader.Load(stream);
            Art=new DragonCels();Get<Canvas>("Stage").Children.Insert(0,Art);
            bubble=Get<Canvas>("Bubble");dot1=Get<Ellipse>("Dot1");dot2=Get<Ellipse>("Dot2");
            pop=Get<ScaleTransform>("Pop");drift=Get<TranslateTransform>("Float");
        }
        Allow=Get<Button>("Allow");Deny=Get<Button>("Deny");
        Allow.Click+=delegate{Decide(true);};
        Deny.Click+=delegate{Decide(false);};
        View.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape)Decide(false);};
        View.Closed+=delegate{closed=true;timer.Stop();};
        Enable(false);
    }
    void Enable(bool ready)
    {
        armed=ready;
        if(!plain)bubble.IsHitTestVisible=ready;
        Allow.IsEnabled=Deny.IsEnabled=ready;
    }
    internal void Decide(bool yes)
    {
        if(closed || speaking || choice.HasValue || (yes && !armed))return;
        chosenAt=clock.IsRunning?clock.Elapsed.TotalSeconds:elapsed;
        choice=yes && chosenAt<(preview?18:120);
        Enable(false);
        if(keep&&choice==true){
            BeginTalk();
            if(Granted!=null)Granted();
            return;
        }
        if(reduced||plain){Finish();return;}
        timer.Interval=TimeSpan.FromMilliseconds(25);
        Advance(chosenAt,true,false);
    }
    internal void BeginTalk(){
        Enable(false);speaking=true;choice=null;startedTalking=elapsed;
        Allow.Visibility=Deny.Visibility=Get<UIElement>("Question").Visibility=Visibility.Collapsed;
        Get<UIElement>("Dialogue").Visibility=Visibility.Visible;
        pop.ScaleX=pop.ScaleY=bubble.Opacity=dot1.Opacity=dot2.Opacity=1;
        var h=new WindowInteropHelper(View).Handle;
        if(h!=IntPtr.Zero){
            var flags=GetWindowLongPtrW(h,-20);
            SetWindowLongPtrW(h,-20,new IntPtr(flags.ToInt64()|0x20));
        }
        Speak("state",fallback);
    }
    internal void Speak(string kind,string text){
        if(!speaking||closed||exitAt>0)return;
        bool voice=kind=="voice";
        if(kind=="cancel"){View.Close();return;}
        if(kind=="done"||kind=="stop"){
            voiceUntil=0;
            choice=kind=="done";exitAt=elapsed+1.25;
        }
        if(voice)voiceUntil=elapsed+4;
        else if(kind=="state"){
            fallback=text;
            if(elapsed<voiceUntil)return;
        }
        string next=DragonCels.Mood(ref text);
        if(String.IsNullOrEmpty(text))return;
        if(next!=mood){mood=next;reactedAt=elapsed;}
        Get<TextBlock>("Speaker").Text=voice?(preview?"示例播报":"Skydive"):"服务状态";
        Get<TextBlock>("Speech").Text=text;
    }
    async void ReadMessages(){
        try{
            using(var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8)){
                while(!closed){
                    string line=await input.ReadLineAsync();
                    if(line==null||line=="cancel"){if(!closed)View.Close();return;}
                    int split=line.IndexOf(' ');
                    if(split<1)continue;
                    Speak(line.Substring(0,split),line.Substring(split+1));
                    if(exitAt>0)return;
                }
            }
        }catch(IOException){if(!closed)View.Close();}
    }
    void Finish()
    {
        if(!preview && !keep && choice==true)ExitCode=10;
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
        double scale=Math.Min(dpi/96.0,Math.Min((rect.right-rect.left-12)/View.Width,(rect.bottom-rect.top-8)/View.Height));
        int w=(int)Math.Round(View.Width*scale),h=(int)Math.Round(View.Height*scale);
        var hwnd=new WindowInteropHelper(View).EnsureHandle();
        var flags=GetWindowLongPtrW(hwnd,-20);
        SetWindowLongPtrW(hwnd,-20,new IntPtr(flags.ToInt64()|0x08000000|0x80));
        HwndSource.FromHwnd(hwnd).AddHook(HitTest);
        SetWindowPos(hwnd,new IntPtr(-1),plain?(rect.right+rect.left-w)/2:rect.right-w-(int)(6*scale),
            plain?(rect.top+rect.bottom-h)/2:rect.bottom-h,w,h,0x10);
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
        if(speaking){
            double age=time-startedTalking;
            if(preview&&exitAt==0){
                int index=(int)(age/2.2);
                if(index>=Examples.Length)Speak("done","预览结束。");
                else if(index!=example){example=index;Speak("voice",Examples[index]);}
            }
            if(voiceUntil>0&&time>=voiceUntil){voiceUntil=0;Speak("state",fallback);}
            if(exitAt>0 && time>=exitAt){
                if(reduced||time-exitAt>=(choice==true?DragonCels.HappyEnd:DragonCels.QuietEnd)){Finish();return;}
                Frame(time+4,time-exitAt);
            }else Art.React(exitAt>0?"收势":mood,time-reactedAt,age,reduced);
            return;
        }
        if(!choice.HasValue && time>=(preview?18:120)){Decide(false);return;}
        if(choice.HasValue){
            double since=time-chosenAt;
            if(reduced || since>=(choice.Value?DragonCels.HappyEnd:DragonCels.QuietEnd)){Finish();return;}
            Frame(time,since);
            return;
        }
        if(!plain && (animate || !armed))Frame(animate?time:4,0);
        bool ready=time>=(animate&&!plain?DragonCels.Ready:.5);
        if(ready!=armed)Enable(ready);
    }
    internal void Start(Process parent,bool observe=false)
    {
        Place();
        bool animate=SystemParameters.ClientAreaAnimation;
        if(observe)BeginTalk();
        Advance(0,animate,false);
        View.Show();
        clock.Start();
        timer.Interval=TimeSpan.FromMilliseconds(25);
        timer.Tick+=delegate{
            Advance(clock.Elapsed.TotalSeconds,animate,parent!=null&&parent.HasExited);
            if(armed||speaking)timer.Interval=TimeSpan.FromMilliseconds(!animate?250:plain?150:exitAt>0||Art.Moving?30:50);
        };
        timer.Start();
        if(keep&&!preview)View.Dispatcher.BeginInvoke(new Action(ReadMessages));
    }
    [STAThread] static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        string mode=args.Length==0?"--demo":args[0];
        bool preview=args.Length<=1&&(mode=="--preview"||mode=="--demo"||mode=="--plain-preview");
        bool observe=mode=="--observe";
        bool persistent=observe||mode=="--companion"||mode=="--demo"||mode=="--preview";
        int id;
        Process parent=null;
        try{
            if(!preview){
                if(args.Length!=2||(!persistent&&mode!="--plain"&&mode!="--request")||!Int32.TryParse(args[1],out id))return 2;
                parent=Process.GetProcessById(id);
            }
            var app=new Application();
            var prompt=new Prompt(preview,mode=="--plain"||mode=="--plain-preview",persistent);
            if(!preview&&mode=="--companion")prompt.Granted=delegate{
                try{var stream=Console.OpenStandardOutput();var bytes=Encoding.ASCII.GetBytes("allowed\n");stream.Write(bytes,0,bytes.Length);stream.Flush();}
                catch(IOException){prompt.View.Close();}
            };
            prompt.Start(parent,observe);
            app.Run();
            return prompt.ExitCode;
        } catch(Exception){return 2;}
        finally{if(parent!=null)parent.Dispose();}
    }
}
