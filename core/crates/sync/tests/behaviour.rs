//! 逐条验证同步的规矩。前三条是 1.x 会丢数据的场景。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::fs;
use std::path::Path;
use std::sync::Arc;

use bytes::Bytes;
use markio_base::{Clock, Code, Error, ManualClock, RelPath, Result};
use markio_ink::{Color, Drawing, Point, Stroke, StrokeId, Tool};
use markio_sources::local::{LocalFolder, LocalOptions};
use markio_sources::testing::{Fault, MemorySource, WriteMode};
use markio_sources::{Capabilities, Expect, Listing, ListingBuilder, Object, Receipt, Source, Version, WriteSafety};
use markio_sync::{Action, Cancel, Engine, Options, Report, Side, SyncState, Why, original_of};

struct Pair {
    local: MemorySource,
    remote: MemorySource,
    state: Arc<SyncState>,
    clock: ManualClock,
    options: Options,
}

impl Pair {
    fn new() -> Self {
        Self {
            local: MemorySource::new("本机").without_ids(),
            remote: MemorySource::new("对方"),
            state: Arc::new(SyncState::in_memory().unwrap()),
            clock: ManualClock::at(1_000_000),
            options: Options::new("电脑"),
        }
    }

    fn engine(&self) -> Engine {
        self.clock.advance(60_000);
        Engine::with_clock(
            Arc::new(self.local.clone()),
            Arc::new(self.remote.clone()),
            Arc::clone(&self.state),
            self.options.clone(),
            Arc::new(self.clock.clone()),
        )
    }

    async fn sync(&self) -> Report {
        self.engine().run(&Cancel::default()).await.unwrap()
    }

    /// 两边先放好同样的几篇。
    async fn with_notes(count: usize) -> Self {
        let pair = Self::new();
        for i in 0..count {
            pair.local.put_directly(&format!("笔记/{i}.md"), format!("# 第 {i} 篇\n\n正文 {i}\n"));
        }
        assert!(pair.sync().await.is_clean());
        assert_eq!(pair.remote.dump().len(), count);
        pair
    }

    fn here(&self, path: &str) -> Option<String> {
        self.local.dump().get(path).map(text)
    }

    fn there(&self, path: &str) -> Option<String> {
        self.remote.dump().get(path).map(text)
    }
}

fn text(bytes: &Bytes) -> String {
    String::from_utf8(bytes.to_vec()).unwrap()
}

fn p(path: &str) -> RelPath {
    path.parse().unwrap()
}

#[tokio::test]
async fn 换到空的新服务器不会清空本地() {
    let mut pair = Pair::with_notes(5).await;
    pair.remote = MemorySource::new("新服务器");
    let report = pair.sync().await;
    assert!(report.is_clean(), "{report:?}");
    assert_eq!((pair.local.dump().len(), pair.remote.dump().len()), (5, 5), "是传上去，不是删掉");
}

#[tokio::test]
async fn 对方偶尔返回空列表不会误删() {
    let pair = Pair::with_notes(5).await;
    pair.remote.set_faults(|op, _| (op == "list").then_some(Fault::EmptyList));
    let report = pair.sync().await;
    assert_eq!(pair.local.dump().len(), 5);
    assert_eq!((report.held[0].missing_on, report.held[0].paths.len(), report.held[0].total), (Side::Remote, 5, 5));
    pair.remote.clear_faults();
    assert!(pair.sync().await.is_clean(), "恢复以后自己就好了");
}

#[tokio::test]
async fn 列表不全时谁也不删但新内容照传() {
    let pair = Pair::with_notes(6).await;
    pair.local.put_directly("笔记/0.md", "改过\n");
    pair.local.put_directly("新.md", "新的\n");
    pair.remote.set_faults(|op, _| (op == "list").then_some(Fault::PartialList));
    let report = pair.sync().await;
    assert!(report.partial && !report.is_clean());
    assert_eq!(pair.local.dump().len(), 7);
    assert_eq!(pair.there("笔记/0.md").as_deref(), Some("改过\n"));

    let broken = Engine::with_clock(
        Arc::new(HalfSeen(pair.local.clone())),
        Arc::new(pair.remote.clone()),
        Arc::clone(&pair.state),
        pair.options.clone(),
        Arc::new(pair.clock.clone()),
    );
    pair.remote.clear_faults();
    let report = broken.run(&Cancel::default()).await.unwrap();
    assert!(report.partial);
    assert!(pair.remote.dump().len() >= 6, "本地只扫到一半，不能去删对方");
}

/// 总是只列出一半的本地文件夹。
struct HalfSeen(MemorySource);

#[async_trait::async_trait]
impl Source for HalfSeen {
    fn fingerprint(&self) -> String {
        self.0.fingerprint()
    }
    async fn capabilities(&self) -> Result<Capabilities> {
        self.0.capabilities().await
    }
    async fn list(&self) -> Result<Listing> {
        self.0.set_faults(|op, _| (op == "list").then_some(Fault::PartialList));
        let listing = self.0.list().await;
        self.0.clear_faults();
        listing
    }
    async fn read(&self, path: &RelPath) -> Result<Object> {
        self.0.read(path).await
    }
    async fn write(&self, path: &RelPath, bytes: Bytes, expect: Expect<'_>) -> Result<Receipt> {
        self.0.write(path, bytes, expect).await
    }
    async fn remove(&self, path: &RelPath, expect: &Version) -> Result<()> {
        self.0.remove(path, expect).await
    }
}

#[tokio::test]
async fn 删除会传过去并且留得回来() {
    let pair = Pair::with_notes(3).await;
    pair.local.remove_directly("笔记/1.md");
    let report = pair.sync().await;
    assert_eq!(report.actions, [Action::RemovedRemote(p("笔记/1.md"))]);
    pair.remote.remove_directly("笔记/2.md");
    let report = pair.sync().await;
    assert_eq!(report.actions, [Action::TrashedLocal(p("笔记/2.md"))]);
    assert_eq!((pair.local.dump().len(), pair.remote.dump().len()), (1, 1));

    let kept = pair.state.kept(None).unwrap();
    let whys: Vec<_> = kept.iter().map(|k| k.why).collect();
    assert_eq!(whys, [Why::Trashed, Why::RemovedRemotely]);
    assert!(text(&pair.state.blob(kept[0].hash).unwrap().unwrap()).contains("正文 2"));
}

