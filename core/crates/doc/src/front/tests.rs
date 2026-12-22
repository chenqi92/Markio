use super::*;

fn front(text: &str) -> Front {
    parse(text).unwrap_or_else(|| panic!("{text:?} 应当有属性"))
}

fn value(text: &str) -> Value {
    front(&format!("---\nk: {text}\n---\n")).entries[0].value.clone()
}

fn list(items: &[&str]) -> Value {
    Value::List(items.iter().map(|s| s.to_string()).collect())
}

#[test]
fn 各种值() {
    assert_eq!(value("茶经 # 注释"), Value::Text("茶经".into()));
    assert_eq!(value("a#b"), Value::Text("a#b".into()));
    assert_eq!(value("\"a # b\" # c"), Value::Text("a # b".into()));
    assert_eq!(value("https://a.com/x#y"), Value::Text("https://a.com/x#y".into()));
    assert_eq!(value("true"), Value::Bool(true));
    assert_eq!(value("3"), Value::Number(3.0));
    assert_eq!(value("\"3\""), Value::Text("3".into()));
    assert_eq!(value("2026-12-22"), Value::Text("2026-12-22".into()));
    assert_eq!(value(""), Value::Text(String::new()));
    assert_eq!(value("# 只有注释"), Value::Text(String::new()));
    assert_eq!(value("[茶, \"b, c\", 'd', #e]"), list(&["茶", "b, c", "d", "#e"]));
    assert_eq!(value("[]"), list(&[]));
    assert_eq!(value("[a,\n  b]"), list(&["a", "b"]));
}

#[test]
fn 多行的写法() {
    assert_eq!(value("\n  - 茶\n  - \"水: 泉\" # x\n  - 'b'"), list(&["茶", "水: 泉", "b"]));
    assert_eq!(value("\n- 茶\n- #水"), list(&["茶", "#水"]), "和键对齐的列表也算");
    assert_eq!(value("|\n  第一行\n    缩进\n\n  第二行"), Value::Text("第一行\n  缩进\n\n第二行".into()));
    assert_eq!(value(">-\n  one\n  two\n\n  three"), Value::Text("one two\nthree".into()));
    assert_eq!(value("one\n  two"), Value::Text("one two".into()));
}

#[test]
fn 看不懂的原样留着() {
    for raw in ["{a: 1}", "&x 1", "*x", "!!str 1", "[a, [b]]", "[a: b]", "\"没写完", "[没写完", "\"a\" b"] {
        assert_eq!(value(raw), Value::Raw { raw: raw.into() }, "{raw}");
    }
    assert_eq!(value("\n  name: 陆羽\n  born: 733"), Value::Raw { raw: "  name: 陆羽\n  born: 733".into() });
    assert_eq!(value("\n  - name: x\n    age: 1"), Value::Raw { raw: "  - name: x\n    age: 1".into() });
}

#[test]
fn 位置切出来正好() {
    let text = "---\r\ntitle: \"茶经\"  # 注\r\ntags: [茶, 'b']\r\nempty:\r\nlist:\r\n  - x\r\n\r\n# 注释\r\nlast: 1\r\n---\r\n正文";
    let front = front(text);
    let cut = |key: &str| front.entry(key).unwrap().span.of(text);
    assert_eq!(cut("title"), "title: \"茶经\"");
    assert_eq!(cut("tags"), "tags: [茶, 'b']");
    assert_eq!(cut("empty"), "empty:");
    assert_eq!(cut("list"), "list:\r\n  - x");
    assert_eq!(cut("last"), "last: 1");
    assert_eq!(&text[front.body..], "正文");
    assert!(front.span.of(text).starts_with("---\r\n") && front.span.of(text).ends_with("\r\n---"));
    assert_eq!(&text[front.close..front.close + 3], "---");
    assert_eq!(front.entry("title").unwrap().lines.of(text), "title: \"茶经\"  # 注\r\n");
    assert_eq!(front.entry("tags").unwrap().items[1].inner.of(text), "b");
    assert!(front.has_other_lines);
}

#[test]
fn 不是属性的当正文() {
    for text in [
        "",
        "正文",
        "---",
        "---\ntitle: x",
        "---\n一段话\n---\n",
        " ---\na: 1\n---",
        "----\na: 1\n----",
        "a\n---\nb: 1\n---",
    ] {
        assert_eq!(parse(text), None, "{text:?}");
    }
}

#[test]
fn 边角情况() {
    assert!(front("---\n---").entries.is_empty());
    assert!(front("---\n\n# 只有注释\n--- \n正文").entries.is_empty());
    assert_eq!(front("\u{FEFF}---\na: 1\n---\n").entries.len(), 1);
    let old_mac = "---\ra: 1\r---\r正文";
    assert_eq!(&old_mac[front(old_mac).body..], "正文");
    let odd = front("---\n\"a b\": 1\n'c:d' : 2\nmy key: 3\nhttp://x\n中文：全角\n---");
    let keys: Vec<_> = odd.entries.iter().map(|e| e.key.as_str()).collect();
    assert_eq!(keys, ["a b", "c:d", "my key"]);
    assert!(odd.has_other_lines);
}

#[test]
fn 标签可以写成一行() {
    let words = |text: &str| front(text).tags(text).into_iter().map(|i| i.text).collect::<Vec<_>>();
    assert_eq!(words("---\ntags: 茶, 读书/唐代 #水\n---"), ["茶", "读书/唐代"], "井号前有空格，后面是注释");
    assert_eq!(words("---\nTag: \"茶、水\"\n---"), ["茶", "水"]);
    assert_eq!(words("---\ntags:\n  - 茶\n  - #水\n---"), ["茶", "#水"]);
    assert_eq!(words("---\ntags:\n---"), Vec::<String>::new());
}
