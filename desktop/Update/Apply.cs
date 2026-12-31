using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Map=System.Collections.Generic.Dictionary<string,object>;

static partial class Updates
{
    // Change files in place by renaming, never by truncating an image mapped by
    // a live MCP client. Use siblings so a redirected CODEX_HOME can be on D:.
    sealed class Change
    {
        public string path,backup,temp,sha256;
        public bool existed;
    }
    sealed class Swap : IDisposable
    {
        sealed class Peer { public int pid; public long birth; }
        sealed class Roster { public Peer[] peers; }
        static bool Alive(Peer peer){
            try{using(var p=Process.GetProcessById(peer.pid))return p.StartTime.ToFileTimeUtc()==peer.birth;}
            catch(ArgumentException){return false;}
            catch(InvalidOperationException){return false;}
            catch(System.ComponentModel.Win32Exception){return true;}
        }
        internal static void Collect(){
            foreach(string file in Directory.GetFiles(Home,"mapped-*.json")){
                try{
                    Guid id;
                    if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file).Substring(7),"N",out id))continue;
                    var roster=ReadJson<Roster>(file);
                    if(roster==null||roster.peers==null)continue;
                    bool mapped=roster.peers.Any(Alive);
                    foreach(string name in ReleasePackage.Payload){
                        if(mapped && name==ReleasePackage.Service)continue;
                        string old=Path.Combine(Root,name+".swap-"+id.ToString("N")+".old");
                        if(File.Exists(old)){ReleasePackage.Physical(old);File.Delete(old);}
                    }
                    if(!mapped)File.Delete(file);
                }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}
            }
        }
        readonly List<Change> files=new List<Change>();
        readonly string id=Guid.NewGuid().ToString("N");
        string suffix{get{return ".swap-"+id;}}
        string roster{get{return Path.Combine(Home,"mapped-"+id+".json");}}
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr handle,int flags,StringBuilder buffer,ref int count);
        internal void Capture(int server)
        {
            var peers=new List<object>();
            foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Core)))using(p){
                try{
                    int n=32768;var buffer=new StringBuilder(n);
                    if(!QueryFullProcessImageName(p.Handle,0,buffer,ref n) ||
                       !String.Equals(buffer.ToString(),Core,StringComparison.OrdinalIgnoreCase))continue;
                    peers.Add(new {pid=p.Id,birth=p.StartTime.ToFileTimeUtc(),server=p.Id==server});
                }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            }
            WriteJson(roster,new{peers=peers});
        }
        internal bool committed;
        internal void Add(string source,string target,string digest)
        {
            ReleasePackage.Physical(target);
            if(File.Exists(target)&&ReleasePackage.Digest(target)==digest)return;
            var row=new Change {path=target,backup=target+suffix+".old",temp=target+suffix+".new",
                existed=File.Exists(target),sha256=digest};
            files.Add(row);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(source,row.temp,false);
            if(ReleasePackage.Digest(row.temp)!=digest)throw new IOException("更新文件复制后校验失败。");
        }
        internal void Stage(string src,ReleasePackage.Manifest before,ReleasePackage.Manifest after)
        {
            foreach(var name in ReleasePackage.Payload.Concat(new[]{"release.json","release.sig"})){
                string file=Path.Combine(src,name);
                Add(file,Path.Combine(Root,name),ReleasePackage.Digest(file));
            }
            string link=Path.Combine(Home,"skill.path");
            if(!File.Exists(link))return;
            string skill=File.ReadAllText(link,Utf8).Trim();
            ReleasePackage.Physical(skill);
            if(!Path.GetFileName(skill).Equals("skydive-test",StringComparison.OrdinalIgnoreCase)||
               !Path.GetFileName(Path.GetDirectoryName(skill)).Equals("skills",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("技能目录不匹配。");
            foreach(var f in after.files.Where(x=>ReleasePackage.IsSkill(x.path))){
                var relative=f.path.Replace('/','\\');
                var target=Path.Combine(skill,relative);
                ReleasePackage.Physical(target);
                var prior=before.files.FirstOrDefault(x=>x.path==f.path);
                if(File.Exists(target)){
                    var hash=ReleasePackage.Digest(target);
                    if(hash==f.sha256)continue;
                    if(prior==null||hash!=prior.sha256)
                        throw new InvalidOperationException("本地技能有改动，已保留，请核对 "+f.path);
                }
                Add(Path.Combine(src,relative),target,f.sha256);
            }
        }
        internal void Replace()
        {
            foreach(var item in files){
                if(item.existed)File.Move(item.path,item.backup);
                File.Move(item.temp,item.path);
                if(ReleasePackage.Digest(item.path)!=item.sha256)throw new IOException("切换后文件校验失败。");
            }
        }
        // Files already mapped by a running scheduler can be removed on the next check.
        public void Dispose()
        {
            var errors=new List<string>();
            foreach(var item in files.AsEnumerable().Reverse()){
                try{
                    if(!committed){
                        if(File.Exists(item.backup)){
                            if(File.Exists(item.path))File.Move(item.path,item.temp);
                            File.Move(item.backup,item.path);
                        }else if(!item.existed&&!File.Exists(item.temp)&&File.Exists(item.path)&&ReleasePackage.Digest(item.path)==item.sha256)
                            File.Delete(item.path);
                    }
                    if(File.Exists(item.temp))File.Delete(item.temp);
                    if(committed&&File.Exists(item.backup))File.Delete(item.backup);
                }catch(Exception){if(!committed)errors.Add(item.path);}
            }
            if(!committed&&File.Exists(roster))File.Delete(roster);
            if(errors.Count!=0)throw new IOException("部分文件被锁定，保留了回退副本。请检查 "+String.Join("、",errors));
        }
    }
    static ProcessStartInfo StartInfo(string file,string args){
        return new ProcessStartInfo(file,args){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(file)};
    }
    [StructLayout(LayoutKind.Sequential)]struct StartupInfo {
        public int size;
        public IntPtr reserved,desktop,title;
        public int x,y,width,height,col,row,fill,flags;
        public short show,extra;
        public IntPtr data,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]struct ProcessInfo {
        public IntPtr process,thread;
        public int id,threadId;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcessW(string application,StringBuilder line,IntPtr pa,IntPtr ta,bool inherit,
        uint flags,IntPtr environment,string folder,ref StartupInfo start,out ProcessInfo process);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr handle);
    static Process Background(string file,string args)
    {
        // No inherited handles at all, including duplicates of the caller's pipes.
        // Both the path and the single switch are fixed by the installed program.
        var start=new StartupInfo {size=Marshal.SizeOf(typeof(StartupInfo)),flags=1,show=0};
        var command=new StringBuilder("\""+file+"\" "+args);
        ProcessInfo pi;
        if(!CreateProcessW(file,command,IntPtr.Zero,IntPtr.Zero,false,0x08000000,IntPtr.Zero,
                           Root,ref start,out pi))throw new System.ComponentModel.Win32Exception();
        try{return Process.GetProcessById(pi.id);}
        finally{CloseHandle(pi.thread);CloseHandle(pi.process);}
    }
    static string Run(string exe,string args){
        var psi=StartInfo(exe,args);
        psi.RedirectStandardOutput=psi.RedirectStandardError=true;
        psi.StandardOutputEncoding=psi.StandardErrorEncoding=Utf8;
        using(var child=Process.Start(psi)){
            var stdout=child.StandardOutput.ReadToEndAsync();
            var stderr=child.StandardError.ReadToEndAsync();
            if(!child.WaitForExit(9000)||!stdout.Wait(1800)||!stderr.Wait(1800))throw new IOException("服务管理命令超时。");
            if(child.ExitCode!=0)throw new IOException("服务管理命令失败。"+Trim(stderr.Result,200));
            return stdout.Result.Trim();
        }
    }
    static Map ServiceCall(string args){return Json.Deserialize<Map>(Run(Core,args));}
    static bool Flag(Map v,string key){return v.ContainsKey(key)&&Object.Equals(v[key],true);}
    static void Stop(int pid)
    {
        using(var child=Process.GetProcessById(pid)){
            if(!Flag(ServiceCall("--update-stop"),"stopping")||!child.WaitForExit(7500))throw new IOException("调度服务未能安全退出。");
        }
    }
    static int StartService()
    {
        using(var process=Background(Core,"--update-restart")){
            for(int n=0;n<50&&!process.HasExited;n++){
                Thread.Sleep(120);
                try{
                    var answer=ServiceCall("--status");
                    if(Convert.ToInt32(answer["pid"])==process.Id&&Flag(answer,"updating")&&answer["fault"]==null)return process.Id;
                }catch(IOException){}
            }
            throw new IOException("新版调度服务没有就绪。");
        }
    }
    static void Commit(int expectedPid,string target)
    {
        var result=ServiceCall("--update-commit");
        if(Convert.ToInt32(result["pid"])!=expectedPid||Flag(result,"updating")||(string)result["version"]!=ShowVersion(target))
            throw new IOException("服务未确认目标版本。");
    }
    static void RemoveStage(string folder)
    {
        if(!String.Equals(Path.GetDirectoryName(folder),Home,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(folder).StartsWith("stage-"))return;
        try{
            ReleasePackage.Physical(folder);
            foreach(var file in Directory.GetFiles(folder)){ReleasePackage.Physical(file);File.Delete(file);}
            foreach(var sub in Directory.GetDirectories(folder)){
                ReleasePackage.Physical(sub);
                foreach(var file in Directory.GetFiles(sub)){ReleasePackage.Physical(file);File.Delete(file);}
                Directory.Delete(sub,false);
            }
            Directory.Delete(folder,false);
        }catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static string Install(string zip,string version,bool reopen)
    {
        if(!Newer(version))throw new InvalidOperationException("忽略相同或更低的版本。");
        var stage=Path.Combine(Home,"stage-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try{
            var before=ReleasePackage.Installed(Root,VersionHere);
            var after=ReleasePackage.Open(zip,version,stage);
            if(Run(Path.Combine(stage,ReleasePackage.Service),"--version")!=ShowVersion(version))
                throw new InvalidDataException("候选服务版本自检失败。");
            bool hot=before.core==after.core;
            bool offline=false;
            using(var gate=Lock("swap.lock")){
                var query=ServiceCall("--update-prepare");
                if(Flag(query,"busy")){
                    Save("waitingForExit","已校验。任务、会话授权结束且管理窗口关闭后自动切换。");
                    return "busy";
                }
                offline=Flag(query,"offline");
                if(!offline&&(!Flag(query,"updating")||(string)query["version"]!=ShowVersion(VersionHere)))
                    throw new IOException("正在运行的服务与安装版本不一致。");
                int prior=offline?0:Convert.ToInt32(query["pid"]);
                bool stopped=false;
                int newPid=0;
                try{
                    using(var files=new Swap()){
                        files.Stage(stage,before,after);
                        if(!offline&&!hot){Stop(prior);stopped=true;}
                        files.Capture(prior);
                        files.Replace();
                        // GetFileVersionInfo can resolve a mapped EXE to our original image.
                        // Verify the files and the actual new entry point in a fresh process.
                        if(Run(Exe,"--verify-current")!=version)throw new IOException("新版文件回读失败。");
                        if(!offline){
                            if(stopped)newPid=StartService();
                            Commit(stopped?newPid:prior,version);
                        }
                        files.committed=true;
                    }
                }catch(Exception failure){
                    try{
                        if(newPid>0)Stop(newPid);
                        ReleasePackage.Installed(Root,VersionHere);
                        if(!offline){
                            int pid=stopped?StartService():prior;
                            Commit(pid,VersionHere);
                        }
                    }catch(Exception recovery){
                        ResetPending();Save("failed","更新未完成，请核对安装目录和服务。"+Reason(failure)+" "+Reason(recovery));throw;
                    }
                    ResetPending();Current.nextCheckMs=Now+3600000;
                    Save("rolledBack","已恢复原版本。"+Reason(failure));return "rolledBack";
                }
            }
            ResetPending();Current.installedVersion=version;Current.latestVersion=version;
            Current.lastCheckedUtc=DateTime.UtcNow.ToString("o");Current.nextCheckMs=Now+6*3600000;
            Save("installed",offline?"已完成更新。":hot?"已热更新，调度进程保持运行。":"已自动切换到新版本，调度服务已恢复。");
            if(reopen)Run(Core,"--open");
            return "installed";
        }finally{RemoveStage(stage);}
    }
}