#[tokio::test]
async fn 一下子少了很多要先问人() {
    let pair = Pair::with_notes(20).await;
    for i in 0..12 {
        pair.local.remove_directly(&format!("笔记/{i}.md"));
    }
    let report = pair.sync().await;
    assert_eq!((report.held[0].missing_on, report.held[0].paths.len()), (Side::Local, 12));
    assert_eq!(pair.remote.dump().len(), 20, "没点头之前一篇都不删");

    pair.engine().approve(&report.held[0]).unwrap();
    // 点头以后又少了一篇，这篇不在批准的名单里，但单独一篇也不算可疑。
    pair.local.remove_directly("笔记/15.md");
    assert!(pair.sync().await.held.is_empty());
    assert_eq!(pair.remote.dump().len(), 7);
}

#[tokio::test]
async fn 不是我删的就放回来() {
    let pair = Pair::with_notes(20).await;
    for i in 0..12 {
        pair.remote.remove_directly(&format!("笔记/{i}.md"));
    }
    let report = pair.sync().await;
    assert_eq!(report.held[0].missing_on, Side::Remote);
    pair.engine().put_back(&report.held[0]).unwrap();
    assert!(pair.sync().await.is_clean());
    assert_eq!((pair.local.dump().len(), pair.remote.dump().len()), (20, 20));
}

#[tokio::test]
async fn 改名两边都跟着走而不是删了再传() {
    for ids in [true, false] {
        let mut pair = Pair::with_notes(3).await;
        if !ids {
            pair.remote = pair.remote.clone().without_ids().without_rename();
            pair.sync().await;
        }
        let body = pair.here("笔记/0.md").unwrap();
        pair.local.remove_directly("笔记/0.md");
        pair.local.put_directly("归档/零.md", body.clone());
        let report = pair.sync().await;
        assert_eq!(report.actions, [Action::RenamedRemote { from: p("笔记/0.md"), to: p("归档/零.md") }], "编号 {ids}");
        assert_eq!((pair.there("笔记/0.md"), pair.there("归档/零.md")), (None, Some(body)));
    }
}

#[tokio::test]
async fn 对方改名本地跟着改并且文档编号不变() {
    let pair = Pair::with_notes(3).await;
    let engine = pair.engine();
    let doc = |path: &str| {
        let bases = pair.state.bases(engine.binding().unwrap()).unwrap();
        bases.iter().find(|b| b.path.as_str() == path).map(|b| b.doc)
    };
    let before = doc("笔记/0.md");
    let version = pair.remote.read(&p("笔记/0.md")).await.unwrap().version;
    pair.remote.rename(&p("笔记/0.md"), &p("读书/零.md"), &version).await.unwrap();
    // 改名的同时本地也在改内容，两件事都要保住。
    pair.local.put_directly("笔记/0.md", "# 第 0 篇\n\n正文 0\n\n本地加的\n");
    let report = pair.sync().await;
    assert!(report.actions.contains(&Action::RenamedLocal { from: p("笔记/0.md"), to: p("读书/零.md") }));
    assert!(pair.there("读书/零.md").unwrap().contains("本地加的"));
    assert_eq!((pair.here("笔记/0.md"), doc("读书/零.md")), (None, before));
}

#[tokio::test]
async fn 两边改了不同段落自动合好() {
    let pair = Pair::new();
    pair.local.put_directly("茶.md", "水温。\n\n投茶。\n\n出汤。\n");
    pair.sync().await;
    pair.local.put_directly("茶.md", "水温九十度。\n\n投茶。\n\n出汤。\n");
    pair.remote.put_directly("茶.md", "水温。\n\n投茶。\n\n出汤要快。\n");
    let report = pair.sync().await;
    assert_eq!(report.actions, [Action::Merged(p("茶.md")), Action::Pushed(p("茶.md"))]);
    let both = "水温九十度。\n\n投茶。\n\n出汤要快。\n";
    assert_eq!((pair.here("茶.md").as_deref(), pair.there("茶.md").as_deref()), (Some(both), Some(both)));
}

fn stroke(at: f32) -> Stroke {
    let point = |i: u8| Point::at(at + f32::from(i), at, u32::from(i) * 8);
    Stroke {
        id: StrokeId::generate(),
        tool: Tool::Pen,
        color: Color::Ink,
        width: 2.0,
        points: (0..6).map(point).collect(),
    }
}

#[tokio::test]
async fn 两台设备同时写同一块手写每一笔都在() {
    let pair = Pair::new();
    let ids = |text: Option<String>| -> Vec<StrokeId> {
        Drawing::from_svg(text.unwrap().as_bytes()).unwrap().strokes.iter().map(|s| s.id).collect()
    };
    let mut start = Drawing::new(400.0, 200.0, 160.0);
    let (kept, erased) = (stroke(10.0), stroke(20.0));
    start.add(kept.clone());
    start.add(erased.clone());
    pair.local.put_directly("手写/a.svg", start.to_svg().unwrap());
    pair.sync().await;

    // 平板上擦掉一笔、写了一笔，手机上写了另外一笔。
    let (mut tablet, mut phone) = (start.clone(), start.clone());
    let (on_tablet, on_phone) = (stroke(30.0), stroke(40.0));
    tablet.remove(erased.id);
    tablet.add(on_tablet.clone());
    phone.add(on_phone.clone());
    pair.local.put_directly("手写/a.svg", tablet.to_svg().unwrap());
    pair.remote.put_directly("手写/a.svg", phone.to_svg().unwrap());
    let report = pair.sync().await;
    assert_eq!(report.actions, [Action::Merged(p("手写/a.svg")), Action::Pushed(p("手写/a.svg"))]);
    let mut wanted = vec![kept.id, on_tablet.id, on_phone.id];
    wanted.sort();
    assert_eq!((ids(pair.here("手写/a.svg")), ids(pair.there("手写/a.svg"))), (wanted.clone(), wanted));
    assert_eq!(pair.local.dump().len(), 1, "没有冲突副本");
}

#[tokio::test]
async fn 看不懂的手写块不去拼两份都留() {
    let pair = Pair::new();
    let mut drawing = Drawing::new(400.0, 200.0, 160.0);
    drawing.add(stroke(10.0));
    let old = drawing.to_svg().unwrap();
    pair.local.put_directly("手写/a.svg", old.clone());
    pair.sync().await;
    drawing.add(stroke(20.0));
    pair.local.put_directly("手写/a.svg", drawing.to_svg().unwrap());
    // 对方的设备装了更新的版本。
    let newer = old.replace("data-markio=\"1\"", "data-markio=\"9\"");
    assert_ne!(newer, old);
    pair.remote.put_directly("手写/a.svg", newer.clone());
    let report = pair.sync().await;
    assert!(report.actions.iter().any(|a| matches!(a, Action::Clashed { .. })), "{report:?}");
    assert_eq!(pair.here("手写/a.svg").unwrap(), newer, "对方的原样留着");
    assert_eq!(pair.local.dump().len(), 2, "本地那份另存了一份");
}

