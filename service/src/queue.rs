use crate::{Res, err, ipc, store::Store};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sha2::{Digest, Sha256};
use std::{
    path::Path,
    time::{SystemTime, UNIX_EPOCH},
};
use uuid::Uuid;

pub fn now() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_millis() as u64
}
pub fn digest(x: &str) -> String {
    format!("{:x}", Sha256::digest(x.as_bytes()))
}
pub fn id() -> String {
    Uuid::new_v4().simple().to_string()
}
#[derive(Clone, Serialize, Deserialize, Debug, PartialEq)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Settings {
    #[serde(default = "legacy_mode")]
    pub send_mode: String,
    #[serde(default = "idle_default")]
    pub idle_seconds: u32,
    pub countdown: u32,
    pub timeout: u32,
    pub reconnect: u32,
    pub retries: u32,
    pub continues: u32,
    pub minutes: u32,
    pub retention: u32,
    pub reply_mode: String,
    pub paused: bool,
}
fn legacy_mode() -> String {
    "Countdown".into()
}
fn idle_default() -> u32 {
    6
}
impl Default for Settings {
    fn default() -> Self {
        Self {
            send_mode: "Ask".into(),
            idle_seconds: idle_default(),
            countdown: 6,
            timeout: 600,
            reconnect: 60,
            retries: 2,
            continues: 2,
            minutes: 240,
            retention: 7,
            reply_mode: "Auto".into(),
            paused: false,
        }
    }
}
impl Settings {
    pub fn validate(&self) -> Res<()> {
        for (name, value, min, max) in [
            ("投送倒计时秒数", self.countdown, 1, 120),
            ("鼠标空闲秒数", self.idle_seconds, 1, 600),
            ("任务超时", self.timeout, 1, 86400),
            ("重连等待", self.reconnect, 1, 600),
            ("连接重试上限", self.retries, 0, 5),
            ("额度提醒继续上限", self.continues, 0, 5),
            ("下次授权时长", self.minutes, 5, 480),
            ("历史保留天数", self.retention, 1, 90),
        ] {
            if !(min..=max).contains(&value) {
                return Err(format!("{name}需设置为 {min} 至 {max} 之间的整数。"));
            }
        }
        if !matches!(self.send_mode.as_str(), "Ask" | "Countdown" | "Idle") {
            return Err("请选择有效的投送方式。".into());
        }
        if !matches!(
            self.reply_mode.as_str(),
            "Service" | "Window" | "Title" | "Auto"
        ) {
            return Err("请选择有效的回传方式。".into());
        }
        Ok(())
    }
}
#[derive(Default, Clone, Serialize, Deserialize, Debug, PartialEq)]
#[serde(rename_all = "camelCase", deny_unknown_fields, default)]
pub struct Input {
    pub task: String,
    pub request_id: String,
    pub project: String,
    pub target_window: String,
    pub target_pid: u32,
    pub expected_text: String,
    pub control_name: String,
    pub control_state: String,
    pub log_path: String,
    pub log_contains: String,
    pub timeout_seconds: Option<u32>,
    pub reply_mode: String,
    pub format: String,
}
impl Input {
    fn validate(&self) -> Res<()> {
        if self.task.trim().is_empty()
            || self.task.encode_utf16().count() > 14500
            || self.task.contains('\0')
        {
            return Err("请提供 1–14500 字的测试指令".into());
        }
        if self.request_id.len() > 128
            || self.project.chars().count() > 100
            || self.target_window.len() > 1500
            || self.target_pid > i32::MAX as u32
            || self
                .timeout_seconds
                .is_some_and(|v| !(1..=86400).contains(&v))
        {
            return Err("任务参数超出范围".into());
        }
        if !matches!(self.format.as_str(), "" | "Text" | "Json")
            || !matches!(
                self.reply_mode.as_str(),
                "" | "Service" | "Window" | "Title" | "Auto"
            )
            || self.format == "Json" && matches!(self.reply_mode.as_str(), "Service" | "Window")
        {
            return Err("JSON 需要标题回传".into());
        }
        if self.control_name.is_empty() != self.control_state.is_empty()
            || !matches!(
                self.control_state.as_str(),
                "" | "enabled"
                    | "disabled"
                    | "checked"
                    | "unchecked"
                    | "selected"
                    | "unselected"
                    | "expanded"
                    | "collapsed"
                    | "readonly"
                    | "editable"
            )
        {
            return Err("控件名称和状态必须配套".into());
        }
        if self.target_window.is_empty()
            && (self.target_pid != 0
                || !self.expected_text.is_empty()
                || !self.control_name.is_empty())
        {
            return Err("请填写完整的目标窗口标题".into());
        }
        if self.log_path.is_empty() != self.log_contains.is_empty()
            || !self.log_path.is_empty()
                && (!Path::new(&self.log_path).is_absolute()
                    || self.log_path.starts_with(r"\\")
                    || self.log_path.starts_with("//"))
        {
            return Err("请配套指定本机日志绝对路径和新增标记".into());
        }
        Ok(())
    }
}
#[derive(Clone, Serialize, Deserialize, PartialEq, Debug)]
#[serde(rename_all = "camelCase")]
pub struct Job {
    pub id: String,
    pub owner: String,
    pub input: Input,
    pub target: Option<Target>,
    pub rank: u64,
    pub created: u64,
    pub started: Option<u64>,
    pub ended: Option<u64>,
    pub updated: u64,
    pub revision: u64,
    pub status: String,
    pub stage: String,
    pub report: Value,
    pub cancel: bool,
    pub progress: Value,
}
#[derive(Clone, Serialize, Deserialize, PartialEq, Debug)]
pub struct Target {
    pub pid: u32,
    pub birth: u64,
    pub hwnd: i64,
}
impl Target {
    pub fn find(name: &str, pid: u32) -> Res<Self> {
        use windows_sys::Win32::{Foundation::HWND, UI::WindowsAndMessaging::*};
        struct Find<'a> {
            name: &'a str,
            pid: u32,
            found: Vec<(i64, u32)>,
        }
        unsafe extern "system" fn visit(h: HWND, p: isize) -> i32 {
            unsafe {
                let f = &mut *(p as *mut Find);
                if IsWindowVisible(h) == 0 || IsIconic(h) != 0 {
                    return 1;
                }
                let mut pid = 0;
                GetWindowThreadProcessId(h, &mut pid);
                if f.pid != 0 && f.pid != pid {
                    return 1;
                }
                let mut buf = [0u16; 1024];
                let n = GetWindowTextW(h, buf.as_mut_ptr(), 1024);
                if n > 0 && String::from_utf16_lossy(&buf[..n as usize]) == f.name {
                    f.found.push((h as i64, pid));
                }
                (f.found.len() < 2) as i32
            }
        }
        let mut f = Find {
            name,
            pid,
            found: vec![],
        };
        unsafe {
            EnumWindows(Some(visit), &mut f as *mut _ as isize);
        }
        let [(hwnd, pid)] = f.found[..] else {
            return Err("未找到唯一且可见的目标窗口".into());
        };
        let (_, birth) = ipc::process(pid).ok_or("不能核对目标进程")?;
        Ok(Self { pid, birth, hwnd })
    }
}
impl Job {
    pub fn touch(&mut self) {
        self.updated = now();
        self.revision += 1
    }
    pub fn phase(&mut self, status: &str, stage: &str) {
        self.status = status.into();
        self.stage = stage.into();
        self.touch()
    }
    pub fn finish(&mut self, status: &str, stage: &str, report: Value) {
        self.phase(status, stage);
        self.ended = Some(self.updated);
        self.report = report;
    }
    pub fn terminal(&self) -> bool {
        self.ended.is_some()
    }
    pub fn pending(&self) -> bool {
        self.started.is_none() && !self.terminal()
    }
    pub fn active(&self) -> bool {
        self.started.is_some() && !self.terminal()
    }
    pub fn accepting(&self) -> bool {
        self.active()
            && !self.cancel
            && self.progress["replyMode"] == "Service"
            && self.progress["sendAttempted"] == true
            && !matches!(
                self.stage.as_str(),
                "finishing" | "verifying" | "report_received"
            )
    }
    pub fn target_valid(&self) -> bool {
        self.target.as_ref().is_none_or(|t| {
            Target::find(&self.input.target_window, self.input.target_pid).as_ref() == Ok(t)
        })
    }
    pub fn command(&self, cfg: &Settings) -> Value {
        let i = &self.input;
        let mode = if i.format == "Json" {
            "Title"
        } else if i.reply_mode.is_empty() {
            &cfg.reply_mode
        } else {
            &i.reply_mode
        };
        let mode = if mode == "Window" { "Service" } else { mode };
        let mut evidence = json!({"targetPid":self.target.as_ref().map_or(0,|t|t.pid)});
        for (k, v) in [
            ("window", &i.target_window),
            ("expectedText", &i.expected_text),
            ("control", &i.control_name),
            ("state", &i.control_state),
            ("logPath", &i.log_path),
            ("logContains", &i.log_contains),
        ] {
            if !v.is_empty() {
                evidence[k] = json!(v)
            }
        }
        if let Some(t) = &self.target {
            evidence["boundHandle"] = json!(t.hwnd);
            evidence["boundBirth"] = json!(t.birth);
        }
        json!({"cmd":"run","id":self.id,"request":{
            "task":i.task,"evidence":evidence,"timeout":i.timeout_seconds.unwrap_or(cfg.timeout),
            "retries":cfg.retries,"continues":cfg.continues,"reconnect":cfg.reconnect,
            "sendMode":cfg.send_mode,"idleSeconds":cfg.idle_seconds,"countdown":cfg.countdown,
            "replyMode":mode,"json":i.format=="Json"
        }})
    }
}
pub struct Queue {
    db: Store,
    pub jobs: Vec<Job>,
    pub cfg: Settings,
    pub fault: Option<String>,
}
impl Queue {
    pub fn load(path: &Path) -> Res<Self> {
        // Earlier releases only wrote a settings row after an explicit change.
        let existing = path.metadata().is_ok_and(|meta| meta.len() > 0);
        let db = Store::open(path)?;
        let mut jobs: Vec<Job> = vec![];
        let mut settings = None;
        for data in db.read()? {
            let item: Value = serde_json::from_slice(&data).map_err(err)?;
            if item.get("id").is_some() {
                jobs.push(serde_json::from_value(item).map_err(err)?)
            } else {
                settings = Some(serde_json::from_value(item).map_err(err)?)
            }
        }
        let cfg: Settings = match settings {
            Some(cfg) => cfg,
            None => {
                let mut cfg = Settings::default();
                if existing {
                    cfg.send_mode = legacy_mode();
                }
                db.write("settings", Some(&serde_json::to_vec(&cfg).map_err(err)?))?;
                cfg
            }
        };
        cfg.validate()?;
        let mut q = Self {
            db,
            jobs,
            cfg,
            fault: None,
        };
        // A crash can happen between the actual UI action and its receipt. Never replay it.
        let uncertain: Vec<_> = q
            .jobs
            .iter()
            .filter(|j| j.active())
            .map(|j| j.id.clone())
            .collect();
        for id in uncertain {
            q.update(&id,|j|j.finish("error","interrupted",json!({"detail":"服务重启，任务可能已执行。请先核对原窗口和记录，不会自动重发。"})))?;
            q.configure(|c| c.paused = true)?;
        }
        q.prune()?;
        Ok(q)
    }
    pub fn prune(&mut self) -> Res<()> {
        let cutoff = now().saturating_sub(self.cfg.retention as u64 * 86400000);
        let old = |j: &Job| j.ended.is_some_and(|t| t < cutoff);
        self.db.atomic(|| {
            for j in self.jobs.iter().filter(|j| old(j)) {
                self.db.write(&j.id, None)?
            }
            Ok(())
        })?;
        self.jobs.retain(|j| !old(j));
        Ok(())
    }
    pub fn get(&self, key: &str) -> Res<&Job> {
        self.jobs
            .iter()
            .find(|j| j.id == key)
            .ok_or_else(|| "没有可访问的任务".into())
    }
    pub fn active(&self) -> Option<&Job> {
        self.jobs.iter().find(|j| j.active())
    }
    pub fn next(&self) -> Option<&Job> {
        self.jobs
            .iter()
            .filter(|j| j.pending())
            .min_by_key(|j| j.rank)
    }
    pub fn update(&mut self, key: &str, f: impl FnOnce(&mut Job)) -> Res<()> {
        let j = self
            .jobs
            .iter_mut()
            .find(|j| j.id == key)
            .ok_or("没有可访问的任务")?;
        let mut updated = j.clone();
        f(&mut updated);
        if *j != updated {
            self.db
                .write(key, Some(&serde_json::to_vec(&updated).map_err(err)?))?;
            *j = updated;
        }
        Ok(())
    }
    pub fn configure(&mut self, f: impl FnOnce(&mut Settings)) -> Res<()> {
        let mut c = self.cfg.clone();
        f(&mut c);
        c.validate()?;
        self.db
            .write("settings", Some(&serde_json::to_vec(&c).map_err(err)?))?;
        self.cfg = c;
        Ok(())
    }
    pub fn submit(&mut self, owner: String, i: Input) -> Res<Value> {
        i.validate()?;
        if !i.request_id.is_empty()
            && let Some(j) = self
                .jobs
                .iter()
                .find(|j| j.owner == owner && j.input.request_id == i.request_id)
        {
            if j.input != i {
                return Err("该 requestId 已用于不同的任务".into());
            }
            let mut v = self.view(j, false);
            v["duplicate"] = json!(true);
            return Ok(v);
        }
        if self.jobs.iter().filter(|j| !j.terminal()).count() >= 256 {
            return Err("队列已满".into());
        }
        let target = if i.target_window.is_empty() {
            None
        } else {
            Some(Target::find(&i.target_window, i.target_pid)?)
        };
        let created = now();
        let rank = self.jobs.iter().map(|j| j.rank).max().unwrap_or(0) + 1;
        let j = Job {
            id: id(),
            owner,
            input: i,
            target,
            rank,
            created,
            updated: created,
            started: None,
            ended: None,
            revision: 1,
            status: "waiting".into(),
            stage: "queued".into(),
            cancel: false,
            report: Value::Null,
            progress: Value::Null,
        };
        self.db
            .write(&j.id, Some(&serde_json::to_vec(&j).map_err(err)?))?;
        let v = self.view(&j, false);
        self.jobs.push(j);
        Ok(v)
    }
    pub fn shift(&mut self, key: &str, up: bool) -> Res<()> {
        let mut a = self.get(key)?.clone();
        if !a.pending() {
            return Err("只能调整等待中的任务".into());
        }
        let mut b = self
            .jobs
            .iter()
            .filter(|j| j.pending() && if up { j.rank < a.rank } else { j.rank > a.rank })
            .min_by_key(|j| a.rank.abs_diff(j.rank))
            .ok_or("已到队列边界")?
            .clone();
        std::mem::swap(&mut a.rank, &mut b.rank);
        a.touch();
        b.touch();
        self.db.atomic(|| {
            for j in [&a, &b] {
                self.db
                    .write(&j.id, Some(&serde_json::to_vec(j).map_err(err)?))?
            }
            Ok(())
        })?;
        for j in [a, b] {
            let slot = self.jobs.iter_mut().find(|v| v.id == j.id).unwrap();
            *slot = j;
        }
        Ok(())
    }
    pub fn view(&self, j: &Job, full: bool) -> Value {
        let pos = if j.pending() {
            Some(
                1 + self
                    .jobs
                    .iter()
                    .filter(|k| k.pending() && k.rank < j.rank)
                    .count(),
            )
        } else {
            None
        };
        let mut v = json!({"taskId":j.id,"requestId":j.input.request_id,"project":j.input.project,"task":if full{j.input.task.clone()}else{j.input.task.chars().take(150).collect()},
 "status":j.status,"stage":j.stage,"queuePosition":pos,"tasksAhead":pos.map(|x|x-1+usize::from(self.active().is_some())),
 "createdAt":j.created,"startedAt":j.started,"updatedAt":j.updated,"finishedAt":j.ended,"revision":j.revision,"cancelRequested":j.cancel,
 "targetWindow":j.input.target_window,"progress":j.progress,"verdict":j.report["verdict"],"verified":j.report["verified"]});
        // Progress is a live snapshot, not a second, potentially stale verdict.
        if j.terminal() {
            v["progress"] = Value::Null;
        }
        if full {
            v["result"] = j.report.clone();
            // The standalone PS response has session metadata that the service
            // engine does not populate. Only skydive_status owns authorization.
            if let Some(result) = v["result"].as_object_mut() {
                for key in ["session", "sessionPid", "helperPid", "expires"] {
                    result.remove(key);
                }
                if let Some(native) = result.remove("taskId") {
                    result.insert("skydiveTaskId".into(), native);
                }
            }
        }
        v
    }
}
