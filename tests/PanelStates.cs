using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
partial class States {
 static Window w;
 static readonly BindingFlags Flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
 static void MouseMove(FrameworkElement b,string action) {
 var source=PresentationSource.FromVisual(w);
 var point=b==null?new Point(10,6):b.TranslatePoint(new Point(b.ActualWidth/2,b.ActualHeight/2),w);
 var p=source.CompositionTarget.TransformToDevice.Transform(point);
 var a=typeof(UIElement).Assembly;
 var mouse=a.GetType("System.Windows.Input.RawMouseInputReport");
 var ctor=mouse.GetConstructors(Flags)[0];
 var pars=ctor.GetParameters();
 var report=ctor.Invoke(new object[]{Enum.Parse(pars[0].ParameterType,"Foreground"),Environment.TickCount,source,Enum.Parse(pars[3].ParameterType,action),(int)p.X,(int)p.Y,0,IntPtr.Zero});
 var e=(InputEventArgs)a.GetType("System.Windows.Input.InputReportEventArgs").GetConstructors(Flags)[0].Invoke(new object[]{null,report});
 e.RoutedEvent=(RoutedEvent)typeof(InputManager).GetField("PreviewInputReportEvent",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).GetValue(null);
 InputManager.Current.ProcessInput(e);
 }

