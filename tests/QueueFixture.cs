using System;
using System.IO;
using System.Threading;
using System.Collections.Generic;
using System.Web.Script.Serialization;

// Test-only stdio peer. Never loads UI Automation, accesses Skydive, or runs supplied code.
static class Fixture
{
    static readonly object Gate = new object();
    static string current;
    static void Emit(object item)
    {
        lock(Gate) { Console.WriteLine(new JavaScriptSerializer().Serialize(item));Console.Out.Flush(); }
    }
    static void Main()
    {
        Console.InputEncoding = Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        bool manual=Environment.GetEnvironmentVariable("SKYDIVE_FIXTURE_GRANT")=="1";
        if(!manual)Emit(new {session="authorized"});
        string line;
        while((line=Console.ReadLine())!=null)
        {
            var v=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(line);
            var cmd=(string)v["cmd"];
            if(cmd=="exit") break;
            if(cmd=="probe"){Emit(new {probe="fixture"});continue;}
            if(cmd=="grant"){
                int minutes=(int)v["minutes"];
                if(!manual || (int)v["panelPid"]<=0 || minutes<5 || minutes>480)Environment.Exit(4);
                Emit(new {session="confirming"});
                Thread.Sleep(900);
                var until=DateTimeOffset.Now.AddMinutes(minutes);
                Emit(new {session="authorized",expires=until.ToString("o"),expiryMs=until.ToUnixTimeMilliseconds()});
                continue;
            }
            if(cmd=="end"){Emit(new {session="closed",reason="已结束授权。"});continue;}
            string id=(string)v["id"];
            if(cmd=="reply"){
                lock(Gate){
                    bool accepted=current==id;
                    Emit(new {@event="receipt",id=id,receipt=v["receipt"],accepted=accepted});
                    if(accepted){
                        current=null;
                        Emit(new {@event="result",id=id,result=new {status=v["verdict"],verdict=v["verdict"],
                            report=v["text"],reportSource="service",sendAttempted=true,cleanup="hidden"}});
                    }
                }
                continue;
            }
            if(cmd=="cancel"){
                lock(Gate){if(current==id){current=null; Emit(new { @event="result",id=id,result=new{status="cancelled",cleanup="hidden"}});}}
                continue;
            }
            if(cmd!="run")continue;
            var req=(Dictionary<string,object>)v["request"];
            string task=(string)req["task"];
            lock(Gate)
            {
                if(current!=null) Environment.Exit(2);
                current=id;
                File.AppendAllText("order.txt",id+"\n");
            }
            string mode=(string)req["sendMode"];
            string stage=mode=="Ask"?"asking":mode=="Idle"?"user_idle":mode=="Countdown"?"countdown":null;
            if(stage==null || (int)req["idleSeconds"]<1)Environment.Exit(5);
            Emit(new {@event="phase",stage=stage,id=id,progress=new {sendMode=mode,sendAttempted=false}});
            if(task=="wait-for-permission")continue;
            new Thread(delegate(){
                Thread.Sleep(150);
                lock(Gate){
                    if(current!=id)return;
                    Emit(new {@event="phase",stage="operating",id=id,progress=new {accepted=true,sendAttempted=true,replyMode=req["replyMode"]}});
                    if((string)req["replyMode"]=="Service"){
                        if(task.StartsWith("open:"))Emit(new {@event="request_page",id=id});
                        return;
                    }
                }
                if(task.StartsWith("hold"))return;
                Thread.Sleep(370);
                lock(Gate){
                    if(current!=id)return; current=null;
                    if(task=="lost"){Environment.Exit(3);return;}
                    string verdict=task.StartsWith("failed")?"failed":"passed";
                    Emit(new {@event="result",id=id,result=new{status=verdict,verdict=verdict,report=task,sendAttempted=true,
                        session="closed",sessionPid=0,helperPid=0,expires=(string)null,taskId=17,
                        cleanup=task=="leave-visible"?"idle_visible":"hidden"}});
                }
            }){IsBackground=true}.Start();
        }
    }
}
