//! 测试共用的几个帮手。

use markio_base::{ContentHash, DocId, RelPath};
use markio_index::{Attachment, Document, Index, Visibility};

pub const HOME: &str = "本机";

pub fn path(path: &str) -> RelPath {
    RelPath::parse(path).unwrap()
}

/// 编号由位置算出来，同一个位置总是同一篇。
pub fn id(source: &str, path: &str) -> DocId {
    let hash = ContentHash::of(format!("{source}\n{path}").as_bytes()).to_string();
    format!("0{}", &hash[..25]).to_uppercase().parse().unwrap()
}

/// 解析一篇，默认是本机的内部文档。
pub fn doc(at: &str, text: &str) -> Document {
    let analysis = markio_doc::analyze(text);
    Document {
        id: id(HOME, at),
        source: HOME.into(),
        path: path(at),
        title: analysis.title.clone().unwrap_or_default(),
        hash: ContentHash::of(text.as_bytes()),
        modified_ms: 0,
        visibility: Visibility::Internal,
        analysis,
    }
}

pub fn public(document: Document) -> Document {
    Document { visibility: Visibility::Public, ..document }
}

pub fn from(source: &str, document: Document) -> Document {
    let id = id(source, document.path.as_str());
    Document { id, source: source.into(), ..document }
}

pub fn file(at: &str) -> Attachment {
    Attachment { id: id(HOME, at), source: HOME.into(), path: path(at), visibility: Visibility::Internal }
}

/// 建一个库，放进这几篇：`(路径, 正文)`。
pub fn index(documents: &[(&str, &str)]) -> Index {
    let index = Index::in_memory().unwrap();
    let documents: Vec<_> = documents.iter().map(|(at, text)| doc(at, text)).collect();
    index.put(&documents).unwrap();
    index
}
