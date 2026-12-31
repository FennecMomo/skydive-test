using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Obj=System.Collections.Generic.Dictionary<string,object>;

sealed partial class Dashboard
{
    static readonly string UpdateAgent=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"SkydiveService.Update.exe");
    static readonly string StateFile=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,".updates","status.json");
    bool updateRunning,updateDirty,buildingUpdate;
    DateTime nextStatus;
    UniformGrid updateSource,updatePolicy;
    TextBox serverId,itemId,resourceName;
    FrameworkElement[] bindingRows;
    TextBlock updateMessage,versionStatus,updateNotes,lastCheck;
    Button checkVersion,downloadVersion,installVersion,savePolicy;
    Obj prefs;
    static string Pretty(string version){
        return version.EndsWith(".0") && version.Split('.').Length==4 ? version.Substring(0,version.Length-2) : version;
    }
    static Obj ReadUpdates(){
        if(!File.Exists(StateFile))return new Obj{{"source","github"},{"policy","automatic"},{"resourceName","Skydive Service"}};
        using(var stream=new FileStream(StateFile,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var reader=new StreamReader(stream,Encoding.UTF8)){
            if(stream.Length>65536)throw new IOException("更新配置过大。");
            return new JavaScriptSerializer().Deserialize<Obj>(reader.ReadToEnd());
        }
    }
    UniformGrid Choices(string key,string current,string[] options){
        var line=new UniformGrid {Rows=1};
        for(int i=0;i<options.Length;i+=2){
            var b=new RadioButton{Name=key+options[i],Tag=options[i],Content=options[i+1],IsChecked=options[i]==current};
            line.Children.Add(b);
            b.Checked+=delegate{MarkUpdateChange();};
        }
        return line;
    }
    void MarkUpdateChange(){
        if(buildingUpdate||page!="Updates")return;
        updateDirty=true;RefreshUpdates();
    }
    TextBox BindingInput(string key,string title,string value,int length){
        var input=new TextBox{Name=key,Text=value,MaxLength=length};
        Field(title,input);
        input.TextChanged+=delegate{MarkUpdateChange();};
        return input;
    }
    void BuildUpdates(WrapPanel actions){
        buildingUpdate=true;
        try{
            prefs=ReadUpdates();
            var box=new StackPanel();
            var header=new DockPanel();
            checkVersion=Command("CheckRelease","检查更新",true,delegate{ChangeUpdate("check");});
            checkVersion.Margin=new Thickness(14,0,0,0);
            DockPanel.SetDock(checkVersion,Dock.Right);
            header.Children.Add(checkVersion);
            header.Children.Add(new TextBlock{Text="Skydive Service  v"+S(snapshot,"version"),FontSize=23,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
            box.Children.Add(header);
            versionStatus=new TextBlock{FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,14,0,3),TextWrapping=TextWrapping.Wrap};
            updateMessage=new TextBlock{TextWrapping=TextWrapping.Wrap,Foreground=Color("#50525D")};
            lastCheck=new TextBlock{Margin=new Thickness(0,7,0,0),Style=(Style)Window.FindResource("Muted")};
            box.Children.Add(versionStatus);box.Children.Add(updateMessage);box.Children.Add(lastCheck);
            fields.Children.Add(new Border{Child=box,Background=StyleBrush("White"),CornerRadius=new CornerRadius(12),Margin=new Thickness(0,12,0,15),Padding=new Thickness(21,17,21,17)});
            Heading("更新设置");
            updateSource=Choices("Source",S(prefs,"source"),new[]{"github","GitHub Releases","rm","ResourceManager"});
            Field("更新来源",updateSource);
            int n=fields.Children.Count;
            serverId=BindingInput("ServerIdentity","服务器身份",S(prefs,"serverIdentity"),32);
            itemId=BindingInput("ResourceItemId","软件资源编号",S(prefs,"itemId"),32);
            resourceName=BindingInput("ResourceName","资源名称",S(prefs,"resourceName"),160);
            bindingRows=new[]{(FrameworkElement)fields.Children[n],(FrameworkElement)fields.Children[n+1],(FrameworkElement)fields.Children[n+2]};
            updatePolicy=Choices("Policy",S(prefs,"policy"),new[]{"automatic","自动安装","download","下载后提醒","notify","仅提醒","paused","暂停"});
            Field("自动更新",updatePolicy);
            updateNotes=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,12,0,0)};
            fields.Children.Add(updateNotes);
            savePolicy=Command("SaveUpdates","保存更新设置",true,delegate{ChangeUpdate("save");});
            downloadVersion=Command("DownloadRelease","下载新版",false,delegate{ChangeUpdate("prepare");});
            installVersion=Command("InstallRelease","安装并重开",false,delegate{ChangeUpdate("apply");});
            actions.Children.Add(savePolicy);actions.Children.Add(downloadVersion);actions.Children.Add(installVersion);
            actions.Children.Add(Command("Back","返回队列",false,delegate{Navigate("Queue");}));
            updateDirty=false;nextStatus=DateTime.MinValue;
        }finally{buildingUpdate=false;}
    }
    void RefreshUpdates()
    {
        if(buildingUpdate||updateSource==null)return;
        if(!updateRunning){
            try{
                prefs=ReadUpdates();
                if(!updateDirty && ModeValue(updateSource)==S(prefs,"source") && ModeValue(updatePolicy)!=S(prefs,"policy")){
                    buildingUpdate=true;
                    try{
                        foreach(RadioButton option in updatePolicy.Children)
                            if((string)option.Tag==S(prefs,"policy"))option.IsChecked=true;
                    }finally{buildingUpdate=false;}
                }
            }catch(IOException){}
        }else{
            var live=Data(snapshot,"update");
            if(live!=null&&(S(live,"state")=="downloading" || S(live,"state")=="checking")){
                foreach(var pair in live)prefs[pair.Key]=pair.Value;
            }
        }
        bool rm=ModeValue(updateSource)=="rm";
        foreach(var row in bindingRows)row.Visibility=rm?Visibility.Visible:Visibility.Collapsed;
        bool installed=File.Exists(UpdateAgent)&&File.Exists(StateFile);
        var phase=S(prefs,"state");
        var latest=Pretty(S(prefs,"latestVersion"));
        string text=S(prefs,"message");
        bool waiting=phase=="waitingForExit";
        bool busy=Flag(snapshot,"running")||N(snapshot,"waiting")!=0||S(snapshot,"session")!="closed";
        bool error=phase=="failed"||phase=="offline"||phase=="rolledBack";
        bool active=phase=="checking"||phase=="downloading"||phase=="queued"||phase=="installing";
        string label;
        switch(phase){
            case "checking":label="正在检查";break;
            case "queued":label="等待下载";break;
            case "downloading":
                label="正在下载";
                long done=N(prefs,"downloadedBytes"),total=N(prefs,"totalBytes");
                if(total>0)label+=String.Format("   {0:P0}    {1:0.0} / {2:0.0} MB",(double)done/total,done/1048576.0,total/1048576.0);
                break;
            case "available":label="发现新版本";break;
            case "ready":label="新版已下载";break;
            case "installing":label="正在安装";break;
            case "waitingForExit":label="等待空闲";break;
            case "installed":label="更新完成";break;
            case "current":label="已是最新版本";break;
            case "paused":label="自动检查已暂停";break;
            case "offline":label="更新来源未连接";break;
            case "failed":label="更新未完成";break;
            case "rolledBack":label="已回退";break;
            case "empty":label="暂无可用发行版";break;
            default:label="尚未检查";break;
        }
        if(!installed){label="未安装更新组件";text="请在完整解压目录运行 Install.ps1 后再检查更新。";}
        else if(updateDirty){label="设置尚未保存";text="保存后按选中的来源与策略检查。";}
        else if(waiting){text=busy?"任务、排队和授权结束后可切换版本。":"关闭管理窗口后自动安装，也可选择安装并重开。";}
        if(!updateDirty&&latest!=""&&(phase=="available"||phase=="ready"||waiting))label+="  v"+latest;
        versionStatus.Text=label;versionStatus.Foreground=Color(error&&!updateDirty?"#A13F28":phase=="current"||phase=="installed"?"#197951":"#423E4B");
        updateMessage.Text=text;updateMessage.Visibility=text.Length==0?Visibility.Collapsed:Visibility.Visible;
        DateTime dt;
        lastCheck.Text=DateTime.TryParse(S(prefs,"lastCheckedUtc"),out dt)?"上次检查  "+dt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"):"";
        lastCheck.Visibility=lastCheck.Text==""?Visibility.Collapsed:Visibility.Visible;
        updateNotes.Text=updateDirty?"":S(prefs,"releaseNotes");
        bool ok=installed&&!updateRunning;
        checkVersion.IsEnabled=ok&&!updateDirty&&!waiting;
        savePolicy.IsEnabled=ok&&updateDirty;
        foreach(FrameworkElement row in bindingRows)row.IsEnabled=!updateRunning;
        updatePolicy.IsEnabled=updateSource.IsEnabled=!updateRunning;
        downloadVersion.Visibility=phase=="available"?Visibility.Visible:Visibility.Collapsed;
        installVersion.Visibility=phase=="ready"||waiting?Visibility.Visible:Visibility.Collapsed;
        downloadVersion.IsEnabled=ok&&!updateDirty;installVersion.IsEnabled=ok&&!busy&&!updateDirty;
        if(ok&&!updateDirty&&rm&&DateTime.UtcNow>=nextStatus){
            nextStatus=DateTime.UtcNow.AddSeconds(active?3:30);
            ChangeUpdate("status");
        }
    }
    static async Task<Obj> CallAgent(object input){
        var enc=new UTF8Encoding(false);
        var start=new ProcessStartInfo(UpdateAgent,"--manage"){WorkingDirectory=Path.GetDirectoryName(UpdateAgent),
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            RedirectStandardError=true,StandardOutputEncoding=enc,StandardErrorEncoding=enc};
        using(var p=Process.Start(start)){
            var text=new JavaScriptSerializer();
            var receive=p.StandardOutput.ReadToEndAsync();var errors=p.StandardError.ReadToEndAsync();
            using(var writer=new StreamWriter(p.StandardInput.BaseStream,enc)){await writer.WriteLineAsync(text.Serialize(input));}
            var response=await receive;
            if(response.Length==0)throw new IOException("更新程序无响应。"+(await errors));
            var answer=text.Deserialize<Obj>(response);
            if(!Flag(answer,"success"))throw new IOException(S(answer,"error"));
            return Data(answer,"data");
        }
    }
    static string ExplainUpdateError(string error)
    {
        switch(error){
            case "not_registered":return "更新中心中没有这项登记。请重新绑定软件资源。";
            case "source_mismatch":return "当前安装目录已绑定其他资源。请先解除原托管。";
            case "update_in_progress":return "更新中心正处理上次操作，请稍后再试。";
            default:return error;
        }
    }
    async void ChangeUpdate(string op)
    {
        if(updateRunning||page!="Updates")return;
        var source=ModeValue(updateSource);
        if(op=="save"&&source=="github"&&S(prefs,"source")=="rm"&&!Confirm("停止 ResourceManager 托管，改用 GitHub Releases？"))return;
        if(op=="apply"&&!Confirm("关闭管理窗口，校验并安装新版后自动重开？"))return;
        var req=new{command=op,source=source,policy=ModeValue(updatePolicy),
            itemId=itemId.Text.Trim(),serverIdentity=serverId.Text.Trim(),resourceName=resourceName.Text.Trim()};
        var original=updateSource;
        updateRunning=true;
        try{
            RefreshUpdates();
            if(op!="status")Alert("");
            var state=await CallAgent(req);
            if(disposed||page!="Updates"||original!=updateSource)return;
            prefs=state;
            if(op=="apply"&&(source=="github"?Flag(state,"pendingInstall"):Flag(state,"reopen"))){
                Window.Close();return;
            }
            if(op=="save"){updateDirty=false;BuildForm();}
            nextStatus=DateTime.UtcNow.AddSeconds(op=="status"&&S(state,"state")!="checking"&&S(state,"state")!="downloading"?30:2);
        }catch(Exception ex){
            if(!disposed&&page=="Updates"&&op!="status")Alert(ExplainUpdateError(ex.Message));
        }finally{
            updateRunning=false;
            if(!disposed&&page=="Updates")RefreshUpdates();
        }
    }
}
