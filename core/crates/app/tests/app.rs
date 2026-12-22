//! 从界面的角度用一遍：打开、写、撤销、存、改名，以及两台设备对着真的服务端同时写。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::collections::BTreeSet;
use std::fs;
use std::net::SocketAddr;
use std::path::{Path, PathBuf};
use std::sync::Arc;
use std::time::Duration;

use markio_app::{App, Brush, Change, Event, Keep, Key, Saved, SecretFile, Session};
use markio_base::{Clock, Code, DocId, ManualClock, RelPath};
use markio_doc::look::Line;
use markio_doc::typing::{Block, Style};
use markio_ink::{Color, Drawing, Point, Stroke, StrokeId, Tool};
use markio_server::{Config, Inside, Role};
use rand::rngs::StdRng;
use rand::{RngExt, SeedableRng};
use tokio::task::JoinHandle;

fn p(path: &str) -> RelPath {
    path.parse().unwrap()
}

fn app(home: &Path, device: &str) -> App {
    App::open(home, device, Arc::new(SecretFile::open(home).unwrap())).unwrap()
}

/// 一台只开着本机文件夹的设备。
struct Alone {
    _dir: tempfile::TempDir,
    folder: PathBuf,
    app: App,
    place: String,
    clock: ManualClock,
}

async fn alone(files: &[(&str, &[u8])]) -> Alone {
    let dir = tempfile::tempdir().unwrap();
    let folder = dir.path().join("笔记");
    fs::create_dir_all(&folder).unwrap();
    for (name, bytes) in files {
        fs::create_dir_all(folder.join(name).parent().unwrap()).unwrap();
        fs::write(folder.join(name), bytes).unwrap();
    }
    let home = dir.path().join("数据");
    let clock = ManualClock::at(markio_base::SystemClock.now_ms());
    let secrets = Arc::new(SecretFile::open(&home).unwrap());
    let app = App::open_with_clock(&home, "这台", secrets, Arc::new(clock.clone())).unwrap();
    let place = app.add_folder(&folder, "笔记").await.unwrap().id;
    app.refresh(&place).await.unwrap();
    Alone { _dir: dir, folder, app, place, clock }
}

impl Alone {
    fn id(&self, path: &str) -> DocId {
        self.app.docs(None).unwrap().into_iter().find(|card| card.path == p(path)).unwrap().id
    }

    async fn open(&self, path: &str) -> Page {
        Page::new(self.app.open_doc(self.id(path)).await.unwrap())
    }

    fn disk(&self, path: &str) -> String {
        fs::read_to_string(self.folder.join(path)).unwrap()
    }
}

/// 界面里的那份文字，和真的文本控件一样按 UTF-16 存，只照核心给的改动去改。
struct Page {
    doc: Arc<Session>,
    shown: Vec<u16>,
    revision: u64,
    brush: Brush,
    /// 屏幕上是画笔哪一次给的。
    ticket: u64,
    /// 每个字在屏幕上的样子。字挪了样子跟着挪，只有画笔给出来的几行才重新涂。
    faces: Vec<String>,
}

fn face(line: &Line, at: u32) -> String {
    let within = |start: u32, end: u32| (start..end).contains(&at);
    let runs: Vec<_> = line.runs.iter().filter(|run| within(run.start, run.end)).map(|run| &run.kind).collect();
    let bullet = line.bullet.as_ref().filter(|bullet| within(bullet.start, bullet.end));
    let hidden = line.hidden.iter().any(|&(start, end)| within(start, end));
    let cell = line.cells.iter().position(|cell| within(cell.start, cell.end));
    format!("{:?}", (&line.kind, line.quote, line.level, runs, bullet.is_some(), hidden, cell))
}

impl Page {
    fn new(doc: Arc<Session>) -> Self {
        let (revision, text) = doc.text();
        let shown: Vec<u16> = text.encode_utf16().collect();
        let faces = vec![String::new(); shown.len()];
        Self { brush: Brush::new(Arc::clone(&doc)), doc, shown, revision, ticket: 0, faces }
    }

