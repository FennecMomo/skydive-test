use crate::{Event, Res, Tx, dir, ipc::wide};
use serde_json::json;
use std::{
    ptr::{null, null_mut},
    sync::{OnceLock, mpsc},
    time::Duration,
};
use windows_sys::Win32::{
    Foundation::*,
    System::{LibraryLoader::GetModuleHandleW, Registry::*},
    UI::{Shell::*, WindowsAndMessaging::*},
};

const RUN: &str = r"Software\Microsoft\Windows\CurrentVersion\Run";
const NAME: &str = "SkydiveService";
pub fn auto_start() -> bool {
    unsafe {
        let mut size = 0;
        RegGetValueW(
            HKEY_CURRENT_USER,
            wide(RUN).as_ptr(),
            wide(NAME).as_ptr(),
            RRF_RT_REG_SZ,
            null_mut(),
            null_mut(),
            &mut size,
        ) == 0
    }
}
pub fn set_auto_start(enable: bool) -> Res<()> {
    let rc = unsafe {
        if enable {
            let command = wide(&format!(
                "\"{}\" --background",
                std::env::current_exe().map_err(crate::err)?.display()
            ));
            RegSetKeyValueW(
                HKEY_CURRENT_USER,
                wide(RUN).as_ptr(),
                wide(NAME).as_ptr(),
                REG_SZ,
                command.as_ptr().cast(),
                (command.len() * 2) as u32,
            )
        } else {
            RegDeleteKeyValueW(HKEY_CURRENT_USER, wide(RUN).as_ptr(), wide(NAME).as_ptr())
        }
    };
    if rc == 0 {
        Ok(())
    } else {
        Err(format!("登录启动设置失败 ({rc})"))
    }
}
pub fn raise(pid: u32) {
    unsafe extern "system" fn show(h: HWND, p: isize) -> i32 {
        let mut id = 0;
        unsafe {
            GetWindowThreadProcessId(h, &mut id);
            if id == p as u32 && IsWindowVisible(h) != 0 && GetWindowTextLengthW(h) > 0 {
                if IsIconic(h) != 0 {
                    ShowWindowAsync(h, SW_RESTORE);
                }
                SetForegroundWindow(h);
                return 0;
            }
        }
        1
    }
    unsafe {
        EnumWindows(Some(show), pid as isize);
    }
}
static SENDER: OnceLock<Tx> = OnceLock::new();
static CREATED: OnceLock<u32> = OnceLock::new();
const MSG_TRAY: u32 = WM_APP + 7;
const MSG_END: u32 = WM_APP + 8;
const MSG_REFRESH: u32 = WM_APP + 9;
static HWND_ID: OnceLock<usize> = OnceLock::new();
fn request(op: &str) -> Res<serde_json::Value> {
    let (reply, rx) = mpsc::channel();
    SENDER
        .get()
        .ok_or("服务未启动")?
        .send(Event::Rpc {
            pid: 0,
            v: json!({"op":op}),
            reply,
        })
        .map_err(crate::err)?;
    rx.recv_timeout(Duration::from_secs(3))
        .map_err(crate::err)?
}
fn icon(h: HWND, add: bool) {
    unsafe {
        let mut data = NOTIFYICONDATAW {
            cbSize: size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: h,
            uID: 1,
            uFlags: NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage: MSG_TRAY,
            ..Default::default()
        };
        if add {
            let path = wide(&dir().join("Skydive.ico").to_string_lossy());
            data.hIcon = LoadImageW(
                null_mut(),
                path.as_ptr(),
                IMAGE_ICON,
                32,
                32,
                LR_LOADFROMFILE,
            );
            let own = !data.hIcon.is_null();
            if !own {
                data.hIcon = LoadIconW(null_mut(), IDI_APPLICATION)
            }
            let tip = wide(&format!(
                "Skydive Service v{} · 任务调度",
                crate::update::version()
            ));
            data.szTip[..tip.len()].copy_from_slice(&tip);
            Shell_NotifyIconW(NIM_ADD, &data);
            if own {
                DestroyIcon(data.hIcon);
            }
        } else {
            Shell_NotifyIconW(NIM_DELETE, &data);
        }
    }
}
unsafe extern "system" fn procedure(h: HWND, m: u32, w: usize, l: isize) -> isize {
    unsafe {
        if m == MSG_REFRESH {
            icon(h, false);
            icon(h, true);
            return 0;
        }
        if CREATED.get() == Some(&m) {
            icon(h, true);
            return 0;
        }
        if m == MSG_END {
            DestroyWindow(h);
            return 0;
        }
        if m == WM_DESTROY {
            icon(h, false);
            PostQuitMessage(0);
            return 0;
        }
        if m == MSG_TRAY {
            let mut op = "";
            if l as u32 == WM_LBUTTONUP {
                op = "open"
            }
            if l as u32 == WM_RBUTTONUP {
                let status = request("skydive_status").unwrap_or_default();
                let paused = status["paused"] == true;
                let auth = match status["remainingSeconds"].as_u64().unwrap_or(0) {
                    0 if status["session"] == "confirming" => "等待 Windows 确认".into(),
                    0 => "测试授权".into(),
                    s @ 1..60 => format!("管理授权 · 剩余 {s} 秒"),
                    s => format!(
                        "管理授权 · 剩余 {} 小时 {:02} 分",
                        s / 3600,
                        (s % 3600) / 60
                    ),
                };
                let menu = CreatePopupMenu();
                let title = format!("Skydive Service v{}", crate::update::version());
                for (idx, label) in [
                    title.as_str(),
                    if paused {
                        "恢复调度"
                    } else {
                        "暂停调度"
                    },
                    &auth,
                    "退出服务",
                ]
                .iter()
                .enumerate()
                {
                    AppendMenuW(menu, MF_STRING, idx + 1, wide(label).as_ptr());
                }
                let mut pos = POINT::default();
                GetCursorPos(&mut pos);
                SetForegroundWindow(h);
                let chosen = TrackPopupMenu(
                    menu,
                    TPM_RETURNCMD | TPM_RIGHTBUTTON,
                    pos.x,
                    pos.y,
                    0,
                    h,
                    null(),
                );
                DestroyMenu(menu);
                op = match chosen {
                    1 => "open",
                    2 if paused => "resume",
                    2 => "pause",
                    3 => "authorize",
                    4 => "exit",
                    _ => "",
                };
            }
            if !op.is_empty()
                && let Err(e) = request(op)
            {
                MessageBoxW(
                    h,
                    wide(&e).as_ptr(),
                    wide(NAME).as_ptr(),
                    MB_OK | MB_ICONWARNING,
                );
            }
            return 0;
        }
        DefWindowProcW(h, m, w, l)
    }
}
pub fn refresh() {
    if let Some(&h) = HWND_ID.get() {
        unsafe {
            PostMessageW(h as HWND, MSG_REFRESH, 0, 0);
        }
    }
}
pub fn stop() {
    if let Some(&h) = HWND_ID.get() {
        unsafe {
            PostMessageW(h as HWND, MSG_END, 0, 0);
        }
    }
}
pub fn run(tx: Tx) {
    unsafe {
        let _ = SENDER.set(tx);
        let _ = CREATED.set(RegisterWindowMessageW(wide("TaskbarCreated").as_ptr()));
        let class = wide("SkydiveService.Tray");
        let inst = GetModuleHandleW(null());
        let wc = WNDCLASSW {
            hInstance: inst,
            lpszClassName: class.as_ptr(),
            lpfnWndProc: Some(procedure),
            ..Default::default()
        };
        RegisterClassW(&wc);
        let h = CreateWindowExW(
            0,
            class.as_ptr(),
            null(),
            0,
            0,
            0,
            0,
            0,
            null_mut(),
            null_mut(),
            inst,
            null(),
        );
        if h.is_null() {
            return;
        }
        let _ = HWND_ID.set(h as usize);
        icon(h, true);
        let mut msg = MSG::default();
        while GetMessageW(&mut msg, null_mut(), 0, 0) > 0 {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
}