/// 别的软件把这一页改得少了几笔。照着它合并，两边的笔迹会一起没掉。
#[tokio::test]
async fn 被别的软件改残的手写不会带走两边的笔迹() {
    let pair = Pair::new();
    let mut drawing = Drawing::new(400.0, 200.0, 160.0);
    (1..=30).for_each(|i| drawing.add(stroke(i as f32 * 5.0)));
    let whole = drawing.to_svg().unwrap();
    pair.local.put_directly("手写/a.svg", whole.clone());
    pair.sync().await;
    // 对方的数据属性被去掉了，画面还在。
    let stripped: String =
        whole.split(" data-p=\"").map(|part| part.split_once('"').map_or(part, |(_, rest)| rest)).collect();
    pair.remote.put_directly("手写/a.svg", stripped);
    let extra = stroke(190.0);
    drawing.add(extra.clone());
    pair.local.put_directly("手写/a.svg", drawing.to_svg().unwrap());
    let report = pair.sync().await;
    let Some(Action::Clashed { copy, .. }) = report.actions.iter().find(|a| matches!(a, Action::Clashed { .. })) else {
        panic!("{report:?}");
    };
    let kept = Drawing::from_svg(pair.here(copy.as_str()).unwrap().as_bytes()).unwrap();
    assert_eq!(kept.strokes.len(), 31, "本地写的全在另存的那份里");
    assert_eq!(pair.there(copy.as_str()), pair.here(copy.as_str()));
}

/// 两台设备各新建了一张，碰巧同名。叠在一起谁也看不清。
#[tokio::test]
async fn 同名的两张纸不会叠成一张() {
    let pair = Pair::new();
    let sheet = |at: f32| {
        let mut drawing = Drawing::new(400.0, 200.0, 160.0);
        drawing.add(stroke(at));
        drawing.to_svg().unwrap()
    };
    let (mine, theirs) = (sheet(10.0), sheet(90.0));
    pair.local.put_directly("手写/a.svg", mine.clone());
    pair.remote.put_directly("手写/a.svg", theirs.clone());
    pair.sync().await;
    let all: Vec<String> =
        pair.local.dump().into_values().map(|bytes| String::from_utf8(bytes.to_vec()).unwrap()).collect();
    assert_eq!(all.len(), 2);
    assert!(all.contains(&mine) && all.contains(&theirs));
}

#[tokio::test]
async fn 合不上的两份都留并且副本也同步出去() {
    let pair = Pair::new();
    pair.local.put_directly("茶.md", "头\n\n茶很好。\n\n尾\n");
    pair.sync().await;
    pair.local.put_directly("茶.md", "头\n\n茶很香。\n\n尾\n");
    pair.remote.put_directly("茶.md", "头改\n\n茶很苦。\n\n尾\n");
    let report = pair.sync().await;
    let Some(Action::Clashed { copy, .. }) = report.actions.iter().find(|a| matches!(a, Action::Clashed { .. })) else {
        panic!("{report:?}");
    };
    assert!(original_of(copy).is_some() && copy.as_str().contains("电脑"));
    assert_eq!(pair.here("茶.md").as_deref(), Some("头改\n\n茶很苦。\n\n尾\n"));
    assert_eq!(
        pair.there(copy.as_str()).as_deref(),
        Some("头\n\n茶很香。\n\n尾\n"),
        "本地那份原样留着，别的设备也看得到"
    );

    let binding = pair.engine().binding().unwrap();
    let open = pair.state.conflicts(binding).unwrap();
    assert_eq!((open.len(), open[0].copy.clone()), (1, copy.clone()));
    pair.local.remove_directly(copy.as_str());
    pair.sync().await;
    assert!(pair.state.conflicts(binding).unwrap().is_empty(), "副本处理掉以后不再提醒");
}

#[tokio::test]
async fn 一边删一边改留下改过的() {
    let pair = Pair::with_notes(3).await;
    pair.local.remove_directly("笔记/0.md");
    pair.remote.put_directly("笔记/0.md", "对方改了\n");
    pair.remote.remove_directly("笔记/1.md");
    pair.local.put_directly("笔记/1.md", "本地改了\n");
    pair.sync().await;
    for (path, body) in [("笔记/0.md", "对方改了\n"), ("笔记/1.md", "本地改了\n")] {
        assert_eq!((pair.here(path).as_deref(), pair.there(path).as_deref()), (Some(body), Some(body)));
    }
}

#[tokio::test]
async fn 写完但回应丢了不会多出一份() {
    let pair = Pair::with_notes(1).await;
    pair.local.put_directly("笔记/0.md", "改一\n");
    pair.remote.set_faults(|op, _| (op == "write").then_some(Fault::ReplyLost));
    assert_eq!(pair.sync().await.errors[0].1.code(), Code::Offline);
    pair.remote.clear_faults();
    pair.local.put_directly("笔记/0.md", "改一\n改二\n");
    assert!(pair.sync().await.is_clean());
    assert_eq!(pair.there("笔记/0.md").as_deref(), Some("改一\n改二\n"));
    assert_eq!(pair.local.dump().len(), 1, "没有冲突副本");
}

/// 写成了，只是没听到回音，别的设备又接着改。认错起点的话，同一句会合出两遍来。
#[tokio::test]
async fn 没听到回音别处又接着改的不会写出两遍() {
    let pair = Pair::with_notes(0).await;
    pair.local.put_directly("茶.md", "第一段\n\n第二段\n");
    pair.sync().await;
    pair.local.put_directly("茶.md", "第一段\n我新写的一句\n\n第二段\n");
    pair.remote.set_faults(|op, _| (op == "write").then_some(Fault::ReplyLost));
    pair.sync().await;
    pair.remote.clear_faults();
    pair.remote.put_directly("茶.md", "第一段\n我新写的一句\n别处接着写的\n第二段\n");
    pair.local.put_directly("茶.md", "第一段\n我新写的一句\n\n第二段，再改\n");
    assert!(pair.sync().await.is_clean());
    assert_eq!(pair.here("茶.md").as_deref(), Some("第一段\n我新写的一句\n别处接着写的\n第二段，再改\n"));
}

/// 没写成，别处却正好写了差不多的开头。不能当成是在我那一版上改的，那样我写的就没了。
#[tokio::test]
async fn 没听到回音其实没写成的不会当成写成了() {
    let pair = Pair::with_notes(0).await;
    pair.local.put_directly("茶.md", "很长的一行，两边原来都有这几句话");
    pair.sync().await;
    pair.local.put_directly("茶.md", "很长的一行，两边原来都有这几句话，后面是电脑写的半句\n");
    // 列目录时恰好是空的，写过去又没有回音：基线没了，只剩下“打算写什么”。
    pair.remote.set_faults(|op, _| match op {
        "list" => Some(Fault::EmptyList),
        "write" => Some(Fault::ReplyLost),
        _ => None,
    });
    pair.remote.put_directly("茶.md", "很长的一行，两边原来都有这几句话\n下一行是手机写的\n");
    pair.sync().await;
    pair.remote.clear_faults();
    pair.sync().await;
    pair.sync().await;
    let all: String = pair.local.dump().values().map(text).collect();
    assert!(all.contains("后面是电脑写的半句") && all.contains("下一行是手机写的"), "{all}");
}

