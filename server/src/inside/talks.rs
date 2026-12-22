//! 坐席用的：会话、草稿、核对、缺口。
//!
//! 能写的人才看得到访客说了什么。系统只拟稿，发出去的每一句都要有人点。

use axum::Router;
use axum::extract::{Path, Query, State};
use axum::http::StatusCode;
use axum::response::{IntoResponse, Json};
use axum::routing::{get, post, put};
use markio_base::{Code, Error, RelPath};
use markio_desk::{Claim, Match, Private, check, draft, redact};
use serde::{Deserialize, Serialize};

use super::{Inside, Signed};
use crate::desk::{Asked, Gap, Kind, Line, Numbers, Talk};
use crate::http::Reply;
use crate::library::{Change, Need};
use crate::link::Cite;
use crate::members::Role;
use crate::presence::Present;
use crate::shelf::Hit;

const LONGEST: usize = 10_000;
/// 拟稿时看这么多段。
const SOURCES: usize = 4;

pub fn routes() -> Router<Inside> {
    Router::new()
        .route("/api/talks", get(talks))
        .route("/api/talks/{id}", get(talk))
        .route("/api/talks/{id}/replies", post(reply))
        .route("/api/talks/{id}/notes", post(note))
        .route("/api/talks/{id}/done", post(done))
        .route("/api/talks/{id}/draft", get(suggest))
        .route("/api/talks/{id}/here", put(here).delete(leave))
        .route("/api/check", post(claims))
        .route("/api/gaps", get(gaps).post(record))
        .route("/api/gaps/{id}", get(gap))
        .route("/api/gaps/{id}/join", post(join))
        .route("/api/gaps/{id}/closed", post(close))
        .route("/api/gaps/{id}/write", post(start_writing))
        .route("/api/gaps/{id}/tell", post(tell))
        .route("/api/numbers", get(numbers))
}

/// 访客的话只给能回复的人看。
pub(super) fn staff(who: &Signed) -> Reply<()> {
    if who.member.role >= Role::Editor {
        return Ok(());
    }
    Err(Error::new(Code::Forbidden, "只有编辑可以"))?
}

#[derive(Deserialize)]
struct Which {
    #[serde(default)]
    done: bool,
}

async fn talks(State(inside): State<Inside>, who: Signed, Query(q): Query<Which>) -> Reply<Json<Vec<Talk>>> {
    staff(&who)?;
    Ok(Json(inside.desk.talks(q.done).await?))
}

#[derive(Serialize)]
struct Whole {
    #[serde(flatten)]
    talk: Talk,
    lines: Vec<Line>,
    /// 除了自己，还有谁开着这一段。
    here: Vec<Present>,
}

async fn talk(State(inside): State<Inside>, who: Signed, Path(id): Path<String>) -> Reply<Json<Whole>> {
    staff(&who)?;
    let (talk, lines) = inside.desk.talk(&id).await?;
    let here = inside.desk.presence.others(&id, who.member.id);
    Ok(Json(Whole { talk, lines, here }))
}

#[derive(Deserialize)]
struct Here {
    /// 正在写回复。
    #[serde(default)]
    writing: bool,
}

/// 开着这一段的客户端十来秒报一次，免得两个人重复回复。顺便告诉他还有谁在。
async fn here(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
    Json(form): Json<Here>,
) -> Reply<Json<Vec<Present>>> {
    staff(&who)?;
    inside.desk.must_exist(&id).await?;
    inside.desk.presence.here(&id, &who.member, who.session, form.writing);
    Ok(Json(inside.desk.presence.others(&id, who.member.id)))
}

async fn leave(State(inside): State<Inside>, who: Signed, Path(id): Path<String>) -> Reply<StatusCode> {
    staff(&who)?;
    inside.desk.presence.leave(&id, who.session);
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize)]
struct NewReply {
    text: String,
    /// 看到第几句了。后面访客又说了话、同事已经回了，就不发，返回冲突。看过以后还要发，带上
    /// 新的编号再来一次。
    after: i64,
    #[serde(default)]
    cites: Vec<Source>,
    /// 里面像是有密钥，看过了，还是要发。
    #[serde(default)]
    sure: bool,
}

#[derive(Deserialize)]
struct Source {
    slug: String,
    locale: String,
    anchor: Option<String>,
}

async fn reply(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
    Json(form): Json<NewReply>,
) -> Reply<impl IntoResponse> {
    staff(&who)?;
    let text = said(&form.text, form.sure)?;
    let cites = cite(&inside, form.cites)?;
    let line = inside.desk.reply(&id, (who.member.id, who.member.name), text, cites, Some(form.after)).await?;
    Ok((StatusCode::CREATED, Json(line)))
}

