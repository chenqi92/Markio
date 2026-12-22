//! 混在别处的账号块。
//!
//! 写对了的账号块由解析器认出来。这里管没写对的：上一个代码块忘了结尾，包在 HTML
//! 里，缩进多了，开头那一行被别的写法吞掉。照普通内容处理会把密码带进索引和发布页，
//! 所以从它的开头到结尾，没有结尾就到文末，碰到的块全部藏起来。宁可多藏。

use comrak::nodes::NodeCodeBlock;

use super::fence;
use super::lines::Lines;
use crate::Span;

/// 看起来是账号块开头的一行。
#[derive(Clone, Copy)]
struct Opener {
    row: usize,
    /// 围栏的位置、字符和长度。
    at: usize,
    mark: u8,
    len: usize,
}

pub(crate) struct Strays<'s, 'm> {
    lines: &'m Lines<'s>,
    openers: Vec<Opener>,
    /// `openers` 看过了几个。
    seen: usize,
    hidden_until: usize,
}

impl<'s, 'm> Strays<'s, 'm> {
    pub fn new(lines: &'m Lines<'s>) -> Self {
        let openers = lines.iter_from(0).enumerate().filter_map(|(row, (start, line))| {
            let (indent, mark, len) = fence::credential_opener(line)?;
            Some(Opener { row, at: start + indent, mark, len })
        });
        Self { lines, openers: openers.collect(), seen: 0, hidden_until: 0 }
    }

    /// 这个块要不要藏起来。每个放文字的块按出现顺序问一次，`code` 是它的围栏。
    pub fn cover(&mut self, span: Span, code: Option<&NodeCodeBlock>) -> bool {
        while let Some(&opener) = self.openers.get(self.seen).filter(|opener| opener.at < span.end) {
            self.seen += 1;
            let belongs = code.is_some_and(|code| {
                // 用更长的、或者另一种围栏包起来，而且写完整的，是在演示写法。
                let quoted = code.closed && (code.fence_char != opener.mark || code.fence_length > opener.len);
                opener.at == span.start || (opener.at > span.start && quoted)
            });
            if !belongs {
                self.hide_from(opener);
            }
        }
        span.start < self.hidden_until
    }

    fn hide_from(&mut self, opener: Opener) {
        if opener.at < self.hidden_until {
            return;
        }
        let mut after = self.lines.iter_from(opener.row + 1);
        let closing = after.find(|(_, line)| fence::closes(line, opener.mark, opener.len));
        self.hidden_until = closing.map_or(usize::MAX, |(at, line)| at + line.len());
    }
}
