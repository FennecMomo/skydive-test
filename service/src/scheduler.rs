use crate::{Event, Reply, Res, Tx, dir, engine::Engine, err, ipc, queue::*};
use serde_json::{Value, json};
use std::{
    process::Child,
    sync::mpsc::{Receiver, RecvTimeoutError},
    time::{Duration, Instant},
};

struct Waiter {
    id: String,
    revision: Option<u64>,
    until: Instant,
    reply: Reply,
}
struct Receipt {
    id: String,
    token: String,
    reply: Reply,
    until: Instant,
}
struct Runtime {
    q: Queue,
    tx: Tx,
    engine: Option<Engine>,
    panel: Option<Child>,
    session: String,
    probe: String,
    expires: Value,
    expiry_ms: u64,
    auth_message: String,
    auth_message_at: Option<u64>,
    open_authorization: bool,
    needs_auth: bool,
    waiters: Vec<Waiter>,
    exit: bool,
    updating: bool,
    probes: Vec<Reply>,
    probe_until: Option<Instant>,
    receipt: Option<Receipt>,
    show_report: Option<(String, String)>,
}
impl Runtime {
    fn start(q: Queue, tx: Tx) -> Self {
        Self {
            q,
            tx,
            engine: None,
            panel: None,
            session: "closed".into(),
            probe: "unknown".into(),
            expires: Value::Null,
            expiry_ms: 0,
            auth_message: String::new(),
            auth_message_at: None,
            open_authorization: false,
            needs_auth: false,
            waiters: vec![],
            exit: false,
            updating: crate::update::locked(),
            probes: Vec::new(),
            probe_until: None,
            receipt: None,
            show_report: None,
        }
    }
    fn engine(&mut self, v: Value) -> Res<()> {
        if self.engine.is_none() {
            self.engine = Some(Engine::start(self.tx.clone())?)
        }
        self.engine.as_mut().unwrap().write(v)
    }
    fn auth(&mut self) -> Res<()> {
        self.open_authorization = true;
        self.open()
    }
    fn open(&mut self) -> Res<()> {
        if let Some(p) = &mut self.panel
            && p.try_wait().map_err(err)?.is_none()
        {
            crate::tray::raise(p.id());
            return Ok(());
        }
        self.panel = Some(
            ipc::child(&dir().join("SkydivePanel.exe"))
                .arg(ipc::name())
                .arg(std::process::id().to_string())
                .spawn()
                .map_err(err)?,
        );
        Ok(())
    }
    fn summary(&self) -> Value {
        json!({"service":"online","version":crate::update::version(),"pid":std::process::id(),"paused":self.q.cfg.paused,"fault":self.q.fault,
 "updating":self.updating,"update":crate::update::state(),
 "session":self.session,"authorizationRequired":self.needs_auth,"expires":self.expires,"skydive":self.probe,
 "remainingSeconds":self.expiry_ms.saturating_sub(now())/1000,"authorizationMessage":self.auth_message,
 "authorizationMessageAt":self.auth_message_at,
 "sendMode":self.q.cfg.send_mode,"showPet":self.q.cfg.show_pet,
 "waiting":self.q.jobs.iter().filter(|j|j.pending()).count(),"running":self.q.active().is_some(),"enginePid":self.engine.as_ref().map(|e|e.pid())})
    }
    fn panel(&self) -> Value {
        let mut response = self.summary();
        let mut jobs: Vec<_> = self.q.jobs.iter().collect();
        jobs.sort_by_key(|j| {
            if j.active() {
                (0, 0)
            } else if j.pending() {
                (1, j.rank)
            } else {
                (2, u64::MAX - j.ended.unwrap())
            }
        });
        let all: Vec<_> = jobs
            .iter()
            .take(600)
            .map(|j| {
                let mut v = self.q.view(j, false);
                v["source"] = json!(&j.owner[..j.owner.len().min(6)]);
                v
            })
            .collect();
        response["listedCount"] = json!(all.len());
        response["totalCount"] = json!(self.q.jobs.len());
        response["jobs"] = Value::Array(all);
        response["settings"] = json!(self.q.cfg);
        response["autoStart"] = json!(crate::tray::auto_start());
        if let Some(j) = self.q.active().filter(|j| j.accepting()) {
            response["reportTask"] = json!(j.id);
            if let Some((key, token)) = &self.show_report
                && *key == j.id
            {
                response["reportPage"] = json!(token);
            }
        }
        response
    }
    fn cancel(&mut self, id: &str) -> Res<Value> {
        let j = self.q.get(id)?;
        if !j.terminal() {
            if j.pending() {
                self.q.update(id, |j| {
                    j.finish("cancelled", "cancelled", json!({"sendAttempted":false}))
                })?;
            } else if !j.cancel {
                self.q.update(id, |j| {
                    j.cancel = true;
                    j.touch()
                })?;
                self.engine(json!({"cmd":"cancel","id":id}))?;
            }
        }
        Ok(self.q.view(self.q.get(id)?, false))
    }
    fn list(&self, owner: &str, args: &Value) -> Value {
        let offset = args["offset"].as_u64().unwrap_or(0) as usize;
        let limit = args["limit"].as_u64().unwrap_or(30).clamp(1, 100) as usize;
        let mut jobs: Vec<_> = self.q.jobs.iter().filter(|j| j.owner == owner).collect();
        jobs.sort_by_key(|j| std::cmp::Reverse(j.created));
        json!({"total":jobs.len(),"items":jobs.into_iter().skip(offset).take(limit).map(|j|self.q.view(j,false)).collect::<Vec<_>>()})
    }
    fn update_idle(&mut self) -> bool {
        self.q.active().is_none()
            && self.q.next().is_none()
            && self.session == "closed"
            && self.probes.is_empty()
            && self.receipt.is_none()
            && self
                .panel
                .as_mut()
                .is_none_or(|p| matches!(p.try_wait(), Ok(Some(_))))
    }
    fn rpc(&mut self, pid: u32, v: Value, reply: &Reply) -> Res<Option<Value>> {
        let op = v["op"].as_str().ok_or("无效命令")?;
        let args = &v["args"];
        let owner = v["owner"].as_str().unwrap_or_default();
        let key = args["taskId"].as_str().unwrap_or_default();
        let panel = self
            .panel
            .as_mut()
            .is_some_and(|p| p.id() == pid && matches!(p.try_wait(), Ok(None)));
        let local = pid == 0
            || panel
            || ipc::process(pid).is_some_and(|(p, _)| {
                p == dir().join("SkydiveService.exe")
                    || std::env::current_exe().as_ref().ok() == Some(&p)
            });
        if op.starts_with("skydive_") && op != "skydive_status" {
            if owner.len() != 64 || !owner.bytes().all(|c| c.is_ascii_hexdigit()) {
                return Err("缺少有效的会话凭据".into());
            }
            if op != "skydive_list" && op != "skydive_submit" && self.q.get(key)?.owner != owner {
                return Err("没有可访问的任务".into());
            }
        }
        if self.updating && !crate::update::locked() {
            self.updating = false;
        }
        if self.updating
            && !matches!(
                op,
                "skydive_status"
                    | "skydive_result"
                    | "skydive_task_status"
                    | "skydive_list"
                    | "skydive_wait"
                    | "update-stop"
                    | "update-commit"
            )
        {
            return Err("正在切换版本，本次未入队，请稍后再试。".into());
        }
        let response = match op {
            "update-prepare" if local && crate::update::locked() => {
                if !self.update_idle() {
                    return Ok(Some(json!({"busy":true,"pid":std::process::id()})));
                }
                if let Some(mut e) = self.engine.take() {
                    let _ = e.write(json!({"cmd":"exit"}));
                }
                self.updating = true;
                self.summary()
            }
            "update-commit" if local && self.updating && crate::update::locked() => {
                crate::update::reload(v["version"].as_str().ok_or("缺少版本")?)?;
                self.updating = false;
                self.summary()
            }
            "update-stop" if local && self.updating && crate::update::locked() => {
                self.exit = true;
                json!({"stopping":true})
            }
            "skydive_status" => {
                if args["refresh"] == true
                    && !self.updating
                    && self.q.active().is_none()
                    && self.session != "confirming"
                {
                    if self.probes.is_empty() {
                        self.engine(json!({"cmd":"probe"}))?;
                        self.probe_until = Some(Instant::now() + Duration::from_secs(5));
                    }
                    self.probes.push(reply.clone());
                    return Ok(None);
                }
                self.summary()
            }
            "skydive_submit" => {
                if self.q.fault.is_some() {
                    return Err("服务已暂停，请检查管理窗口".into());
                }
                self.q.submit(
                    owner.into(),
                    serde_json::from_value(args.clone()).map_err(err)?,
                )?
            }
            "skydive_list" => self.list(owner, args),
            "skydive_result" | "skydive_task_status" => {
                self.q.view(self.q.get(key)?, op == "skydive_result")
            }
            "skydive_wait" => {
                let j = self.q.get(key)?;
                let revision = args["revision"].as_u64();
                if !j.terminal() && revision.is_none_or(|r| r == j.revision) {
                    if self.waiters.len() >= 64 {
                        return Err("同时等待的连接过多，请改用状态查询".into());
                    }
                    self.waiters.push(Waiter {
                        id: key.into(),
                        revision,
                        until: Instant::now()
                            + Duration::from_secs(
                                args["timeoutSeconds"].as_u64().unwrap_or(30).clamp(1, 120),
                            ),
                        reply: reply.clone(),
                    });
                    return Ok(None);
                }
                self.q.view(j, true)
            }
            "skydive_cancel" => self.cancel(key)?,
            "open" if local => {
                self.open()?;
                self.summary()
            }
            "snapshot" if panel => {
                let mut v = self.panel();
                v["openAuthorization"] = json!(std::mem::take(&mut self.open_authorization));
                v
            }
            "grant" if panel => {
                if self.q.active().is_some()
                    || matches!(self.session.as_str(), "confirming" | "authorized" | "busy")
                {
                    return Err("请等当前操作结束后再授权。".into());
                }
                let minutes = args["minutes"]
                    .as_u64()
                    .filter(|m| (5..=480).contains(m))
                    .ok_or("授权时长应为 5–480 分钟")?;
                self.engine(json!({"cmd":"grant","minutes":minutes,"panelPid":pid}))?;
                self.session = "confirming".into();
                self.auth_message.clear();
                self.auth_message_at = None;
                self.panel()
            }
            "create" if panel => {
                if self.q.fault.is_some() {
                    return Err("服务异常，请先检查队列".into());
                }
                self.q.submit(
                    "local-panel".into(),
                    serde_json::from_value(args.clone()).map_err(err)?,
                )?
            }
            "details" if panel => self.q.view(self.q.get(key)?, true),
            "pause" | "resume" if local => {
                self.q.configure(|c| c.paused = op == "pause")?;
                if op == "resume" {
                    self.q.fault = None;
                }
                self.summary()
            }
            "authorize" if local => {
                self.auth()?;
                self.summary()
            }
            "end_session" if local => {
                if self.q.active().is_some() {
                    return Err("请先停止当前任务，再结束授权".into());
                }
                if self.engine.is_some() {
                    self.engine(json!({"cmd":"end"}))?;
                }
                self.summary()
            }
            "settings" if panel => {
                let mut settings: Settings =
                    serde_json::from_value(args["settings"].clone()).map_err(err)?;
                settings.paused = self.q.cfg.paused;
                settings.validate()?;
                if let Some(start) = args["autoStart"].as_bool()
                    && start != crate::tray::auto_start()
                {
                    crate::tray::set_auto_start(start)?
                }
                self.q.configure(|s| *s = settings)?;
                self.q.prune()?;
                self.summary()
            }
            "up" | "down" if panel => {
                self.q.shift(key, op == "up")?;
                self.summary()
            }
            "cancel" if panel => self.cancel(key)?,
            "submit_report" if panel => {
                let current = self
                    .q
                    .active()
                    .filter(|j| j.accepting() && j.id == key)
                    .ok_or("该任务已结束或当前没有待回传的任务。")?;
                if self.receipt.is_some() {
                    return Err("上一条回传正在确认，请勿重复提交。".into());
                }
                let body = args["text"].as_str().unwrap_or("").trim();
                let verdict = args["verdict"].as_str().unwrap_or("");
                if body.is_empty()
                    || body.contains('\0')
                    || body.encode_utf16().count() > 24000
                    || !matches!(verdict, "passed" | "failed" | "blocked")
                {
                    return Err("请填写有效的实际结果并选择结论。".into());
                }
                let token = id();
                let msg = json!({"cmd":"reply","id":current.id,"receipt":token,"text":body,"verdict":verdict});
                self.engine
                    .as_mut()
                    .ok_or("本次执行助手已断开")?
                    .write(msg)?;
                self.receipt = Some(Receipt {
                    id: key.into(),
                    token,
                    until: Instant::now() + Duration::from_secs(4),
                    reply: reply.clone(),
                });
                return Ok(None);
            }
            "exit" if local => {
                if self.q.active().is_some() {
                    return Err("有任务正在执行，请先取消或等它完成。".into());
                }
                self.exit = true;
                json!({"stopping":true})
            }
            _ => return Err("不支持此操作".into()),
        };
        Ok(Some(response))
    }
    fn notify(&mut self) {
        if self.receipt.as_ref().is_some_and(|r| {
            r.until <= Instant::now() || self.q.active().is_none_or(|j| j.id != r.id)
        }) && let Some(r) = self.receipt.take()
        {
            let _ = r
                .reply
                .send(Err("未收到本次回传确认，请先核对任务历史。".into()));
        }
        if self.probe_until.is_some_and(|d| d <= Instant::now()) {
            self.finish_probe("unavailable");
        }
        self.waiters.retain(|w| {
            let Ok(j) = self.q.get(&w.id) else {
                let _ = w.reply.send(Err("记录已过期".into()));
                return false;
            };
            let expired = Instant::now() >= w.until;
            let changed = j.terminal() || w.revision.is_some_and(|v| v != j.revision);
            if !expired && !changed {
                return true;
            }
            let mut v = self.q.view(j, true);
            v["waitTimedOut"] = json!(expired && !changed);
            let _ = w.reply.send(Ok(v));
            false
        })
    }
    fn finish_probe(&mut self, status: &str) {
        self.probe = status.into();
        self.probe_until = None;
        let snapshot = self.summary();
        for reply in self.probes.drain(..) {
            let _ = reply.send(Ok(snapshot.clone()));
        }
    }
    fn schedule(&mut self) -> Res<()> {
        if self.updating && !crate::update::locked() {
            self.updating = false;
        }
        if self.updating
            || self.q.active().is_some()
            || self.q.cfg.paused
            || self.q.fault.is_some()
            || self.exit
            || self.session == "confirming"
        {
            return Ok(());
        }
        while let Some(j) = self.q.next() {
            let key = j.id.clone();
            if self.needs_auth && self.session != "authorized" {
                if j.stage != "authorization" {
                    self.q
                        .update(&key, |j| j.phase("waiting", "authorization"))?;
                    if self.session == "closed" {
                        self.auth()?;
                    }
                }
                return Ok(());
            }
            if !j.target_valid() {
                self.q.update(&key,|j|j.finish("completed","target_changed",json!({"status":"target_changed","sendAttempted":false,"detail":"目标窗口已改变，未操作。"})))?;
                continue;
            }
            let command = j.command(&self.q.cfg);
            self.q.update(&key, |j| {
                j.started = Some(now());
                j.phase("running", "starting");
            })?;
            if let Err(e) = self.engine(command) {
                self.interrupt(&e)?;
                return Err(e);
            }
            break;
        }
        Ok(())
    }
    fn interrupt(&mut self, reason: &str) -> Res<()> {
        if let Some(key) = self.q.active().map(|j| j.id.clone()) {
            self.q.configure(|c| c.paused = true)?;
            self.q.update(&key, |j| {
                j.finish(
                    "error",
                    "interrupted",
                    json!({"detail":reason,"deliveryUnknown":true}),
                )
            })?;
        }
        Ok(())
    }
    fn on_engine(&mut self, message: Value) -> Res<()> {
        let kind = message["event"].as_str().unwrap_or("");
        if let Some(v) = message["session"].as_str() {
            self.session = v.into();
            self.expires = message["expires"].clone();
            self.expiry_ms = message["expiryMs"].as_u64().unwrap_or(0);
            self.auth_message = message["reason"].as_str().unwrap_or("").to_owned();
            self.auth_message_at = (!self.auth_message.is_empty()).then(now);
            if v == "authorized" {
                self.needs_auth = false
            }
        }
        if let Some(probe) = message["probe"].as_str() {
            if probe == "needs_authorization" {
                self.needs_auth = true;
            }
            self.finish_probe(probe);
        }
        let key = message["id"].as_str().unwrap_or("");
        if self.q.active().is_none_or(|j| j.id != key) {
            return Ok(());
        }
        if kind == "request_page" && self.q.get(key)?.accepting() {
            self.show_report = Some((key.to_owned(), id()));
            self.open()?;
        } else if kind == "receipt" {
            if self
                .receipt
                .as_ref()
                .is_some_and(|r| r.id == key && message["receipt"] == r.token)
                && let Some(r) = self.receipt.take()
            {
                let answer = if message["accepted"] == true {
                    self.q
                        .update(key, |j| j.phase("running", "report_received"))?;
                    Ok(json!({"received":true,"taskId":key}))
                } else {
                    Err("接收器已关闭或编号不匹配，未写入。".into())
                };
                let _ = r.reply.send(answer);
            }
        } else if kind == "phase" {
            let stage = match message["stage"].as_str().unwrap_or("observing") {
                "waiting" if message["progress"]["executionState"] == "running" => "operating",
                "waiting" => "observing",
                other => other,
            };
            if stage == "operating" {
                self.probe = "operating".into();
            }
            let status = if matches!(
                stage,
                "countdown"
                    | "asking"
                    | "user_idle"
                    | "focus_wait"
                    | "waiting_reconnect"
                    | "waiting_launch"
                    | "recovering"
                    | "notice"
                    | "navigating"
            ) {
                "waiting"
            } else {
                "running"
            };
            self.q.update(key, |j| {
                j.phase(status, stage);
                j.progress = message["progress"].clone()
            })?;
        } else if kind == "result" {
            let r = &message["result"];
            let code = r["status"].as_str().unwrap_or("error");
            self.probe = match (code, r["cleanup"].as_str()) {
                (_, Some("hidden")) => "hidden",
                (_, Some("idle_visible")) => "ready",
                (_, Some("quit")) => "not_running",
                (
                    "needs_authorization"
                    | "setup_required"
                    | "busy"
                    | "connection_error"
                    | "usage_limit",
                    _,
                ) => code,
                _ => "unknown",
            }
            .into();
            let cancelled = self.q.get(key)?.cancel;
            if code == "needs_authorization" && r["sendAttempted"] == false && !cancelled {
                self.needs_auth = true;
                self.q.update(key, |j| {
                    j.started = None;
                    j.phase("waiting", "authorization");
                })?;
                self.auth()?;
            } else {
                let status = match code {
                    "passed"
                    | "failed"
                    | "blocked"
                    | "unverified"
                    | "target_changed"
                    | "precondition_matched" => "completed",
                    "cancelled" => "cancelled",
                    _ => "error",
                };
                let unsafe_next = r["sendAttempted"] == true
                    && !matches!(
                        r["cleanup"].as_str(),
                        Some("hidden" | "quit" | "stopped" | "idle_visible")
                    );
                if unsafe_next
                    || matches!(
                        code,
                        "user_takeover" | "usage_limit" | "setup_required" | "busy"
                    )
                {
                    self.q.configure(|c| c.paused = true)?;
                }
                self.q.update(key, |j| j.finish(status, code, r.clone()))?;
            }
        }
        Ok(())
    }
}
pub fn run(mut q: Queue, tx: Tx, rx: Receiver<Event>) -> Res<()> {
    if !dir().join("SkydiveTest.exe").is_file() {
        q.fault = Some("缺少桌面执行助手".into());
    }
    let mut s = Runtime::start(q, tx);
    let mut updates = crate::update::Timer::new();
    let mut cleanup = Instant::now() + Duration::from_secs(3600);
    loop {
        if let Err(e) = s.schedule() {
            s.q.fault = Some(e)
        }
        s.notify();
        if Instant::now() >= updates.next {
            updates.poll(s.update_idle());
        }
        let deadline = s
            .waiters
            .iter()
            .map(|w| w.until)
            .min()
            .unwrap_or(cleanup)
            .min(cleanup);
        let deadline = deadline
            .min(s.probe_until.unwrap_or(cleanup))
            .min(updates.next);
        let deadline = deadline.min(s.receipt.as_ref().map_or(cleanup, |r| r.until));
        match rx.recv_timeout(deadline.saturating_duration_since(Instant::now())) {
            Ok(Event::Rpc { pid, v, reply }) => {
                let res = s.rpc(pid, v, &reply);
                match res {
                    Ok(None) => {}
                    Ok(Some(r)) => {
                        let _ = reply.send(Ok(r));
                    }
                    Err(e) => {
                        let _ = reply.send(Err(e));
                    }
                }
                if s.exit {
                    if let Some(engine) = &mut s.engine {
                        let _ = engine.write(json!({"cmd":"exit"}));
                    }
                    return Ok(());
                }
            }
            Ok(Event::Engine { pid, message })
                if s.engine.as_ref().is_some_and(|e| e.pid() == pid) =>
            {
                if let Err(e) = s.on_engine(message) {
                    s.q.fault = Some(e)
                }
            }
            Ok(Event::Lost(pid)) if s.engine.as_ref().is_some_and(|e| e.pid() == pid) => {
                s.engine = None;
                let interrupted = s.q.active().is_some();
                // An ordinary idle exit after revoke must preserve the original explanation.
                if matches!(s.session.as_str(), "authorized" | "busy" | "confirming") {
                    s.auth_message = format!("桌面执行器（进程 {pid}）意外断开，授权已失效。");
                    s.auth_message_at = Some(now());
                }
                s.session = "closed".into();
                s.expires = Value::Null;
                s.expiry_ms = 0;
                if interrupted || !s.probes.is_empty() {
                    s.finish_probe("unavailable");
                }
                if let Err(e) = s.interrupt("执行助手已断开，请核对原任务。") {
                    s.q.fault = Some(e)
                }
            }
            Err(RecvTimeoutError::Disconnected) => return Ok(()),
            _ => {}
        }
        if Instant::now() >= cleanup {
            if let Err(e) = s.q.prune() {
                s.q.fault = Some(e)
            }
            cleanup = Instant::now() + Duration::from_secs(3600);
        }
    }
}
