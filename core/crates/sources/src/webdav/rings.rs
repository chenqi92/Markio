//! 认出绕了圈的链接。
//!
//! 服务器上一个指回上级的链接，在 WebDAV 里看上去就是一个普通文件夹，里面又有它自己，
//! 一层套一层。两个这样的链接，每深一层就翻一倍，光靠限制深度挡不住。
//!
//! 办法是记下每一级文件夹看上去的样子。里面的样子和某个上级一模一样，多半就是同一处。
//! 正经的文件夹也可能同名套同名，所以要看有没有凭据：里面有文件，文件和文件夹自己的修
//! 改时间都对得上，见到一次就能断定；只有名字一样的，要连着见到几次才算。

use std::sync::Arc;

use markio_base::ContentHash;

use super::multistatus::{Kind, Record};

/// 光凭名字，要在上级里见过这么多次才算绕圈。
const ENOUGH: usize = 3;

/// 一个文件夹里面看上去的样子。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) struct Face {
    digest: ContentHash,
    /// 里面有文件，文件夹自己和文件的修改时间也都有。
    solid: bool,
}

impl Default for Face {
    fn default() -> Self {
        Sketch::default().finish()
    }
}

#[derive(Default)]
pub(super) struct Sketch {
    own_time: Option<i64>,
    lines: Vec<String>,
    dated_files: usize,
}

impl Sketch {
    pub fn itself(&mut self, record: &Record) {
        self.own_time = record.modified;
    }

    pub fn child(&mut self, name: &str, record: &Record) {
        self.dated_files += usize::from(record.kind == Kind::File && record.modified.is_some());
        let Record { kind, size, modified, tag, .. } = record;
        self.lines.push(format!("{name}\0{kind:?}\0{size:?}\0{modified:?}\0{tag:?}"));
    }

    pub fn finish(mut self) -> Face {
        self.lines.sort_unstable();
        let text = format!("{:?}\n{}", self.own_time, self.lines.join("\n"));
        Face { digest: ContentHash::of(text.as_bytes()), solid: self.own_time.is_some() && self.dated_files > 0 }
    }
}

/// 从根目录一路走到这里，每一级是什么样子。
pub(super) struct Trail {
    face: Face,
    above: Option<Arc<Trail>>,
}

#[derive(Debug, PartialEq, Eq)]
pub(super) enum Ring {
    No,
    /// 就是某个上级，那边已经列过了，这里不用再列。
    Sure,
    /// 像是，可没有凭据。不接着往下找，也不能说都列全了。
    Likely,
}

impl Trail {
    pub fn extend(above: Option<Arc<Trail>>, face: Face) -> (Arc<Trail>, Ring) {
        let mut seen = 0;
        let mut at = above.as_ref();
        while let Some(step) = at {
            seen += usize::from(step.face == face);
            at = step.above.as_ref();
        }
        let ring = match seen {
            0 => Ring::No,
            _ if face.solid => Ring::Sure,
            n if n < ENOUGH => Ring::No,
            _ => Ring::Likely,
        };
        (Arc::new(Trail { face, above }), ring)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn record(kind: Kind, modified: Option<i64>) -> Record {
        Record { href: String::new(), failed: None, kind, size: Some(1), modified, tag: None, id: None }
    }

    fn face(own: Option<i64>, files: &[(&str, i64)]) -> Face {
        let mut sketch = Sketch::default();
        sketch.itself(&record(Kind::Folder, own));
        sketch.child("链接", &record(Kind::Folder, own));
        files.iter().for_each(|(name, at)| sketch.child(name, &record(Kind::File, Some(*at))));
        sketch.finish()
    }

    /// 沿着这些文件夹一路往下，在第几级认出来，认得有多准。
    fn walk(faces: &[Face]) -> Option<(usize, Ring)> {
        let mut trail = None;
        for (depth, face) in faces.iter().enumerate() {
            let (next, ring) = Trail::extend(trail, *face);
            if ring != Ring::No {
                return Some((depth, ring));
            }
            trail = Some(next);
        }
        None
    }

    #[test]
    fn 有凭据的见一次就认得出() {
        let (root, inner) = (face(Some(7), &[("a.md", 1)]), face(Some(8), &[("b.md", 2)]));
        assert_eq!(walk(&[root, root]), Some((1, Ring::Sure)));
        assert_eq!(walk(&[root, inner, root]), Some((2, Ring::Sure)), "隔着一级指回去的");
        assert_eq!(face(Some(7), &[("a.md", 1), ("b.md", 2)]), face(Some(7), &[("b.md", 2), ("a.md", 1)]));
    }

    #[test]
    fn 正经的文件夹不冤枉() {
        let was = face(Some(7), &[("a.md", 1)]);
        for other in [face(Some(9), &[("a.md", 1)]), face(Some(7), &[("a.md", 2)]), face(Some(7), &[("b.md", 1)])] {
            assert_eq!(walk(&[was, other]), None);
        }
        // 同一秒里建好的 2026/2026/2026。
        let nested = face(Some(7), &[]);
        assert_eq!(walk(&[nested, nested, nested]), None);
        assert_eq!(walk(&[nested; 5]), Some((3, Ring::Likely)));
        assert_eq!(walk(&[face(None, &[("a.md", 1)]); 5]), Some((3, Ring::Likely)), "文件夹自己没有时间，凭据不够");
    }
}