#[tokio::test]
async fn 新建后回应丢了再删掉或改名也认得是自己的() {
    let pair = Pair::with_notes(1).await;
    pair.local.put_directly("删.md", "# 删\n");
    pair.local.put_directly("改名.md", "# 改名\n");
    pair.remote.set_faults(|op, _| (op == "write").then_some(Fault::ReplyLost));
    pair.sync().await;
    pair.remote.clear_faults();
    assert_eq!(pair.remote.dump().len(), 3, "其实都写进去了");
    pair.local.remove_directly("删.md");
    pair.local.remove_directly("改名.md");
    pair.local.put_directly("新名.md", "# 改名\n");
    assert!(pair.sync().await.is_clean());
    let names: Vec<_> = pair.remote.dump().into_keys().collect();
    assert_eq!(names, ["新名.md", "笔记/0.md"], "删掉的没有回来，改名的没有变成两份");
    assert_eq!(pair.local.dump().into_keys().collect::<Vec<_>>(), names);
}

#[tokio::test]
async fn 没有改动就不产生任何写入() {
    let pair = Pair::with_notes(8).await;
    let before = (pair.remote.traffic(), pair.local.traffic().1);
    let report = pair.sync().await;
    assert!(report.is_clean() && report.actions.is_empty());
    assert_eq!((pair.remote.traffic(), pair.local.traffic().1), before);
}

#[tokio::test]
async fn 说好只看的来源一个字都不写() {
    let mut pair = Pair::new();
    pair.options.write_back = false;
    pair.remote.put_directly("茶.md", "一\n");
    pair.sync().await;
    pair.local.put_directly("茶.md", "一\n本地加的\n");
    pair.local.put_directly("新.md", "新\n");
    let report = pair.sync().await;
    let mut waiting: Vec<_> = report.waiting.iter().map(RelPath::to_string).collect();
    waiting.sort();
    assert_eq!(waiting, ["新.md", "茶.md"]);
    assert_eq!(pair.there("茶.md").as_deref(), Some("一\n"), "一个字都不写");

    // 对方的更新照样并进来。
    pair.remote.put_directly("茶.md", "零\n一\n");
    pair.sync().await;
    assert_eq!(pair.here("茶.md").as_deref(), Some("零\n一\n本地加的\n"));

    pair.options.write_back = true;
    assert!(pair.sync().await.is_clean());
    assert_eq!(pair.there("茶.md").as_deref(), Some("零\n一\n本地加的\n"));
}

/// 两台设备共用一台只能先看再写的老服务器。
fn old_server() -> (Pair, Pair) {
    let clock = ManualClock::at(1_000_000);
    let remote = MemorySource::new("老 NAS")
        .write_mode(WriteMode::CompareThenWrite)
        .tearing()
        .telling_time(Arc::new(clock.clone()));
    let device =
        |name| Pair { remote: remote.clone(), clock: clock.clone(), options: Options::new(name), ..Pair::new() };
    (device("电脑"), device("手机"))
}

/// 手机看的时候还没有电脑刚写的那一版，写下去正好盖在上面。
#[tokio::test]
async fn 晚到的写入盖掉了刚写的会自己补回来() {
    let (mac, phone) = old_server();
    let start = "# 茶\n\n第一段\n\n第二段\n";
    mac.local.put_directly("茶.md", start);
    mac.sync().await;
    phone.sync().await;
    mac.local.put_directly("茶.md", start.replace("第一段", "第一段，电脑加的"));
    let report = mac.sync().await;
    assert!(report.look_again_ms.is_some(), "写过去的还要回头再看一眼");
    mac.clock.advance(2_000);
    let late = start.replace("第二段", "第二段，手机加的");
    mac.remote.put_directly("茶.md", late.clone());
    phone.local.put_directly("茶.md", late);

    let both = "# 茶\n\n第一段，电脑加的\n\n第二段，手机加的\n";
    let report = mac.sync().await;
    assert_eq!(report.actions, [Action::Merged(p("茶.md")), Action::Pushed(p("茶.md"))]);
    phone.sync().await;
    assert_eq!((mac.here("茶.md").as_deref(), phone.here("茶.md").as_deref()), (Some(both), Some(both)));
    let quiet = [mac.sync().await, phone.sync().await, mac.sync().await];
    assert!(quiet.iter().all(|r| r.is_clean() && r.actions.is_empty() && r.look_again_ms.is_none()), "{quiet:?}");
}

/// 上面那种补救不能把别人有意删掉的又放回来。
#[tokio::test]
async fn 看过第二眼以后别处删掉的就是删掉了() {
    let (mac, phone) = old_server();
    mac.local.put_directly("茶.md", "一\n二\n");
    mac.sync().await;
    phone.sync().await;
    mac.local.put_directly("茶.md", "一\n电脑加的\n二\n");
    mac.sync().await;
    mac.sync().await;
    phone.sync().await;
    phone.local.put_directly("茶.md", "一\n二\n");
    phone.sync().await;
    mac.sync().await;
    assert_eq!(mac.here("茶.md").as_deref(), Some("一\n二\n"));

    // 写完就合上了电脑，手机过了很久才删。
    mac.local.put_directly("茶.md", "一\n又加的\n二\n");
    mac.sync().await;
    mac.clock.advance(3_600_000);
    phone.sync().await;
    phone.local.put_directly("茶.md", "一\n二\n");
    phone.sync().await;
    mac.sync().await;
    assert_eq!(mac.here("茶.md").as_deref(), Some("一\n二\n"));
}

#[tokio::test]
async fn 删的人没看见刚写的就不跟着删() {
    let (mac, phone) = old_server();
    mac.local.put_directly("茶.md", "一\n");
    mac.sync().await;
    mac.sync().await;
    mac.local.put_directly("茶.md", "一\n刚加的\n");
    mac.sync().await;
    mac.remote.remove_directly("茶.md");
    let engine = Engine::with_clock(
        Arc::new(mac.local.clone()),
        Arc::new(mac.remote.clone()),
        Arc::clone(&mac.state),
        mac.options.clone(),
        Arc::new(mac.clock.clone()),
    );
    let report = engine.run(&Cancel::default()).await.unwrap();
    assert_eq!(report.actions, [Action::Pushed(p("茶.md")), Action::Restored(p("茶.md"))]);
    // 看过第二眼以后再删，就是真的不要了。
    mac.sync().await;
    phone.sync().await;
    phone.local.remove_directly("茶.md");
    let report = phone.sync().await;
    phone.engine().approve(&report.held[0]).unwrap();
    phone.sync().await;
    let report = mac.sync().await;
    mac.engine().approve(&report.held[0]).unwrap();
    mac.sync().await;
    assert!(mac.local.dump().is_empty() && mac.remote.dump().is_empty());
}

