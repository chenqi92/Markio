//! 最后一道净化。前面写出来的已经只有白名单里的东西，这里再核对一遍：两边的理解有出入
//! 时，以这里为准。

use std::collections::{BTreeSet, HashMap, HashSet};

use ammonia::Builder;

use super::links::is_image_data;
use super::raw::{BLOCK, INLINE};
use super::writer::STOP;

const GENERATED: &[&str] = &["input"];

const ATTRIBUTES: &[&str] = &[
    "align",
    "alt",
    "checked",
    "class",
    "color",
    "colspan",
    "data-callout",
    "data-diagram",
    "data-lines",
    "data-source",
    "data-src",
    "data-target",
    "data-task",
    "data-tex",
    "data-title",
    "datetime",
    "dir",
    "disabled",
    "height",
    "id",
    "lang",
    "open",
    "reversed",
    "rowspan",
    "span",
    "start",
    "title",
    "valign",
    "value",
    "width",
];

/// `schemes` 是调用方给的地址用到的协议，例如客户端自己读附件用的。
pub(super) fn clean(html: &str, schemes: &BTreeSet<String>) -> String {
    let set = |names: &[&'static str]| names.iter().copied().collect::<HashSet<_>>();
    let mut allowed = set(&["http", "https", "mailto", "tel", "sms", "ftp", "data"]);
    allowed.extend(schemes.iter().map(String::as_str));
    Builder::empty()
        .tags([INLINE, BLOCK, GENERATED].concat().into_iter().collect())
        .generic_attributes(set(ATTRIBUTES))
        .tag_attributes(HashMap::from([
            ("a", set(&["href", "rel"])),
            ("img", set(&["src"])),
            ("ol", set(&["type"])),
            ("ul", set(&["type"])),
        ]))
        .tag_attribute_values(HashMap::from([("input", HashMap::from([("type", set(&["checkbox"]))]))]))
        .url_schemes(allowed)
        // `rel` 只加给站外链接，前面已经写好。
        .link_rel(None)
        .attribute_filter(|_, attribute, value| {
            let is_data = value.get(..5).is_some_and(|head| head.eq_ignore_ascii_case("data:"));
            let allowed = match attribute {
                "href" => !is_data,
                "src" => !is_data || is_image_data(value),
                _ => true,
            };
            allowed.then(|| value.into())
        })
        .clean(html)
        .to_string()
        .replace(STOP, "")
}
