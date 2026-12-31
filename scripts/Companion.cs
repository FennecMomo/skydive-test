using System;
using System.Diagnostics;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading.Tasks;

// A dedicated pipe pair per run. No global endpoints, database, or MCP transcript.
sealed class Companion
{
    readonly Process child;
    readonly bool asking;
    readonly StreamWriter writer;
    string last;
    internal readonly Task<string> Decision;
    internal bool Granted {get{return Decision.Status==TaskStatus.RanToCompletion&&Decision.Result=="allowed"&&!child.HasExited;}}
    internal Companion(bool ask){
        asking=ask;
        var psi=new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"SkydivePrompt.exe"),
            (ask?"--companion ":"--observe ")+Process.GetCurrentProcess().Id){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardOutputEncoding=new UTF8Encoding(false)};
        child=Process.Start(psi);
        writer=new StreamWriter(child.StandardInput.BaseStream,new UTF8Encoding(false)){AutoFlush=true};
        Decision=child.StandardOutput.ReadLineAsync();
        Task.Run(delegate{
            try{
                foreach(var line in messages.GetConsumingEnumerable())writer.WriteLine(line);
            }catch(IOException){}catch(InvalidOperationException){}
            finally{try{writer.Dispose();}catch(IOException){}}
        });
    }
    internal void Say(string kind,string text){
        if(String.IsNullOrWhiteSpace(text))return;
        string line=kind+" "+text.Replace('\r',' ').Replace('\n',' ');
        if(last==line)return;
        last=line;
        // A stalled overlay must not block the controller or the task's STA.
        if(!messages.IsAddingCompleted)messages.TryAdd(line);
    }
    readonly BlockingCollection<string> messages=new BlockingCollection<string>(16);
    internal void Stage(string phase){
        switch(phase){
            case "starting_skydive":Say("state","正在连接 Skydive…");break;
            case "waiting_launch":Say("state","正在等待浮窗启动…");break;
            case "focus_wait":Say("state","等键鼠空闲后继续。");break;
            case "submitted":Say("state","正在投送指令…");break;
            case "waiting":Say("state","等待 Skydive 回传…");break;
            case "waiting_reconnect":Say("state","连接暂时中断，正在等原任务回传。");break;
            case "recovering":Say("state","正在恢复连接…");break;
            case "verifying":Say("state","正在核对结果…");break;
        }
    }
    internal void End(Result result){
        bool granted=!asking||Decision.Status==TaskStatus.RanToCompletion&&Decision.Result=="allowed";
        string line=result.status=="passed"?"done 本次任务已通过。":
            result.status=="failed"?"stop 本次任务未通过。":
            result.status=="needs_authorization"?"stop 请在管理窗口确认测试授权。":
            result.status=="cancelled"?"stop 本次任务已取消。":"stop 本次操作已结束。";
        if(!messages.TryAdd(granted?line:"cancel")){
            string ignored;messages.TryTake(out ignored);messages.TryAdd(granted?line:"cancel");
        }
        messages.CompleteAdding();
        Task.Run(delegate{
            try{if(!child.WaitForExit(6500))child.Kill();}
            catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            finally{child.Dispose();}
        });
    }
}