#[tokio::test]
async fn 两台同时新建同一篇后写的不会盖掉先写的() {
    let (mac, _) = old_server();
    mac.local.put_directly("日记.md", "# 今天\n\n## 早\n\n## 晚\n电脑写的\n");
    mac.local.put_directly("便签.md", "买茶\n");
    mac.sync().await;
    mac.remote.put_directly("日记.md", "# 今天\n\n## 早\n手机写的\n\n## 晚\n");
    mac.remote.put_directly("便签.md", "修灯\n");
    mac.sync().await;
    assert_eq!(mac.there("日记.md").as_deref(), Some("# 今天\n\n## 早\n手机写的\n\n## 晚\n电脑写的\n"));
    let notes: Vec<String> = mac.remote.dump().values().map(text).filter(|t| !t.contains("今天")).collect();
    assert!(notes.len() == 2 && notes.contains(&"买茶\n".to_owned()) && notes.contains(&"修灯\n".to_owned()));
}

/// 有的服务器断在半路会留下前半截。写的那台要认得出来，别的设备不能以为后半篇被删了。
#[tokio::test]
async fn 只传了一半的会补完别的设备也不会照着删() {
    let (mac, phone) = old_server();
    let start = "# 茶\n\n第一段\n\n第二段\n\n第三段\n\n第四段\n";
    let picture: Bytes = (0..4_000u32).flat_map(u32::to_le_bytes).collect::<Vec<_>>().into();
    mac.local.put_directly("茶.md", start);
    mac.sync().await;
    phone.sync().await;
    let longer = start.replace("第一段", "第一段，又加了几个字");
    mac.local.put_directly("茶.md", longer.clone());
    mac.local.put_directly("图.png", picture.clone());
    mac.remote.set_faults(|op, _| (op == "write").then_some(Fault::Cut));
    assert!(!mac.sync().await.is_clean());
    mac.remote.clear_faults();
    assert!(mac.remote.dump()["茶.md"].len() < start.len());

    let report = phone.sync().await;
    assert_eq!((report.blocked.len(), phone.here("茶.md").as_deref()), (1, Some(start)), "{report:?}");
    // 电脑上后来又写了些，照样接得上。
    let longest = longer.replace("第四段", "第四段，再加");
    mac.local.put_directly("茶.md", longest.clone());
    mac.sync().await;
    phone.sync().await;
    for pair in [&mac, &phone] {
        assert_eq!(pair.here("茶.md").as_ref(), Some(&longest));
        assert_eq!(pair.local.dump().get("图.png"), Some(&picture));
        assert_eq!(pair.local.dump().len(), 2, "没有多出副本");
    }

    // 写的那台一直没回来，等久了就当是真的。
    phone.remote.put_directly("茶.md", longest[..longest.find("几个字").unwrap()].to_owned());
    phone.sync().await;
    assert_eq!(phone.here("茶.md").as_ref(), Some(&longest));
    phone.clock.advance(11 * 60_000);
    phone.sync().await;
    assert_ne!(phone.here("茶.md").as_ref(), Some(&longest));
}

/// 别的设备等不及，在那半截上接着写了。写的那台回来以后，后半篇要补得回来。
#[tokio::test]
async fn 别处在半截上接着写后半篇也补得回来() {
    let (mac, phone) = old_server();
    let start = "# 茶\n\n第一段原来的话\n\n第二段原来的话\n\n第三段原来的话\n";
    mac.local.put_directly("茶.md", start);
    mac.sync().await;
    phone.sync().await;
    let longer = start.replace("第一段原来的话\n", "第一段原来的话\n电脑新写的一整句话\n");
    mac.local.put_directly("茶.md", longer.clone());
    mac.remote.set_faults(|op, _| (op == "write").then_some(Fault::Lost));
    mac.sync().await;
    mac.remote.clear_faults();
    // 断在电脑新写的那一句快写完的地方。
    let cut = longer.find("整句话").unwrap();
    mac.remote.put_directly("茶.md", longer[..cut].to_owned());
    phone.clock.advance(11 * 60_000);
    phone.sync().await;
    let halfway = phone.here("茶.md").unwrap();
    assert!(!halfway.contains("第三段"), "等久了就当是真的");
    phone.local.put_directly("茶.md", halfway.replace("第一段原来的话", "第一段手机改过的话"));
    phone.sync().await;
    // 看着还是半截，电脑也要等一等才取。
    mac.clock.advance(11 * 60_000);
    for _ in 0..3 {
        mac.sync().await;
        phone.sync().await;
    }
    for pair in [&mac, &phone] {
        let all: String = pair.local.dump().values().map(text).collect();
        for words in ["手机改过", "电脑新写的一整句话", "第二段原来的话", "第三段原来的话"] {
            assert!(all.contains(words), "{words}不见了：{all}");
        }
    }
}

/// 断在一句快写完的地方，别的设备又拿自己手上那份接了上去：看着头尾都在，中间少了几个字。
#[tokio::test]
async fn 只断掉几个字也补得回来() {
    let (mac, phone) = old_server();
    let start = "# 茶\n\n第一段原来的话\n\n第二段原来的话\n";
    mac.local.put_directly("茶.md", start);
    mac.sync().await;
    phone.sync().await;
    let longer = start.replace("第一段原来的话\n", "第一段原来的话\n电脑新写的一整句话\n");
    mac.local.put_directly("茶.md", longer.clone());
    mac.remote.set_faults(|op, _| (op == "write").then_some(Fault::Lost));
    mac.sync().await;
    mac.remote.clear_faults();
    let joined = longer.replace("一整句话\n", "一整句\n手机写的话\n");
    mac.remote.put_directly("茶.md", joined);
    mac.clock.advance(11 * 60_000);
    for _ in 0..3 {
        mac.sync().await;
        phone.sync().await;
    }
    for pair in [&mac, &phone] {
        let whole = longer.replace("一整句话\n", "一整句话\n手机写的话\n");
        assert_eq!(pair.here("茶.md").unwrap(), whole);
    }
}

