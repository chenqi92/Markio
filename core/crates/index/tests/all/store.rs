//! 库文件：新建、重开、换版本、坏了自己好。

use std::fs;
use std::path::{Path, PathBuf};

use markio_base::Code;
use markio_index::{Document, Index, Scope};
use rusqlite::Connection;
use tempfile::TempDir;

use crate::common::{HOME, doc, id};
use crate::notes::NOTES;

fn notes() -> Vec<Document> {
    NOTES.iter().map(|(at, text)| doc(at, text)).collect()
}

/// 建好、关掉的一个库。
fn built(folder: &TempDir) -> PathBuf {
    let file = folder.path().join("index.db");
    Index::open(&file).unwrap().put(&notes()).unwrap();
    file
}

fn count(index: &Index, query: &str) -> usize {
    index.search(query, 100, &Scope::all()).unwrap().len()
}

/// 不管之前怎样，现在是空的，而且能正常用。
fn assert_rebuilt(file: &Path, why: &str) {
    let index = Index::open(file).unwrap_or_else(|e| panic!("{why}：{e}"));
    assert!(index.known(HOME).unwrap().is_empty(), "{why}");
    assert_eq!(index.put(&notes()).unwrap(), NOTES.len(), "{why}");
    assert!(count(&index, "绿茶") > 0, "{why}");
    drop(index);
    assert_eq!(Index::open(file).unwrap().known(HOME).unwrap().len(), NOTES.len(), "{why}");
}

#[test]
fn 关掉再打开还在() {
    let folder = TempDir::new().unwrap();
    let file = folder.path().join("深一点/的文件夹/index.db");
    let index = Index::open(&file).unwrap();
    index.put(&notes()).unwrap();
    let before = count(&index, "绿茶");
    drop(index);
    let index = Index::open(&file).unwrap();
    assert_eq!(count(&index, "绿茶"), before);
    let known = index.known(HOME).unwrap();
    assert_eq!(known.len(), NOTES.len());
    assert!(known.iter().all(|known| known.hash.is_some() && known.id == id(HOME, known.path.as_str())));
    assert_eq!(index.put(&notes()).unwrap(), 0, "哈希没变的不用重来");
}

#[test]
fn 结构版本不同就重建() {
    let folder = TempDir::new().unwrap();
    let file = built(&folder);
    let conn = Connection::open(&file).unwrap();
    conn.execute_batch("PRAGMA user_version = 99").unwrap();
    drop(conn);
    assert_rebuilt(&file, "以后的版本");
    let conn = Connection::open(&file).unwrap();
    conn.execute_batch("PRAGMA user_version = 0; CREATE TABLE 别的 (a)").unwrap();
    drop(conn);
    assert_rebuilt(&file, "别的程序的库");
}

#[test]
fn 少了表也重建() {
    for table in ["piece", "block", "doc", "edge", "task"] {
        let folder = TempDir::new().unwrap();
        let file = built(&folder);
        Connection::open(&file).unwrap().execute_batch(&format!("DROP TABLE {table}")).unwrap();
        assert_rebuilt(&file, table);
    }
}

#[test]
fn 不是数据库的文件也能打开() {
    for (why, bytes) in [
        ("空文件", Vec::new()),
        ("文本", "这不是数据库".repeat(1000).into_bytes()),
        ("全是零", vec![0; 8192]),
        ("只有文件头", b"SQLite format 3\0".to_vec()),
        ("文件头后面是乱的", [b"SQLite format 3\0".to_vec(), vec![0xA5; 20_000]].concat()),
    ] {
        let folder = TempDir::new().unwrap();
        let file = folder.path().join("index.db");
        fs::write(&file, bytes).unwrap();
        assert_rebuilt(&file, why);
    }
}

#[test]
fn 截断的文件也能打开() {
    let folder = TempDir::new().unwrap();
    let file = built(&folder);
    let whole = fs::read(&file).unwrap();
    for keep in [1, 100, 1000, 4096, 4097, whole.len() / 2, whole.len() - 4096] {
        fs::write(&file, &whole[..keep]).unwrap();
        assert_rebuilt(&file, &format!("只剩 {keep} 字节"));
        fs::write(&file, &whole).unwrap();
    }
}

#[test]
fn 哪里坏了都不会卡住() {
    let folder = TempDir::new().unwrap();
    let file = built(&folder);
    let whole = fs::read(&file).unwrap();
    let pages = whole.len() / 4096;
    for page in 0..pages {
        let mut bytes = whole.clone();
        bytes[page * 4096..page * 4096 + 4096].fill(0x5A);
        fs::write(&file, &bytes).unwrap();
        let index = Index::open(&file).unwrap_or_else(|e| panic!("第 {page} 页坏了打不开：{e}"));
        // 打开时不一定看得出来。用到时要么没事，要么说坏了、清空，再放一遍就好。
        let works = || -> markio_base::Result<()> {
            index.search("绿茶 -红茶", 100, &Scope::all())?;
            index.passages("绿茶怎么保存", 5, &Scope::all())?;
            index.tags(&Scope::all())?;
            index.open_tasks(100, &Scope::all())?;
            index.broken_links(100, &Scope::all())?;
            index.put(&[doc("新的.md", "# 新的\n\n[[绿茶冲泡]]")])?;
            index.remove(&notes().iter().map(|note| note.id).collect::<Vec<_>>())?;
            index.put(&notes()).map(drop)
        };
        for _ in 0..3 {
            if let Err(error) = works() {
                assert_eq!(error.code(), Code::Corrupt, "第 {page} 页：{error}");
            }
        }
        index.put(&notes()).unwrap();
        assert!(count(&index, "绿茶") > 0, "第 {page} 页");
    }
}

#[test]
fn 打不开的地方要报错() {
    let folder = TempDir::new().unwrap();
    assert!(Index::open(folder.path()).is_err(), "是个文件夹");
    let file = folder.path().join("文件");
    fs::write(&file, "x").unwrap();
    assert!(Index::open(&file.join("index.db")).is_err(), "上一级是个文件");
}

#[test]
fn 几个线程可以共用() {
    let index = Index::in_memory().unwrap();
    std::thread::scope(|scope| {
        for part in notes().chunks(4) {
            let (index, part) = (&index, part.to_vec());
            scope.spawn(move || index.put(&part).unwrap());
            scope.spawn(move || (0..20).for_each(|_| assert!(count(index, "茶") <= NOTES.len())));
        }
    });
    assert_eq!(index.known(HOME).unwrap().len(), NOTES.len());
}
