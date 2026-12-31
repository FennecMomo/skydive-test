#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
#[cfg(test)]
mod checks;
mod engine;
mod ipc;
mod mcp;
mod queue;
mod scheduler;
mod store;
mod tray;
mod update;
use serde_json::{Value, json};
use std::{path::PathBuf, sync::mpsc, thread, time::Duration};
type Res<T> = Result<T, String>;
type Reply = mpsc::Sender<Res<Value>>;
type Tx = mpsc::Sender<Event>;
enum Event {
    Rpc { pid: u32, v: Value, reply: Reply },
    Engine { pid: u32, message: Value },
    Lost(u32),
}
fn err(e: impl std::fmt::Display) -> String {
    e.to_string()
}
fn dir() -> PathBuf {
    std::env::current_exe()
        .unwrap()
        .parent()
        .unwrap()
        .to_owned()
}
fn profile() -> String {
    #[cfg(debug_assertions)]
    if let Ok(v) = std::env::var("SKYDIVE_DEV_INSTANCE")
        && !v.is_empty()
    {
        return format!("dev-{}", &queue::digest(&v)[..12]);
    }
    "default".to_string()
}
fn data_dir() -> PathBuf {
    PathBuf::from(std::env::var_os("LOCALAPPDATA").unwrap())
        .join("SkydiveService")
        .join(profile())
}
fn daemon() -> Res<()> {
    if update::locked() && std::env::args().nth(1).as_deref() != Some("--update-restart") {
        return Err("正在切换版本，请稍候。".into());
    }
    use std::os::windows::fs::OpenOptionsExt;
    let _lock = ipc::lock()?;
    let folder = data_dir();
    std::fs::create_dir_all(&folder).map_err(err)?;
    // RW access is exclusive even if this account owns another Windows login desktop.
    let _lease = std::fs::OpenOptions::new()
        .write(true)
        .create(true)
        .truncate(false)
        .share_mode(0)
        .open(folder.join("service.lock"))
        .map_err(|_| "当前用户的队列正由另一登录桌面使用或目录不可写")?;
    let q = queue::Queue::load(&folder.join("tasks.sqlite3"))?;
    let (tx, rx) = mpsc::channel();
    let tray_tx = tx.clone();
    let pipe_tx = tx.clone();
    let tray = thread::spawn(move || tray::run(tray_tx));
    thread::spawn(move || {
        if let Err(e) = ipc::serve(pipe_tx) {
            log(&e);
            std::process::exit(2)
        }
    });
    let result = scheduler::run(q, tx, rx);
    thread::sleep(Duration::from_millis(180));
    tray::stop();
    let _ = tray.join();
    result
}
fn log(message: &str) {
    let dir = data_dir();
    let _ = std::fs::create_dir_all(&dir);
    let _ = std::fs::write(dir.join("last-start-error.log"), message);
}
fn run() -> Res<()> {
    let flag = std::env::args().nth(1).unwrap_or_else(|| "--open".into());
    if flag == "--version" {
        println!("{}", update::version());
        return Ok(());
    }
    if flag == "--update-restart" && update::locked() {
        return daemon();
    }
    if matches!(
        flag.as_str(),
        "--update-prepare" | "--update-stop" | "--update-commit"
    ) {
        if !update::locked() {
            return Err("更新锁不存在".into());
        }
        let value = match ipc::call(json!({"op":&flag[2..],"version":update::version()}), false) {
            Ok(r) => r,
            Err(_) if flag == "--update-prepare" && update::offline().is_ok() => {
                json!({"offline":true})
            }
            Err(e) => return Err(e),
        };
        println!("{value}");
        return Ok(());
    }
    if flag == "--call" {
        let name = std::env::args().nth(2).ok_or("需要指定 MCP 工具名")?;
        let args = ipc::line(&mut std::io::stdin().lock(), 256 * 1024)?;
        let answer = mcp::once(&name, args)?;
        return ipc::send(&mut std::io::stdout().lock(), &answer);
    }
    let op=match flag.as_str(){
 "--mcp"=>{mcp::run();return Ok(())},
 "--background"=>return daemon(),
 "--open"=>"open","--status"=>"skydive_status","--pause"=>"pause","--resume"=>"resume",
 "--authorize"=>"authorize","--end-session"=>"end_session","--exit"=>"exit",
 _=>return Err("Use --open, --background, --mcp, --call, --status, --authorize, --end-session, --pause, --resume or --exit".into())
 };
    let value = ipc::call(json!({"op":op}), matches!(op, "open" | "authorize"))?;
    println!("{value}");
    Ok(())
}
fn main() {
    if let Err(e) = run() {
        if std::env::args().nth(1).as_deref() == Some("--background") && e != "服务已在运行" {
            log(&e)
        }
        eprintln!("{e}");
        std::process::exit(1)
    }
}