/// 刚写好还没来得及再看一眼，别人就把另一篇挪到了这个名字上。隔了多久才发现都一样。
#[tokio::test]
async fn 名字被另一篇占了两篇都在() {
    let (mac, _) = old_server();
    mac.local.put_directly("摘抄.md", "# 标题\n\n电脑抄的第一段话\n\n电脑抄的第二段话\n");
    mac.sync().await;
    mac.clock.advance(3_600_000);
    mac.remote.put_directly("摘抄.md", "# 标题\n\n旁路由要先关掉地址分配\n\n再改网关\n");
    let report = mac.sync().await;
    assert!(report.is_clean(), "{report:?}");
    let all: Vec<String> = mac.local.dump().values().map(text).collect();
    assert!(all.len() == 2 && all.iter().any(|t| t.contains("电脑抄的第二段话")), "{all:?}");
    assert_eq!(mac.remote.dump().len(), 2, "另存的那份也传出去了");
}

/// 副本自己又合不上时，算出来的名字就是它自己，不能存回原处又被盖掉。
#[tokio::test]
async fn 副本自己又冲突时也留得住() {
    let (mac, _) = old_server();
    mac.local.put_directly("茶.md", "甲写的\n");
    mac.remote.put_directly("茶.md", "乙写的\n");
    let report = mac.sync().await;
    let copy = report.actions.iter().find_map(|a| match a {
        Action::Clashed { copy, .. } => Some(copy.to_string()),
        _ => None,
    });
    let copy = copy.unwrap();
    let another = SyncState::in_memory().unwrap();
    let mac = Pair { state: Arc::new(another), ..mac };
    mac.remote.put_directly(&copy, "丙改成了完全不同的\n");
    mac.sync().await;
    let all: String = mac.local.dump().values().map(text).collect();
    assert!(all.contains("甲写的") && all.contains("乙写的") && all.contains("丙改成了"), "{all}");
}

/// 对方换了一版的时候正好读不出来，过了很久才读到。那时也要记得是紧挨着写的。
#[tokio::test]
async fn 紧挨着的两次写隔很久才读到也认得出来() {
    let (mac, phone) = old_server();
    let start = "# 茶\n\n第一段\n\n第二段\n";
    mac.local.put_directly("茶.md", start);
    mac.sync().await;
    phone.sync().await;
    mac.local.put_directly("茶.md", start.replace("第一段", "第一段，电脑加的"));
    mac.sync().await;
    // 电脑还没看第二眼，手机照着旧的写了下去。
    mac.remote.put_directly("茶.md", start.replace("第二段", "第二段，手机加的"));
    mac.remote.set_faults(|op, _| (op == "read").then_some(Fault::Lost));
    mac.sync().await;
    mac.remote.clear_faults();
    mac.clock.advance(3_600_000);
    mac.sync().await;
    let here = mac.here("茶.md").unwrap();
    assert!(here.contains("电脑加的") && here.contains("手机加的"), "{here}");
}

/// 不会留半截的服务器上，只剩开头一段就是有人把后面删了，不能当成没传完又补回去。
#[tokio::test]
async fn 别处从结尾删掉的不会又补回来() {
    let pair = Pair::with_notes(0).await;
    pair.local.put_directly("茶.md", "一\n二\n三\n");
    pair.sync().await;
    pair.local.put_directly("茶.md", "一\n二\n三\n四\n");
    pair.remote.set_faults(|op, _| (op == "write").then_some(Fault::Lost));
    pair.sync().await;
    pair.remote.clear_faults();
    pair.remote.put_directly("茶.md", "一\n");
    pair.sync().await;
    let there = pair.there("茶.md").unwrap();
    assert!(!there.contains('二') && !there.contains('三') && there.contains('四'), "{there}");
    assert_eq!(pair.here("茶.md"), Some(there));
}

/// 钟快了几个小时的服务器，文件永远像是刚写的。等够了就算数，不能一直等下去。
#[tokio::test]
async fn 服务器的钟不准也不会一直等() {
    let (mac, phone) = old_server();
    let start = "# 茶\n\n第一段\n\n第二段\n";
    mac.local.put_directly("茶.md", start);
    mac.sync().await;
    let ahead = ManualClock::at(phone.clock.now_ms() + 5 * 3_600_000);
    let remote = phone.remote.clone().telling_time(Arc::new(ahead));
    let phone = Pair { remote, ..phone };
    phone.sync().await;
    phone.remote.put_directly("茶.md", "# 茶\n\n第一");
    let engine = phone.engine();
    let run = async || engine.run(&Cancel::default()).await.unwrap();
    assert_eq!(run().await.blocked.len(), 1);
    phone.clock.advance(5 * 60_000);
    assert_eq!(run().await.blocked.len(), 1);
    phone.clock.advance(6 * 60_000);
    assert!(run().await.is_clean());
    assert_eq!(phone.here("茶.md").as_deref(), Some("# 茶\n\n第一"));
}

/// 边写边存时只写那一篇，不去把整个目录又列一遍。
#[tokio::test]
async fn 只写一篇时不列目录说不清的才从头来() {
    let (mac, phone) = old_server();
    for name in ["茶.md", "水.md"] {
        mac.local.put_directly(name, "一\n二\n");
    }
    mac.sync().await;
    mac.sync().await;
    phone.sync().await;
    let lists = Arc::new(std::sync::atomic::AtomicUsize::new(0));
    let count = Arc::clone(&lists);
    mac.remote.set_faults(move |op, _| {
        count.fetch_add(usize::from(op == "list"), std::sync::atomic::Ordering::Relaxed);
        None
    });
    mac.local.put_directly("茶.md", "一\n二\n三\n");
    let quick = mac.engine().touch_up(&[p("茶.md")]).await.unwrap();
    assert_eq!((quick.actions, quick.needs_run), (vec![Action::Pushed(p("茶.md"))], false));
    assert!(quick.look_again_ms.is_some());
    assert_eq!(mac.there("茶.md").as_deref(), Some("一\n二\n三\n"));
    let quick = mac.engine().touch_up(&[p("茶.md")]).await.unwrap();
    assert!(quick.actions.is_empty() && !quick.needs_run && quick.look_again_ms.is_none(), "看过第二眼，放心了");

    // 别处改过的、新建的、刚写就被换掉的，都要从头来一轮。
    mac.remote.put_directly("水.md", "零\n一\n二\n");
    mac.local.put_directly("水.md", "一\n二\n三\n");
    mac.local.put_directly("新.md", "新\n");
    for path in ["水.md", "新.md"] {
        let quick = mac.engine().touch_up(&[p(path)]).await.unwrap();
        assert!(quick.needs_run && quick.actions.is_empty(), "{path}");
    }
    assert_eq!(mac.there("水.md").as_deref(), Some("零\n一\n二\n"), "对不上就一个字都不写");
    mac.local.put_directly("茶.md", "一\n二\n三\n四\n");
    mac.engine().touch_up(&[p("茶.md")]).await.unwrap();
    mac.remote.put_directly("茶.md", "别处写的\n一\n二\n三\n");
    assert!(mac.engine().touch_up(&[]).await.unwrap().needs_run);
    assert_eq!(lists.load(std::sync::atomic::Ordering::Relaxed), 0);
    mac.sync().await;
    assert_eq!(mac.here("水.md").as_deref(), Some("零\n一\n二\n三\n"));
    assert_eq!(mac.there("茶.md").as_deref(), Some("别处写的\n一\n二\n三\n四\n"));
    assert_eq!(mac.there("新.md").as_deref(), Some("新\n"));
}

