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
class States {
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
    Check(!b.IsMouseOver && !b.IsPressed,key+" release");
    b.IsEnabled=false;
    Check(!b.IsEnabled,key+" disabled");
    if(key=="Pause")Save(key+"-disabled");
    b.IsEnabled=true;
    Check(b.IsEnabled,key+" re-enabled");
 }
 static void Buttons(params string[] names){
    foreach(string name in names)Exercise((Button)w.FindName(name));
 }
 [STAThread] static int Main(string[] args){
 try{
 var app=new Application();
 if(args.Length>1) output=args[1];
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
 Buttons("Queue","History","Authority","Settings","All","Minimize","Maximize","Close","SideToggle","Refresh","Pause","Inspect","New","Up","Down","Cancel","Copy","ShowReport");
 ((Button)w.FindName("Clear")).Visibility=Visibility.Visible; w.UpdateLayout();
 Buttons("Clear");
 ((Button)w.FindName("Reply")).IsEnabled=true;
 Buttons("Reply");
 var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
 MouseMove(row,"AbsoluteMove");Check(row.IsMouseOver,"row hover");
 row.IsSelected=true;Check(list.SelectedIndex==1,"row select");Save("selected");
 list.SelectedIndex=0;Check(!row.IsSelected,"deselect");
 ((UIElement)w.FindName("Workspace")).Visibility=Visibility.Collapsed;
 ((UIElement)w.FindName("Options")).Visibility=Visibility.Visible;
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
 foreach(string title in new[]{"通过并回传","失败并回传","受阻并回传","3 秒","6 秒","10 秒","30 秒"})
 {
    var btn=new Button {Content=title,Name="Choice"+rowButtons.Children.Count};
    rowButtons.Children.Add(btn);w.UpdateLayout();Exercise(btn);
 }
 w.Close();Console.WriteLine("PASS "+count+" panel checks");return 0;
 }catch(Exception e){Console.WriteLine(e);return 1;}
 }
}
