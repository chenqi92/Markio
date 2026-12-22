//! 把库里的一篇文档公开到帮助中心。
//!
//! 文件是唯一真相：想不想公开，看文档开头的属性。变得更公开，一定要有人看过预览点头，点的正是
//! 他看到的那一版；变得更不公开不用点头，后台发现了马上撤下。
//!
//! 公开出去的是点头时的那一版。原文后来又改了，对外的不变，清单里标成“有改动”。

mod address;
mod again;
mod around;
mod clean;
mod draft;
mod files;
mod html;
mod page;
mod passages;
mod pictures;
mod proof;
mod store;
mod view;
mod watch;
mod wish;

use std::collections::HashSet;
use std::sync::Arc;

use markio_base::{Clock, Code, ContentHash, DocId, Error, Result};
use markio_doc::codec::decode;
use serde::Deserialize;
use tokio::sync::Mutex;

use crate::articles::{self, Article, Articles, page_body};
use crate::db::Db;
use crate::libraries::Libraries;
use crate::library::{Change, Library};
use crate::link::Card;
use again::{Renewed, again};
use around::{Around, Public};
use draft::Draft;
use files::Files;
use pictures::Pictures;
use proof::{Choice, Proof, prove};
use store::{Approved, Seen, Store, approve};
pub(crate) use view::{Entry, Preview};

pub(crate) use store::SCHEMA;

#[derive(Clone)]
pub struct Publisher {
    store: Store,
    libraries: Libraries,
    articles: Articles,
    clock: Arc<dyn Clock>,
    pictures: Pictures,
    /// 改对外内容的，一次只让一个动。看“现在公开着哪些”和真的改掉，中间不能有别人插进来。
    turn: Arc<Mutex<()>>,
}

/// 点头：看到的是哪一版，要不要顺手定一下网址和分组。
#[derive(Debug, Clone, Deserialize)]
pub(crate) struct Nod {
    /// 预览里原文的那个编号。
    pub source: ContentHash,
    /// 预览里图片的那个编号。不带就不核对图片。
    pub attachments: Option<ContentHash>,
    pub slug: Option<String>,
    /// 空的是不要分组。
    pub group: Option<String>,
}

impl Publisher {
    pub(crate) fn new(db: Db, libraries: Libraries, articles: Articles, clock: Arc<dyn Clock>) -> Self {
        Self { store: Store(db), libraries, articles, clock, pictures: Pictures::default(), turn: Arc::default() }
    }

    /// 这些库里想公开的和公开着的。
    pub(crate) async fn list(&self, libraries: &HashSet<String>) -> Result<Vec<Entry>> {
        let (wanted, around, ratings) = self.store.overview().await?;
        Ok(view::entries(wanted, &around, &ratings, libraries))
    }

    pub(crate) async fn preview(&self, library: &Library, doc: DocId) -> Result<Preview> {
        let draft = self.open(library, doc).await?;
        let draft = self.draft(library, draft, false).await?;
        let (id, around) = (library.id().to_owned(), self.store.around().await?);
        in_background(move || Ok(Preview::of(&prove(draft, &id, &around, Choice::default()), &id, &around))).await
    }

    /// 公开他看到的这一版。
    pub(crate) async fn publish(&self, library: &Library, doc: DocId, nod: Nod, by: i64) -> Result<Card> {
        let opened = self.open(library, doc).await?;
        if opened.0.hash != Some(nod.source) {
            return Err(changed("原文"));
        }
        // 读文件可能很慢，读完再排队，不耽误别的库撤下。
        let draft = self.draft(library, opened, true).await?;
        if nod.attachments.is_some_and(|seen| seen != draft.attachments()) {
            return Err(changed("用到的图片"));
        }
        let _turn = self.turn.lock().await;
        // 读完以后原文又变了，后台可能已经看过新的那一版，这时再公开旧的就没有人来撤了。
        if self.store.latest(library.id(), vec![doc]).await?.get(&doc) != Some(&draft.change.rev) {
            return Err(changed("原文"));
        }
        let around = self.store.around().await?;
        let trimmed = |text: Option<String>| text.map(|text| text.trim().to_owned());
        let choice = Choice { slug: trimmed(nod.slug).filter(|slug| !slug.is_empty()), group: trimmed(nod.group) };
        let id = library.id().to_owned();
        let (proof, around) = in_background(move || {
            let given = choice.slug.clone();
            let proof = prove(draft, &id, &around, choice);
            may_publish(&proof, given.as_deref())?;
            Ok((proof, around))
        })
        .await?;
        self.put_up(library.id(), proof, around, by).await
    }

    /// 撤下，返回原来是不是公开着。库所在的盘没接上也能撤。
    pub(crate) async fn withdraw(&self, library: &str, doc: DocId) -> Result<bool> {
        let _turn = self.turn.lock().await;
        let around = self.store.around().await?;
        let shown = around.of(library, doc).is_some();
        if shown {
            self.take_down(library, vec![doc], around).await?;
        }
        Ok(shown)
    }

