using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

static class ReleasePackage
{
    public const string Id="SkydiveService.Update", Service="SkydiveService.exe", Updater=Id+".exe";
    public const int MaxBytes=96*1024*1024;
    internal static readonly string[] Payload={Service,"SkydiveTest.exe","SkydivePanel.exe","SkydivePrompt.exe","Skydive.ico",Updater};
    internal sealed class Item { public string path,sha256; public long bytes; }
    internal sealed class Manifest
    {
        public int schema;
        public string appId,platform,version,core;
        public Item[] files;
    }
    public static string ExecutableVersion(string file)
    {
        var v=FileVersionInfo.GetVersionInfo(file);
        return new Version(v.FileMajorPart,v.FileMinorPart,v.FileBuildPart,v.FilePrivatePart).ToString(4);
    }
    public static Version ParseVersion(string s)
    {
        Version v;
        if(!Version.TryParse(s,out v)||v.Revision<0||v.ToString(4)!=s||
            new[]{v.Major,v.Minor,v.Build,v.Revision}.Any(n=>n>65535))
            throw new InvalidDataException("版本号应为四段整数。");
        return v;
    }
    public static string FileName(string version){return Id+"-"+ParseVersion(version)+"-win-x64.zip";}
    internal static string Hex(byte[] b){return BitConverter.ToString(b).Replace("-","").ToLowerInvariant();}
    internal static string Hash(byte[] b){using(var h=SHA256.Create())return Hex(h.ComputeHash(b));}
    internal static string Digest(string path)
    {
        using(var f=File.OpenRead(path))using(var h=SHA256.Create())return Hex(h.ComputeHash(f));
    }
    internal static void Physical(string path)
    {
        if(string.IsNullOrEmpty(path)||path.Length<4||path[1]!=':'||path[2]!='\\'||path.IndexOf(':',2)>=0||
            path!=Path.GetFullPath(path))throw new InvalidDataException("必须使用本机规范绝对路径。");
        for(string p=path;!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p)){
            if((File.Exists(p)||Directory.Exists(p))&&(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
                throw new InvalidDataException("更新路径不能经过链接。");
        }
    }
    internal static bool IsSkill(string path)
    {
        return path=="SKILL.md"||path.StartsWith("scripts/",StringComparison.Ordinal)||path.StartsWith("agents/",StringComparison.Ordinal);
    }
    static void ValidateName(string name)
    {
        if(String.IsNullOrWhiteSpace(name)||name.Length>200||name.Any(char.IsControl)||
           name.Split('/').Any(p=>p.Length==0||p.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
             p.EndsWith(".")||p.EndsWith(" ")||Regex.IsMatch(p,@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)",RegexOptions.IgnoreCase)))
            throw new InvalidDataException("包内文件名无效。");
    }
    static byte[] Read(ZipArchiveEntry e,int maximum)
    {
        if(e.Length<0||e.Length>maximum)throw new InvalidDataException("包内文件大小超限。");
        var bytes=new byte[checked((int)e.Length)];
        using(var input=e.Open()){
            for(int at=0;at<bytes.Length;){
                int n=input.Read(bytes,at,bytes.Length-at);
                if(n==0)throw new InvalidDataException("更新包被截断。");
                at+=n;
            }
            if(input.ReadByte()!=-1)throw new InvalidDataException("解压长度不符。");
        }
        return bytes;
    }
    static Manifest Verify(byte[] bytes,byte[] sig,string expected)
    {
        using(var input=Assembly.GetExecutingAssembly().GetManifestResourceStream("release.pub"))
        using(var reader=new StreamReader(input))
        using(var rsa=RSA.Create()){
            var key=reader.ReadToEnd().Trim().Split('.');
            rsa.ImportParameters(new RSAParameters{Modulus=Convert.FromBase64String(key[0]),Exponent=Convert.FromBase64String(key[1])});
            if(!rsa.VerifyData(bytes,sig,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("发布签名不匹配，已保留当前版本。");
        }
        var m=new JavaScriptSerializer().Deserialize<Manifest>(new UTF8Encoding(false,true).GetString(bytes));
        if(m==null||m.schema!=1||m.appId!=Id||m.platform!="win-x64"||m.version!=expected||
           m.files==null||m.files.Length>160||!Regex.IsMatch(m.core??"",@"\A[0-9a-f]{64}\z"))
            throw new InvalidDataException("更新包的程序、架构或目标版本不一致。");
        ParseVersion(m.version);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total=0;
        foreach(var f in m.files){
            ValidateName(f.path);
            if(!names.Add(f.path)||String.Equals(f.path,"release.json",StringComparison.OrdinalIgnoreCase)||
               String.Equals(f.path,"release.sig",StringComparison.OrdinalIgnoreCase)||
               f.bytes<0||f.bytes>MaxBytes||(total+=f.bytes)>MaxBytes||
               !Regex.IsMatch(f.sha256??"",@"\A[0-9a-f]{64}\z"))
                throw new InvalidDataException("更新清单含重复或无效文件。");
        }
        foreach(string path in Payload.Concat(new[]{"Install.ps1","SKILL.md","agents/openai.yaml","scripts/Invoke-SkydiveQueue.ps1"}))
            if(!m.files.Any(f=>f.path==path))throw new InvalidDataException("更新包缺少 "+path);
        return m;
    }
    public static Manifest Installed(string root,string version)
    {
        var m=Verify(File.ReadAllBytes(Path.Combine(root,"release.json")),File.ReadAllBytes(Path.Combine(root,"release.sig")),version);
        foreach(var f in m.files.Where(x=>Payload.Contains(x.path))){
            var file=Path.Combine(root,f.path);Physical(file);
            if(new FileInfo(file).Length!=f.bytes || Digest(file)!=f.sha256)throw new InvalidDataException("安装文件已改变，请先核对 "+f.path);
        }
        CheckVersions(root,m.version);
        return m;
    }
    static void CheckVersions(string folder,string version)
    {
        foreach(string path in Payload.Where(p=>p.EndsWith(".exe")))
            if(ExecutableVersion(Path.Combine(folder,path))!=version)throw new InvalidDataException("文件版本不匹配 "+path);
    }
    public static Manifest Folder(string root,string version)
    {
        var m=Installed(root,version);
        foreach(var f in m.files.Where(x=>!Payload.Contains(x.path))){
            string path=Path.Combine(root,f.path.Replace('/','\\'));Physical(path);
            if(new FileInfo(path).Length!=f.bytes||Digest(path)!=f.sha256)throw new InvalidDataException("安装包校验未通过 "+f.path);
        }
        return m;
    }
    public static Manifest Open(string zip,string expected,string stage)
    {
        Physical(zip);
        using(var fs=new FileStream(zip,FileMode.Open,FileAccess.Read,FileShare.Read)){
            if(fs.Length==0||fs.Length>MaxBytes)throw new InvalidDataException("更新包大小超限。");
            using(var archive=new ZipArchive(fs,ZipArchiveMode.Read,false,Encoding.UTF8)){
                if(archive.Entries.Count>162)throw new InvalidDataException("文件数超限。");
                var items=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
                foreach(var e in archive.Entries){
                    ValidateName(e.FullName);
                    if(items.ContainsKey(e.FullName))throw new InvalidDataException("重复的包条目。");
                    items.Add(e.FullName,e);
                }
                if(!items.ContainsKey("release.json")||!items.ContainsKey("release.sig"))throw new InvalidDataException("更新包没有签名清单。");
                var manifest=Read(items["release.json"],131072);var signature=Read(items["release.sig"],1024);
                var m=Verify(manifest,signature,expected);
                if(m.files.Length+2!=items.Count)throw new InvalidDataException("包与签名清单文件数不符。");
                foreach(var f in m.files){
                    ZipArchiveEntry e;
                    if(!items.TryGetValue(f.path,out e)||e.FullName!=f.path||e.Length!=f.bytes)throw new InvalidDataException("包内文件不一致 "+f.path);
                    var bytes=Read(e,(int)f.bytes);
                    if(Hash(bytes)!=f.sha256)throw new InvalidDataException("文件校验失败 "+f.path);
                    if(stage!=null && (Payload.Contains(f.path)||IsSkill(f.path))){
                        var dst=Path.Combine(stage,f.path.Replace('/','\\'));
                        Directory.CreateDirectory(Path.GetDirectoryName(dst));File.WriteAllBytes(dst,bytes);
                    }
                }
                if(stage!=null){
                    File.WriteAllBytes(Path.Combine(stage,"release.json"),manifest);
                    File.WriteAllBytes(Path.Combine(stage,"release.sig"),signature);
                    CheckVersions(stage,expected);
                }
                return m;
            }
        }
    }
}
