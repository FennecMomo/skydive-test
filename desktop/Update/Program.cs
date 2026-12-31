using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

static partial class Updates
{
    sealed class Preferences
    {
        public string source="github", policy="automatic", resourceName="Skydive Service";
        public string serverIdentity,itemId,instanceId;
        public string state="idle", message="尚未检查", latestVersion, lastCheckedUtc, releaseNotes, installedVersion;
        public long downloadedBytes,totalBytes,nextCheckMs;
        public bool pendingInstall,reopen;
    }
    sealed class Request
    {
        public string command,source,policy,serverIdentity,itemId,resourceName;
    }
    static readonly string Root=Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
    static readonly string Home=Path.Combine(Root,".updates");
    static readonly string StateFile=Path.Combine(Home,"status.json");
    static readonly string Pending=Path.Combine(Home,"pending.zip");
    static readonly string Exe=Path.Combine(Root,ReleasePackage.Updater);
    static readonly string Core=Path.Combine(Root,ReleasePackage.Service);
    static readonly string VersionHere=Assembly.GetExecutingAssembly().GetName().Version.ToString(4);
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer{MaxJsonLength=2097152};
    static Preferences Current;
    static long Now { get {return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();} }
    static string ShowVersion(string v){return v!=null&&v.EndsWith(".0")?v.Substring(0,v.Length-2):v;}
    static string Trim(string s,int n){return s!=null&&s.Length>n?s.Substring(0,n):s;}
    static string Reason(Exception e){return Trim(e.GetBaseException().Message,500);}
    static void WriteJson(string path,object value)
    {
        // RM's receipt already contains the instance, update and attempt IDs.
        // A short sibling name keeps the atomic rename below MAX_PATH.
        string temp=Path.Combine(Path.GetDirectoryName(path),Path.GetRandomFileName());
        try{
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(output,Utf8))writer.Write(Json.Serialize(value));
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
    static T ReadJson<T>(string path)
    {
        ReleasePackage.Physical(path);
        if(new FileInfo(path).Length>65536)throw new InvalidDataException("更新配置或请求过大。");
        return Json.Deserialize<T>(File.ReadAllText(path,Utf8));
    }
    static bool ValidPolicy(string v){return new[]{"automatic","download","notify","paused"}.Contains(v);}
    static void Load()
    {
        Current=File.Exists(StateFile)?ReadJson<Preferences>(StateFile):new Preferences();
        if(Current==null || !ValidPolicy(Current.policy) || Current.source!="github"&&Current.source!="rm")
            throw new InvalidDataException("更新配置无效，请检查安装目录。");
        Current.installedVersion=VersionHere;
    }
    static void Save(string state,string message)
    {
        Current.state=state;Current.message=Trim(message,800);
        WriteJson(StateFile,Current);
    }
    static void ResetPending(){
        Current.pendingInstall=Current.reopen=false;
        Current.latestVersion=null;Current.downloadedBytes=Current.totalBytes=0;
        Current.releaseNotes=null;
    }
    static void Configure(Request req)
    {
        if(!ValidPolicy(req.policy)||req.source!="github"&&req.source!="rm")throw new ArgumentException("请选择更新来源和策略。");
        if(req.source=="rm"){
            var offer=Registration(req);
            if(Current.source=="rm"&&(Current.serverIdentity!=offer.serverIdentity ||Current.itemId!=offer.itemId||Current.resourceName!=offer.resourceName))
                throw new InvalidOperationException("请先切回 GitHub 解除原托管，再绑定新资源。");
            var snapshot=Pipe(offer);
            Adopt(offer,snapshot);
            if(Current.policy!=req.policy)SyncRm("setPolicy",req.policy);
        }else{
            if(Current.source=="rm"){
                try{Pipe(new{protocol=1,command="unregister",instanceId=Current.instanceId});}
                catch(InvalidOperationException e){if(e.Message!="not_registered")throw;}
                Current=new Preferences {installedVersion=VersionHere};
                if(File.Exists(Pending))File.Delete(Pending);
            }
            Current.policy=req.policy;
            Current.pendingInstall=req.policy=="automatic"&&File.Exists(Pending)&&Newer(Current.latestVersion);
            Current.reopen=false;
            Current.nextCheckMs=0;
            Save(Current.pendingInstall?"waitingForExit":req.policy=="paused"?"paused":"idle",
                Current.pendingInstall?"已下载，将在空闲时安装。":req.policy=="paused"?"自动更新已暂停。":"更新设置已保存。");
        }
    }
    static bool Newer(string version){return !String.IsNullOrEmpty(version)&&ReleasePackage.ParseVersion(version)>Version.Parse(VersionHere);}
    static void Manage(Request req)
    {
        if(req==null)throw new ArgumentException("缺少更新请求。");
        if(req.command=="save"){Configure(req);return;}
        if(!new[]{"status","check","prepare","apply"}.Contains(req.command))throw new ArgumentException("未知更新操作。");
        if(Current.source=="rm"){
            SyncRm(req.command=="apply"?"install":req.command,null);
            return;
        }
        if(req.command=="status")return;
        if(req.command=="apply"){
            if(!File.Exists(Pending)||!Newer(Current.latestVersion))throw new InvalidOperationException("请先下载新版。");
            ReleasePackage.Open(Pending,Current.latestVersion,null);
            Current.pendingInstall=true;Current.reopen=true;
            Save("waitingForExit","关闭管理窗口后将自动安装并重新打开。");
            return;
        }
        GitHub(req.command=="prepare",false);
    }
    static void Tick()
    {
        if(!File.Exists(StateFile)||Current.source!="github")return;
        if(!Current.pendingInstall){
            if(Current.policy=="paused"||Current.nextCheckMs>Now)return;
            GitHub(Current.policy=="automatic"||Current.policy=="download",Current.policy=="automatic");
        }
        if(!Current.pendingInstall)return;
        if(!File.Exists(Pending)||!Newer(Current.latestVersion)){
            ResetPending();Current.nextCheckMs=Now+3600000;
            Save("failed","候选包已失效，请重新检查。");return;
        }
        bool reopen=Current.reopen;
        var result=Install(Pending,Current.latestVersion,reopen);
        if(result=="installed" && File.Exists(Pending))File.Delete(Pending);
    }
    static int Execute(string[] args)
    {
        if(args.Length==0)throw new ArgumentException("请从 Skydive Service 的版本更新页使用。");
        if(args[0]=="--verify-folder"){
            ReleasePackage.Folder(Root,VersionHere);Console.WriteLine(VersionHere);return 0;
        }
        if(args[0]=="--verify-current"){
            ReleasePackage.Installed(Root,VersionHere);Console.WriteLine(VersionHere);return 0;
        }
        if(args[0]=="--verify-candidate"&&args.Length==2){
            var target=ReleasePackage.ExecutableVersion(Path.Combine(args[1],ReleasePackage.Updater));
            if(ReleasePackage.ParseVersion(target)<Version.Parse(VersionHere))throw new InvalidDataException("安装包版本低于当前版本。");
            ReleasePackage.Folder(args[1],target);Console.WriteLine(target);return 0;
        }
        if(args[0]=="--verify-package"&&args.Length==2){
            ReleasePackage.Open(args[1],VersionHere,null);Console.WriteLine(VersionHere);return 0;
        }
        if(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("请使用当前普通用户执行更新。");
        ReleasePackage.Physical(Home);
        Directory.CreateDirectory(Home);
        if(args[0]=="--rm-update"&&args.Length==2)return RmInstall(args[1]);
        using(var lease=Lock("agent.lock")){
            Load();
            Swap.Collect();
            if(args[0]=="--rm-register"&&args.Length==2)return RegisterFromFile(args[1]);
            if(args[0]=="--init"){
                ReleasePackage.Installed(Root,VersionHere);
                ResetPending();Current.nextCheckMs=0;
                if(Current.source=="rm"){
                    try{SyncRm("register",null);}
                    catch(Exception e){Save("offline","保留已有托管，暂未连接更新中心。"+Reason(e));}
                }
                else Save("idle","安装完成。");
            }else if(args[0]=="--tick"){
                try{ Tick(); }
                catch(Exception ex){
                    if(Current.state!="rolledBack"){
                        Current.pendingInstall=false;Current.reopen=false;Current.nextCheckMs=Now+3600000;
                        Save("failed",Reason(ex));
                    }
                    throw;
                }
            }else if(args[0]=="--manage"){
                var input=Json.Deserialize<Request>(Console.ReadLine()??"");
                try{ Manage(input); }
                catch(Exception e){
                    if(input!=null && input.command!="save"){
                        Current.nextCheckMs=Now+3600000;
                        Save(Current.source=="rm"?"offline":"failed",Reason(e));
                    }
                    throw;
                }
                if(input.command=="apply"&&Current.source=="github"){
                    StartSelf("--later");
                }
            }else if(args[0]!="--later")throw new ArgumentException("未知的更新命令。");
            Console.WriteLine(Json.Serialize(new{success=true,data=Current}));
        }
        return 0;
    }
    static FileStream Lock(string name){
        try{return new FileStream(Path.Combine(Home,name),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
        catch(IOException){throw new InvalidOperationException("正在检查或安装更新，请稍后再试。");}
    }
    static void StartSelf(string args){
        using(var p=Background(Exe,args)){}
    }
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int handle);
    [DllImport("kernel32.dll")] static extern bool SetHandleInformation(IntPtr handle,uint mask,uint flags);
    static int Main(string[] args){
        try{
            // A restarted service must not keep an installer's stdout pipe alive.
            foreach(var index in new[]{-10,-11,-12}){
                var handle=GetStdHandle(index);
                if(handle!=IntPtr.Zero&&handle!=new IntPtr(-1))SetHandleInformation(handle,1,0);
            }
            // WinExe has no console code page when launched by the scheduler.
            Console.SetIn(new StreamReader(Console.OpenStandardInput(),Utf8));
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),Utf8){AutoFlush=true});
            if(args.Length==1&&args[0]=="--later"){Console.SetOut(TextWriter.Null);Thread.Sleep(1600);args[0]="--tick";}
            return Execute(args);
        }catch(Exception e){
            Console.WriteLine(Json.Serialize(new{success=false,error=Reason(e)}));
            return 1;
        }
    }
}