    async fn put_up(&self, library: &str, proof: Proof, mut around: Around, by: i64) -> Result<Card> {
        let bodies = proof.bodies();
        let wanted = proof.wanted(library);
        let Proof { draft, title, slug, locale, group, set, .. } = proof;
        let (doc, source, attachments, goes) = (draft.change.doc, wanted.hash, wanted.attachments, draft.goes());
        let (_, page) = page_body(&set.page)?;
        let card = Card { slug: slug.text, locale, title, group, updated_ms: self.clock.now_ms(), page };
        if let Some(now) = around.of(library, doc) {
            let same = Card { updated_ms: now.card.updated_ms, ..card.clone() } == now.card;
            // 多半是上次公开成了，对方没收到回应又点了一次。
            if same && now.source == source && now.origin.as_ref().is_some_and(|(_, seen)| *seen == attachments) {
                return Ok(now.card.clone());
            }
        }
        // 后台可能还没看到这一版。别名要先记下，别的文章里用别名写的链接才找得到它。
        let seen = Seen { doc, rev: draft.change.rev, aliases: draft.wish.aliases, wanted: Some(wanted) };
        self.store.note(library, vec![seen]).await?;
        let (path, library) = (draft.change.path, library.to_owned());
        around.put(Public {
            library: library.clone(),
            doc,
            card: card.clone(),
            source,
            origin: Some((path.clone(), attachments)),
            by: None,
        });
        let renewed = self.renew(&library, Some(doc), around).await;
        let approved = Approved { library: library.clone(), doc, path, text: draft.text, attachments, goes };
        let article = Article { library: library.clone(), doc, source, card: card.clone() };
        self.articles
            .change(move |tx| {
                articles::put(tx, &article, &set.page, &bodies, by)?;
                approve(tx, &approved, &article.card.slug)?;
                save(tx, &library, &renewed)?;
                Ok(Some(()))
            })
            .await?;
        Ok(card)
    }

    /// 撤下这几篇。要先轮到自己。`around` 是撤下之前的样子。
    async fn take_down(&self, library: &str, docs: Vec<DocId>, mut around: Around) -> Result<()> {
        if docs.is_empty() {
            return Ok(());
        }
        around.drop(library, &docs);
        let renewed = self.renew(library, None, around).await;
        let library = library.to_owned();
        let work = move |tx: &rusqlite::Transaction<'_>| {
            for doc in docs {
                articles::take_down(tx, &library, doc)?;
            }
            save(tx, &library, &renewed)?;
            Ok(Some(()))
        };
        self.articles.change(work).await.map(drop)
    }

    /// 别的文章里的链接跟着变。`except` 是正要公开的那篇，它自己另有新的。这一步出了错不拦着公开和撤下。
    async fn renew(&self, library: &str, except: Option<DocId>, around: Around) -> Vec<Renewed> {
        let work = async {
            let mut approved = self.store.approved(library).await?;
            approved.retain(|one| Some(one.doc) != except);
            let (files, id) = (self.store.files(library).await?, library.to_owned());
            in_background(move || Ok(again(&id, approved, &files, &around))).await
        };
        work.await.unwrap_or_else(|e: Error| {
            tracing::warn!("别的文章里的链接没有跟着变：{e}");
            vec![]
        })
    }

    /// 从磁盘上读出这篇文档现在的样子。
    async fn open(&self, library: &Library, doc: DocId) -> Result<(Change, String)> {
        let gone = || Error::not_found("没有这篇文档");
        let path = self.store.place(library.id(), doc).await?.ok_or_else(gone)?;
        if !path.is_markdown() {
            return Err(Error::invalid("只有 Markdown 文档能公开"));
        }
        let (change, bytes) = match library.read(&path).await {
            Ok(read) => read,
            Err(e) if e.is(Code::NotFound) => return Err(gone()),
            Err(e) => return Err(e),
        };
        if change.doc != doc {
            return Err(gone());
        }
        let decoded = in_background(move || decode(&bytes).map_err(|e| Error::invalid(e.message())));
        Ok((change, decoded.await?.text))
    }

    async fn draft(&self, library: &Library, (change, text): (Change, String), whole: bool) -> Result<Draft> {
        let files = Arc::new(self.store.files(library.id()).await?);
        self.draft_with(library, files, change, text, whole).await
    }

    async fn draft_with(
        &self,
        library: &Library,
        files: Arc<Files>,
        change: Change,
        text: String,
        whole: bool,
    ) -> Result<Draft> {
        let (draft, wanted) = in_background(move || Draft::read(change, text, &files)).await?;
        Ok(draft.look(library, &self.pictures, wanted, whole).await)
    }
}

/// 能公开就什么都不返回。网址被占是冲突，换一个就行；其余的要改了原文再来。
fn may_publish(proof: &Proof, given: Option<&str>) -> Result<()> {
    if given.is_some_and(|given| given != proof.slug.text) {
        return Err(Error::invalid(format!("公开以后网址不变，还是 {}", proof.slug.text)));
    }
    if !proof.draft.wish.public {
        return Err(Error::invalid(view::NOT_WANTED));
    }
    if !proof.troubles.is_empty() {
        return Err(Error::invalid(format!("还不能公开。{}", proof.troubles.join("；"))));
    }
    proof.slug.trouble.clone().map_or(Ok(()), Err)
}

fn changed(what: &str) -> Error {
    Error::conflict(format!("{what}刚刚又变了，和你看到的不一样。重新看过预览再公开"))
}

fn save(tx: &rusqlite::Transaction<'_>, library: &str, renewed: &[Renewed]) -> Result<()> {
    renewed.iter().try_for_each(|one| articles::reset(tx, library, one.doc, &one.page, &one.bodies))
}

/// 费时的计算放到后台线程里，不占住处理网络请求的线程。
async fn in_background<T: Send + 'static>(work: impl FnOnce() -> Result<T> + Send + 'static) -> Result<T> {
    tokio::task::spawn_blocking(work).await.map_err(|e| Error::internal(format!("后台任务中断：{e}")))?
}