 static int count;
 static string output;
 static void Save(string path){
    if (output==null) return;
    w.UpdateLayout();
    var b=new RenderTargetBitmap((int)w.ActualWidth,(int)w.ActualHeight,96,96,PixelFormats.Pbgra32);
    b.Render(w);
    var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(b));
    using(var s=File.Create(Path.Combine(output,path+".png")))png.Save(s);
 }
 static void Check(bool ok,string name) { if(!ok)throw new Exception(name); count++; }
 static void KeyEvent(ButtonBase b,bool down){
    b.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(w),Environment.TickCount,Key.Space){
        RoutedEvent=down?Keyboard.KeyDownEvent:Keyboard.KeyUpEvent});
 }
 static void Exercise(ButtonBase b){
    var key=b.Name;
    b.BringIntoView();
    w.UpdateLayout();
    MouseMove(b,"AbsoluteMove");
    Check(b.IsMouseOver,key+" hover");
    if (key=="New" || key=="ModeTitle" || key=="Up")Save(key+"-hover");
    KeyEvent(b,true);
    Check(b.IsPressed,key+" down");
    if (key=="New" || key=="AutoStart" || key=="Cancel")Save(key+"-pressed");
    KeyEvent(b,false);
    MouseMove(null,"AbsoluteMove");
    Check(!b.IsPressed,key+" release");
    Check(!b.IsMouseOver,key+" leave. Pointer over "+Mouse.DirectlyOver);
    b.IsEnabled=false;
    Check(!b.IsEnabled,key+" disabled");
    if(key=="Pause")Save(key+"-disabled");
    b.IsEnabled=true;
    Check(b.IsEnabled,key+" re-enabled");
 }
 static void Buttons(params string[] names){
    foreach(string name in names)Exercise((Button)w.FindName(name));
 }
 static Prompt OpenPrompt(bool demo){
    var p=new Prompt(demo);
    w=p.View;
    w.Left=-16000;w.Top=-16000;w.Show();w.UpdateLayout();
    MouseMove(null,"Activate,AbsoluteMove");
    return p;
 }
 static void PromptChecks(){
    foreach(bool allow in new[]{true,false}){
        var p=OpenPrompt(false);
        var b=allow?p.Allow:p.Deny;
        if(allow){
            for(int i=0;i<=118;i++){
                p.Advance(i/30.0,true,false);
                Check(!p.Allow.IsEnabled,"not enabled until bubble settles");
                if(i==28||i==46||i==72||i==84||i==111)Save("entry-"+i);
            }
        }else p.Advance(3.79,true,false);
        Check(!p.Allow.IsEnabled && !p.Deny.IsEnabled,"blocked during appearance");
        p.Decide(true);
        Check(w.IsVisible && p.ExitCode==20,"early click ignored");
        Save("prompt-disabled");
        p.Advance(4,true,false);
        Save("ready");
        Check(p.Allow.IsEnabled && p.Deny.IsEnabled,"prompt ready");
        w.UpdateLayout();
        MouseMove(b,"AbsoluteMove");
        Check(b.IsMouseOver,b.Name+" hover");Save(b.Name+"-hover");
        MouseMove(null,"AbsoluteMove");
        Check(!b.IsMouseOver,b.Name+" leave");
        MouseMove(b,"AbsoluteMove");
        KeyEvent(b,true);Check(b.IsPressed,b.Name+" down");Save(b.Name+"-pressed");
        KeyEvent(b,false);
        Check(w.IsVisible&&!p.Allow.IsEnabled&&!p.Deny.IsEnabled&&p.ExitCode==20,b.Name+" exits before dispatch");
        p.Decide(!allow);
        p.Advance(4.58,true,false);Save(b.Name+"-exit");
        Check(p.Art.Current==(allow?"keys3":"no2"),"correct exit pose");
        p.Advance(5.6,true,false);Save(b.Name+"-leave");
        p.Advance(6.10,true,false);Check(w.IsVisible!=allow,"different exit durations");
        p.Advance(6.9,true,false);
        Check(!w.IsVisible && p.ExitCode==(allow?10:20),b.Name+" decision");
        p.Decide(!allow);Check(p.ExitCode==(allow?10:20),"immutable decision");
    }
    string neg="[开心]还没成功。";
    Check(DragonCels.Mood(ref neg)=="受阻"&&neg=="还没成功。","negative wins over positive");
    var example=new Prompt(true,false,true);
    w=example.View;w.Left=-16000;w.Top=-16000;w.Show();
    example.Advance(4,true,false);example.Decide(true);
    for(int i=0;i<6;i++){
        for(int j=0;j<=19;j++)example.Advance(4+i*2.2+j*.04,true,false);
        Check(!((TextBlock)w.FindName("Speech")).Text.Contains("["),"hidden mood metadata");
        example.Advance(4.84+i*2.2,true,false);
        Check(example.Art.Current==new[]{"mood0","mood1","mood3","idle3","mood2","yes2"}[i],"react "+i+" "+example.Art.Current);
        Save("reaction"+i);
        for(int j=22;j<55;j++)example.Advance(4+i*2.2+j*.04,true,false);
    }
    w.Close();
    var companion=new Prompt(false,false,true);
    w=companion.View;w.Left=-16000;w.Top=-16000;w.Show();
    int signals=0;companion.Granted=delegate{signals++;};
    companion.Advance(4,true,false);companion.Decide(true);companion.Decide(true);
    Check(signals==1&&companion.Speaking&&!companion.Allow.IsVisible,"one grant and persistent pet");
    companion.Speak("voice","我先打开计算器。");
    companion.Speak("state","等待回传");
    companion.Advance(5.5,true,false);Save("speaking");
    Check(((TextBlock)w.FindName("Speaker")).Text=="Skydive"&&((TextBlock)w.FindName("Speech")).Text.StartsWith("我先"),"voice precedence");
    companion.Advance(9,true,false);
    Check(((TextBlock)w.FindName("Speech")).Text=="等待回传","return to labelled status");
    companion.Advance(130,true,false);Check(w.IsVisible,"no request timeout during work");
    companion.Speak("done","已完成");companion.Advance(134,true,false);
    Check(!w.IsVisible&&signals==1,"exit after task");
    foreach(bool yes in new[]{true,false}){
        var simple=new Prompt(false,true);
        w=simple.View;w.Left=-16000;w.Top=-16000;w.Show();
        simple.Advance(.6,true,false);w.UpdateLayout();
        MouseMove(null,"Activate,AbsoluteMove");Save("plain");
        var button=yes?simple.Allow:simple.Deny;
        MouseMove(button,"AbsoluteMove");Check(button.IsMouseOver,"plain hover");
        KeyEvent(button,true);Check(button.IsPressed,"plain down");KeyEvent(button,false);
        Check(!w.IsVisible&&simple.ExitCode==(yes?10:20),"plain selection");
    }
    var preview=OpenPrompt(true);
    preview.Advance(4,true,false);preview.Decide(true);preview.Advance(6,true,false);
    Check(!w.IsVisible && preview.ExitCode==0,"preview cannot grant");
    var close=OpenPrompt(false);
    close.Advance(4,true,false);close.Decide(true);w.Close();close.Advance(7,true,false);
    Check(close.ExitCode==20,"closing cannot grant");
    var lost=OpenPrompt(false);
    lost.Advance(4,true,false);lost.Decide(true);lost.Advance(5,true,true);
    Check(!w.IsVisible && lost.ExitCode==20,"parent exit");
    var late=OpenPrompt(false);
    late.Advance(5,true,false);late.Advance(120,true,false);late.Decide(true);
    late.Advance(123,true,false);Check(!w.IsVisible&&late.ExitCode==20,"animated timeout");
    var quick=OpenPrompt(false);
    quick.Advance(.6,false,false);quick.Decide(true);
    Check(!w.IsVisible&&quick.ExitCode==10,"no motion decision");
    foreach(bool demo in new[]{true,false}){
        var p=OpenPrompt(demo);
        p.Advance(0,false,false);
        Check(!p.Allow.IsEnabled,"reduced motion guarded");
        p.Advance(.6,false,false);
        Check(p.Allow.IsEnabled,"reduced motion ready");
        double limit=demo?18:120;
        p.Advance(limit-.01,false,false);Check(w.IsVisible,"before timeout");
        p.Advance(limit,false,false);
        Check(!w.IsVisible && p.ExitCode==(demo?0:20),"timeout");
    }
 }
 [STAThread] static int Main(string[] args){
 try{
 var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
 if(args.Length>1) output=args[1];
#if CHECK_UPDATES
 UpdateChecks();app.Shutdown();
 Console.WriteLine("PASS "+count+" update page checks");return 0;
#else
 using(var f=File.OpenRead(args[0]))w=(Window)XamlReader.Load(f);
 w.WindowStartupLocation=WindowStartupLocation.Manual;w.Left=-20000;w.Top=-20000;w.ShowActivated=false;w.ShowInTaskbar=false;
 ((UIElement)w.FindName("Empty")).Visibility=Visibility.Collapsed;
 var list=(ListBox)w.FindName("List");
 list.Items.Add(new {Title="测试任务 A",Project="桌面测试",Icon="\uE823",Ink="#AA6600",State="排队中",Time="14:30"});
 list.Items.Add(new {Title="校验读数",Project="计数器",Icon="\uE73E",Ink="#338855",State="已完成",Time="14:22"});
 ((TextBlock)w.FindName("TaskHeading")).Text="校验读数";
 ((TextBox)w.FindName("Report")).Text="计数器读数为 1";
 w.Show(); w.UpdateLayout();
 MouseMove(null,"Activate,AbsoluteMove");
 Buttons("Queue","History","Authority","Updates","Settings","All","Minimize","Maximize","Close","SideToggle","Refresh","Pause","Inspect","New","Up","Down","Cancel","Copy","ShowReport");
 ((Button)w.FindName("Clear")).Visibility=Visibility.Visible; w.UpdateLayout();
 Buttons("Clear");
 ((Button)w.FindName("Reply")).IsEnabled=true;
 Buttons("Reply");
 var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
 MouseMove(row,"AbsoluteMove");Check(row.IsMouseOver,"row hover");
 row.IsSelected=true;Check(list.SelectedIndex==1,"row select");Save("selected");
 list.SelectedIndex=0;Check(!row.IsSelected,"deselect");
 ((UIElement)w.FindName("Workspace")).Visibility=Visibility.Collapsed;
 ((UIElement)w.FindName("FormPage")).Visibility=Visibility.Visible;
 var fields=(StackPanel)w.FindName("Fields");
 var mode=new RadioButton{Name="ModeTitle",Content="任务标题"};
 var mode2=new RadioButton{Name="ModeService",Content="程序内回传"};
 var startup=new CheckBox{Name="AutoStart",Content="登录后启动"};
 var input=new TextBox{Name="Input", Text="6"};
 fields.Children.Add(mode);fields.Children.Add(mode2);fields.Children.Add(startup);fields.Children.Add(input);w.UpdateLayout();
 Exercise(mode);Check(mode.IsChecked==true,"select title");
 Exercise(mode2);Check(mode2.IsChecked==true && mode.IsChecked==false,"select service");
 Exercise(startup);Check(startup.IsChecked==true,"switch on");
 Exercise(startup);Check(startup.IsChecked==false,"switch off");
 MouseMove(input,"AbsoluteMove");Check(input.IsMouseOver,"text hover");
 MouseMove(null,"AbsoluteMove");Check(!input.IsMouseOver,"text leave");
 fields.Children.Clear();
 var rowButtons=new WrapPanel();
 fields.Children.Add(rowButtons);
 foreach(string title in new[]{"通过并回传","失败并回传","受阻并回传","3 秒","6 秒","10 秒","30 秒",
     "授权测试助手","结束授权","1 小时","2 小时","4 小时","8 小时","预览小助手","保存设置"})
 {
    var btn=new Button {Content=title,Name="Choice"+rowButtons.Children.Count};
    rowButtons.Children.Add(btn);w.UpdateLayout();Exercise(btn);
 }
 fields.Children.Clear();
 var gates=new UniformGrid{Rows=1};fields.Children.Add(gates);
 foreach(string title in new[]{"弹窗请求允许","倒计时提示","鼠标空闲时插入"}){
    var b=new RadioButton{Name="Gate"+gates.Children.Count,Content=title};
    gates.Children.Add(b);w.UpdateLayout();Exercise(b);
    Check(b.IsChecked==true && gates.Children.OfType<RadioButton>().Count(x=>x.IsChecked==true)==1,"one mode "+title);
 }
 w.Close();PromptChecks();
 app.Shutdown();
 Console.WriteLine("PASS "+count+" panel and prompt checks");return 0;
#endif
 }catch(Exception e){Console.WriteLine(e);return 1;}
 }
}