    fn put(&mut self, start: usize, end: usize, text: &str) {
        self.shown.splice(start..end, text.encode_utf16());
        let near = start.checked_sub(1).map(|at| self.faces[at].clone()).unwrap_or_default();
        self.faces.splice(start..end, text.encode_utf16().map(|_| near.clone()));
    }

    /// 照画笔给的几行涂，涂完要和从头涂一遍一样。
    fn paint(&mut self, caret: (u32, u32)) -> usize {
        let painted = self.brush.paint(self.ticket, caret);
        assert_eq!(painted.revision, self.revision);
        self.ticket = painted.sheet.ticket;
        let lay = |faces: &mut Vec<String>, lines: &[Line]| {
            for line in lines {
                (line.start..line.end).for_each(|at| faces[at as usize] = face(line, at));
            }
        };
        lay(&mut self.faces, &painted.sheet.lines);
        let mut whole = vec![String::new(); self.faces.len()];
        lay(&mut whole, &Brush::new(Arc::clone(&self.doc)).paint(0, caret).sheet.lines);
        if let Some(at) = (0..whole.len()).find(|&at| whole[at] != self.faces[at]) {
            panic!("{:?} 第 {at} 个字\n屏幕上 {}\n应该是 {}", self.text(), self.faces[at], whole[at]);
        }
        painted.sheet.lines.len()
    }

    /// 按一个键。核心说没有特别要做的，就照系统平常的来。
    fn press(&mut self, key: &Key, select: (u32, u32)) {
        let change = self.doc.press(self.revision, key, select).unwrap();
        if !self.follow(change) {
            let (start, end) = (select.0 as usize, select.1 as usize);
            match key {
                Key::Enter => self.replace(start, end, "\n"),
                Key::Backspace if start < end => self.replace(start, end, ""),
                _ => {}
            }
        }
    }

    fn text(&self) -> String {
        String::from_utf16(&self.shown).expect("把一个字切成了两半")
    }

    fn replace(&mut self, start: usize, end: usize, text: &str) {
        self.put(start, end, text);
        let (start, end) = (u32::try_from(start).unwrap(), u32::try_from(end).unwrap());
        self.revision = self.doc.edit(self.revision, start, end, text).unwrap();
        self.same();
    }

    /// 在某几个字后面接着写。
    fn write_after(&mut self, words: &str, text: &str) {
        let shown = self.text();
        let at = shown[..shown.find(words).unwrap() + words.len()].encode_utf16().count();
        self.replace(at, at, text);
    }

    fn follow(&mut self, change: Option<Change>) -> bool {
        let Some(change) = change else { return false };
        for edit in change.edits {
            self.put(edit.start as usize, edit.end as usize, &edit.text);
        }
        self.revision = change.revision;
        if let Some((start, end)) = change.select {
            assert!(start <= end && end as usize <= self.shown.len());
        }
        self.same();
        true
    }

    fn same(&self) {
        let (revision, text) = self.doc.text();
        assert_eq!((self.revision, self.text()), (revision, text), "界面和核心的文字错开了");
    }

    /// 存盘，需要时先把别处的修改并进来。
    async fn save(&mut self, app: &App) {
        for _ in 0..5 {
            if app.save(&self.doc).await.unwrap() != Saved::TakeInFirst {
                return;
            }
            let change = self.doc.take_in();
            self.follow(change);
        }
        panic!("一直存不进去");
    }
}