#[tokio::test]
async fn 正在编辑的文档这一轮不碰() {
    let mut pair = Pair::with_notes(2).await;
    pair.remote.put_directly("笔记/0.md", "对方改了\n");
    pair.options.busy = Arc::new(|path| path.as_str() == "笔记/0.md");
    pair.sync().await;
    assert!(pair.here("笔记/0.md").unwrap().contains("正文 0"));
    pair.options.busy = Arc::new(|_| false);
    pair.sync().await;
    assert_eq!(pair.here("笔记/0.md").as_deref(), Some("对方改了\n"));
}

#[tokio::test]
async fn 登录失效马上停下() {
    let pair = Pair::with_notes(6).await;
    for i in 0..6 {
        pair.local.put_directly(&format!("笔记/{i}.md"), "改\n");
    }
    let engine = Engine::with_clock(
        Arc::new(pair.local.clone()),
        Arc::new(LoggedOut(pair.remote.clone())),
        Arc::clone(&pair.state),
        Options { parallel: 1, ..pair.options.clone() },
        Arc::new(pair.clock.clone()),
    );
    let report = engine.run(&Cancel::default()).await.unwrap();
    assert_eq!(report.stopped.map(|e| e.code()), Some(Code::Unauthorized));
    assert_eq!(report.errors.len(), 1, "第一次被拒就停，不接着撞");
}

struct LoggedOut(MemorySource);

#[async_trait::async_trait]
impl Source for LoggedOut {
    fn fingerprint(&self) -> String {
        self.0.fingerprint()
    }
    async fn capabilities(&self) -> Result<Capabilities> {
        self.0.capabilities().await
    }
    async fn list(&self) -> Result<Listing> {
        self.0.list().await
    }
    async fn read(&self, path: &RelPath) -> Result<Object> {
        self.0.read(path).await
    }
    async fn write(&self, _: &RelPath, _: Bytes, _: Expect<'_>) -> Result<Receipt> {
        Err(Error::new(Code::Unauthorized, "登录已失效"))
    }
    async fn remove(&self, _: &RelPath, _: &Version) -> Result<()> {
        Err(Error::new(Code::Unauthorized, "登录已失效"))
    }
}

#[tokio::test]
async fn 随时能叫停() {
    let pair = Pair::with_notes(3).await;
    pair.local.put_directly("笔记/0.md", "改\n");
    let cancel = Cancel::default();
    cancel.cancel();
    let report = pair.engine().run(&cancel).await.unwrap();
    assert_eq!(report.stopped.map(|e| e.code()), Some(Code::Cancelled));
    assert!(pair.there("笔记/0.md").unwrap().contains("正文 0"));
}

#[tokio::test]
async fn 只差大小写的两个文件只同步一个并说明() {
    let mut pair = Pair::new();
    pair.local = MemorySource::new("mac").without_ids().folding_case();
    pair.remote.put_directly("README.md", "大写\n");
    pair.remote.put_directly("readme.md", "小写\n");
    let report = pair.sync().await;
    assert_eq!((pair.local.dump().len(), report.blocked.len()), (1, 1));
    assert_eq!(pair.remote.dump().len(), 2, "被挡住的那个不能因此被删");
    assert_eq!(pair.sync().await.blocked.len(), 1);
}

#[tokio::test]
async fn 真实文件夹走一遍() {
    let dir = tempfile::tempdir().unwrap();
    let (root, trash) = (dir.path().join("笔记"), dir.path().join("回收站"));
    fs::create_dir(&root).unwrap();
    let write = |name: &str, body: &str| {
        let full = root.join(name);
        fs::create_dir_all(full.parent().unwrap()).unwrap();
        fs::write(full, body).unwrap();
    };
    write("茶.md", "一\r\n二\r\n");
    write("草稿/私.md", "不要传\n");
    write(".markioignore", "草稿/\n");
    let remote = MemorySource::new("对方");
    let clock: Arc<dyn Clock> = Arc::new(markio_base::SystemClock);
    let engine = Engine::with_clock(
        Arc::new(LocalFolder::open(&root, LocalOptions { trash: Some(trash.clone()), ..Default::default() }).unwrap()),
        Arc::new(remote.clone()),
        Arc::new(SyncState::open(&dir.path().join("数据/同步.db")).unwrap()),
        Options::new("电脑"),
        clock,
    );
    let sync = || async { engine.run(&Cancel::default()).await.unwrap() };
    assert!(sync().await.is_clean());
    assert_eq!(remote.dump().keys().cloned().collect::<Vec<_>>(), [".markioignore", "茶.md"]);

    remote.put_directly("茶.md", "一\r\n二\r\n三\r\n");
    remote.put_directly("读书/水经注.md", "河水\n");
    sync().await;
    assert_eq!(fs::read(root.join("茶.md")).unwrap(), "一\r\n二\r\n三\r\n".as_bytes());
    assert!(root.join("读书/水经注.md").exists());

    remote.remove_directly("读书/水经注.md");
    sync().await;
    assert!(!root.join("读书").exists(), "空文件夹也收掉");
    assert_eq!(count_files(&trash), 1);
    assert!(root.join("草稿/私.md").exists());

    // 把整个文件夹搬走，就像外接盘被拔掉。
    fs::rename(&root, dir.path().join("拔掉")).unwrap();
    assert_eq!(engine.run(&Cancel::default()).await.unwrap_err().code(), Code::Offline);
    assert_eq!(remote.dump().len(), 2);
}

fn count_files(dir: &Path) -> usize {
    fs::read_dir(dir)
        .into_iter()
        .flatten()
        .flatten()
        .map(|e| if e.path().is_dir() { count_files(&e.path()) } else { 1 })
        .sum()
}

