using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Obj = System.Collections.Generic.Dictionary<string,object>;
using Button = System.Windows.Controls.Button;
using Brush = System.Windows.Media.Brush;

static class PanelApp
{
    static string endpoint;
    static int daemon;
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out int pid);

    internal static T Load<T>(string name) where T:class
    {
        using (var s=Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
            return (T)XamlReader.Load(s);
    }
    internal static async Task<Obj> Request(string op, object arguments=null)
    {
        using (var pipe=new NamedPipeClientStream(".",endpoint,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification))
        {
            await pipe.ConnectAsync(2000);
            int pid;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out pid)||pid!=daemon)
                throw new IOException("调度服务已重新启动，请重新打开管理窗口。");
            var utf=new UTF8Encoding(false,true);
            var json=new JavaScriptSerializer {MaxJsonLength=16777216,RecursionLimit=48};
            using (var input=new StreamReader(pipe,utf,false,4096,true))
            using (var output=new StreamWriter(pipe,utf,4096,true) {AutoFlush=true})
            {
                await output.WriteLineAsync(json.Serialize(new {op=op, args=arguments}));
                var read=input.ReadLineAsync();
                if (await Task.WhenAny(read,Task.Delay(6000))!=read || read.Result==null)
                    throw new IOException("调度服务未响应，请先核对任务状态。");
                var reply=json.Deserialize<Obj>(read.Result);
                if (reply.ContainsKey("error")) throw new IOException(reply["error"].ToString());
                return (Obj)reply["value"];
            }
        }
    }
    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length!=2 || !Int32.TryParse(args[1],out daemon)) return 2;
        endpoint=args[0];
        try
        {
            var app=new Application();
            var panel=new Dashboard();
            var parent=Process.GetProcessById(daemon);
            parent.EnableRaisingEvents=true;
            parent.Exited+=delegate {app.Dispatcher.BeginInvoke(new Action(app.Shutdown));};
            if (parent.HasExited) return 1;
            app.Run(panel.Window);
            return 0;
        }
        catch(Exception e)
        {
            var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SkydiveService");
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root,"panel-error.log"),e.ToString());
            return 1;
        }
    }
}