#[tokio::test]
async fn 打开写存撤销没动过的字节一个不变() {
    let crlf = "# 茶\r\n\r\n第一段\r\n第二段\r\n";
    let gbk = [b"\xb2\xe8\xa3\xba\xc2\xcc\xb2\xe8\n".as_slice(), &[0xba, 0xec, 0xb2, 0xe8]].concat();
    let a = alone(&[("茶.md", crlf.as_bytes()), ("旧/国标.md", &gbk), ("图.png", b"\x89PNG\0")]).await;
    let cards = a.app.docs(None).unwrap();
    assert_eq!(cards.len(), 2, "附件不当文档");
    let tea = cards.iter().find(|card| card.path == p("茶.md")).unwrap();
    assert_eq!((tea.name(), tea.excerpt.as_str()), ("茶", "第一段第二段"));

    let mut page = a.open("茶.md").await;
    assert_eq!(a.app.save(&page.doc).await.unwrap(), Saved::Clean);
    page.write_after("第一段", "，加了几个字😀");
    page.save(&a.app).await;
    assert_eq!(a.disk("茶.md"), "# 茶\r\n\r\n第一段，加了几个字😀\r\n第二段\r\n");
    let undone = page.doc.undo();
    assert!(page.follow(undone) && !page.doc.can_undo() && page.doc.can_redo());
    page.save(&a.app).await;
    assert_eq!(a.disk("茶.md"), crlf);
    let again = page.doc.redo();
    assert!(page.follow(again) && page.text().contains('😀'));

    let mut old = a.open("旧/国标.md").await;
    old.write_after("绿茶", "很香");
    old.save(&a.app).await;
    let expected =
        [b"\xb2\xe8\xa3\xba\xc2\xcc\xb2\xe8\xba\xdc\xcf\xe3\n".as_slice(), &[0xba, 0xec, 0xb2, 0xe8]].concat();
    assert_eq!(fs::read(a.folder.join("旧/国标.md")).unwrap(), expected, "国标编码的还是国标编码");

    // 应用重新打开，来源和编号都还在。
    let id = page.doc.id();
    let app = app(&a._dir.path().join("数据"), "这台");
    assert_eq!((app.places().len(), app.card(id).unwrap().path), (1, p("茶.md")));
}

#[tokio::test]
async fn 连着打字算一步停一下另起一步() {
    let a = alone(&[("茶.md", b"")]).await;
    let mut page = a.open("茶.md").await;
    for word in ["春", "水", "煎茶"] {
        let end = page.shown.len();
        page.replace(end, end, word);
        a.clock.advance(200);
    }
    a.clock.advance(3_000);
    let end = page.shown.len();
    page.replace(end, end, "。");
    a.clock.advance(3_000);
    // 按两下退格。
    for _ in 0..2 {
        let end = page.shown.len();
        page.replace(end - 1, end, "");
    }
    assert_eq!(page.text(), "春水煎");
    for wanted in ["春水煎茶。", "春水煎茶", ""] {
        let undone = page.doc.undo();
        page.follow(undone);
        assert_eq!(page.text(), wanted);
    }
    assert!(page.doc.undo().is_none());
    // 界面落后了一版时不接受改动，免得改错地方。
    assert!(page.doc.edit(page.revision - 1, 0, 0, "x").unwrap_err().is(Code::Conflict));
    assert!(page.doc.edit(page.revision, 9, 9, "x").unwrap_err().is(Code::Invalid));
}

