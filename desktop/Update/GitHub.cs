using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;

static partial class Updates
{
    const string Repository="FennecMomo/skydive-test";
    const string Latest="https://api.github.com/repos/"+Repository+"/releases/latest";
    sealed class Release { public string tag_name,body; public bool draft,prerelease; public Asset[] assets; }
    sealed class Asset { public string name,browser_download_url,digest,state; public long size; }
    static bool Allowed(Uri u)
    {
#if UPDATE_FIXTURE
        if(u.IsLoopback && u.Scheme=="http")return true;
#endif
        return u.Scheme==Uri.UriSchemeHttps && u.IsDefaultPort && u.UserInfo=="" &&
             (u.Host=="api.github.com" || u.Host=="github.com" || u.Host.EndsWith(".githubusercontent.com",StringComparison.OrdinalIgnoreCase));
    }
    static HttpResponseMessage Get(HttpClient client,string url,CancellationToken token)
    {
        var uri=new Uri(url);
        for(int i=0;i<6;i++){
            if(!Allowed(uri))throw new InvalidDataException("发行版地址不在预期的 GitHub 域名内。");
            var r=client.GetAsync(uri,HttpCompletionOption.ResponseHeadersRead,token).GetAwaiter().GetResult();
            if((int)r.StatusCode<300||(int)r.StatusCode>=400)return r;
            using(r){
                if(r.Headers.Location==null)throw new IOException("发行版重定向没有目标。");
                uri=new Uri(uri,r.Headers.Location);
            }
        }
        throw new IOException("发行版重定向过多。");
    }
    static void Transfer(HttpResponseMessage r,Stream dst,long limit,CancellationToken token,bool progress)
    {
        r.EnsureSuccessStatusCode();
        if(r.Content.Headers.ContentLength>limit)throw new InvalidDataException("下载大小超过上限。");
        using(var input=r.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
        using(token.Register(delegate{input.Dispose();})){
            var bytes=new byte[65536];long n=0,next=0;
            while(true){
                token.ThrowIfCancellationRequested();
                int got=input.ReadAsync(bytes,0,bytes.Length,token).GetAwaiter().GetResult();
                if(got==0)break;
                if((n+=got)>limit)throw new InvalidDataException("下载文件与申报大小不符。");
                dst.Write(bytes,0,got);
                if(progress&&Now>=next){Current.downloadedBytes=n;Save("downloading","正在下载更新包。");next=Now+350;}
            }
        }
    }
    static string StableTag(string tag)
    {
        if(String.IsNullOrEmpty(tag))throw new InvalidDataException("发行版缺少版本号。");
        if(tag.StartsWith("v",StringComparison.OrdinalIgnoreCase))tag=tag.Substring(1);
        if(tag.Split('.').Length==3)tag+=".0";
        return ReleasePackage.ParseVersion(tag).ToString(4);
    }
    static void GitHub(bool download,bool automatic)
    {
        string url=Latest;
#if UPDATE_FIXTURE
        url=Environment.GetEnvironmentVariable("SKYDIVE_TEST_RELEASES");
        if(String.IsNullOrEmpty(url)||!new Uri(url).IsLoopback)throw new InvalidOperationException("测试仅使用本机。");
#endif
        ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
        using(var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseCookies=false}))
        using(var token=new CancellationTokenSource(TimeSpan.FromSeconds(18))){
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SkydiveService/"+VersionHere);
            client.DefaultRequestHeaders.Add("Accept","application/vnd.github+json");
            Current.nextCheckMs=Now+6*3600000;Current.lastCheckedUtc=DateTime.UtcNow.ToString("o");
            Save("checking","正在检查 GitHub 正式发行版。");
            Release rel;
            using(var reply=Get(client,url,token.Token))
            using(var buf=new MemoryStream()){
                if(reply.StatusCode==HttpStatusCode.NotFound){
                    if(File.Exists(Pending)&&Newer(Current.latestVersion)){
                        Save("ready","GitHub 暂无可见发行版，已保留校验过的更新包。");return;
                    }
                    ResetPending();Save("empty","GitHub 上暂未找到公开的正式发行版。");return;
                }
                Transfer(reply,buf,2097152,token.Token,false);
                rel=Json.Deserialize<Release>(Utf8.GetString(buf.ToArray()));
            }
            if(rel==null||rel.draft||rel.prerelease)throw new InvalidDataException("只接受正式发行版。");
            var version=StableTag(rel.tag_name);
            if(!Newer(version)){
                ResetPending();Current.latestVersion=version;
                Save("current","当前版本已是最新。");return;
            }
            var file=ReleasePackage.FileName(version);
            var a=(rel.assets??new Asset[0]).SingleOrDefault(x=>x.name==file&&x.state=="uploaded");
            if(a==null||a.size<1||a.size>ReleasePackage.MaxBytes)
                throw new InvalidDataException("发行版中未找到完整的 "+file);
            if(!a.browser_download_url.StartsWith("https://github.com/"+Repository+"/releases/download/"+rel.tag_name+"/",StringComparison.OrdinalIgnoreCase)
#if UPDATE_FIXTURE
               && !new Uri(a.browser_download_url).IsLoopback
#endif
               )throw new InvalidDataException("下载地址与仓库或版本不符。");
            Current.latestVersion=version;Current.releaseNotes=Trim(rel.body,2000);
            Current.totalBytes=a.size;Current.downloadedBytes=0;
            if(File.Exists(Pending)){
                try{
                    ValidateAsset(Pending,a,version);Ready(automatic);return;
                }catch(Exception){ File.Delete(Pending); }
            }
            if(!download){Save("available","发现新版本 v"+ShowVersion(version)+"。");return;}
            var part=Path.Combine(Home,"download.tmp");
            token.CancelAfter(TimeSpan.FromMinutes(4));
            try{
                client.DefaultRequestHeaders.Remove("Accept");
                client.DefaultRequestHeaders.Add("Accept","application/octet-stream");
                using(var response=Get(client,a.browser_download_url,token.Token))
                using(var fs=new FileStream(part,FileMode.Create,FileAccess.Write,FileShare.None))
                    Transfer(response,fs,a.size,token.Token,true);
                ValidateAsset(part,a,version);
                File.Move(part,Pending);Ready(automatic);
            }finally{if(File.Exists(part))File.Delete(part);}
        }
    }
    static void ValidateAsset(string path,Asset a,string version)
    {
        if(new FileInfo(path).Length!=a.size || (!String.IsNullOrEmpty(a.digest)&&
            !String.Equals("sha256:"+ReleasePackage.Digest(path),a.digest,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("下载的长度或 SHA-256 校验失败。");
        ReleasePackage.Open(path,version,null);
    }
    static void Ready(bool install)
    {
        Current.downloadedBytes=Current.totalBytes;
        Current.pendingInstall=install;
        Save(install?"waitingForExit":"ready",install?"已校验，等待空闲安装。":"已下载并通过发布签名校验。");
    }
}