/// 只能引用已经公开的文章，访客点得开。标题由这里填，不信客户端的。
fn cite(inside: &Inside, sources: Vec<Source>) -> Result<Vec<Cite>, Error> {
    let shelf = inside.articles.shelf();
    let found = |s: Source| {
        let card = shelf.article(&s.slug, Some(&s.locale)).filter(|c| c.locale == s.locale);
        let card = card.ok_or_else(|| Error::invalid(format!("引用的文章没有公开：{}", s.slug)))?;
        Ok(Cite { slug: card.slug.clone(), locale: card.locale.clone(), title: card.title.clone(), anchor: s.anchor })
    };
    sources.into_iter().map(found).collect()
}

fn said(text: &str, sure: bool) -> Result<String, Error> {
    let text = text.trim();
    let length = text.chars().count();
    if length == 0 || length > LONGEST {
        return Err(Error::invalid(format!("内容要在 1 到 {LONGEST} 个字之间")));
    }
    if !sure && redact(text).1.contains(&Private::Secret) {
        return Err(Error::invalid("里面像是有密钥，确认能给对方看再发"));
    }
    Ok(text.to_owned())
}

#[derive(Deserialize)]
struct Text {
    text: String,
}

async fn note(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
    Json(form): Json<Text>,
) -> Reply<StatusCode> {
    staff(&who)?;
    inside.desk.note(&id, who.member.id, said(&form.text, true)?).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize)]
struct Done {
    done: bool,
}

async fn done(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
    Json(form): Json<Done>,
) -> Reply<StatusCode> {
    staff(&who)?;
    inside.desk.finish(&id, form.done).await?;
    Ok(StatusCode::NO_CONTENT)
}

/// 拟好的一份草稿。
#[derive(Serialize)]
struct Draft {
    /// 在公开的文章里对得上多少。`nothing` 就是没写过。
    #[serde(rename = "match")]
    how: Match,
    text: String,
    /// 草稿逐句的依据，`claims[i].support` 里的编号指向 `sources`。
    claims: Vec<Claim>,
    sources: Vec<Hit>,
}

/// 从公开的文章里摘原句拼成草稿，一个字不编。没有依据就给空的。
async fn suggest(State(inside): State<Inside>, who: Signed, Path(id): Path<String>) -> Reply<Json<Draft>> {
    staff(&who)?;
    let (talk, lines) = inside.desk.talk(&id).await?;
    let question = asking(&lines);
    let shelf = inside.articles.shelf();
    let (how, sources) = shelf.find(&question, shelf.locale(&talk.locale), SOURCES);
    let texts: Vec<&str> = sources.iter().map(|s| s.text.as_str()).collect();
    let picked = if how == Match::Clear { draft(&question, &texts) } else { vec![] };
    let mut text = String::new();
    let mut last = None;
    for (source, span) in picked {
        // 换了一份材料就另起一段。
        if last.is_some_and(|l| l != source) {
            text.push_str("\n\n");
        }
        text.push_str(&texts[source][span]);
        last = Some(source);
    }
    let claims = check(&text, &texts);
    Ok(Json(Draft { how, text, claims, sources }))
}

/// 访客最后一次开口说的全部：上一次有人回复之后的那几句。
fn asking(lines: &[Line]) -> String {
    let since = lines.iter().rposition(|l| l.kind == Kind::Reply).map_or(0, |i| i + 1);
    let recent: Vec<&str> =
        lines[since..].iter().filter(|l| l.kind == Kind::Visitor).map(|l| l.text.as_str()).collect();
    if recent.is_empty() {
        let last = lines.iter().rfind(|l| l.kind == Kind::Visitor);
        return last.map(|l| l.text.clone()).unwrap_or_default();
    }
    recent.join("\n")
}

#[derive(Deserialize)]
struct ToCheck {
    text: String,
    sources: Vec<String>,
}

/// 逐句看有没有依据。坐席边改边问，没有依据的画波浪线。
async fn claims(who: Signed, Json(form): Json<ToCheck>) -> Reply<Json<Vec<Claim>>> {
    staff(&who)?;
    if form.text.chars().count() > LONGEST || form.sources.len() > 20 {
        return Err(Error::invalid("太长了").into());
    }
    let sources: Vec<&str> = form.sources.iter().map(String::as_str).collect();
    Ok(Json(check(&form.text, &sources)))
}

// ---------- 缺口 ----------

async fn gaps(State(inside): State<Inside>, who: Signed) -> Reply<Json<Vec<Gap>>> {
    staff(&who)?;
    Ok(Json(inside.desk.gaps().await?))
}