sealed partial class Dashboard
{
    internal readonly Window Window=PanelApp.Load<Window>("Panel.xaml");
    T Get<T>(string name) where T:class {return (T)Window.FindName(name);}
    Button B(string name){return Get<Button>(name);}
    void Show(string name,bool show){Get<UIElement>(name).Visibility=show?Visibility.Visible:Visibility.Collapsed;}
    void Label(string name,string value){Get<TextBlock>(name).Text=value;}
    Brush StyleBrush(string name){return (Brush)Window.FindResource(name);}
    static Brush Color(string value){return (Brush)new BrushConverter().ConvertFromString(value);}
    static string S(Obj d,string key){return d!=null && d.ContainsKey(key) && d[key]!=null?d[key].ToString():"";}
    static bool Flag(Obj d,string key){return S(d,key)=="True";}
    static Obj Data(Obj d,string key){return d!=null&&d.ContainsKey(key)?d[key] as Obj:null;}
    static long N(Obj d,string key){ long v;return long.TryParse(S(d,key),out v)?v:0; }
    static string Local(Obj d,string key,bool full)
    {
        long ms=N(d,key);
        if(ms==0)return "—";
        DateTime t=DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;
        return t.ToString(full?"MM-dd HH:mm:ss":t.Date==DateTime.Today?"HH:mm:ss":"MM-dd HH:mm");
    }
    static readonly Dictionary<string,string> States = new Dictionary<string,string>{
        {"queued","排队中"},{"authorization","等待授权"},{"starting","准备中"},{"countdown","倒计时"},
        {"asking","等待允许"},{"focus_wait","等待焦点"},{"user_idle","等待空闲"},{"idle_visible","浮窗空闲"},
        {"starting_skydive","启动中"},{"waiting_launch","等待启动"},{"submitted","已投送"},{"dispatching","投送中"},
        {"waiting","等待回传"},{"observing","等待回传"},{"operating","执行中"},{"waiting_reconnect","等待重连"},{"recovering","恢复中"},
        {"notice","等待处理"},{"finishing","收尾中"},{"verifying","核验中"},{"passed","通过"},{"failed","失败"},
        {"unverified","待核对"},{"cancelled","已取消"},{"blocked","受阻"},{"target_changed","目标变化"},
        {"precondition_matched","已满足"},{"timeout","超时"},{"interrupted","已中断"},{"connection_error","连接失败"},
        {"setup_required","等待设置"},{"error","异常"},{"no_report","未回传"},{"needs_input","等待输入"},{"paused","已暂停"},
        {"busy","桌面忙碌"},{"draft_returned","退回草稿"},{"ready","就绪"},{"not_running","未启动"},{"hidden","浮窗已收起"},
        {"needs_authorization","需要授权"},{"closed","普通权限"},{"waiting_confirmation","待确认"},{"authorized","已授权"},
        {"confirming","授权中"},{"unknown","未检查"},{"unavailable","暂不可用"},{"user_takeover","用户接管"},
        {"usage_limit","用量受限"},{"usage_warning","用量提醒"},{"execution_failed","执行出错"},{"preserved","保留现场"},
        {"untouched","未操作"},{"unconfirmed","未确认"},{"quit","已退出"},{"stopped","已停止"}
    };
    static string State(string s){return States.ContainsKey(s)?States[s]:s==""?"—":s;}
    public sealed class Row
    {
        public Obj Job;
        public string Title {get{return S(Job,"task").Replace("\r"," ").Replace("\n"," ");}}
        public string Project {get{return S(Job,"project")==""?"未分组":S(Job,"project");}}
        public string State {get{return Flag(Job,"cancelRequested")&&!Ended?"正在停止":Dashboard.State(S(Job,"stage"));}}
        public string Time {get{return Local(Job,"createdAt",false);}}
        public bool Ended {get{return N(Job,"finishedAt")!=0;}}
        public string Id {get{return S(Job,"taskId");}}
        public string Ink {get{
            if (!Ended)return S(Job,"status")=="waiting"?"#AD6A1D":"#3169AB";
            return S(Job,"stage")=="passed"?"#278463":S(Job,"stage")=="cancelled"?"#747785":"#C34B42";
        }}
        public string Icon {get{
            if (!Ended)return S(Job,"status")=="waiting"?"\uE823":"\uE768";
            return S(Job,"stage")=="passed"?"\uE73E":S(Job,"stage")=="cancelled"?"\uE711":"\uE7BA";
        }}
        public override string ToString(){return Title;}
    }
    readonly DispatcherTimer pulse = new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(1200)};
    readonly ListBox list;
    readonly TextBox search;
    bool loading,rendering,details=true,disposed;
    string page="Queue",project="",selection="",signature="",detailKey="",projectsKey="";
    Obj snapshot;
    string reportTarget="", reportRequest="", draftId="", draft="";
    bool submitting;
    List<Row> rows=new List<Row>();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h,int attr,ref int value,int n);

    internal Dashboard(bool connect=true)
    {
        var icon=BitmapFrame.Create(new Uri(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Skydive.ico")));
        Window.Icon=icon; Get<Image>("Logo").Source=icon;
        WindowChrome.SetWindowChrome(Window,new WindowChrome{CaptionHeight=0,GlassFrameThickness=new Thickness(0),ResizeBorderThickness=new Thickness(6),UseAeroCaptionButtons=false});
        Window.SourceInitialized+=delegate {int round=2;DwmSetWindowAttribute(new WindowInteropHelper(Window).Handle,33,ref round,4);};
        Window.StateChanged+=delegate {
            bool max=Window.WindowState==WindowState.Maximized;
            B("Maximize").Tag=max?"\uE923":"\uE922";
            B("Maximize").ToolTip=max?"还原":"最大化";
            Get<Grid>("Shell").Margin=new Thickness(max?8:0);
        };
        Window.SizeChanged+=delegate{
            Get<ContentControl>("SmallScenery").Height=Window.ActualHeight<675?66:128;
            Get<TextBlock>("CurrentProject").MaxWidth=Math.Max(65,Math.Min(180,Window.ActualWidth-860));
        };
        Get<Grid>("TitleBand").MouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e){
            if(Get<Grid>("TitleBand").IsMouseOver && Get<TextBox>("Search").IsMouseOver)return;
            if (e.ClickCount==2) Maximize(); else if(e.LeftButton==MouseButtonState.Pressed)Window.DragMove();
        };
        B("Close").Click+=delegate{Window.Close();};
        B("Minimize").Click+=delegate{Window.WindowState=WindowState.Minimized;};
        B("Maximize").Click+=delegate{Maximize();};
        B("SideToggle").Click+=delegate{
            var column=Get<ColumnDefinition>("SideWidth");
            column.Width=new GridLength(column.ActualWidth<1?210:0);
        };
        Get<ContentControl>("Scenery").Content=PanelApp.Load<Viewbox>("Flight.xaml");
        Get<ContentControl>("SmallScenery").Content=PanelApp.Load<Viewbox>("Flight.xaml");
        list=Get<ListBox>("List");
        list.SelectionChanged+=delegate{
            if(rendering)return;
            var row=list.SelectedItem as Row;selection=row==null?"":row.Id;UpdateDetails();
        };
        list.MouseDoubleClick+=delegate{if(list.SelectedItem!=null){details=true;UpdateDetails();}};
        search=Get<TextBox>("Search");
        search.TextChanged+=delegate{
            Show("Placeholder",search.Text=="");Show("Clear",search.Text!="");signature="";Render();
        };
        Window.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
            if(e.Key==Key.F&&Keyboard.Modifiers==ModifierKeys.Control&&Browsing){search.Focus();search.SelectAll();e.Handled=true;}
            if(e.Key==Key.Escape){if(Browsing)search.Clear();else Navigate("Queue");e.Handled=true;}
            if(e.Key==Key.F5){Refresh(true);e.Handled=true;}
        };
        B("Clear").Click+=delegate{search.Clear();search.Focus();};
        B("Queue").Click+=delegate{Navigate("Queue");};
        B("History").Click+=delegate{Navigate("History");};
        B("Reply").Click+=delegate{Navigate("Reply");};
        B("ShowReport").Click+=delegate{if(selection==reportTarget)Navigate("Reply");};
        B("Settings").Click+=delegate{Navigate("Settings");};
        B("Updates").Click+=delegate{Navigate("Updates");};
        B("New").Click+=delegate{Navigate("New");};
        B("All").Click+=delegate{ChooseProject("");};
        B("EmptyAction").Click+=delegate{if(project!=""||search.Text!=""){search.Clear();ChooseProject("");}else Navigate("New");};
        B("Inspect").Click+=delegate{details=!details;UpdateDetails();};
        B("Refresh").Click+=delegate{Refresh(true);};
        B("Pause").Click+=delegate{if(snapshot!=null)Action(Flag(snapshot,"paused")?"resume":"pause",null);};
        B("Authority").Click+=delegate{Navigate("Authority");};
        B("Copy").Click+=delegate{try{Clipboard.SetText(Get<TextBox>("Report").Text);}catch(Exception e){Alert(e.Message);}};
        foreach(string n in new[]{"Up","Down","Cancel"}){
            string op=n.ToLowerInvariant();
            B(n).Click+=delegate{
                var key=selection;
                if(key!=""&&(op!="cancel"||Confirm("取消当前选中的任务？已执行的操作无法撤销。")))Action(op,new{taskId=key});
            };
        }
        pulse.Tick+=delegate{if(Window.WindowState!=WindowState.Minimized)Refresh(false);};
        if(connect)Window.Loaded+=delegate{Refresh(true);pulse.Start();};
        Window.Closed+=delegate{disposed=true;pulse.Stop();};
    }
    void Maximize(){Window.WindowState=Window.WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;}
    bool Confirm(string text){return MessageBox.Show(Window,text,"Skydive",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK;}
    bool Browsing {get{return page=="Queue"||page=="History";}}
    void Alert(string e){Label("Message",e);Show("Alert",!String.IsNullOrEmpty(e));}
    void Highlight(Button b,bool selected){b.Background=selected?StyleBrush("White"):Brushes.Transparent;b.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;}
    void ChooseProject(string p){project=p;signature="";Navigate(Browsing?page:"Queue");}
    void Navigate(string pageName){
        if(snapshot==null)return;
        page=pageName;Alert("");signature="";selection="";detailKey="";
        if(!Browsing)BuildForm();
        Render();
    }
    async void Action(string op,object args)
    {
        try {await PanelApp.Request(op,args);Alert("");Refresh(false);}
        catch(Exception ex){Alert(ex.Message);}
    }
    async void Refresh(bool probe)
    {
        if (loading||disposed)return;loading=true;
        try {
            if (probe) await PanelApp.Request("skydive_status",new{refresh=true});
            var s=await PanelApp.Request("snapshot");
            if(disposed)return;
            snapshot=s;
            if(Flag(s,"openAuthorization")) {Navigate("Authority");return;}
            if(probe)Alert("");
            if(S(s,"fault")!="")Alert(S(s,"fault"));
            reportTarget=S(s,"reportTask");
            B("Reply").IsEnabled=reportTarget!="" && !submitting;
            string request=S(s,"reportPage");
            if(!submitting && reportTarget!="" && request!="" && reportRequest!=request){
                reportRequest=request;
                Navigate("Reply");
                return;
            }
            if(page=="Reply" && reportTarget!=draftId && !submitting){
                Navigate("Queue");
                Alert("原任务已结束，回传已关闭。");
                return;
            }
            Render();
        }catch(Exception e){Alert(e.Message);}
        finally{loading=false;}
    }

    void Render()
    {
        if(snapshot==null)return;
        Window.Title="Skydive Service  v"+S(snapshot,"version");
        B("Updates").Content="版本更新   v"+S(snapshot,"version");
        string updatePhase=S(Data(snapshot,"update"),"state");
        B("Updates").Foreground=Color(updatePhase=="ready"||updatePhase=="available"||updatePhase=="waitingForExit"?"#AD421A":"#32353C");
        bool paused=Flag(snapshot,"paused");
        string auth=S(snapshot,"session"), probe=State(S(snapshot,"skydive"));
        B("Pause").Tag=paused?"\uE768":"\uE769";B("Pause").Content=paused?"恢复调度":"暂停调度";
        B("Authority").Content=auth=="authorized"||auth=="busy"?"管理授权":auth=="waiting_confirmation"?"确认授权":"测试授权";
        Get<System.Windows.Shapes.Ellipse>("Light").Fill=Color(paused?"#C17B3B":"#338867");
        string expires=S(snapshot,"expires");DateTime expiry;
        string authText=auth=="busy"?"助手运行中":State(auth);
        if (auth=="authorized" && DateTime.TryParse(expires,out expiry))authText+=" 至 "+expiry.ToString("HH:mm");
        Label("State",(paused?"调度已暂停":"服务在线")+"    ·    Skydive "+probe+"    ·    "+authText);
        Label("Location",page=="Updates"?"版本更新":page=="Authority"?"测试授权":page=="Reply"?"任务回传":page=="Settings"?"设置":page=="New"?"新建任务":page=="Queue"?"任务队列":"执行历史");
        Show("Chevron",Browsing);Show("CurrentProject",Browsing);Show("Tools",Browsing);
        Show("Workspace",Browsing);Show("FormPage",!Browsing);
        search.IsEnabled=Browsing;
        Label("CurrentProject",project==""?"全部项目":project);
        foreach(var name in new[]{"Queue","History","Settings","Reply","Authority","Updates"})Highlight(B(name),page==name);
        if(page=="Authority")UpdateAuthority();
        if(page=="Updates")RefreshUpdates();
        Highlight(B("All"),project=="");
        var jobs=((System.Collections.IEnumerable)snapshot["jobs"]).Cast<Obj>().Select(j=>new Row{Job=j}).ToList();
        var projects=jobs.Select(j=>j.Project).Distinct().ToArray();
        string key=String.Join("\n",projects)+"|"+project;
        if(key!=projectsKey){
            projectsKey=key;
            var panel=Get<StackPanel>("Projects");panel.Children.Clear();
            foreach(var name in projects){
                var b=new Button{Tag="\uE8B7",Content=name.Length>10?name.Substring(0,9)+"…":name,ToolTip=name,Style=(Style)Window.FindResource("Nav")};
                b.Click+=delegate{ChooseProject(name);};Highlight(b,project==name);panel.Children.Add(b);
            }
        }
        if(!Browsing){Label("Summary","");return;}
        var word=search.Text.Trim();
        rows=jobs.Where(r=>r.Ended==(page=="History")&&(project==""||project==r.Project)&&
            (word==""||(r.Title+" "+r.Project+" "+r.Id+" "+r.State).IndexOf(word,StringComparison.OrdinalIgnoreCase)>=0)).ToList();
        Label("Summary",rows.Count+" 个任务"+(page=="Queue"?"    ·    "+S(snapshot,"waiting")+" 个等待中":""));
        string sig=String.Join(",",rows.Select(r=>r.Id+":"+S(r.Job,"revision")+":"+S(r.Job,"queuePosition")));
        if(signature!=sig||rows.Count==0){
            signature=sig;
            rendering=true;
            if(rows.Count!=0&&!rows.Any(r=>r.Id==selection))selection=rows[0].Id;
            if(rows.Count==0)selection="";
            list.ItemsSource=rows;
            list.SelectedItem=rows.FirstOrDefault(r=>r.Id==selection);
            rendering=false;
            Show("Empty",rows.Count==0);
            bool filter=project!=""||word!="";
            Label("EmptyText",filter?"没有匹配的任务":page=="History"?"暂无执行历史":"队列为空");
            B("EmptyAction").Content=filter?"清除筛选":"新建任务";
            B("EmptyAction").Tag=filter?"\uE711":"\uE710";
        }
        UpdateDetails();
    }
    void Fact(string name,string value){
        if(String.IsNullOrEmpty(value))return;
        var g=new Grid{Margin=new Thickness(0,6,0,6)};
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(77)});
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock {Text=name,Foreground=Color("#73737D")});
        var val=new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap};
        Grid.SetColumn(val,1);g.Children.Add(val);Get<StackPanel>("Facts").Children.Add(g);
    }
    async void UpdateDetails(){
        if(!Browsing)return;
        var row=rows.FirstOrDefault(x=>x.Id==selection);
        bool show=details&&row!=null;
        Get<ColumnDefinition>("DetailWidth").Width=new GridLength(show?281:0);
        Show("Details",show); B("Inspect").Background=show?StyleBrush("Shade"):Brushes.Transparent;
        if(!show){detailKey="";return;}
        string key=row.Id+":"+S(row.Job,"revision")+":"+S(row.Job,"queuePosition")+":"+S(snapshot,"waiting");
        if(key==detailKey)return;detailKey=key;
        Show("Actions",false);Show("Report",false);Show("ResultHeading",false);
        Get<StackPanel>("Facts").Children.Clear();
        Label("TaskHeading",row.Title);
        try {
            var data=await PanelApp.Request("details",new{taskId=row.Id});
            if(disposed||detailKey!=key)return;
            var result=Data(data,"result");
            var progress=Data(data,"progress");
            long pos=N(data,"queuePosition");
            Label("TaskHeading",S(data,"task"));
            Fact("项目",row.Project);
            Fact("状态",row.State);
            if(pos>0)Fact("队列位置","第 "+pos+" 位");
            Fact("来源",S(row.Job,"source")=="local-"?"本机":"会话 "+S(row.Job,"source"));
            Fact("任务编号",row.Id.Substring(0,12));
            Fact("提交时间",Local(data,"createdAt",true));
            if(N(data,"startedAt")>0)Fact("开始时间",Local(data,"startedAt",true));
            if(row.Ended)Fact("结束时间",Local(data,"finishedAt",true));
            Fact("目标窗口",S(data,"targetWindow"));
            Fact("回传窗口",S(result??progress,"replyWindow"));
            if(S(result,"verified")!="")Fact("独立核验",Flag(result,"verified")?"已核对":"未确认");
            if(S(result,"cleanup")!="")Fact("收尾",State(S(result,"cleanup")));
            if(N(result??progress,"retryCount")+N(result??progress,"continueCount")>0)
                Fact("恢复次数",N(result??progress,"retryCount")+" 次重试，"+N(result??progress,"continueCount")+" 次继续");
            Show("Actions",true);Show("Up",pos>0);Show("Down",pos>0);
            B("Up").IsEnabled=pos>1;B("Down").IsEnabled=pos<N(snapshot,"waiting");
            Show("ShowReport",!row.Ended&&pos==0&&row.Id==reportTarget);
            Show("Cancel",!row.Ended);B("Cancel").IsEnabled=!Flag(data,"cancelRequested");
            string report=(S(result,"report")+"\n"+S(result,"detail")).Trim();
            if(report=="" && S(progress,"waitReason")!="")report=State(S(progress,"waitReason"));
            Show("Copy",report!="");Show("Report",report!="");
            if(report!=""){Show("ResultHeading",true);Label("ResultHeading",row.Ended?"执行结果":"等待原因");Get<TextBox>("Report").Text=report;}
        }
        catch(Exception e){detailKey="";Alert(e.Message);}
    }
    StackPanel fields;
    void Heading(string text){
        fields.Children.Add(new TextBlock{Text=text,FontSize=17,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,10,0,9)});
    }
    void Field(string name,FrameworkElement input)
    {
        var g=new Grid{Margin=new Thickness(0,5,0,6)};
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(190)});
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center});
        AutomationProperties.SetName(input,name);
        Grid.SetColumn(input,1);g.Children.Add(input);fields.Children.Add(g);
    }
    Button Command(string name,string label,bool accent,Action click)
    {
        var b=new Button{Name=name,Content=label,Margin=new Thickness(0,0,10,0),Padding=new Thickness(18,0,18,0),
            Foreground=accent?Brushes.White:Color("#32353C"),Background=StyleBrush(accent?"Accent":"Shade")};
        b.Click+=delegate{click();};return b;
    }
    System.Windows.Controls.Primitives.UniformGrid Mode(string selectedMode)
    {
        var c=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
        if(selectedMode=="Window") selectedMode="Service";
        foreach(string mode in new[]{"Auto","Service","Title"})
            c.Children.Add(new RadioButton{Name="Mode"+mode, Tag=mode, IsChecked=selectedMode==mode,
                Content=mode=="Auto"?"自动选择":mode=="Title"?"任务标题":"程序内回传"});
        return c;
    }
    static string ModeValue(System.Windows.Controls.Primitives.UniformGrid c){return (string)c.Children.OfType<RadioButton>().Single(r=>r.IsChecked==true).Tag;}
    void BuildReply(WrapPanel actions)
    {
        string key=reportTarget;
        if(key.Length!=32){Heading("没有等待回传的任务");return;}
        if(draftId!=key){ draftId=key; draft=""; }
        var task=((System.Collections.IEnumerable)snapshot["jobs"]).Cast<Obj>().FirstOrDefault(x=>S(x,"taskId")==key);
        Heading("当前任务  "+key.Substring(0,8).ToUpperInvariant());
        fields.Children.Add(new TextBlock{Text=S(task,"task"),TextWrapping=TextWrapping.Wrap,MaxHeight=80,
            TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,0,0,16)});
        Heading("实际结果");
        var body=new TextBox{Name="ReplyText",Text=draft,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
            VerticalContentAlignment=VerticalAlignment.Top,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Height=204,MaxLength=24000,Padding=new Thickness(14,10,14,10)};
        AutomationProperties.SetName(body,"实际结果");
        body.TextChanged+=delegate{if(draftId==key)draft=body.Text;};
        fields.Children.Add(body);
        foreach(var verdict in new[]{"passed","failed","blocked"}){
            string v=verdict;
            var b=Command("Reply"+v,v=="passed"?"通过并回传":v=="failed"?"失败并回传":"受阻并回传",
                v=="passed",async delegate{
                    if(submitting||reportTarget!=key||draftId!=key)return;
                    if(String.IsNullOrWhiteSpace(body.Text)){Alert("请先填写实际结果。");body.Focus();return;}
                    submitting=true;
                    actions.IsEnabled=false;
                    body.IsReadOnly=true;
                    try{
                        var receipt=await PanelApp.Request("submit_report",new{taskId=key,text=body.Text,verdict=v});
                        if(!Flag(receipt,"received")||S(receipt,"taskId")!=key)throw new IOException("未确认回传，请核对原任务。");
                        draft=draftId=reportTarget="";
                        B("Reply").IsEnabled=false;
                        Navigate("Queue");
                    }catch(Exception e){Alert(e.Message);}
                    finally{submitting=false;actions.IsEnabled=true;body.IsReadOnly=false;}
                });
            if(v=="failed")b.Foreground=Color("#A4362C");
            actions.Children.Add(b);
        }
        body.Loaded+=delegate{body.Focus();body.CaretIndex=body.Text.Length;};
    }
    TextBlock authState,authExpiry,authRemaining,authMessage;
    FrameworkElement durationRow;
    TextBox grantMinutes;
    Button grant,revoke;
    void UpdateAuthority()
    {
        var state=S(snapshot,"session");
        bool valid=state=="authorized" || state=="busy" && S(snapshot,"expires")!="";
        bool pending=state=="confirming";
        authState.Text=valid?"已授权":pending?"等待 Windows 确认":"尚未授权";
        authState.Foreground=Color(valid?"#197951":"#9C4825");
        DateTime when;
        authExpiry.Text=valid && DateTime.TryParse(S(snapshot,"expires"),out when)?"到期时间  "+when.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"):"";
        authRemaining.Text=valid?TimeSpan.FromSeconds(N(snapshot,"remainingSeconds")).ToString(@"hh\:mm\:ss"):"";
        string message=S(snapshot,"authorizationMessage");
        authMessage.Text=message!="" && N(snapshot,"authorizationMessageAt")>0
            ? Local(snapshot,"authorizationMessageAt",true)+"  "+message : message;
        durationRow.Visibility=grant.Visibility=valid?Visibility.Collapsed:Visibility.Visible;
        revoke.Visibility=valid?Visibility.Visible:Visibility.Collapsed;
        grant.IsEnabled=durationRow.IsEnabled=!pending&&!Flag(snapshot,"running");
        revoke.IsEnabled=!Flag(snapshot,"running");
    }
    void BuildAuthority(WrapPanel actions,Obj cfg)
    {
        var summary=new StackPanel();
        authState=new TextBlock{FontSize=22,FontWeight=FontWeights.SemiBold};
        authRemaining=new TextBlock{FontFamily=new FontFamily("Consolas"),FontSize=30,HorizontalAlignment=HorizontalAlignment.Right};
        var top=new DockPanel();
        DockPanel.SetDock(authRemaining,Dock.Right);
        top.Children.Add(authRemaining);top.Children.Add(authState);
        authExpiry=new TextBlock{Margin=new Thickness(0,8,0,0)};
        summary.Children.Add(top);summary.Children.Add(authExpiry);
        fields.Children.Add(new Border{Padding=new Thickness(22),Margin=new Thickness(0,12,0,18),Background=StyleBrush("White"),CornerRadius=new CornerRadius(12),Child=summary});
        Heading("授权范围");
        fields.Children.Add(new TextBlock{Text="当前 Windows 用户的多个 Agent 可共用助手。它只负责操作官方 Skydive 浮窗。关闭管理窗口不影响授权，锁屏、注销、到期或退出服务时结束。",
            TextWrapping=TextWrapping.Wrap,LineHeight=24,Margin=new Thickness(0,0,0,16)});
        grantMinutes=new TextBox{Name="GrantMinutes",Text=S(cfg,"minutes"),MaxLength=3};
        var line=new DockPanel();
        foreach(int item in new[]{8,4,2,1})
        {
            int n=item;
            var b=Command("Hours"+n,n+" 小时",false,delegate{grantMinutes.Text=(n*60).ToString();});
            b.Padding=new Thickness(10,0,10,0);b.Margin=new Thickness(6,0,0,0);
            DockPanel.SetDock(b,Dock.Right);line.Children.Add(b);
        }
        AutomationProperties.SetName(grantMinutes,"本次授权分钟数");
        line.Children.Add(grantMinutes);Field("本次授权时长（分钟）",line);
        durationRow=fields.Children[fields.Children.Count-1] as FrameworkElement;
        authMessage=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=Color("#984321"),Margin=new Thickness(0,8,0,0)};
        fields.Children.Add(authMessage);
        grant=Command("Grant","授权测试助手",true,async delegate{
            int minutes;
            if(!Int32.TryParse(grantMinutes.Text,out minutes)||minutes<5||minutes>480){Alert("授权时长应为 5 至 480 分钟。");return;}
            if(!Window.IsActive){Alert("请在前台窗口点击授权。");return;}
            grant.IsEnabled=false;
            try {snapshot=await PanelApp.Request("grant",new{minutes=minutes});Alert("");Render();}
            catch(Exception e){Alert(e.Message);grant.IsEnabled=true;}
        });
        revoke=Command("EndAuth","结束授权",false,delegate{if(Confirm("确认结束共享测试授权？"))Action("end_session",null);});
        actions.Children.Add(grant);actions.Children.Add(revoke);
        actions.Children.Add(Command("Back","返回队列",false,delegate{Navigate("Queue");}));
        UpdateAuthority();
    }
    Process preview;
    void Preview(bool pet)
    {
        if(preview!=null && !preview.HasExited)return;
        try{
            preview=Process.Start(new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"SkydivePrompt.exe"),pet?"--demo":"--plain-preview"){
                UseShellExecute=false});
        }catch(Exception ex){Alert(ex.Message);}
    }
    FrameworkElement DurationField(TextBox value)
    {
        var line=new DockPanel();
        foreach(int seconds in new[]{30,10,6,3}){
            int n=seconds;
            var preset=Command("Seconds"+n,n+" 秒",false,delegate{value.Text=n.ToString();});
            preset.Padding=new Thickness(10,0,10,0);
            preset.Margin=new Thickness(7,0,0,0);
            DockPanel.SetDock(preset,Dock.Right);
            line.Children.Add(preset);
        }
        AutomationProperties.SetName(value,"投送倒计时秒数");
        value.ToolTip="1–120 秒，检测到键鼠输入后重新倒计时";
        line.Children.Add(value);
        return line;
    }
    void BuildForm()
    {
        Get<ScrollViewer>("Options").ScrollToTop();
        fields=Get<StackPanel>("Fields");fields.Children.Clear();
        Obj cfg=Data(snapshot,"settings");
        var actions=new WrapPanel();
        var mode=Mode(S(cfg,"replyMode"));
        if(page=="Authority")BuildAuthority(actions,cfg);
        else if(page=="Updates")BuildUpdates(actions);
        else if(page=="Reply")BuildReply(actions);
        else if(page=="New")
        {
            Heading("桌面测试");
            var name=new TextBox{Name="ProjectName",Text=project,MaxLength=100};
            var title=new TextBox{Name="WindowName"};
            var task=new TextBox{Name="TaskInput",TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,Height=152,MaxLength=14500,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalContentAlignment=VerticalAlignment.Top};
            Field("项目（可选）",name);Field("目标窗口标题（可选）",title);
            Field("任务与预期结果",task);Field("回传方式",mode);
            fields.Children.Add(new TextBlock{Text="服务将按设置的投送方式发送指令。Skydive 会共享当前桌面并操作软件。",TextWrapping=TextWrapping.Wrap,
                Foreground=Color("#864B29"),Margin=new Thickness(0,12,0,0)});
            var requestId=Guid.NewGuid().ToString("N");
            Button submit=null;
            submit=Command("Submit","加入队列",true,async delegate {
                if(String.IsNullOrWhiteSpace(task.Text)){Alert("请填写任务与预期结果。");return;}
                submit.IsEnabled=false;
                try{
                    var v=await PanelApp.Request("create",new{task=task.Text,project=name.Text.Trim(),targetWindow=title.Text.Trim(),requestId=requestId,replyMode=ModeValue(mode)});
                    project="";search.Clear();Navigate("Queue");selection=S(v,"taskId");signature="";Refresh(false);
                }catch(Exception e){Alert(e.Message);submit.IsEnabled=true;}
            });
            actions.Children.Add(submit);
            actions.Children.Add(Command("Back","取消",false,delegate{Navigate("Queue");}));
        }
        else
        {
            Heading("指令投送");
            var modes=new System.Windows.Controls.Primitives.UniformGrid{Rows=1};
            foreach(var k in new[]{"Ask","Countdown","Idle"}){
                var radio=new RadioButton{Name="Gate"+k,Tag=k,Content=k=="Ask"?"弹窗请求允许":k=="Countdown"?"倒计时提示":"鼠标空闲时插入",IsChecked=S(cfg,"sendMode")==k};
                modes.Children.Add(radio);
            }
            Field("投送方式",modes);
            var boxes=new Dictionary<string,TextBox>();
            Action<string,string> add=delegate(string k,string label){var t=new TextBox{Name=k,Text=S(cfg,k),MaxLength=5};boxes[k]=t;Field(label,t);};
            var duration=new TextBox{Name="countdown",Text=S(cfg,"countdown"),MaxLength=3};
            boxes["countdown"]=duration;
            Field("投送倒计时（秒）",DurationField(duration));
            var countdownRow=(FrameworkElement)fields.Children[fields.Children.Count-1];
            add("idleSeconds","连续空闲时间（秒）");
            var idleRow=(FrameworkElement)fields.Children[fields.Children.Count-1];
            var pet=new CheckBox{Name="ShowPet",Content="显示 GPT 桌宠并转述操作消息",IsChecked=Flag(cfg,"showPet"),VerticalAlignment=VerticalAlignment.Center};
            Field("桌宠",pet);
            var previewButton=Command("Preview","预览投送提示",false,delegate{Preview(pet.IsChecked==true);});
            previewButton.HorizontalAlignment=HorizontalAlignment.Left;
            Field("只预览，不发送任务",previewButton);
            var previewRow=(FrameworkElement)fields.Children[fields.Children.Count-1];
            Action sync=delegate{
                string v=ModeValue(modes);
                countdownRow.Visibility=v=="Countdown"?Visibility.Visible:Visibility.Collapsed;
                idleRow.Visibility=v=="Idle"?Visibility.Visible:Visibility.Collapsed;
                previewRow.Visibility=v=="Ask"||pet.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
            };
            pet.Checked+=delegate{sync();};pet.Unchecked+=delegate{sync();};
            foreach(RadioButton b in modes.Children)b.Checked+=delegate{sync();};
            sync();
            add("timeout","任务超时（秒）");add("reconnect","重连等待（秒）");
            add("retries","连接重试上限");add("continues","额度提醒继续上限");
            Field("默认回传方式",mode);
            Heading("服务");
            add("minutes","下次授权时长（分钟）");add("retention","历史保留天数");
            var startup=new CheckBox{Name="AutoStart",IsChecked=Flag(snapshot,"autoStart"),Content="登录 Windows 后启动服务",VerticalAlignment=VerticalAlignment.Center};
            Field("登录启动",startup);
            Button save=null;
            save=Command("Save","保存设置",true,async delegate {
                var values=new Obj();
                foreach(var item in boxes){
                    int n;
                    if(!Int32.TryParse(item.Value.Text,out n)||n<0){Alert("请填写非负整数。");item.Value.Focus();return;}
                    values[item.Key]=n;
                }
                values["showPet"]=pet.IsChecked==true;values["sendMode"]=ModeValue(modes);values["replyMode"]=ModeValue(mode);values["paused"]=Flag(snapshot,"paused");
                save.IsEnabled=false;
                try{
                    await PanelApp.Request("settings",new{settings=values,autoStart=startup.IsChecked==true});
                    Navigate("Queue");Refresh(false);
                }catch(Exception e){Alert(e.Message);}
                finally{save.IsEnabled=true;}
            });
            actions.Children.Add(save);actions.Children.Add(Command("Back","返回",false,delegate{Navigate("Queue");}));
            actions.Children.Add(Command("Exit","退出服务",false,delegate{if(Confirm("退出服务并停止接收任务？"))Action("exit",null);}));
        }
        Get<ContentControl>("FormActions").Content=actions;
    }
}