#[tokio::test]
async fn 写着的时候别处也改了能合就合合不上两份都留() {
    let a = alone(&[("茶.md", "一\n二\n三\n四\n五\n".as_bytes())]).await;
    let mut events = a.app.events();
    let mut page = a.open("茶.md").await;
    page.write_after("一", "甲");
    fs::write(a.folder.join("茶.md"), "一\n二\n三\n四\n五乙\n").unwrap();
    a.app.refresh(&a.place).await.unwrap();
    assert!(std::iter::from_fn(|| events.try_recv().ok()).any(|e| e == Event::Incoming { doc: page.doc.id() }));
    page.write_after("甲", "丙");
    page.save(&a.app).await;
    assert_eq!(
        (page.text().as_str(), a.disk("茶.md").as_str()),
        ("一甲丙\n二\n三\n四\n五乙\n", "一甲丙\n二\n三\n四\n五乙\n")
    );
    let undone = page.doc.undo();
    page.follow(undone);
    assert_eq!(page.text(), "一\n二\n三\n四\n五乙\n", "撤销只撤自己写的");

    // 同一行里两边各改一头，也合得上。
    page.write_after("二", "，前面");
    fs::write(a.folder.join("茶.md"), a.disk("茶.md").replace("五乙", "五乙，后面").replace("二\n", "再二\n")).unwrap();
    page.save(&a.app).await;
    assert!(page.text().contains("再二，前面\n") && page.text().contains("五乙，后面"), "{}", page.text());

    // 同一处两边写得不一样。
    page.replace(0, page.text().find('三').map(|at| page.text()[..at].encode_utf16().count()).unwrap(), "");
    page.replace(0, 1, "三这里写的");
    fs::write(a.folder.join("茶.md"), a.disk("茶.md").replace('三', "那里写的")).unwrap();
    page.save(&a.app).await;
    assert!(a.disk("茶.md").contains("三这里写的"));
    a.app.refresh(&a.place).await.unwrap();
    let clash = a.app.clashes(Some(&a.place)).unwrap().remove(0);
    assert_eq!(clash.original.as_ref().unwrap().id, page.doc.id());
    assert!(clash.copy.is_copy() && a.disk(clash.copy.path.as_str()).contains("那里写的"), "另一份存在旁边");
    // 选了留另一份：开着的那篇跟着变，自己写的还能在历史里找到。
    a.app.settle(clash.copy.id, Keep::Copy).await.unwrap();
    let change = page.doc.take_in();
    assert!(page.follow(change) && page.text().contains("那里写的") && !page.text().contains("这里写的"));
    assert!(a.app.clashes(None).unwrap().is_empty() && a.app.settle(page.doc.id(), Keep::Copy).await.is_err());
    let history = a.app.history(page.doc.id()).unwrap();
    assert!(a.app.old_text(&history[0]).unwrap().contains("这里写的"));

    // 写到一半文件被删了，留下手里的。
    page.write_after("四", "还在");
    fs::remove_file(a.folder.join("茶.md")).unwrap();
    page.save(&a.app).await;
    assert!(a.disk("茶.md").contains("四还在"));
    assert!(!a.app.history(page.doc.id()).unwrap().is_empty());
}

#[tokio::test]
async fn 改名时链接跟着改正开着的也不断() {
    let a = alone(&[
        ("茶.md", "# 茶\n见 [[水经注]] 和 [图](图/壶.png)\n".as_bytes()),
        ("读书/水经注.md", "回到 [茶](../茶.md)\n".as_bytes()),
        ("图/壶.png", b"\x89PNG\0"),
    ])
    .await;
    let mut open = a.open("茶.md").await;
    open.write_after("# 茶", "事");
    let id = open.doc.id();
    let goes =
        |target| a.app.follow(id, target).unwrap().into_iter().map(|card| card.path.to_string()).collect::<Vec<_>>();
    assert_eq!(
        (goes("水经注"), goes("图/壶.png"), goes("没有的")),
        (vec!["读书/水经注.md".to_owned()], vec!["图/壶.png".to_owned()], vec![])
    );
    let changed = a.app.rename(id, &p("读书/茶事.md")).await.unwrap();
    assert_eq!(changed, 2);
    assert_eq!(a.disk("读书/水经注.md"), "回到 [茶](茶事.md)\n");
    let moved = a.disk("读书/茶事.md");
    assert!(moved.starts_with("# 茶事\n") && moved.contains("[图](../图/壶.png)"), "{moved}");
    assert_eq!((open.doc.path(), a.app.card(id).unwrap().path), (p("读书/茶事.md"), p("读书/茶事.md")));
    // 磁盘上那份因为改链接变了，接着写要先并进来。
    open.write_after("见 ", "一见");
    open.save(&a.app).await;
    assert!(a.disk("读书/茶事.md").contains("见 一见") && a.disk("读书/茶事.md").contains("../图/壶.png"));

    a.app.trash(id).await.unwrap();
    assert!(a.app.card(id).unwrap_err().is(Code::NotFound));
    assert!(!a.folder.join("读书/茶事.md").exists());
    let copy = a.app.history(id).unwrap();
    assert!(a.app.old_text(&copy[0]).unwrap().contains("一见"));
}

