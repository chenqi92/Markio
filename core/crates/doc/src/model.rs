use serde::{Deserialize, Serialize};

use crate::syntax::url;

/// 原文里的一段，按 UTF-8 字节计，左闭右开，两端都落在字的边界上。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
pub struct Span {
    pub start: usize,
    pub end: usize,
}

impl Span {
    pub fn new(start: usize, end: usize) -> Self {
        Self { start, end }
    }

    pub fn of<'a>(&self, text: &'a str) -> &'a str {
        text.get(self.start..self.end).unwrap_or_default()
    }

    pub fn len(&self) -> usize {
        self.end.saturating_sub(self.start)
    }

    pub fn is_empty(&self) -> bool {
        self.len() == 0
    }
}

/// 一篇文档里除了排版以外，别处要用到的一切。
#[derive(Debug, Clone, Default, PartialEq, Serialize, Deserialize)]
pub struct Analysis {
    /// 属性里的 `title`，没有就取第一个一级标题，再没有是 `None`，由调用方用文件名。
    pub title: Option<String>,
    pub front: Option<FrontMatter>,
    pub headings: Vec<Heading>,
    pub links: Vec<Link>,
    pub tags: Vec<Tag>,
    pub tasks: Vec<Task>,
    /// 按出现顺序排好的内容块。搜索和引用出处都以块为单位。
    pub blocks: Vec<Block>,
}

/// 文档开头的 YAML 属性。
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct FrontMatter {
    /// 含上下两条 `---`。
    pub span: Span,
    pub fields: Vec<Field>,
}

impl FrontMatter {
    pub fn get(&self, key: &str) -> Option<&Value> {
        self.fields.iter().find(|f| f.key == key).map(|f| &f.value)
    }

    /// `aliases` 或 `alias` 里写的别名，可以是列表，也可以是逗号隔开的一行。
    pub fn aliases(&self) -> Vec<String> {
        let named = |f: &&Field| ["aliases", "alias"].iter().any(|name| f.key.eq_ignore_ascii_case(name));
        let mut aliases: Vec<String> = Vec::new();
        for field in self.fields.iter().filter(named) {
            match &field.value {
                Value::List(items) => aliases.extend(items.iter().cloned()),
                Value::Text(line) => aliases.extend(line.split([',', '，']).map(str::to_owned)),
                _ => {}
            }
        }
        aliases.iter().map(|name| name.trim().to_owned()).filter(|name| !name.is_empty()).collect()
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct Field {
    pub key: String,
    pub value: Value,
    /// 整个字段，从键名到值的末尾，不含行尾换行。
    pub span: Span,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(untagged)]
pub enum Value {
    Bool(bool),
    Number(f64),
    Text(String),
    List(Vec<String>),
    /// 看不懂的写法原样留着，既不丢也不改。
    Raw {
        raw: String,
    },
}

impl Value {
    pub fn as_text(&self) -> Option<&str> {
        match self {
            Value::Text(t) => Some(t),
            _ => None,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Heading {
    pub level: u8,
    /// 去掉标记以后的文字。
    pub text: String,
    /// 跳转用的锚点，同一篇里不重复。
    pub anchor: String,
    pub span: Span,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum LinkKind {
    /// `[[目标#标题|显示]]`
    Wiki,
    /// `![[目标]]`
    Embed,
    /// `[显示](目标)` 以及引用式链接
    Markdown,
    /// `![说明](目标)`
    Image,
    /// `<https://…>` 或裸网址
    Auto,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Link {
    pub kind: LinkKind,
    /// 解码后的目标，不含 `#` 后面的部分。同一篇内的 `[[#标题]]` 这里是空的。
    pub target: String,
    pub anchor: Option<String>,
    /// 显示出来的文字。套在别的图片说明里的图片不显示，没有。
    pub label: Option<String>,
    pub span: Span,
    /// 原文里目标那几个字的位置，改链接只替换这一段。引用式链接指向定义处。
    pub target_span: Span,
}

impl Link {
    /// 网址、邮箱这些站外地址，不归链接解析规则管。
    pub fn is_external(&self) -> bool {
        match self.kind {
            LinkKind::Wiki | LinkKind::Embed => url::is_full(&self.target),
            _ => url::has_scheme(&self.target),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Tag {
    /// 不带 `#`，层级用 `/` 分隔。
    pub name: String,
    pub span: Span,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Task {
    pub done: bool,
    pub text: String,
    pub span: Span,
    /// 方括号里那一个字符的位置，勾选只改它。
    pub mark: Span,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum BlockKind {
    Heading,
    Paragraph,
    ListItem,
    Quote,
    Callout,
    Code,
    Table,
    Math,
    Diagram,
    Html,
    Footnote,
    /// 含账号密码的块。绝不进索引、AI、分享和发布。
    Credential,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct Block {
    pub kind: BlockKind,
    /// 去掉标记以后的纯文字，给搜索和引用用。
    pub text: String,
    /// 所在小节：`headings` 里的下标。第一个标题之前是 `None`。
    pub section: Option<usize>,
    pub span: Span,
}
