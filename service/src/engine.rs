use crate::{Event, Res, Tx, dir, err, ipc};
use serde_json::Value;
use std::{
    io::{BufRead, BufReader},
    process::{Child, ChildStdin, Stdio},
    thread,
};

pub struct Engine {
    process: Child,
    input: ChildStdin,
}
impl Engine {
    pub fn start(tx: Tx) -> Res<Self> {
        let mut process = ipc::child(&dir().join("SkydiveTest.exe"))
            .arg("--service-engine")
            .arg(std::process::id().to_string())
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()
            .map_err(err)?;
        let input = process.stdin.take().unwrap();
        let output = process.stdout.take().unwrap();
        let pid = process.id();
        thread::spawn(move || {
            for line in BufReader::new(output).lines().map_while(Result::ok) {
                let Ok(message) = serde_json::from_str(&line) else {
                    break;
                };
                if tx.send(Event::Engine { pid, message }).is_err() {
                    break;
                }
            }
            let _ = tx.send(Event::Lost(pid));
        });
        Ok(Self { process, input })
    }
    pub fn pid(&self) -> u32 {
        self.process.id()
    }
    pub fn write(&mut self, v: Value) -> Res<()> {
        ipc::send(&mut self.input, &v)
    }
}
