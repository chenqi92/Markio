//! 点头、后台、改文件撞在一起。真的跑起来碰不上几次，所以这里不起后台，由测试决定谁先谁后。

use super::*;
use crate::library::{Need, Who};
use crate::link::Card;
use crate::publish::Nod;
use crate::{Config, Inside, Role};

const WANTS: &str = "---\npublish: true\n---\n第一版\n";

struct Stage {
    inside: Inside,
    library: Arc<Library>,
    /// 点头的人。
    by: i64,
    _data: tempfile::TempDir,
}

impl Stage {
    async fn new() -> Self {
        let data = tempfile::tempdir().unwrap();
        let inside = Inside::open(Config::new(data.path())).await.unwrap();
        let code = inside.members.invite(Role::Editor).await.unwrap();
        let home = [127, 0, 0, 1].into();
        let (_, member) = inside.members.join(&code, "林", "一二三四五六七八九十", "电脑", home).await.unwrap();
        inside.libraries.add("资料", &inside.libraries.default_folder(), None).await.unwrap();
        let library = inside.libraries.all().remove(0);
        Self { inside, library, by: member.id, _data: data }
    }

    async fn put(&self, path: &str, text: &'static str, need: Need) -> Change {
        self.library.write(&path.parse().unwrap(), text.into(), need, Who::default()).await.unwrap().0
    }

    async fn nod(&self, seen: &Change) -> Result<Card> {
        let nod = Nod { source: seen.hash.unwrap(), attachments: None, slug: None, group: None };
        self.inside.publisher.publish(&self.library, seen.doc, nod, self.by).await
    }

    async fn count(&self) -> usize {
        self.inside.articles.all().await.unwrap().len()
    }

    /// 对外的那一页，原样存着的。
    async fn page(&self, doc: DocId) -> String {
        let all = self.inside.articles.all().await.unwrap();
        let page = all.iter().find(|one| one.doc == doc).unwrap().card.page;
        String::from_utf8(self.inside.articles.blob(page).await.unwrap().unwrap().to_vec()).unwrap()
    }
}

#[tokio::test]
async fn 读完以后轮到之前又变了就不公开() {
    let stage = Stage::new().await;
    let old = stage.put("a.md", WANTS, Need::Absent).await;
    let turn = stage.inside.publisher.turn.lock().await;
    let mut nod = std::pin::pin!(stage.nod(&old));
    // 轮不到它，读完原文就停在那里等。
    assert!(tokio::time::timeout(Duration::from_millis(300), &mut nod).await.is_err());
    stage.put("a.md", "不想公开了\n", Need::Exactly(old.hash.unwrap())).await;
    drop(turn);
    assert_eq!(nod.await.unwrap_err().code(), Code::Conflict);
    assert_eq!(stage.count().await, 0);
}

#[tokio::test]
async fn 看的是旧的那一版就不能照着撤() {
    let stage = Stage::new().await;
    let old = stage.put("a.md", "还不想公开\n", Need::Absent).await;
    let new = stage.put("a.md", WANTS, Need::Exactly(old.hash.unwrap())).await;
    stage.nod(&new).await.unwrap();
    let (publisher, id) = (&stage.inside.publisher, stage.library.id());
    let gone = |rev| vec![Seen::unwanted(new.doc, rev, vec![])];
    publisher.note(id, gone(old.rev)).await.unwrap();
    assert_eq!(stage.count().await, 1, "后台看旧的那一版看得慢，这时已经点过新的了");
    publisher.note(id, gone(new.rev)).await.unwrap();
    assert_eq!(stage.count().await, 0);
}

#[tokio::test]
async fn 后台还没看到的别名点头以后就认得() {
    let stage = Stage::new().await;
    let from = "---\npublish: true\nslug: from\n---\n见 [[老名字]]\n";
    let from = stage.put("a.md", from, Need::Absent).await;
    stage.nod(&from).await.unwrap();
    assert!(!stage.page(from.doc).await.contains("/a/"), "那一篇还没写");
    let to = "---\npublish: true\nslug: to\naliases: [老名字]\n---\n内容\n";
    let to = stage.put("b.md", to, Need::Absent).await;
    stage.nod(&to).await.unwrap();
    assert!(stage.page(from.doc).await.contains("/a/to"));
}
