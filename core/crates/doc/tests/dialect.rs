//! 跑 `core/dialect/` 里的用例。格式见那里的 `README.md`，别的语言也读同一份。

// 测试的辅助函数断言失败也该当场停下，clippy.toml 只管得到带 `#[test]` 的函数。
#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::collections::BTreeMap;
use std::fs;
use std::path::PathBuf;

use markio_base::{RelPath, Result};
use markio_doc::codec::{self, Encoding, Format, Newline};
use markio_doc::edit::{self, Edit};
use markio_doc::links::{Catalog, Rename, Resolution, resolve, retarget};
use markio_doc::render::{Address, LinkRequest, RenderOptions};
use markio_doc::{Value, analyze, anchor, render};
use serde::Deserialize;
use serde::de::DeserializeOwned;
use serde_json::{Map, Value as Json};

fn folder() -> PathBuf {
    PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../dialect")
}

/// 不认识的字段会报错，免得写错了名字，那一项其实没检查。
#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct File<C> {
    about: String,
    cases: Vec<C>,
}

fn load<C: DeserializeOwned>(name: &str) -> Vec<C> {
    let text = fs::read_to_string(folder().join(name)).unwrap_or_else(|error| panic!("{name}：{error}"));
    let file: File<C> = serde_json::from_str(&text).unwrap_or_else(|error| panic!("{name}：{error}"));
    assert!(!file.about.is_empty() && !file.cases.is_empty(), "{name}");
    file.cases
}

/// 全部跑完再一起报，一次能看到所有不对的。
#[derive(Default)]
struct Report(Vec<String>);

impl Report {
    fn equal<T: PartialEq + std::fmt::Debug>(&mut self, place: &str, got: T, want: T) {
        if got != want {
            self.0.push(format!("{place}\n    应当是 {want:?}\n    实际是 {got:?}"));
        }
    }

