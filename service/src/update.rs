use crate::{Res, dir, ipc};
use serde_json::Value;
use std::{
    fs::OpenOptions,
    io::Read,
    os::windows::fs::OpenOptionsExt,
    process::Stdio,
    sync::{OnceLock, RwLock},
    time::{Duration, Instant},
};
use windows_sys::Win32::Storage::FileSystem::*;

const UPDATER: &str = "SkydiveService.Update.exe";
static CURRENT: OnceLock<RwLock<String>> = OnceLock::new();

// The packaging step stamps all PE files with the same four-part release version.
// Plain cargo builds have no VERSIONINFO resource.
fn file_version() -> Option<String> {
    let path = ipc::wide(&std::env::current_exe().ok()?.to_string_lossy());
    unsafe {
        let n = GetFileVersionInfoSizeW(path.as_ptr(), std::ptr::null_mut());
        if n == 0 || n > 1024 * 1024 {
            return None;
        }
        let mut buf = vec![0u8; n as usize];
        let data = buf.as_mut_ptr().cast();
        if GetFileVersionInfoW(path.as_ptr(), 0, n, data) == 0 {
            return None;
        }
        let mut p = std::ptr::null_mut();
        let mut len = 0;
        if VerQueryValueW(data, ipc::wide("\\").as_ptr(), &mut p, &mut len) == 0
            || p.is_null()
            || len < size_of::<VS_FIXEDFILEINFO>() as u32
        {
            return None;
        }
        let v = p.cast::<VS_FIXEDFILEINFO>().read_unaligned();
        let (a, b) = (v.dwFileVersionMS, v.dwFileVersionLS);
        let mut s = format!("{}.{}.{}", a >> 16, a & 65535, b >> 16);
        if b & 65535 != 0 {
            s.push_str(&format!(".{}", b & 65535));
        }
        Some(s)
    }
}
fn current() -> &'static RwLock<String> {
    CURRENT.get_or_init(|| {
        RwLock::new(file_version().unwrap_or_else(|| env!("CARGO_PKG_VERSION").into()))
    })
}
pub fn version() -> String {
    current().read().unwrap().clone()
}
pub fn reload(s: &str) -> Res<()> {
    if !(3..=4).contains(&s.split('.').count())
        || s.split('.')
            .any(|n| n.parse::<u16>().is_err() || n.len() > 5)
    {
        return Err("版本号无效".into());
    }
    *current().write().unwrap() = s.to_owned();
    crate::tray::refresh();
    Ok(())
}

pub fn locked() -> bool {
    OpenOptions::new()
        .read(true)
        .open(dir().join(".updates/swap.lock"))
        .is_err_and(|e| e.raw_os_error() == Some(32))
}

// Windows reports the renamed image path for an already running server / stdio client.
// A filename is insufficient. Only processes seen before this exact swap are eligible.
pub fn is_retired(file: &str, pid: u32, birth: u64, server: bool) -> bool {
    let Some(id) = file
        .strip_prefix("SkydiveService.exe.swap-")
        .and_then(|s| s.strip_suffix(".old"))
    else {
        return false;
    };
    if id.len() != 32 || !id.bytes().all(|b| b.is_ascii_hexdigit()) {
        return false;
    }
    let mut data = vec![];
    let Ok(f) = std::fs::File::open(dir().join(".updates").join(format!("mapped-{id}.json")))
    else {
        return false;
    };
    if f.take(32769).read_to_end(&mut data).is_err() || data.len() > 32768 {
        return false;
    }
    serde_json::from_slice::<Value>(&data)
        .ok()
        .is_some_and(|v| {
            v["peers"].as_array().is_some_and(|rows| {
                rows.iter()
                    .any(|r| r["pid"] == pid && r["birth"] == birth && r["server"] == server)
            })
        })
}
pub fn offline() -> Res<()> {
    let _mutex = ipc::lock()?;
    let lease = crate::data_dir().join("service.lock");
    if lease.exists() {
        OpenOptions::new()
            .read(true)
            .share_mode(0)
            .open(lease)
            .map_err(crate::err)?;
    }
    Ok(())
}

pub fn state() -> Value {
    let mut data = Vec::new();
    if let Ok(file) = std::fs::File::open(dir().join(".updates/status.json"))
        && file.take(65537).read_to_end(&mut data).is_ok()
        && data.len() <= 65536
        && let Ok(mut state) = serde_json::from_slice::<Value>(&data)
        && let Some(obj) = state.as_object_mut()
    {
        obj.retain(|k, _| {
            matches!(
                k.as_str(),
                "source"
                    | "policy"
                    | "state"
                    | "installedVersion"
                    | "latestVersion"
                    | "message"
                    | "downloadedBytes"
                    | "totalBytes"
                    | "lastCheckedUtc"
                    | "nextCheckMs"
                    | "pendingInstall"
            )
        });
        return state;
    }
    Value::Null
}

// No resident CLR checker. Poll a tiny local state file, spawning a short-lived worker
// only when a GitHub check or a deferred apply is due. RM owns its own timer.
pub struct Timer {
    pub next: Instant,
    retry: Instant,
}
impl Timer {
    pub fn new() -> Self {
        Self {
            next: Instant::now() + Duration::from_secs(12),
            retry: Instant::now(),
        }
    }
    pub fn poll(&mut self, idle: bool) {
        let now = Instant::now();
        if now < self.next {
            return;
        }
        self.next = now + Duration::from_secs(10);
        if now < self.retry || locked() {
            return;
        }
        let s = state();
        if s["source"] != "github" {
            return;
        }
        if s["pendingInstall"] == true {
            if !idle {
                return;
            }
        } else if s["policy"] == "paused"
            || s["nextCheckMs"]
                .as_u64()
                .is_none_or(|n| n > crate::queue::now())
        {
            return;
        }
        self.retry = now + Duration::from_secs(55);
        let _ = std::thread::Builder::new()
            .name("release-check".into())
            .spawn(|| {
                let _ = ipc::child(&dir().join(UPDATER))
                    .arg("--tick")
                    .stdin(Stdio::null())
                    .stdout(Stdio::null())
                    .stderr(Stdio::null())
                    .status();
            });
    }
}
