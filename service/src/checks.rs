use crate::{queue::*, store::Store};
use serde_json::json;
fn sample(n: &str) -> Input {
    Input {
        task: format!("步骤 {n}"),
        request_id: n.into(),
        ..Input::default()
    }
}
fn in_dir(test: impl FnOnce(&std::path::Path)) {
    let path = std::env::temp_dir().join(format!("SkyTest-{}.sqlite3", id()));
    test(&path);
    std::fs::remove_file(path).unwrap()
}
#[test]
fn sending_preferences_round_trip_and_upgrade() {
    in_dir(|path| {
        let q = Queue::load(path).unwrap();
        assert_eq!(q.cfg.send_mode, "Ask");
        drop(q);
        let mut q = Queue::load(path).unwrap();
        assert_eq!(q.cfg.send_mode, "Ask");
        q.submit("a".into(), sample("gate")).unwrap();
        for (mode, seconds) in [("Countdown", 1), ("Ask", 6), ("Idle", 600)] {
            q.configure(|s| {
                s.send_mode = mode.into();
                s.show_pet = false;
                s.idle_seconds = seconds;
            })
            .unwrap();
            let cmd = q.next().unwrap().command(&q.cfg);
            assert_eq!(cmd["request"]["sendMode"], mode);
            assert_eq!(cmd["request"]["showPet"], false);
            assert_eq!(cmd["request"]["idleSeconds"], seconds);
        }
        assert!(q.configure(|c| c.idle_seconds = 0).is_err());
        assert!(q.configure(|c| c.idle_seconds = 601).is_err());
        assert!(q.configure(|c| c.send_mode = "Skip".into()).is_err());
        drop(q);
        let q = Queue::load(path).unwrap();
        assert_eq!(q.cfg.send_mode, "Idle");
        assert_eq!(q.cfg.idle_seconds, 600);
    });
    for saved in [true, false] {
        in_dir(|path| {
            let db = Store::open(path).unwrap();
            if saved {
                let mut old = json!(Settings::default());
                old.as_object_mut().unwrap().remove("sendMode");
                old.as_object_mut().unwrap().remove("showPet");
                old.as_object_mut().unwrap().remove("idleSeconds");
                old["countdown"] = json!(12);
                db.write("settings", Some(&serde_json::to_vec(&old).unwrap()))
                    .unwrap();
            }
            drop(db);
            let q = Queue::load(path).unwrap();
            assert_eq!(q.cfg.send_mode, "Ask");
            assert!(q.cfg.show_pet);
            assert_eq!(q.cfg.countdown, if saved { 12 } else { 6 });
            assert_eq!(q.cfg.idle_seconds, 6);
        });
    }
}
#[test]
fn restart_does_not_resend() {
    in_dir(|path| {
        let mut q = Queue::load(path).unwrap();
        let key = q.submit("a".into(), sample("x")).unwrap()["taskId"]
            .as_str()
            .unwrap()
            .to_string();
        q.update(&key, |j| {
            j.started = Some(now());
            j.phase("running", "submitted");
        })
        .unwrap();
        q.submit("b".into(), sample("y")).unwrap();
        drop(q);
        let q = Queue::load(path).unwrap();
        assert!(q.cfg.paused);
        assert_eq!(q.next().unwrap().owner, "b");
        assert_eq!(q.get(&key).unwrap().stage, "interrupted");
        assert!(q.active().is_none());
    });
}
#[test]
fn reorder_persists_and_expiration_skips_queue() {
    in_dir(|path| {
        let mut q = Queue::load(path).unwrap();
        q.submit("a".into(), sample("1")).unwrap();
        let key = q.submit("b".into(), sample("2")).unwrap()["taskId"]
            .as_str()
            .unwrap()
            .to_string();
        q.shift(&key, true).unwrap();
        drop(q);
        let mut q = Queue::load(path).unwrap();
        assert_eq!(q.next().unwrap().owner, "b");
        q.update(&key, |j| {
            j.finish("cancelled", "cancelled", json!({}));
            j.ended = Some(1);
        })
        .unwrap();
        q.prune().unwrap();
        assert_eq!(q.jobs.len(), 1);
        assert_eq!(q.next().unwrap().owner, "a");
    });
}
#[test]
fn route_only_the_current_service_report() {
    in_dir(|path| {
        let mut q = Queue::load(path).unwrap();
        q.configure(|s| s.countdown = 120).unwrap();
        assert!(q.configure(|s| s.countdown = 121).is_err());
        for mode in ["Window", "Service"] {
            let input = Input {
                reply_mode: mode.into(),
                ..sample(mode)
            };
            let id = q.submit(mode.into(), input).unwrap()["taskId"]
                .as_str()
                .unwrap()
                .to_owned();
            let j = q.get(&id).unwrap();
            assert!(!j.accepting());
            let cmd = j.command(&q.cfg);
            assert_eq!(cmd["request"]["replyMode"], "Service");
            assert_eq!(cmd["request"]["countdown"], 120);
            q.update(&id, |j| {
                j.started = Some(now());
                j.phase("running", "submitted");
                j.progress = json!({"sendAttempted":true,"replyMode":"Service"});
            })
            .unwrap();
            assert!(q.active().unwrap().accepting());
            q.update(&id, |j| j.phase("running", "report_received"))
                .unwrap();
            assert!(!q.get(&id).unwrap().accepting());
            q.update(&id, |j| {
                j.finish("completed", "passed", json!({"reportSource":"service"}))
            })
            .unwrap();
            assert!(!q.get(&id).unwrap().accepting());
        }
        q.configure(|s| s.countdown = 1).unwrap();
        assert_eq!(q.cfg.countdown, 1);
    });
}
#[test]
fn transactional_rollback() {
    in_dir(|path| {
        let store = Store::open(path).unwrap();
        let op = store.atomic(|| {
            store.write("a", Some(b"test"))?;
            Err("test".into())
        });
        assert!(op.is_err());
        assert!(store.read().unwrap().is_empty());
    });
}
#[test]
fn validate_before_queuing() {
    in_dir(|path| {
        let mut q = Queue::load(path).unwrap();
        for bad in [
            Input::default(),
            Input {
                control_state: "enabled".into(),
                ..sample("1")
            },
            Input {
                log_path: "relative.log".into(),
                log_contains: "x".into(),
                ..sample("2")
            },
            Input {
                reply_mode: "Window".into(),
                format: "Json".into(),
                ..sample("3")
            },
            Input {
                timeout_seconds: Some(0),
                ..sample("4")
            },
        ] {
            assert!(q.submit("a".into(), bad).is_err());
        }
        assert!(q.configure(|c| c.countdown = 0).is_err());
        assert_eq!(q.cfg.countdown, 6);
        let input = Input {
            format: "Json".into(),
            ..sample("abc")
        };
        q.submit("a".into(), input).unwrap();
        let cmd = q.next().unwrap().command(&q.cfg);
        assert_eq!(cmd["request"]["replyMode"], "Title");
        assert_eq!(cmd["request"]["timeout"], 600);
    });
}
