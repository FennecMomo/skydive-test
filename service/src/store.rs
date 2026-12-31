use crate::Res;
use std::{
    ffi::{CString, c_char, c_int, c_void},
    path::Path,
    ptr::{null, null_mut},
};
use windows_sys::Win32::{Foundation::LocalFree, Security::Cryptography::*};

// The inbox is separate from Skydive's read-only task database. Persist one
// DPAPI-protected record per job. Only the scheduler thread opens this handle.
type Handle = *mut c_void;
#[link(name = "winsqlite3", kind = "raw-dylib")]
unsafe extern "C" {
    fn sqlite3_open(filename: *const c_char, db: *mut Handle) -> c_int;
    fn sqlite3_close(db: Handle) -> c_int;
    fn sqlite3_prepare_v2(
        db: Handle,
        sql: *const c_char,
        n: c_int,
        stmt: *mut Handle,
        tail: *mut *const c_char,
    ) -> c_int;
    fn sqlite3_bind_blob(s: Handle, i: c_int, p: *const u8, n: c_int, destructor: Handle) -> c_int;
    fn sqlite3_bind_text(s: Handle, i: c_int, p: *const u8, n: c_int, destructor: Handle) -> c_int;
    fn sqlite3_column_bytes(s: Handle, i: c_int) -> c_int;
    fn sqlite3_column_blob(s: Handle, i: c_int) -> *const u8;
    fn sqlite3_step(s: Handle) -> c_int;
    fn sqlite3_finalize(s: Handle) -> c_int;
}
fn protect(data: &[u8], write: bool) -> Res<Vec<u8>> {
    let input = CRYPT_INTEGER_BLOB {
        cbData: data.len() as u32,
        pbData: data.as_ptr().cast_mut(),
    };
    let mut out = CRYPT_INTEGER_BLOB::default();
    unsafe {
        let ok = if write {
            CryptProtectData(
                &input,
                null(),
                null(),
                null(),
                null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut out,
            )
        } else {
            CryptUnprotectData(
                &input,
                null_mut(),
                null(),
                null(),
                null(),
                CRYPTPROTECT_UI_FORBIDDEN,
                &mut out,
            )
        };
        if ok == 0 {
            return Err("无法使用当前 Windows 用户保护或读取任务记录".into());
        }
        let result = std::slice::from_raw_parts(out.pbData, out.cbData as usize).to_vec();
        LocalFree(out.pbData.cast());
        Ok(result)
    }
}
fn check(rc: c_int) -> Res<()> {
    if rc == 0 {
        Ok(())
    } else {
        Err(format!("任务库 SQLite 错误 {rc}"))
    }
}
pub struct Store(Handle);
struct Statement(Handle);
impl Drop for Statement {
    fn drop(&mut self) {
        unsafe {
            sqlite3_finalize(self.0);
        }
    }
}
impl Drop for Store {
    fn drop(&mut self) {
        unsafe {
            sqlite3_close(self.0);
        }
    }
}
impl Store {
    pub fn open(path: &Path) -> Res<Self> {
        let p =
            CString::new(path.to_str().ok_or("无效的数据库路径")?).map_err(|e| e.to_string())?;
        let mut db = Self(null_mut());
        check(unsafe { sqlite3_open(p.as_ptr(), &mut db.0) })?;
        db.exec("CREATE TABLE IF NOT EXISTS entries (id TEXT PRIMARY KEY, value BLOB NOT NULL)")?;
        Ok(db)
    }
    fn prepare(&self, sql: &str) -> Res<Statement> {
        let mut stmt = Statement(null_mut());
        check(unsafe {
            sqlite3_prepare_v2(
                self.0,
                sql.as_ptr().cast(),
                sql.len() as i32,
                &mut stmt.0,
                null_mut(),
            )
        })?;
        Ok(stmt)
    }
    fn exec(&self, sql: &str) -> Res<()> {
        let s = self.prepare(sql)?;
        match unsafe { sqlite3_step(s.0) } {
            101 => Ok(()),
            rc => check(rc),
        }
    }
    pub fn read(&self) -> Res<Vec<Vec<u8>>> {
        let s = self.prepare("SELECT value FROM entries ORDER BY rowid")?;
        let mut rows = Vec::new();
        unsafe {
            loop {
                match sqlite3_step(s.0) {
                    101 => break,
                    100 => {
                        let p = sqlite3_column_blob(s.0, 0);
                        let size = sqlite3_column_bytes(s.0, 0);
                        if p.is_null() || size <= 0 {
                            return Err("无效的本地任务记录".into());
                        }
                        rows.push(protect(
                            std::slice::from_raw_parts(p, size as usize),
                            false,
                        )?);
                    }
                    rc => check(rc)?,
                }
            }
        }
        Ok(rows)
    }
    // Key and DPAPI buffer remain valid until after sqlite3_finalize (SQLITE_STATIC).
    pub fn write(&self, id: &str, data: Option<&[u8]>) -> Res<()> {
        let blob = data.map(|v| protect(v, true)).transpose()?;
        let stmt = self.prepare(if data.is_some() {
            "INSERT OR REPLACE INTO entries(id,value) VALUES(?1,?2)"
        } else {
            "DELETE FROM entries WHERE id=?1"
        })?;
        unsafe {
            check(sqlite3_bind_text(
                stmt.0,
                1,
                id.as_ptr(),
                id.len() as i32,
                null_mut(),
            ))?;
            if let Some(v) = &blob {
                check(sqlite3_bind_blob(
                    stmt.0,
                    2,
                    v.as_ptr(),
                    v.len() as i32,
                    null_mut(),
                ))?
            }
            match sqlite3_step(stmt.0) {
                101 => Ok(()),
                rc => check(rc),
            }
        }
    }
    pub fn atomic(&self, ops: impl FnOnce() -> Res<()>) -> Res<()> {
        self.exec("BEGIN IMMEDIATE")?;
        let result = ops().and_then(|_| self.exec("COMMIT"));
        if result.is_err() {
            let _ = self.exec("ROLLBACK");
        }
        result
    }
}