    fn finish(self) {
        assert!(self.0.is_empty(), "{} 处不对：\n{}", self.0.len(), self.0.join("\n"));
    }
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct MarkdownCase {
    name: String,
    text: String,
    #[serde(default)]
    analysis: Map<String, Json>,
    aliases: Option<Vec<String>>,
    html: Option<Html>,
    public_html: Option<Html>,
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct Html {
    is: Option<String>,
    #[serde(default)]
    has: Vec<String>,
    #[serde(default)]
    lacks: Vec<String>,
}

/// 用例里约定好的地址：带“没有”的找不到，带“内部”的不可见，其余的是 `/` 加目标。
fn address(request: &LinkRequest<'_>) -> Address {
    match request.target {
        target if target.contains("没有") => Address::Missing,
        target if target.contains("内部") => Address::Hidden,
        target => Address::found(format!("/{target}")),
    }
}

/// 把 `{start, end}` 换成原文里的那段文字，用例里就不用写数字。
fn with_text(value: Json, source: &str) -> Json {
    match value {
        Json::Object(map) => {
            let at = |key| map.get(key).and_then(Json::as_u64).and_then(|at| usize::try_from(at).ok());
            match (map.len(), at("start"), at("end")) {
                (2, Some(start), Some(end)) => source.get(start..end).expect("位置切在了字中间").into(),
                _ => map.into_iter().map(|(key, value)| (key, with_text(value, source))).collect(),
            }
        }
        Json::Array(items) => items.into_iter().map(|item| with_text(item, source)).collect(),
        other => other,
    }
}

/// 写了的字段要相等，没写的不管；列表的个数和顺序要一致。
fn compare(want: &Json, got: &Json, place: &str, report: &mut Report) {
    match (want, got) {
        (Json::Object(want), Json::Object(got)) => {
            for (key, want) in want {
                let place = format!("{place}.{key}");
                match got.get(key) {
                    Some(got) => compare(want, got, &place, report),
                    None => report.0.push(format!("{place}\n    没有这个字段")),
                }
            }
        }
        (Json::Array(want), Json::Array(got)) if want.len() == got.len() => {
            let pairs = want.iter().zip(got).enumerate();
            pairs.for_each(|(at, (want, got))| compare(want, got, &format!("{place}[{at}]"), report));
        }
        (Json::Number(want), Json::Number(got)) => report.equal(place, got.as_f64(), want.as_f64()),
        _ => report.equal(place, got, want),
    }
}

fn check_html(want: Option<&Html>, got: &str, place: &str, report: &mut Report) {
    let Some(want) = want else { return };
    let got = got.trim_end_matches('\n');
    if let Some(is) = &want.is {
        report.equal(place, got, is.as_str());
    }
    let wrong = want.has.iter().filter(|part| !got.contains(*part)).map(|part| format!("缺少 {part}"));
    let wrong = wrong.chain(want.lacks.iter().filter(|part| got.contains(*part)).map(|part| format!("不该有 {part}")));
    wrong.for_each(|what| report.0.push(format!("{place}\n    {what}\n    实际是 {got}")));
}

#[test]
fn 解析和渲染() {
    let mut report = Report::default();
    let mut files: Vec<_> =
        fs::read_dir(folder().join("markdown")).unwrap().map(|file| file.unwrap().file_name()).collect();
    files.sort();
    assert!(files.len() >= 10, "用例文件少了");
    for file in files {
        let file = file.into_string().unwrap();
        for case in load::<MarkdownCase>(&format!("markdown/{file}")) {
            let place = format!("{file}「{}」", case.name);
            let checks = !case.analysis.is_empty() || case.html.is_some() || case.public_html.is_some();
            assert!(checks || case.aliases.is_some(), "{place} 什么都没检查");
            let got = analyze(&case.text);
            if let Some(aliases) = &case.aliases {
                let front = got.front.as_ref().map(|front| front.aliases()).unwrap_or_default();
                report.equal(&format!("{place}.aliases"), &front, aliases);
            }
            let got = with_text(serde_json::to_value(&got).unwrap(), &case.text);
            compare(&Json::Object(case.analysis), &got, &place, &mut report);
            let private = render(&case.text, &RenderOptions::private(&address));
            check_html(case.html.as_ref(), &private, &format!("{place}.html"), &mut report);
            let public = render(&case.text, &RenderOptions::public(&address));
            check_html(case.public_html.as_ref(), &public, &format!("{place}.public_html"), &mut report);
        }
    }
    report.finish();
}

fn path(text: &str) -> RelPath {
    RelPath::parse(text).unwrap()
}

fn catalog(files: &[String], aliases: &BTreeMap<String, Vec<String>>) -> Catalog {
    let mut catalog: Catalog = files.iter().map(|file| path(file)).collect();
    for (file, names) in aliases {
        assert!(files.contains(file), "{file} 不在清单里");
        names.iter().for_each(|name| catalog.add_alias(name, path(file)));
    }
    catalog
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct ResolveCase {
    name: String,
    files: Vec<String>,
    #[serde(default)]
    aliases: BTreeMap<String, Vec<String>>,
    from: String,
    /// 目标，和应当找到的路径：一个是唯一，几个是有歧义，没有是找不到。
    targets: BTreeMap<String, Vec<String>>,
}

#[test]
fn 链接指到哪里() {
    let mut report = Report::default();
    for case in load::<ResolveCase>("resolve.json") {
        let catalog = catalog(&case.files, &case.aliases);
        for (target, want) in case.targets {
            let got = match resolve(&target, &path(&case.from), &catalog).unwrap() {
                Resolution::Found(path) => vec![path.to_string()],
                Resolution::Ambiguous(paths) => paths.iter().map(RelPath::to_string).collect(),
                Resolution::Missing => vec![],
            };
            report.equal(&format!("resolve.json「{}」{target:?}", case.name), got, want);
        }
    }
    report.finish();
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct RenameCase {
    name: String,
    files: Vec<String>,
    #[serde(default)]
    aliases: BTreeMap<String, Vec<String>>,
    from: String,
    to: String,
    /// 改名之前的路径，和改动前后的内容。
    documents: BTreeMap<String, [String; 2]>,
}

#[test]
fn 改名以后链接怎么写() {
    let mut report = Report::default();
    for case in load::<RenameCase>("rename.json") {
        let catalog = catalog(&case.files, &case.aliases);
        let rename = Rename::new(path(&case.from), path(&case.to));
        for (at, [before, after]) in &case.documents {
            let edits = retarget(before, &analyze(before).links, &path(at), &rename, &catalog).unwrap();
            let got = edit::apply(before, &edits).unwrap();
            report.equal(&format!("rename.json「{}」{at}", case.name), &got, after);
        }
    }
    report.finish();
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct EditCase {
    name: String,
    text: String,
    #[serde(rename = "do")]
    action: Action,
    result: Option<String>,
    error: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "snake_case", deny_unknown_fields)]
enum Action {
    SetField {
        key: String,
        value: Value,
    },
    RemoveField {
        key: String,
    },
    /// `task` 是第几个任务，从 0 数起。
    SetTask {
        task: usize,
        done: bool,
    },
    SetLinkTarget {
        link: usize,
        target: String,
    },
}

impl Action {
    fn edits(&self, text: &str) -> Result<Vec<Edit>> {
        let found = analyze(text);
        match self {
            Action::SetField { key, value } => edit::set_field(text, key, value),
            Action::RemoveField { key } => edit::remove_field(text, key),
            Action::SetTask { task, done } => edit::set_task(text, &found.tasks[*task], *done),
            Action::SetLinkTarget { link, target } => edit::set_link_target(text, &found.links[*link], target),
        }
    }
}

#[test]
fn 最小改动() {
    let mut report = Report::default();
    for case in load::<EditCase>("edit.json") {
        assert!(case.result.is_some() != case.error.is_some(), "{} 要写 result 或 error 其中一个", case.name);
        let got = case.action.edits(&case.text).and_then(|edits| edit::apply(&case.text, &edits));
        let error = got.as_ref().err().map(|error| error.code().as_str().to_owned());
        report.equal(&format!("edit.json「{}」", case.name), (got.ok(), error), (case.result, case.error));
    }
    report.finish();
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct AnchorCase {
    name: String,
    headings: Vec<String>,
    anchors: Vec<String>,
}

#[test]
fn 标题的锚点() {
    let mut report = Report::default();
    for case in load::<AnchorCase>("anchors.json") {
        let mut anchors = anchor::Anchors::new();
        let got: Vec<_> = case.headings.iter().map(|heading| anchors.assign(heading)).collect();
        report.equal(&format!("anchors.json「{}」", case.name), got, case.anchors);
    }
    report.finish();
}

#[derive(Deserialize)]
#[serde(deny_unknown_fields)]
struct EncodingCase {
    name: String,
    /// 十六进制，字节之间可以有空格。
    bytes: String,
    text: Option<String>,
    encoding: Option<Encoding>,
    newline: Option<Newline>,
    error: Option<String>,
    #[serde(default)]
    binary: bool,
}

fn unhex(text: &str) -> Vec<u8> {
    let digits: String = text.split_whitespace().collect();
    assert!(digits.len().is_multiple_of(2), "{text}");
    (0..digits.len()).step_by(2).map(|at| u8::from_str_radix(&digits[at..at + 2], 16).unwrap()).collect()
}

#[test]
fn 编码() {
    let mut report = Report::default();
    for case in load::<EncodingCase>("encoding.json") {
        let (bytes, place) = (unhex(&case.bytes), format!("encoding.json「{}」", case.name));
        report.equal(&format!("{place}.binary"), codec::is_binary(&bytes), case.binary);
        let got = codec::decode(&bytes);
        let error = got.as_ref().err().map(|error| error.code().as_str().to_owned());
        report.equal(&format!("{place}.error"), error, case.error);
        let Ok(got) = got else { continue };
        let (Some(encoding), Some(newline)) = (case.encoding, case.newline) else { panic!("{place} 没写格式") };
        report.equal(&format!("{place}.format"), got.format, Format { encoding, newline });
        report.equal(&format!("{place}.text"), Some(&got.text), case.text.as_ref());
        report.equal(&format!("{place} 写回去"), codec::encode(&got.text, &got.format).unwrap(), bytes);
    }
    report.finish();
}