#[tokio::test]
async fn 新建和来源的规矩() {
    let a = alone(&[("日记/一.md", b"x")]).await;
    let first = a.app.create(&a.place, Some(&p("日记")), "会议/12:30 记录", "正文\n").await.unwrap();
    assert_eq!(a.app.card(first).unwrap().path, p("日记/会议 12 30 记录.md"));
    let second = a.app.create(&a.place, None, "", "").await.unwrap();
    let third = a.app.create(&a.place, None, "...", "").await.unwrap();
    let path = |id| a.app.card(id).unwrap().path;
    assert_eq!((path(second), path(third)), (p("未命名.md"), p("未命名 2.md")));
    let image = a.app.attach(&a.place, Some(&p("日记")), "壶.png", vec![1, 2]).await.unwrap();
    assert_eq!(a.app.read(&a.place, &image).await.unwrap(), vec![1, 2]);
    let one = a.id("日记/一.md");
    for written in ["壶.png", "/日记/壶.png", "日记/壶.png", "./壶.png", "%E5%A3%B6.png"] {
        assert_eq!(a.app.locate(one, written).await.unwrap(), Some(image.clone()), "{written}");
    }
    assert_eq!(a.app.embed(one, &image).unwrap(), "![](壶.png)");
    assert_eq!(a.app.embed(second, &image).unwrap(), "![](日记/壶.png)");
    let odd = a.app.attach(&a.place, Some(&p("图 (新)")), "a [1] 100%.png", vec![3]).await.unwrap();
    let written = a.app.embed(one, &odd).unwrap();
    assert_eq!(written, "![](../图%20(新)/a%20[1]%20100%.png)", "名字里有空格也还是一张图");
    // 只写名字，图在别的文件夹里也找得到。
    assert_eq!(a.app.locate(second, "壶.png").await.unwrap(), Some(image));
    assert_eq!(a.app.locate(one, "../壶.png").await.unwrap(), None);

    assert!(a.app.add_folder(&a.folder.join("日记"), "套在里面").await.unwrap_err().is(Code::Invalid));
    assert!(a.app.add_folder(a._dir.path(), "包住了数据").await.unwrap_err().is(Code::Invalid));
    a.app.remove_place(&a.place).unwrap();
    assert!(a.app.places().is_empty() && a.app.docs(None).unwrap().is_empty());
    assert!(a.folder.join("日记/一.md").exists(), "用户自己的文件夹不碰");
}

#[tokio::test]
async fn 搜得到也找得到谁链接过来() {
    let tea = "---\naliases: [茗]\n---\n# 茶事\n\n八十五度的水泡绿茶 #读书\n";
    let a = alone(&[("茶.md", tea.as_bytes()), ("笔记.md", "看 [[茗]]\n\n- [ ] 买茶叶\n".as_bytes())]).await;
    a.app.index(&a.place).await.unwrap();
    assert!(!a.app.is_indexing(&a.place));
    let (tea, note) = (a.id("茶.md"), a.id("笔记.md"));
    let found = async |words: &str| {
        let hits = a.app.search(words, None, 10).await.unwrap();
        hits.into_iter().map(|hit| hit.card.path.to_string()).collect::<Vec<_>>()
    };
    assert_eq!(found("绿茶").await, ["茶.md"]);
    assert_eq!(a.app.follow(note, "茗").unwrap()[0].id, tea, "别名也认");
    assert_eq!(a.app.quoted(tea, 10).await.unwrap()[0].card.id, note);
    assert_eq!(a.app.tagged("读书", 10).await.unwrap()[0].id, tea);
    assert_eq!(a.app.todos(10).await.unwrap()[0].card.id, note);

    // 在外面改了内容、应用里改了名、删掉，搜出来的都跟着变。
    fs::write(a.folder.join("笔记.md"), "水经注讲河流\n").unwrap();
    a.app.refresh(&a.place).await.unwrap();
    assert_eq!(found("水经注").await, ["笔记.md"]);
    a.app.rename(tea, &p("读书/茶.md")).await.unwrap();
    assert_eq!(found("绿茶").await, ["读书/茶.md"]);
    a.app.trash(tea).await.unwrap();
    assert!(found("绿茶").await.is_empty());
}