#[tokio::test]
async fn 来源说自己只读就绝不写() {
    struct Mirror(MemorySource);
    #[async_trait::async_trait]
    impl Source for Mirror {
        fn fingerprint(&self) -> String {
            "镜像".into()
        }
        async fn capabilities(&self) -> Result<Capabilities> {
            Ok(Capabilities { write: WriteSafety::ReadOnly, ..self.0.capabilities().await? })
        }
        async fn list(&self) -> Result<Listing> {
            self.0.list().await
        }
        async fn read(&self, path: &RelPath) -> Result<Object> {
            self.0.read(path).await
        }
        async fn write(&self, _: &RelPath, _: Bytes, _: Expect<'_>) -> Result<Receipt> {
            panic!("不该写")
        }
        async fn remove(&self, _: &RelPath, _: &Version) -> Result<()> {
            panic!("不该删")
        }
    }
    let pair = Pair::new();
    pair.remote.put_directly("a.md", "a\n");
    let engine = Engine::with_clock(
        Arc::new(pair.local.clone()),
        Arc::new(Mirror(pair.remote.clone())),
        Arc::clone(&pair.state),
        pair.options.clone(),
        Arc::new(pair.clock.clone()),
    );
    engine.run(&Cancel::default()).await.unwrap();
    pair.local.remove_directly("a.md");
    pair.local.put_directly("b.md", "b\n");
    let report = engine.run(&Cancel::default()).await.unwrap();
    assert_eq!(report.waiting.len(), 2);
}

type Look = Box<dyn Fn(Listing) -> Result<Listing> + Send + Sync>;
type Hand = Box<dyn Fn(Object) -> Object + Send + Sync>;

/// 回话不太对劲的服务器。
struct Odd {
    inner: MemorySource,
    listing: Look,
    object: Hand,
    silent: bool,
}

impl Odd {
    fn new(inner: &MemorySource) -> Self {
        Self { inner: inner.clone(), listing: Box::new(Ok), object: Box::new(|o| o), silent: false }
    }
}

#[async_trait::async_trait]
impl Source for Odd {
    fn fingerprint(&self) -> String {
        self.inner.fingerprint()
    }

    async fn capabilities(&self) -> Result<Capabilities> {
        self.inner.capabilities().await
    }

    async fn list(&self) -> Result<Listing> {
        if self.silent {
            std::future::pending::<()>().await;
        }
        (self.listing)(self.inner.list().await?)
    }

    async fn read(&self, path: &RelPath) -> Result<Object> {
        Ok((self.object)(self.inner.read(path).await?))
    }

    async fn write(&self, path: &RelPath, bytes: Bytes, expect: Expect<'_>) -> Result<Receipt> {
        self.inner.write(path, bytes, expect).await
    }

    async fn remove(&self, path: &RelPath, expect: &Version) -> Result<()> {
        self.inner.remove(path, expect).await
    }

    async fn rename(&self, from: &RelPath, to: &RelPath, expect: &Version) -> Result<Receipt> {
        self.inner.rename(from, to, expect).await
    }
}

async fn run_with(pair: &Pair, odd: Odd) -> Report {
    pair.clock.advance(60_000);
    let (local, state) = (Arc::new(pair.local.clone()), Arc::clone(&pair.state));
    let engine = Engine::with_clock(local, Arc::new(odd), state, pair.options.clone(), Arc::new(pair.clock.clone()));
    engine.run(&Cancel::default()).await.unwrap()
}

/// 服务器上有个文件夹打不开，别的文件夹里新写的照样要传上去，传不了的要说出来。
#[tokio::test]
async fn 有个文件夹列不出来不耽误别的() {
    let pair = Pair::with_notes(3).await;
    pair.remote.put_directly("账本/一月.md", "一月\n");
    pair.sync().await;
    pair.local.put_directly("新写的.md", "新\n");
    pair.local.put_directly("账本/二月.md", "二月\n");
    pair.local.put_directly("账本/一月.md", "一月改过\n");
    pair.local.remove_directly("笔记/0.md");
    pair.remote.remove_directly("笔记/1.md");
    let odd = Odd {
        listing: Box::new(|listing| {
            let mut out = ListingBuilder::new();
            for entry in listing.entries().iter().filter(|e| !e.path.as_str().starts_with("账本/")) {
                out.push(entry.clone());
            }
            out.fail_at(p("账本"), Error::new(Code::Forbidden, "没有权限"));
            Ok(out.finish())
        }),
        ..Odd::new(&pair.remote)
    };
    let report = run_with(&pair, odd).await;
    assert_eq!(report.actions, [Action::Pushed(p("新写的.md")), Action::RemovedRemote(p("笔记/0.md"))]);
    let blocked: Vec<_> = report.blocked.iter().map(|b| (b.path.as_str(), b.reason.as_str())).collect();
    let why = "账本 没列出来：没有权限";
    assert_eq!(blocked, [("账本/一月.md", why), ("账本/二月.md", why)]);
    assert!(report.partial && pair.here("笔记/1.md").is_some(), "没列全就不删本地的");
    assert!(pair.sync().await.is_clean());
    assert_eq!(pair.there("账本/一月.md").as_deref(), Some("一月改过\n"));
}

/// 版本对得上，内容却短了一截：中间的代理替断掉的服务器把话说完了。
#[tokio::test]
async fn 收到的比列出来的短就不收() {
    let pair = Pair::with_notes(0).await;
    let whole = "一\n二\n三\n四\n";
    pair.local.put_directly("茶.md", whole);
    pair.sync().await;
    pair.remote.put_directly("茶.md", format!("{whole}五\n"));
    pair.remote.put_directly("新.md", whole);
    let odd = Odd {
        object: Box::new(|object| Object { bytes: object.bytes.slice(..8), ..object }),
        ..Odd::new(&pair.remote)
    };
    let report = run_with(&pair, odd).await;
    assert_eq!(report.errors.iter().map(|(_, e)| e.code()).collect::<Vec<_>>(), [Code::Corrupt; 2]);
    assert_eq!((pair.here("茶.md").as_deref(), pair.here("新.md")), (Some(whole), None));
    assert!(pair.sync().await.is_clean());
    assert_eq!(pair.here("茶.md"), Some(format!("{whole}五\n")));
}

/// 服务器连上了却一直不回话，叫停要马上停得下来。
#[tokio::test(start_paused = true)]
async fn 服务器不回话也叫得停() {
    let pair = Pair::with_notes(1).await;
    let odd = Odd { silent: true, ..Odd::new(&pair.remote) };
    let (local, state) = (Arc::new(pair.local.clone()), Arc::clone(&pair.state));
    let engine = Engine::new(local, Arc::new(odd), state, pair.options.clone());
    let cancel = Cancel::default();
    let stop = async {
        tokio::time::sleep(std::time::Duration::from_secs(1)).await;
        cancel.cancel();
    };
    let (report, ()) = tokio::join!(engine.run(&cancel), stop);
    assert_eq!(report.unwrap().stopped.map(|e| e.code()), Some(Code::Cancelled));
    let report = engine.run(&cancel).await.unwrap();
    assert!(report.stopped.is_some() && report.actions.is_empty(), "已经叫停的不再开始");
}
