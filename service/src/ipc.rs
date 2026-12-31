use crate::{Res, dir, err};
use serde_json::{Value, json};
use std::{
    fs::{File, OpenOptions},
    io::{BufRead, BufReader, Write},
    os::windows::{
        fs::OpenOptionsExt,
        io::{AsRawHandle, FromRawHandle},
        process::CommandExt,
    },
    process::Command,
    ptr::{null, null_mut},
    sync::OnceLock,
    thread,
    time::Duration,
};
use windows_sys::Win32::{
    Foundation::*,
    Security::{Authorization::*, *},
    Storage::FileSystem::*,
    System::{Pipes::*, RemoteDesktop::*, Threading::*},
};
pub fn wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(Some(0)).collect()
}
pub fn child(path: &std::path::Path) -> Command {
    let mut c = Command::new(path);
    c.creation_flags(CREATE_NO_WINDOW);
    c
}
fn os() -> String {
    std::io::Error::last_os_error().to_string()
}
pub fn session(pid: u32) -> u32 {
    unsafe {
        let mut n = u32::MAX;
        ProcessIdToSessionId(pid, &mut n);
        n
    }
}
fn sid() -> String {
    unsafe {
        let mut t = null_mut();
        assert_ne!(
            OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &mut t),
            0
        );
        let mut buf = [0usize; 128];
        let mut size = 0;
        let ok = GetTokenInformation(
            t,
            TokenUser,
            buf.as_mut_ptr().cast(),
            size_of_val(&buf) as u32,
            &mut size,
        );
        CloseHandle(t);
        assert_ne!(ok, 0);
        let mut ps = null_mut();
        let token = &*buf.as_ptr().cast::<TOKEN_USER>();
        assert_ne!(ConvertSidToStringSidW(token.User.Sid, &mut ps), 0);
        let mut len = 0;
        while *ps.add(len) != 0 {
            len += 1
        }
        let result = String::from_utf16_lossy(std::slice::from_raw_parts(ps, len));
        LocalFree(ps.cast());
        result
    }
}
pub fn name() -> &'static str {
    static NAME: OnceLock<String> = OnceLock::new();
    NAME.get_or_init(|| {
        format!(
            "SkydiveService.v1.{}.{}.{}",
            sid(),
            session(std::process::id()),
            crate::profile()
        )
    })
}
pub fn address() -> String {
    format!(r"\\.\pipe\{}", name())
}
pub fn lock() -> Res<File> {
    unsafe {
        let handle = CreateMutexW(null(), 0, wide(&format!(r"Local\{}", name())).as_ptr());
        if handle.is_null() {
            return Err(os());
        }
        if GetLastError() == ERROR_ALREADY_EXISTS {
            CloseHandle(handle);
            return Err("服务已在运行".into());
        }
        Ok(File::from_raw_handle(handle))
    }
}
fn instance(first: bool) -> Res<File> {
    unsafe {
        let mut descriptor = null_mut();
        if ConvertStringSecurityDescriptorToSecurityDescriptorW(
            wide(&format!("D:P(A;;GA;;;{})", sid())).as_ptr(),
            SDDL_REVISION_1,
            &mut descriptor,
            null_mut(),
        ) == 0
        {
            return Err(os());
        }
        let sa = SECURITY_ATTRIBUTES {
            nLength: size_of::<SECURITY_ATTRIBUTES>() as u32,
            lpSecurityDescriptor: descriptor,
            bInheritHandle: 0,
        };
        let flags = PIPE_ACCESS_DUPLEX
            | if first {
                FILE_FLAG_FIRST_PIPE_INSTANCE
            } else {
                0
            };
        let h = CreateNamedPipeW(
            wide(&address()).as_ptr(),
            flags,
            PIPE_REJECT_REMOTE_CLIENTS,
            128,
            32768,
            32768,
            5000,
            &sa,
        );
        let error = os();
        LocalFree(descriptor);
        if h == INVALID_HANDLE_VALUE {
            return Err(error);
        }
        Ok(File::from_raw_handle(h))
    }
}
pub fn process(pid: u32) -> Option<(std::path::PathBuf, u64)> {
    unsafe {
        let p = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid);
        if p.is_null() {
            return None;
        }
        let mut buf = vec![0u16; 32768];
        let mut size = buf.len() as u32;
        let mut t = [FILETIME::default(); 4];
        let ok = QueryFullProcessImageNameW(p, 0, buf.as_mut_ptr(), &mut size) != 0
            && GetProcessTimes(p, &mut t[0], &mut t[1], &mut t[2], &mut t[3]) != 0
            && t[1].dwLowDateTime == 0
            && t[1].dwHighDateTime == 0;
        CloseHandle(p);
        ok.then(|| {
            (
                String::from_utf16_lossy(&buf[..size as usize]).into(),
                ((t[0].dwHighDateTime as u64) << 32) + t[0].dwLowDateTime as u64,
            )
        })
    }
}
fn trusted(pid: u32, server: bool) -> bool {
    if session(pid) != session(std::process::id()) {
        return false;
    }
    let Some((path, birth)) = process(pid) else {
        return false;
    };
    let Some(file) = path.file_name().and_then(|s| s.to_str()) else {
        return false;
    };
    (file.eq_ignore_ascii_case("SkydiveService.exe")
        || (path.parent().is_some_and(|p| p == dir())
            && crate::update::is_retired(file, pid, birth, server))
        || (!server && file.eq_ignore_ascii_case("SkydivePanel.exe")))
        && path.parent().is_some_and(|p| p == dir())
        || std::env::current_exe().is_ok_and(|p| p == path)
}
pub fn line(input: &mut impl BufRead, limit: usize) -> Res<Value> {
    use std::io::Read;
    let mut s = String::new();
    let n = input.take(limit as u64).read_line(&mut s).map_err(err)?;
    if n == 0 || n >= limit {
        return Err("无效的消息长度".into());
    }
    serde_json::from_str(&s).map_err(err)
}
pub fn send(file: &mut impl Write, v: &Value) -> Res<()> {
    serde_json::to_writer(&mut *file, v).map_err(err)?;
    file.write_all(b"\n")
        .and_then(|_| file.flush())
        .map_err(err)
}
pub fn serve(tx: crate::Tx) -> Res<()> {
    let mut current = instance(true)?;
    loop {
        let h = current.as_raw_handle();
        unsafe {
            if ConnectNamedPipe(h, null_mut()) == 0 && GetLastError() != ERROR_PIPE_CONNECTED {
                current = instance(false)?;
                continue;
            }
        }
        let mut f = current;
        current = instance(false)?;
        let tx = tx.clone();
        thread::spawn(move || {
            let mut pid = 0;
            if unsafe { GetNamedPipeClientProcessId(f.as_raw_handle(), &mut pid) } == 0
                || !trusted(pid, false)
            {
                return;
            }
            let Ok(v) = line(&mut BufReader::new(&f), 256 * 1024) else {
                return;
            };
            let (reply, rx) = std::sync::mpsc::channel();
            if tx.send(crate::Event::Rpc { pid, v, reply }).is_err() {
                return;
            }
            if let Ok(res) = rx.recv_timeout(Duration::from_secs(135)) {
                let value = match res {
                    Ok(value) => json!({"value":value}),
                    Err(e) => json!({"error":e}),
                };
                if send(&mut f, &value).is_ok() {
                    unsafe {
                        FlushFileBuffers(f.as_raw_handle());
                    }
                }
            }
        });
    }
}
fn connect() -> Res<File> {
    let file = OpenOptions::new()
        .read(true)
        .write(true)
        .security_qos_flags(SECURITY_IDENTIFICATION)
        .open(address())
        .map_err(err)?;
    let mut pid = 0;
    if unsafe { GetNamedPipeServerProcessId(file.as_raw_handle(), &mut pid) } == 0
        || !trusted(pid, true)
    {
        return Err("无法核对本机服务进程".into());
    }
    Ok(file)
}
pub fn call(v: Value, auto: bool) -> Res<Value> {
    let mut file = match connect() {
        Ok(f) => f,
        Err(e) if !auto => return Err(e),
        Err(_) => {
            // Redirecting the daemon to NUL doesn't stop Windows from also inheriting
            // the original pipe handles. Otherwise the caller waits for EOF until
            // the resident service exits, even after the one-shot client has exited.
            for handle in [
                std::io::stdin().as_raw_handle(),
                std::io::stdout().as_raw_handle(),
                std::io::stderr().as_raw_handle(),
            ] {
                if !handle.is_null() && handle != INVALID_HANDLE_VALUE {
                    unsafe {
                        SetHandleInformation(handle, HANDLE_FLAG_INHERIT, 0);
                    }
                }
            }
            child(&std::env::current_exe().map_err(err)?)
                .arg("--background")
                .stdin(std::process::Stdio::null())
                .stdout(std::process::Stdio::null())
                .stderr(std::process::Stdio::null())
                .spawn()
                .map_err(err)?;
            let mut found = None;
            for _ in 0..100 {
                thread::sleep(Duration::from_millis(60));
                if let Ok(f) = connect() {
                    found = Some(f);
                    break;
                }
            }
            found.ok_or("无法连接本机 Skydive 服务，请检查安装或服务日志")?
        }
    };
    send(&mut file, &v)?;
    let r = line(&mut BufReader::new(file), 16 * 1024 * 1024)?;
    if let Some(e) = r["error"].as_str() {
        return Err(e.into());
    }
    r.get("value")
        .cloned()
        .ok_or_else(|| "没有收到任务结果".into())
}
