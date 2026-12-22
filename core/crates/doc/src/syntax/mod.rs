//! 解析。整个产品只有这里调用解析器，选项和修正规则也都在这里。

mod build;
pub(crate) mod callout;
mod conflicts;
mod credential;
pub(crate) mod fence;
pub(crate) mod html;
mod lines;
mod mask;
pub(crate) mod target;
pub(crate) mod tree;
pub(crate) mod url;
pub(crate) mod wiki;

use comrak::{Arena, Options, parse_document};

use crate::front;
use build::Builder;
use lines::Lines;
use mask::Masks;
use tree::Doc;

/// 遮盖以后最多重新解析几遍。正常文档最多两遍；专门构造的输入可以每遍只露出一处
/// 新问题，到这个数就按现有结果算。
const MAX_PASSES: usize = 6;

pub(crate) fn parse(source: &str) -> Doc<'_> {
    let front = front::parse(source);
    let base = front.as_ref().map_or(0, |f| f.body);
    let body = &source[base..];
    let lines = Lines::new(body);
    let options = options();
    let mut masks = Masks::new(body);
    let mut passes = 0;
    let nodes = loop {
        let arena = Arena::new();
        let hidden = masks.apply();
        let root = parse_document(&arena, &hidden, &options);
        passes += 1;
        if passes < MAX_PASSES && masks.add(conflicts::find(root, body, &lines)) {
            continue;
        }
        break Builder::new(body, base, &lines, &masks).build(root);
    };
    Doc { source, front, nodes }
}

/// 四端、服务端、导出都用这一组选项。改动之前先跑方言用例集。
fn options() -> Options<'static> {
    let mut options = Options::default();
    let extension = &mut options.extension;
    extension.table = true;
    extension.strikethrough = true;
    extension.autolink = true;
    extension.tasklist = true;
    extension.footnotes = true;
    extension.highlight = true;
    extension.math_dollars = true;
    extension.math_dollars_block = true;
    extension.math_code = true;
    extension.wikilinks_title_after_pipe = true;
    // GitHub 的提示块是 Obsidian 写法的子集，打开这一个就够。
    extension.ofm_callouts = true;
    // “这是**重点。**下一句”按标准规则不会加粗，中文里到处是这种写法。
    extension.cjk_friendly_emphasis = true;
    // 定义留在原来的位置，改名时才知道引用式链接的目标写在哪里。
    options.parse.leave_footnote_definitions = true;
    options.parse.leave_link_reference_definitions = true;
    // `\#茶` 的井号单独成一个节点，就不会当成标签的开头。
    options.parse.escaped_char_spans = true;
    options
}

#[cfg(test)]
mod tests;
