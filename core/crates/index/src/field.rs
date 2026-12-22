//! 词出现在文档的哪个部分。

use crate::cut::Cut;

/// 全文表只有一列，词的部分靠前面加的记号来分：标题里的“茶叶”和正文里的“茶叶”是两个词，
/// 各有各的一串位置，要查哪个部分就只读那一串。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(crate) enum Field {
    /// 题目和别名。
    Title,
    Tag,
    /// 文件夹和文件名。
    Path,
    /// 正文里各小节的标题。
    Heading,
    Body,
}

impl Field {
    pub const ALL: [Field; 5] = [Field::Title, Field::Tag, Field::Path, Field::Heading, Field::Body];

    /// 用私用区的字符，正文里就算有也切不出来。
    pub fn mark(self) -> Option<char> {
        match self {
            Field::Title => Some('\u{E001}'),
            Field::Tag => Some('\u{E002}'),
            Field::Path => Some('\u{E003}'),
            Field::Heading => Some('\u{E004}'),
            Field::Body => None,
        }
    }

    /// 命中在这里有多要紧。同样是一处，题目里的要压过正文里写了很多遍的。
    pub fn weight(self) -> f32 {
        match self {
            Field::Title => 4.0,
            Field::Tag => 2.5,
            Field::Heading => 1.5,
            Field::Path | Field::Body => 1.0,
        }
    }

    /// 几段文字一起存。段和段之间隔开，免得前一段的结尾和后一段的开头被当成连着的。
    pub fn write<'a>(self, parts: impl IntoIterator<Item = &'a str>, out: &mut String) {
        for part in parts {
            Cut::of(part).write(self.mark(), out);
            out.push_str(WALL);
        }
    }
}

const WALL: &str = "\u{E000} ";
