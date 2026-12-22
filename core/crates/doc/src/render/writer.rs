//! 往外写 HTML。标签成对、嵌套正确由这里保证，用户写坏的 HTML 影响不到后面的内容。

use super::secret::Secret;

/// 同时打开的标签最多这么多。再深的只留内容：几千层的嵌套会拖垮浏览器和净化。
const MAX_DEPTH: usize = 100;
/// 要核对显示文字的一层套一层时，最多核对这么多层，再深的不看内容就换掉，免得同一段文字
/// 反复核对。
const MAX_SECRETS: usize = 8;

/// 净化时写文字，每遇到一个 `&` 或 U+0080 到 U+00BF 之间的字（`·`、`©`、不换行空格），都会
/// 把后面的扫到下一个 `<` 或 `>` 为止。几十万个连成一片时会越来越慢，所以隔一段放一个记号
/// 让它停下，净化完再去掉。记号里的第二个字是 Unicode 规定不用来写字的，正文里有也不输出。
pub(super) const STOP: &str = "&gt;\u{FDD0}";
const STOP_EVERY: usize = 4096;

/// 标签的属性，值在加进来时就转义好。
#[derive(Default)]
pub(super) struct Attributes(String);

impl Attributes {
    pub fn class(name: &str) -> Self {
        Self::default().set("class", name)
    }

    pub fn set(mut self, name: &str, value: &str) -> Self {
        self.0.push(' ');
        self.0.push_str(name);
        self.0.push_str("=\"");
        write_text(value, &mut self.0, &mut 0, false);
        self.0.push('"');
        self
    }

    pub fn maybe(self, name: &str, value: Option<&str>) -> Self {
        match value {
            Some(value) => self.set(name, value),
            None => self,
        }
    }

    pub fn flag(mut self, name: &str, on: bool) -> Self {
        if on {
            self.0.push(' ');
            self.0.push_str(name);
        }
        self
    }
}

struct Element {
    /// 写出去的标签；太深没写出去的是空的。
    tag: &'static str,
    /// 用户写的标签叫什么；我们自己生成的是 `None`。
    user: Option<&'static str>,
    is_link: bool,
    /// 内容从哪里开始。
    start: usize,
    secret: Option<Secret>,
}

#[derive(Default)]
pub(super) struct Writer {
    out: String,
    open: Vec<Element>,
    /// 正在几层链接里面。
    links: usize,
    /// 正在几层要核对显示文字的里面。
    secrets: usize,
    /// 离上一个 `<` 或 `>` 多远了。
    run: usize,
}

impl Writer {
    pub fn finish(mut self) -> String {
        while !self.open.is_empty() {
            self.pop();
        }
        self.out
    }

    pub fn text(&mut self, text: &str) {
        write_text(text, &mut self.out, &mut self.run, false);
    }

    /// 用户直接写的 HTML 里标签之间的文字，`&nbsp;` 这样的实体照旧。
    pub fn html_text(&mut self, text: &str) {
        write_text(text, &mut self.out, &mut self.run, true);
    }

    /// 另起一行，只为输出好读。
    pub fn fresh_line(&mut self) {
        if !self.out.is_empty() && !self.out.ends_with('\n') {
            self.out.push('\n');
        }
    }

    pub fn void(&mut self, tag: &str, attributes: Attributes) {
        self.start_tag(tag, &attributes);
    }

    pub fn open(&mut self, tag: &'static str, attributes: Attributes) {
        self.push(tag, None, attributes, None);
    }

    pub fn open_block(&mut self, tag: &'static str, attributes: Attributes) {
        self.end_implied(tag);
        self.fresh_line();
        self.open(tag, attributes);
    }

    /// 链接。`tag` 可能是 `span`：指不到地方的链接没有 `href`。
    pub fn open_link(
        &mut self,
        tag: &'static str,
        user: Option<&'static str>,
        attributes: Attributes,
        secret: Option<Secret>,
    ) {
        self.push(tag, user, attributes, secret);
        if let Some(element) = self.open.last_mut() {
            element.is_link = true;
            self.links += 1;
        }
    }

    /// 关掉最近一个我们自己打开的，里面用户没关的一起关。
    pub fn close(&mut self) {
        while self.open.last().is_some_and(|element| element.user.is_some()) {
            self.pop();
        }
        self.pop();
    }

    pub fn open_user(&mut self, tag: &'static str, attributes: Attributes) {
        self.end_implied(tag);
        // 太深的直接不要，他后面写的结尾标签找不到对应的，也会略过。
        if self.accepts(tag) && self.open.len() < MAX_DEPTH {
            self.push(tag, Some(tag), attributes, None);
        }
    }

