use std::path::Path;
use std::sync::{Arc, Mutex, PoisonError};
use std::time::Duration;

use markio_base::{Code, Error, Result};
use rusqlite::Connection;

/// 一个数据库文件，一个连接。写入本来就只能排队，读都很短，不需要连接池。
#[derive(Clone)]
pub struct Db(Arc<Mutex<Connection>>);

impl Db {
    /// `steps` 是从头到尾的建表和升级语句，按下标记着走到了第几步。已经发布过的
    /// 步骤不能再改，只能往后加。
    pub fn open(file: &Path, steps: &[&str]) -> Result<Self> {
        if let Some(folder) = file.parent() {
            std::fs::create_dir_all(folder)?;
        }
        Self::prepare(Connection::open(file).map_err(sql)?, steps)
    }

    fn prepare(mut conn: Connection, steps: &[&str]) -> Result<Self> {
        conn.busy_timeout(Duration::from_secs(5)).map_err(sql)?;
        // 删掉的内容用零盖过去，不只是标成“空闲”。
        conn.execute_batch(
            "PRAGMA journal_mode = WAL; PRAGMA synchronous = FULL; PRAGMA foreign_keys = ON;
             PRAGMA secure_delete = ON; PRAGMA temp_store = MEMORY;",
        )
        .map_err(sql)?;
        let done: usize = conn
            .query_row("PRAGMA user_version", [], |r| r.get::<_, i64>(0))
            .map(|v| usize::try_from(v).unwrap_or(usize::MAX))
            .map_err(sql)?;
        if done > steps.len() {
            return Err(Error::unsupported("数据是更新版本的服务端写的，请先升级"));
        }
        for (i, step) in steps.iter().enumerate().skip(done) {
            let tx = conn.transaction().map_err(sql)?;
            tx.execute_batch(step).map_err(sql)?;
            tx.pragma_update(None, "user_version", i64::try_from(i + 1).unwrap_or(i64::MAX)).map_err(sql)?;
            tx.commit().map_err(sql)?;
        }
        Ok(Self(Arc::new(Mutex::new(conn))))
    }

    /// 在后台线程里跑，不占住处理网络请求的线程。
    pub async fn call<T: Send + 'static>(
        &self,
        work: impl FnOnce(&mut Connection) -> Result<T> + Send + 'static,
    ) -> Result<T> {
        let conn = Arc::clone(&self.0);
        let job = tokio::task::spawn_blocking(move || work(&mut conn.lock().unwrap_or_else(PoisonError::into_inner)));
        job.await.map_err(|e| Error::internal(format!("后台任务中断：{e}")))?
    }
}

/// 日志文件里还留着改动之前的样子，删了该消失的东西以后要一起清掉。
pub(crate) fn wipe_log(c: &Connection) -> Result<()> {
    c.query_row("PRAGMA wal_checkpoint(TRUNCATE)", [], |_| Ok(())).map_err(sql)
}

pub(crate) fn sql(e: rusqlite::Error) -> Error {
    use rusqlite::ErrorCode as E;
    let code = match e.sqlite_error_code() {
        Some(E::DatabaseCorrupt | E::NotADatabase) => Code::Corrupt,
        Some(E::ConstraintViolation) => Code::Conflict,
        Some(E::DiskFull | E::CannotOpen | E::ReadOnly | E::SystemIoFailure | E::DatabaseBusy | E::DatabaseLocked) => {
            Code::Io
        }
        _ if matches!(e, rusqlite::Error::QueryReturnedNoRows) => Code::NotFound,
        _ => Code::Internal,
    };
    Error::new(code, format!("数据库：{e}"))
}