/// 随机地写、删、撤销、重做、存，磁盘上同时被别人改。界面和核心的文字必须一直一样，而且
/// 自己写过、没被自己删掉的记号一个都不能少。
#[tokio::test]
async fn 随便怎么写界面和核心都不会错开() {
    let mut rng = StdRng::seed_from_u64(9);
    let a = alone(&[("茶.md", "一\n二😀\n三\n四\n五\n六\n".as_bytes())]).await;
    let mut page = a.open("茶.md").await;
    let (mut taken, mut painted, mut lines) = (0, 0, 0);
    for n in 0..1_500 {
        a.clock.advance(rng.random_range(0..1_500));
        let edges: Vec<usize> = std::iter::once(0)
            .chain(page.text().chars().scan(0, |at, c| {
                *at += c.len_utf16();
                Some(*at)
            }))
            .collect();
        let from = rng.random_range(0..edges.len());
        let to = (from + rng.random_range(0..3)).min(edges.len() - 1);
        let (start, end) = (edges[from], edges[to]);
        let select = (u32::try_from(start).unwrap(), u32::try_from(end).unwrap());
        match rng.random_range(0..24) {
            0..10 => {
                let words = ["", "字", "两个字", "😀", "\n", "新的一行\n", "**", "- ", "# ", "`", "[[茶]]"];
                page.replace(start, end, words[rng.random_range(0..words.len())]);
            }
            20..24 => {
                let keys = [
                    Key::Enter,
                    Key::Backspace,
                    Key::Tab,
                    Key::BackTab,
                    Key::Style(Style::Strong),
                    Key::Style(Style::Highlight),
                    Key::Block(Block::Task),
                    Key::Block(Block::Heading(2)),
                    Key::Block(Block::Quote),
                    Key::Check,
                    Key::Insert("![图](图.png)".into()),
                ];
                page.press(&keys[rng.random_range(0..keys.len())], select);
            }
            10..13 => {
                let change = page.doc.undo();
                page.follow(change);
            }
            13..15 => {
                let change = page.doc.redo();
                page.follow(change);
            }
            15..18 => {
                // 别的程序改了磁盘上的那份，改在随便哪一行。
                let disk = a.disk("茶.md");
                let mut lines: Vec<String> = disk.split_inclusive('\n').map(str::to_owned).collect();
                let at = rng.random_range(0..=lines.len());
                lines.insert(at, format!("外{n}\n"));
                fs::write(a.folder.join("茶.md"), lines.concat()).unwrap();
                a.app.refresh(&a.place).await.unwrap();
                let change = page.doc.take_in();
                taken += u32::from(page.follow(change));
            }
            _ => page.save(&a.app).await,
        }
        // 有时几步才涂一次，有时算好了又没赶上用。
        if rng.random_ratio(1, 6) {
            page.brush.paint(page.ticket, (0, 0));
        }
        if rng.random_ratio(1, 2) {
            let at = rng.random_range(0..=u32::try_from(page.shown.len()).unwrap());
            painted += page.paint((at, at));
            lines += page.text().lines().count();
        }
    }
    page.save(&a.app).await;
    assert_eq!(a.disk("茶.md"), page.text());
    assert!(taken > 100 && painted * 2 < lines, "并入 {taken} 次，{lines} 行里涂了 {painted} 行");
}