    /// 用户写的结尾标签。只能关他自己打开、又没有隔着我们的标签的，否则不理。
    pub fn close_user(&mut self, name: &str) {
        let own = self.user_elements();
        if let Some(at) = own.iter().rposition(|element| element.user == Some(name)) {
            let count = own.len() - at;
            (0..count).for_each(|_| self.pop());
        }
    }

    pub fn is_in_link(&self) -> bool {
        self.links > 0
    }

    /// 最里面那一截连着的用户标签。
    fn user_elements(&self) -> &[Element] {
        let from = self.open.iter().rposition(|element| element.user.is_none()).map_or(0, |at| at + 1);
        &self.open[from..]
    }

    fn push(&mut self, tag: &'static str, user: Option<&'static str>, attributes: Attributes, secret: Option<Secret>) {
        let tag = if self.open.len() < MAX_DEPTH { tag } else { "" };
        if !tag.is_empty() {
            self.start_tag(tag, &attributes);
        }
        self.secrets += usize::from(secret.is_some());
        self.open.push(Element { tag, user, is_link: false, start: self.out.len(), secret });
    }

    fn pop(&mut self) {
        let Some(element) = self.open.pop() else { return };
        self.links -= usize::from(element.is_link);
        if let Some(secret) = element.secret {
            if self.secrets > MAX_SECRETS || secret.shows_in_html(&self.out[element.start..].replace(STOP, "")) {
                self.out.truncate(element.start);
                self.text(&secret.instead);
            }
            self.secrets -= 1;
        }
        if !element.tag.is_empty() {
            self.out.push_str("</");
            self.out.push_str(element.tag);
            self.out.push('>');
            self.run = 0;
        }
    }

    fn start_tag(&mut self, tag: &str, attributes: &Attributes) {
        self.out.push('<');
        self.out.push_str(tag);
        self.out.push_str(&attributes.0);
        self.out.push('>');
        self.run = 0;
    }

    /// HTML 里有些结尾标签可以不写：下一个 `<li>` 开始，上一个就结束了。这里替他补上，
    /// 不然几万个没关的标签会一层套一层。
    pub fn end_implied(&mut self, tag: &str) {
        let (ends, stops): (&[&str], &[&str]) = match tag {
            "a" => (&["a"], &["td", "th", "caption"]),
            "li" => (&["li"], &["ul", "ol"]),
            "dt" | "dd" => (&["dt", "dd"], &["dl"]),
            "td" | "th" => (&["td", "th"], &["tr", "table"]),
            "tr" => (&["tr"], &["table"]),
            "thead" | "tbody" | "tfoot" => (&["thead", "tbody", "tfoot", "caption", "colgroup"], &["table"]),
            _ => (&[], &[]),
        };
        let own = self.user_elements();
        let matches = |names: &[&str], element: &Element| element.user.is_some_and(|name| names.contains(&name));
        let scope = own.iter().rposition(|element| matches(stops, element)).map_or(0, |at| at + 1);
        let specific = own[scope..].iter().position(|element| matches(ends, element)).map(|at| scope + at);
        // 段落里放不下别的块。
        let cell = own.iter().rposition(|element| matches(&["td", "th", "table"], element)).map_or(0, |at| at + 1);
        let paragraph = own[cell..].iter().position(|element| element.user == Some("p")).map(|at| cell + at);
        let first = match (specific, paragraph.filter(|_| super::raw::is_block(tag))) {
            (Some(a), Some(b)) => Some(a.min(b)),
            (a, b) => a.or(b),
        };
        let count = first.map_or(0, |at| own.len() - at);
        (0..count).for_each(|_| self.pop());
    }

    /// 表格的骨架里只能放骨架，别的浏览器会挪到表格外面去。
    fn accepts(&self, tag: &str) -> bool {
        const FRAME: &[&str] = &["table", "thead", "tbody", "tfoot", "tr", "colgroup"];
        const PARTS: &[&str] = &["caption", "colgroup", "col", "thead", "tbody", "tfoot", "tr", "td", "th"];
        !self.open.last().and_then(|element| element.user).is_some_and(|name| FRAME.contains(&name))
            || PARTS.contains(&tag)
    }
}

/// `run` 是离上一个 `<` 或 `>` 多远。`entities` 时文字里的 `&…;` 照旧。
fn write_text(text: &str, out: &mut String, run: &mut usize, entities: bool) {
    for c in text.chars() {
        *run += c.len_utf8();
        match c {
            // 不能插在 `&…;` 中间。
            ' ' | '&' | '\u{80}'..='\u{BF}' if *run >= STOP_EVERY => {
                out.push_str(STOP);
                *run = 0;
            }
            '<' | '>' => *run = 0,
            _ => {}
        }
        match c {
            '&' if !entities => out.push_str("&amp;"),
            '<' => out.push_str("&lt;"),
            '>' => out.push_str("&gt;"),
            '"' => out.push_str("&quot;"),
            '\u{FDD0}' => {}
            c => out.push(c),
        }
    }
}
