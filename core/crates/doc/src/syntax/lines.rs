use comrak::nodes::Sourcepos;

use crate::Span;
use crate::chars::floor_boundary;

/// 把解析器给的行号列号换成字节位置。
///
/// 行的切法必须和解析器一样：`\n`、`\r\n`、单独的 `\r` 都算换行。
pub(crate) struct Lines<'a> {
    text: &'a str,
    starts: Vec<usize>,
}

impl<'a> Lines<'a> {
    pub fn new(text: &'a str) -> Self {
        let bytes = text.as_bytes();
        let mut starts = vec![0];
        for (at, &byte) in bytes.iter().enumerate() {
            if byte == b'\n' || (byte == b'\r' && bytes.get(at + 1) != Some(&b'\n')) {
                starts.push(at + 1);
            }
        }
        Self { text, starts }
    }

    /// 列号从 1 起按字节数，结尾那一列是最后一个字节。
    pub fn span(&self, pos: Sourcepos) -> Span {
        let start = self.start_of(pos.start.line) + pos.start.column.saturating_sub(1);
        let end = self.start_of(pos.end.line) + pos.end.column;
        let start = floor_boundary(self.text, start);
        let end = floor_boundary(self.text, end).max(start);
        Span::new(start, end)
    }

    /// 从第 `row` 行（从 0 数起）开始，每一行的起点和内容，不含换行符。
    pub fn iter_from(&self, row: usize) -> impl Iterator<Item = (usize, &'a str)> {
        let starts = self.starts.get(row..).unwrap_or_default();
        let ends = starts.iter().skip(1).copied().chain([self.text.len()]);
        starts.iter().zip(ends).map(|(&start, end)| {
            let line = self.text.get(start..end).unwrap_or_default();
            (start, line.trim_end_matches(['\r', '\n']))
        })
    }

    fn start_of(&self, line: usize) -> usize {
        self.starts.get(line.saturating_sub(1)).copied().unwrap_or(self.text.len())
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 三种换行都认() {
        let text = "甲\r\n乙\r丙\n丁";
        let lines = Lines::new(text);
        assert_eq!(lines.iter_from(0).collect::<Vec<_>>(), [(0, "甲"), (5, "乙"), (9, "丙"), (13, "丁")]);
        assert_eq!(lines.iter_from(3).collect::<Vec<_>>(), [(13, "丁")]);
        assert_eq!(lines.iter_from(4).count() + lines.iter_from(9).count(), 0);
    }

    #[test]
    fn 行列换成字节() {
        let text = "ab\n茶经";
        let lines = Lines::new(text);
        assert_eq!(lines.span((2, 4, 2, 6).into()).of(text), "经");
        // 空节点的结尾列是 0，越界的行列也不能出界或切在字中间。
        assert!(lines.span((2, 1, 2, 0).into()).is_empty());
        assert_eq!(lines.span((2, 2, 9, 9).into()), Span::new(3, 9));
    }
}