#[tokio::test]
async fn 按一个键算一步能撤销() {
    let a = alone(&[("茶.md", "- [ ] 买茶\n".as_bytes())]).await;
    let mut page = a.open("茶.md").await;
    page.press(&Key::Enter, (8, 8));
    assert_eq!(page.text(), "- [ ] 买茶\n- [ ] \n", "接着下一项");
    page.press(&Key::Check, (3, 3));
    assert_eq!(page.text(), "- [x] 买茶\n- [ ] \n");
    page.press(&Key::Enter, (15, 15));
    assert_eq!(page.text(), "- [x] 买茶\n\n\n", "空的一项再按回车就离开，和列表隔一行");
    page.press(&Key::Style(Style::Strong), (6, 8));
    assert_eq!(page.text(), "- [x] **买茶**\n\n\n");
    for expected in ["- [x] 买茶\n\n\n", "- [x] 买茶\n- [ ] \n", "- [ ] 买茶\n- [ ] \n", "- [ ] 买茶\n"] {
        let change = page.doc.undo();
        assert!(page.follow(change));
        assert_eq!(page.text(), expected);
    }
    assert!(!page.doc.can_undo());
    let stale = page.doc.press(page.revision + 1, &Key::Enter, (0, 0));
    assert_eq!(stale.unwrap_err().code(), Code::Conflict);
}

// ---- 两台设备 ----

struct Home {
    dir: tempfile::TempDir,
    inside: Inside,
    address: String,
    task: JoinHandle<()>,
}

const PASSWORD: &str = "测试用的一串够长的密码";

async fn server() -> Home {
    let dir = tempfile::tempdir().unwrap();
    let inside = Inside::open(Config::new(dir.path().join("服务端"))).await.unwrap();
    inside.libraries.add("笔记", &dir.path().join("共享"), None).await.unwrap();
    let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
    let address = format!("http://{}", listener.local_addr().unwrap());
    let service = inside.router().into_make_service_with_connect_info::<SocketAddr>();
    let task = tokio::spawn(async move { axum::serve(listener, service).await.unwrap() });
    Home { dir, inside, address, task }
}

impl Home {
    /// 一台连上来、后台一直开着的设备。
    async fn device(&self, name: &str, first: bool) -> (App, String, JoinHandle<()>) {
        let app = app(&self.dir.path().join(name), name);
        let code = if first { Some(self.inside.members.invite(Role::Admin).await.unwrap()) } else { None };
        let signed = app.sign_in(&self.address, "陈", PASSWORD, code.as_deref()).await.unwrap();
        let place = app.add_library(&signed, &signed.libraries[0].id, None).await.unwrap();
        let running = app.clone();
        (app, place.id, tokio::spawn(async move { running.run().await }))
    }
}

async fn until<T>(what: &str, mut look: impl FnMut() -> Option<T>) -> T {
    for _ in 0..600 {
        if let Some(found) = look() {
            return found;
        }
        tokio::time::sleep(Duration::from_millis(25)).await;
    }
    panic!("等了十五秒还没有：{what}");
}

