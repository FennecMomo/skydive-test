using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;

static partial class Updates
{
    [DllImport("kernel32.dll")]static extern bool GetNamedPipeServerProcessId(IntPtr h,out int pid);
    sealed class Binding
    {
        public int protocol=1;
        public string command="register", appId=ReleasePackage.Id, displayName="Skydive Service",exePath=Exe;
        public string serverIdentity,itemId,resourceName,policy;
    }
    sealed class RmData
    {
        public string instanceId,appId,exePath,serverIdentity,itemId,resourceName,policy,state,message;
        public string installedVersion,latestVersion,lastCheckedUtc,releaseNotes;
        public bool managed,restartAfterInstall;
        public long downloadedBytes,totalBytes;
    }
    sealed class RmEnvelope{public bool success;public RmData data;public string error;}
    sealed class RmRequest{
        public int protocol;
        public string action,appId,instanceId,updateId,exePath,installRoot,packagePath,targetVersion,resultPath;
        public bool restartAfterInstall;
    }
    static string InstanceId {
        get{return ReleasePackage.Hash(Utf8.GetBytes((ReleasePackage.Id+"\n"+Root).ToUpperInvariant()));}
    }
    static string GuidText(string s){
        Guid value;
        if(!Guid.TryParseExact((s??"").Trim(),"N",out value))throw new ArgumentException("服务器身份和资源编号应为 32 位标识。");
        return value.ToString("N");
    }
    static Binding Registration(Request r)
    {
        var name=(r.resourceName??"").Trim();
        if(name.Length<1||name.Length>160||name.Any(char.IsControl))throw new ArgumentException("请填写资源库中的完整资源名称。");
        return new Binding{serverIdentity=GuidText(r.serverIdentity),itemId=GuidText(r.itemId),resourceName=name,policy=r.policy};
    }
    static int[] Candidates()
    {
        int p;
        var forced=Environment.GetEnvironmentVariable("RESOURCEMANAGER_CLIENT_PID");
        if(!String.IsNullOrWhiteSpace(forced)){
            if(!Int32.TryParse(forced,out p)||p<=0)throw new ArgumentException("ResourceManager 客户端进程编号无效。");
            return new[]{p};
        }
        int session=Process.GetCurrentProcess().SessionId;
        var found=Process.GetProcessesByName("ResourceManager");
        try{return found.Where(x=>!x.HasExited&&x.SessionId==session).Select(x=>x.Id).ToArray();}
        finally{foreach(var item in found)item.Dispose();}
    }
    static RmData Pipe(object request)
    {
        foreach(int pid in Candidates()){
            string name="FennecMomo.ResourceManager.Software.v1."+pid;
            using(var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)){
                try{pipe.Connect(700);}catch(TimeoutException){continue;}catch(IOException){continue;}
                int who;
                if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out who)||who!=pid)
                    throw new IOException("无法核对 ResourceManager 客户端进程。");
                var payload=Utf8.GetBytes(Json.Serialize(request)+"\n");
                var written=pipe.WriteAsync(payload,0,payload.Length);
                if(!written.Wait(4000))throw new IOException("ResourceManager 响应超时。");
                using(var input=new StreamReader(pipe,Utf8,false,4096,true)){
                    var read=input.ReadLineAsync();
                    if(!read.Wait(16000)||String.IsNullOrEmpty(read.Result)||read.Result.Length>131072)
                        throw new IOException("ResourceManager 暂时没有返回状态。");
                    var reply=Json.Deserialize<RmEnvelope>(read.Result);
                    if(!reply.success||reply.data==null)throw new InvalidOperationException(reply.error??"ResourceManager 未确认请求。");
                    if(reply.data.instanceId!=InstanceId || reply.data.appId!=ReleasePackage.Id ||
                       !String.Equals(reply.data.exePath,Exe,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("ResourceManager 返回的安装目录或软件标识不一致。");
                    return reply.data;
                }
            }
        }
        throw new IOException("ResourceManager 未连接，请启动支持软件更新中心的客户端。");
    }
    static void Adopt(Binding b,RmData s)
    {
        if(!s.managed||s.serverIdentity!=b.serverIdentity||s.itemId!=b.itemId||s.resourceName!=b.resourceName||!ValidPolicy(s.policy))
            throw new InvalidDataException("ResourceManager 托管来源不符。");
        Current.source="rm";Current.serverIdentity=s.serverIdentity;Current.itemId=s.itemId;
        Current.instanceId=s.instanceId;Current.resourceName=s.resourceName;Current.policy=s.policy;
        Current.lastCheckedUtc=s.lastCheckedUtc;Current.latestVersion=s.latestVersion;
        Current.downloadedBytes=s.downloadedBytes;Current.totalBytes=s.totalBytes;
        Current.releaseNotes=Trim(s.releaseNotes,2000);Current.pendingInstall=false;
        Current.reopen=s.restartAfterInstall;Current.nextCheckMs=0;
        Save(s.state,s.message);
    }
    static void SyncRm(string command,string policy)
    {
        var b=new Binding{serverIdentity=Current.serverIdentity,itemId=Current.itemId,resourceName=Current.resourceName,policy=Current.policy};
        var s=command=="register" ? Pipe(b) :
            Pipe(new{protocol=1,command=command,instanceId=InstanceId,policy=policy,restartAfterInstall=command=="install"});
        Adopt(b,s);
    }
    static int RegisterFromFile(string file)
    {
        var json=ReadJson<System.Collections.Generic.Dictionary<string,object>>(file);
        var b=ReadJson<Binding>(file);
        if(b.protocol!=1 || b.command!="register" || b.appId!=ReleasePackage.Id || !String.Equals(b.exePath,Exe,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("登记请求不匹配。");
        var result=(string)json["resultPath"];
        ReleasePackage.Physical(result);
        if(Path.GetDirectoryName(file)!=Path.GetDirectoryName(result)||File.Exists(result)||Path.GetExtension(result)!=".json")
            throw new InvalidDataException("登记回执位置无效。");
        try{
            var data=Pipe(b);Adopt(b,data);
            WriteJson(result,new{success=true,data=data});return 0;
        }catch(Exception e){WriteJson(result,new{success=false,error=Reason(e)});return 1;}
    }
    static int RmInstall(string file)
    {
        var r=ReadJson<RmRequest>(file);
        var attempt=Path.GetDirectoryName(file);
        GuidText(Path.GetFileName(attempt));
        var job=Path.GetDirectoryName(attempt);
        var updates=Path.GetDirectoryName(job);
        if(r.protocol!=1||r.action!="install"||Path.GetFileName(file)!="request.json"||
           r.appId!=ReleasePackage.Id || r.instanceId!=InstanceId || Path.GetFileName(updates)!=InstanceId ||
           Path.GetFileName(job)!=GuidText(r.updateId) ||
           !String.Equals(Path.GetFullPath(r.exePath),Exe,StringComparison.OrdinalIgnoreCase) ||
           !String.Equals(Path.GetFullPath(r.installRoot),Root,StringComparison.OrdinalIgnoreCase) ||
           !String.Equals(r.resultPath,Path.Combine(attempt,"result.json"),StringComparison.OrdinalIgnoreCase) ||
           File.Exists(r.resultPath))throw new InvalidDataException("更新中心交接目录或程序不匹配。");
        string state="failed",message="";
        try{
            if(!String.Equals(r.packagePath,Path.Combine(job,ReleasePackage.FileName(r.targetVersion)),StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包的版本或位置不匹配。");
            FileStream lease=null;
            try{lease=Lock("agent.lock");}catch(InvalidOperationException){state="busy";message="更新程序正忙。";}
            if(lease!=null)using(lease){
                Load();
                Swap.Collect();
                if(Current.source!="rm"||Current.instanceId!=InstanceId)throw new InvalidOperationException("此目录没有委托 ResourceManager 更新。");
                state=Install(r.packagePath,r.targetVersion,r.restartAfterInstall);
                message=Current.message;
            }
        }catch(Exception e){
            message=Reason(e);
            if(Current!=null&&Current.state=="rolledBack")state="rolledBack";
        }
        WriteJson(r.resultPath,new{protocol=1,updateId=r.updateId,state=state,
            installedVersion=state=="installed"?r.targetVersion:VersionHere,message=message});
        return state=="failed"?1:0;
    }
}