#[derive(Serialize)]
struct GapView {
    #[serde(flatten)]
    gap: Gap,
    asked: Vec<Asked>,
    /// 可能是同一件事，由人来并。
    similar: Vec<Gap>,
}

async fn gap(State(inside): State<Inside>, who: Signed, Path(id): Path<String>) -> Reply<Json<GapView>> {
    staff(&who)?;
    let (gap, asked, similar) = inside.desk.gap(&id).await?;
    Ok(Json(GapView { gap, asked, similar }))
}

#[derive(Deserialize)]
struct NewGap {
    question: String,
    locale: String,
    talk: Option<String>,
}

#[derive(Serialize)]
struct Made {
    id: String,
}

async fn record(State(inside): State<Inside>, who: Signed, Json(form): Json<NewGap>) -> Reply<impl IntoResponse> {
    staff(&who)?;
    if let Some(talk) = &form.talk {
        inside.desk.talk(talk).await?;
    }
    let id = inside.desk.record(&form.question, &form.locale, form.talk).await?;
    Ok((StatusCode::CREATED, Json(Made { id })))
}

#[derive(Deserialize)]
struct Into {
    into: String,
}

async fn join(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
    Json(form): Json<Into>,
) -> Reply<StatusCode> {
    staff(&who)?;
    inside.desk.join(&id, &form.into).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize)]
struct Closed {
    closed: bool,
}

async fn close(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
    Json(form): Json<Closed>,
) -> Reply<StatusCode> {
    staff(&who)?;
    inside.desk.close_gap(&id, form.closed).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize)]
struct Writing {
    library: String,
    /// 新文档放哪，例如 `帮助/坚果云专业版.md`。
    path: RelPath,
    /// 已经有的回答，拿来当正文的开头。
    #[serde(default)]
    text: String,
}

/// 把缺口写成一篇草稿。大家问过的原话放在属性里，不会跟着正文公开。
async fn start_writing(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
    Json(form): Json<Writing>,
) -> Reply<impl IntoResponse> {
    staff(&who)?;
    let library = inside.libraries.for_writing(&form.library, &who.member)?;
    if !matches!(form.path.extension().as_deref(), Some("md" | "markdown")) {
        return Err(Error::invalid("文档要以 .md 结尾").into());
    }
    let (gap, asked, _) = inside.desk.gap(&id).await?;
    let text = first_page(&gap, &asked, &form.text);
    let (change, _) = library.write(&form.path, text.into(), Need::Absent, who.who()).await?;
    inside.desk.written(&id, &form.library, change.doc).await?;
    Ok((StatusCode::CREATED, Json::<Change>(change)))
}

fn first_page(gap: &Gap, asked: &[Asked], text: &str) -> String {
    // JSON 的字符串写法在 YAML 里也成立，访客写了什么都跑不出这一行。
    let quoted = |s: &str| serde_json::Value::from(s.split_whitespace().collect::<Vec<_>>().join(" ")).to_string();
    let mut words: Vec<&str> = asked.iter().map(|a| a.text.as_str()).collect();
    words.dedup();
    words.truncate(10);
    let mut page = format!("---\ntitle: {}\n", quoted(&gap.question));
    if !words.is_empty() {
        page.push_str("asked:\n");
        words.iter().for_each(|w| page.push_str(&format!("  - {}\n", quoted(w))));
    }
    page.push_str("---\n\n");
    if !text.trim().is_empty() {
        page.push_str(text.trim());
        page.push('\n');
    }
    page
}

#[derive(Deserialize)]
struct Telling {
    text: String,
    cites: Vec<Source>,
}

#[derive(Serialize)]
struct Told {
    told: usize,
}

/// 告诉问过这个问题的人。会话已经删掉的就算了。
async fn tell(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
    Json(form): Json<Telling>,
) -> Reply<Json<Told>> {
    staff(&who)?;
    let text = said(&form.text, false)?;
    let cites = cite(&inside, form.cites)?;
    let mut told = 0;
    for talk in inside.desk.askers(&id).await? {
        let me = (who.member.id, who.member.name.clone());
        match inside.desk.reply(&talk, me, text.clone(), cites.clone(), None).await {
            Ok(_) => told += 1,
            Err(e) if e.is(Code::NotFound) => {}
            Err(e) => return Err(e.into()),
        }
    }
    Ok(Json(Told { told }))
}

async fn numbers(State(inside): State<Inside>, who: Signed) -> Reply<Json<Numbers>> {
    staff(&who)?;
    Ok(Json(inside.desk.numbers().await?))
}