fn find(app: &App, path: &str) -> Option<DocId> {
    app.docs(None).unwrap().into_iter().find(|card| card.path == p(path)).map(|card| card.id)
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn 两台设备同时写同一篇两边都看得到() {
    let home = server().await;
    let (phone, here, one) = home.device("手机", true).await;
    let (tablet, _, two) = home.device("平板", false).await;
    let id = phone.create(&here, None, "茶", "# 茶\n\n一\n二\n三\n四\n五\n").await.unwrap();
    let there = until("平板上出现这一篇", || find(&tablet, "茶.md")).await;
    let mut a = Page::new(phone.open_doc(id).await.unwrap());
    let mut b = Page::new(tablet.open_doc(there).await.unwrap());
    let mut news = tablet.events();

    a.write_after("一", "手机写的");
    b.write_after("五", "平板写的");
    a.save(&phone).await;
    // 平板这边一直没存，手机的先到。刚打开时可能先来一次没有新内容的提醒。
    while !b.text().contains("一手机写的") {
        let event = tokio::time::timeout(Duration::from_secs(15), news.recv()).await.expect("没等到手机写的").unwrap();
        if event == (Event::Incoming { doc: there }) {
            let change = b.doc.take_in();
            b.follow(change);
        } else {
            b.save(&tablet).await;
        }
    }
    assert!(b.text().contains("五平板写的"), "{}", b.text());
    b.save(&tablet).await;
    until("手机收到平板写的", || {
        let change = a.doc.take_in();
        a.follow(change);
        a.text().contains("五平板写的").then_some(())
    })
    .await;
    assert_eq!(a.text(), b.text());
    let undone = a.doc.undo();
    a.follow(undone);
    assert!(!a.text().contains("手机写的") && a.text().contains("五平板写的"), "撤销只撤自己写的");

    // 断开再连上：登录还在，断开时写的会补上。
    one.abort();
    a.save(&phone).await;
    let offline = phone.create(&here, None, "断网时写的", "离线\n").await.unwrap();
    drop((a, phone));
    let phone = app(&home.dir.path().join("手机"), "手机");
    assert_eq!(phone.card(offline).unwrap().name(), "断网时写的");
    let report = phone.sync(&here).await.unwrap().unwrap();
    assert!(report.is_clean() && !report.actions.is_empty(), "{report:?}");
    until("平板收到断网时写的", || find(&tablet, "断网时写的.md")).await;
    let status = phone.places().remove(0).1;
    assert!(status.last_ok_ms.is_some() && status.trouble.is_none() && status.stuck.is_empty());

    // 服务端没了，照样能写，状态说得清楚。
    home.task.abort();
    two.abort();
    assert!(phone.sync(&here).await.is_err());
    let trouble = phone.places().remove(0).1.trouble.unwrap();
    assert!(trouble.is(Code::Offline), "{trouble:?}");
    phone.create(&here, None, "还能写", "").await.unwrap();
    drop(phone);
    let phone = app(&home.dir.path().join("手机"), "手机");
    assert_eq!(phone.places().remove(0).1.last_ok_ms, status.last_ok_ms, "离线打开也说得出上次是什么时候同步的");
}

fn stroke(y: f32) -> Stroke {
    let points = (0..20).map(|i| Point::at(10.0 + i as f32 * 6.0, y + (i % 4) as f32, i * 8)).collect();
    Stroke { id: StrokeId::generate(), tool: Tool::Pen, color: Color::Ink, width: 2.0, points }
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn 两台设备同时在一张纸上写每一笔都在() {
    let home = server().await;
    let (duo, here, one) = home.device("折叠屏", true).await;
    let (ipad, there, two) = home.device("平板", false).await;
    let paper = duo.new_sketch(&here, None, Drawing::new(300.0, 200.0, 153.0)).unwrap();
    assert_eq!(duo.save_sketch(&here, &paper).await.unwrap(), Saved::Clean, "空白的纸不留文件");
    let mut wanted = BTreeSet::new();
    let mut write = |sketch: &markio_app::Sketch, y: f32| {
        let stroke = stroke(y);
        wanted.insert(stroke.id);
        sketch.with(|paper| paper.draw(stroke));
    };
    write(&paper, 20.0);
    duo.save_sketch(&here, &paper).await.unwrap();
    let path = paper.path().clone();
    let other = {
        let mut found = None;
        for _ in 0..600 {
            found = ipad.open_sketch(&there, &path).await.ok();
            if found.is_some() {
                break;
            }
            tokio::time::sleep(Duration::from_millis(25)).await;
        }
        found.expect("平板上没有出现这张纸")
    };
    for n in 0..12 {
        write(&paper, 30.0 + n as f32);
        write(&other, 100.0 + n as f32);
        for (app, place, sketch) in [(&duo, &here, &paper), (&ipad, &there, &other)] {
            while app.save_sketch(place, sketch).await.unwrap() == Saved::TakeInFirst {
                sketch.take_in();
            }
        }
        tokio::time::sleep(Duration::from_millis(40)).await;
    }
    let ids = |sketch: &markio_app::Sketch| {
        sketch.take_in();
        sketch.with(|paper| paper.drawing().strokes.iter().map(|s| s.id).collect::<BTreeSet<_>>())
    };
    until("两边都有全部的笔画", || (ids(&paper) == wanted && ids(&other) == wanted).then_some(())).await;
    // 撤销只撤自己写的。
    let gone = paper.with(|paper| paper.undo()).unwrap();
    assert_eq!((gone.removed.len(), gone.removed[0].points[0].y < 100.0), (1, true));
    one.abort();
    two.abort();
}
