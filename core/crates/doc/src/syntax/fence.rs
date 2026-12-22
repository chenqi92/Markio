//! 围栏后面那行字说明这是哪一类内容。

/// 旧版放服务器地址、账号、密码的块。
const CREDENTIAL_NAMES: &[&str] = &["server", "conn", "connection", "credential", "credentials", "cred", "secret"];

#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum Fence {
    Code(CodeInfo),
    /// 图表，值是画图引擎的统一叫法。
    Diagram(&'static str),
    Math,
    Credential,
}

#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub(crate) struct CodeInfo {
    pub lang: String,
    /// `title="a.js"`，也认 `file=`、`filename=`。
    pub title: Option<String>,
    /// `{2,4-5}` 要突出的行，原样保留。
    pub marked_lines: Option<String>,
}

pub(crate) fn classify(info: &str) -> Fence {
    if is_credential(info) {
        return Fence::Credential;
    }
    let lang = info.split([' ', '\t', '{']).next().unwrap_or_default();
    match lang.to_ascii_lowercase().as_str() {
        "mermaid" => Fence::Diagram("mermaid"),
        "chart" | "charts" | "markio-chart" => Fence::Diagram("chart"),
        "dot" | "graphviz" => Fence::Diagram("graphviz"),
        "plantuml" | "puml" => Fence::Diagram("plantuml"),
        "math" => Fence::Math,
        _ => Fence::Code(CodeInfo {
            lang: lang.to_owned(),
            title: ["title", "filename", "file"].iter().find_map(|key| attribute(info, key)),
            marked_lines: marked_lines(info),
        }),
    }
}

/// 开头的字母数字是不是账号块的名字。`server{1}`、`server:prod` 也算，宁可多藏。
fn is_credential(info: &str) -> bool {
    let info = info.trim_start();
    let end = info.find(|c: char| !c.is_ascii_alphanumeric() && !matches!(c, '-' | '_')).unwrap_or(info.len());
    CREDENTIAL_NAMES.iter().any(|name| info[..end].eq_ignore_ascii_case(name))
}

/// 一行是不是账号块的开头，返回围栏在这一行的位置、围栏字符和长度。
///
/// 前面的缩进、引用和列表符号都不看，怎么嵌套都认得出。
pub(crate) fn credential_opener(line: &str) -> Option<(usize, u8, usize)> {
    let (at, mark, len) = fence_in(line)?;
    let info = &line[at + len..];
    // 反引号后面还有反引号的是一行之内的代码，不是围栏。
    let is_fence = mark == b'~' || !info.contains('`');
    (is_fence && is_credential(info)).then_some((at, mark, len))
}

/// 一行是不是这种围栏的结尾。前面的符号同样不看。
pub(crate) fn closes(line: &str, mark: u8, len: usize) -> bool {
    fence_in(line)
        .is_some_and(|(at, found, count)| found == mark && count >= len && line[at + count..].trim().is_empty())
}

/// 一行里打头的围栏：位置、字符、长度。
fn fence_in(line: &str) -> Option<(usize, u8, usize)> {
    let fence = line.trim_start_matches(|c: char| " \t>-*+.)".contains(c) || c.is_ascii_digit());
    let mark = *fence.as_bytes().first().filter(|b| matches!(b, b'`' | b'~'))?;
    let len = fence.bytes().take_while(|&b| b == mark).count();
    (len >= 3).then_some((line.len() - fence.len(), mark, len))
}

/// `key="值"` 或 `key=值`。
fn attribute(info: &str, key: &str) -> Option<String> {
    let (at, _) = info
        .match_indices(key)
        .find(|&(at, _)| info[..at].ends_with([' ', '\t']) && info[at + key.len()..].starts_with('='))?;
    let value = &info[at + key.len() + 1..];
    let value = match value.chars().next() {
        Some(quote @ ('"' | '\'')) => value[1..].split(quote).next(),
        _ => value.split([' ', '\t', '{']).next(),
    };
    value.filter(|v| !v.is_empty()).map(str::to_owned)
}

fn marked_lines(info: &str) -> Option<String> {
    let inner = info.split_once('{')?.1.split_once('}')?.0;
    let ok = !inner.is_empty() && inner.bytes().all(|b| b.is_ascii_digit() || matches!(b, b',' | b'-' | b' '));
    ok.then(|| inner.replace(' ', ""))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 账号块的各种写法() {
        for info in ["server", "Server prod", " conn", "credential", "SECRET", "server{1}", "server:prod", "cred,x"] {
            assert_eq!(classify(info), Fence::Credential, "{info}");
        }
        for info in ["serverless", "secrets-x", "conn-string", "", "js server", "yaml"] {
            assert!(matches!(classify(info), Fence::Code(_)), "{info}");
        }
    }

    #[test]
    fn 图表和公式() {
        assert_eq!(classify("Mermaid"), Fence::Diagram("mermaid"));
        assert_eq!(classify("puml server=http://x"), Fence::Diagram("plantuml"));
        assert_eq!(classify("dot"), Fence::Diagram("graphviz"));
        assert_eq!(classify("markio-chart"), Fence::Diagram("chart"));
        assert_eq!(classify("math"), Fence::Math);
    }

    #[test]
    fn 代码块的附加说明() {
        let Fence::Code(info) = classify(r#"js title="a b.js" {2, 4-5}"#) else { panic!() };
        assert_eq!((info.lang.as_str(), info.title.as_deref()), ("js", Some("a b.js")));
        assert_eq!(info.marked_lines.as_deref(), Some("2,4-5"));
        let Fence::Code(info) = classify("rust{1} file=main.rs {x}") else { panic!() };
        assert_eq!((info.lang.as_str(), info.title.as_deref()), ("rust", Some("main.rs")));
        assert_eq!(info.marked_lines.as_deref(), Some("1"));
        let Fence::Code(info) = classify("js subtitle=x title=") else { panic!() };
        assert_eq!((info.title, info.marked_lines), (None, None));
    }

    #[test]
    fn 认出混在别处的开头() {
        assert_eq!(credential_opener("```server"), Some((0, b'`', 3)));
        assert_eq!(credential_opener("  > - 1. ~~~~ secret x"), Some((9, b'~', 4)));
        for line in ["``server``", "```server```", "```js", "server", "见 ```server", ""] {
            assert_eq!(credential_opener(line), None, "{line}");
        }
        assert!(closes("> ```` ", b'`', 3) && closes("```", b'`', 3));
        assert!(!closes("```", b'`', 4) && !closes("~~~", b'`', 3) && !closes("```js", b'`', 3));
    }
}
