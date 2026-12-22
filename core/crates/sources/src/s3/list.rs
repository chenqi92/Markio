//! 列对象（ListObjectsV2）。
//!
//! 一页最多一千个，要一页页翻完。翻到一半失败，前面的可以用来发现新增和修改，但
//! 不能说列全了。

use std::collections::HashSet;

use markio_base::{Error, RelPath, Result};
use percent_encoding::percent_decode_str;
use reqwest::Method;

use super::client::{Ask, Client};
use super::sign::parse_time;
use super::tag_of;
use crate::webdav::http::Answer;
use crate::webdav::scope::{in_scope, is_litter};
use crate::webdav::xml::{Node, each_child};
use crate::{Entry, Listing, ListingBuilder, Version};

/// 翻了这么多页还没完，就是对方在兜圈子。
const MOST_PAGES: usize = 100_000;

/// 存进这些类别的对象要先取回才能读。
const FROZEN: [&str; 5] = ["GLACIER", "DEEP_ARCHIVE", "ARCHIVE", "COLDARCHIVE", "DEEPCOLDARCHIVE"];

#[derive(Default)]
struct Page {
    /// 对方的钟，Unix 秒。
    date: Option<i64>,
    items: Vec<Node>,
    encoded: bool,
    truncated: Option<bool>,
    next: Option<String>,
}

impl Client {
    /// 列出全部对象。第二项是以前探测时没来得及收拾的临时对象。
    pub async fn list(&self) -> Result<(Listing, Vec<RelPath>)> {
        let mut litter = Vec::new();
        let mut out = ListingBuilder::new();
        let mut token: Option<String> = None;
        let mut used = HashSet::new();
        for number in 1..=MOST_PAGES {
            let turn = async {
                let page = self.page(token.as_deref()).await?;
                let next = page.next_token(&mut used)?;
                Ok((page, next))
            };
            let (page, next) = match turn.await {
                Ok(turn) => turn,
                Err(e) if number == 1 => return Err(e),
                Err(e) => {
                    out.fail(format!("第 {number} 页"), e);
                    return Ok((out.finish(), litter));
                }
            };
            for item in &page.items {
                if let Some(path) = self.sort_item(item, page.encoded, &mut out) {
                    let age = modified(item).map(|ms| page.date.unwrap_or(self.now()).saturating_sub(ms / 1000));
                    if is_litter(path.as_str(), size(item), age) {
                        litter.push(path);
                    }
                }
            }
            match next {
                Some(next) => token = Some(next),
                None => return Ok((out.finish(), litter)),
            }
        }
        out.fail("/", Error::corrupt("列对象：翻页没有尽头"));
        Ok((out.finish(), litter))
    }

    /// 桶还在不在、有没有权限。单个对象的“没有”分不清是对象没了还是桶没了。
    pub async fn check_bucket(&self) -> Result<()> {
        self.ask_list(&[("list-type", "2"), ("max-keys", "1"), ("prefix", &self.prefix)]).await.map(drop)
    }

    async fn page(&self, token: Option<&str>) -> Result<Page> {
        let mut query =
            vec![("encoding-type", "url"), ("list-type", "2"), ("max-keys", "1000"), ("prefix", &self.prefix)];
        query.extend(token.map(|t| ("continuation-token", t)));
        let answer = self.ask_list(&query).await?;
        Page::read(&answer).map_err(|e| e.context("列对象"))
    }

    async fn ask_list(&self, query: &[(&str, &str)]) -> Result<Answer> {
        let most = self.wire.limits().max_listing;
        let answer =
            self.send(Ask { query, most, ..Ask::new(Method::GET, "") }).await.map_err(|e| e.context("列对象"))?;
        if answer.status == 200 && answer.is_web_page() {
            return Err(Error::corrupt("列对象：服务器给的是网页，不是对象列表。请检查端点地址"));
        }
        if answer.status != 200 {
            return Err(self.refusal(&answer, "列对象"));
        }
        Ok(answer)
    }

    /// 登记一个对象。不归我们管的原样交回去。
    fn sort_item(&self, item: &Node, encoded: bool, out: &mut ListingBuilder) -> Option<RelPath> {
        let Some(raw) = item.find("Key").map(|n| n.text.as_str()) else {
            out.fail("/", Error::corrupt("列表里有一条没写键名"));
            return None;
        };
        let Some(key) = decode(raw, encoded) else {
            out.skip(raw, "键名不是 UTF-8 编码");
            return None;
        };
        let Some(name) = key.strip_prefix(&self.prefix) else {
            // 要的是这个前缀，给的却是别处的，这份列表不可信。
            out.fail(key, Error::corrupt("列表里混进了别处的对象"));
            return None;
        };
        // 控制台“新建文件夹”留下的占位，本身不是文件。
        if name.is_empty() || name.ends_with('/') {
            return None;
        }
        match RelPath::parse(name) {
            Ok(path) if in_scope(&path) => self.enlist(path, item, out),
            Ok(path) => return Some(path),
            Err(e) => out.skip(name, e.message()),
        }
        None
    }

    fn enlist(&self, path: RelPath, item: &Node, out: &mut ListingBuilder) {
        let class = item.text_of("StorageClass").unwrap_or_default();
        if FROZEN.iter().any(|f| f.eq_ignore_ascii_case(class)) {
            return out.skip(path.as_str(), "在归档存储里，要先取回才能读");
        }
        let Some(size) = size(item) else {
            return out.fail(path.as_str(), Error::corrupt("列表里没写大小"));
        };
        if size > self.wire.limits().max_file {
            return out.skip(path.as_str(), "文件太大");
        }
        let Some(tag) = item.text_of("ETag").and_then(tag_of) else {
            return out.skip(path.as_str(), "服务器没有给出版本标记，没法判断有没有变化");
        };
        let modified_ms = modified(item);
        out.push(Entry { path, size, modified_ms, version: Version::Strong(tag), id: None, hash: None });
    }
}

fn size(item: &Node) -> Option<u64> {
    item.text_of("Size")?.parse().ok()
}

/// 毫秒。
fn modified(item: &Node) -> Option<i64> {
    item.text_of("LastModified").and_then(parse_time)
}

impl Page {
    fn read(answer: &Answer) -> Result<Self> {
        let mut page = Self { date: answer.date(), ..Self::default() };
        each_child(
            &answer.body,
            |_, name| name == "ListBucketResult",
            |node| {
                let text = node.text.trim();
                match node.name.as_str() {
                    "Contents" => page.items.push(node),
                    "EncodingType" => page.encoded = text.eq_ignore_ascii_case("url"),
                    "IsTruncated" => page.truncated = text.to_ascii_lowercase().parse().ok(),
                    "NextContinuationToken" if !text.is_empty() => page.next = Some(text.to_owned()),
                    _ => {}
                }
                Ok(())
            },
        )?;
        Ok(page)
    }

    /// 下一页的凭据。说不清还有没有的，不能当成到头了。
    fn next_token(&self, used: &mut HashSet<String>) -> Result<Option<String>> {
        match (self.truncated, &self.next) {
            (Some(false), _) => Ok(None),
            (Some(true), Some(next)) if used.insert(next.clone()) => Ok(Some(next.clone())),
            (Some(true), Some(_)) => Err(Error::corrupt("列对象：下一页又回到了前面")),
            (Some(true), None) => Err(Error::corrupt("列对象：说还有下一页，却没说怎么取")),
            (None, _) => Err(Error::corrupt("列对象：没说清楚列完了没有")),
        }
    }
}

/// 我们要求对方把键名编码了再放进 XML，免得控制字符弄坏整份回应。对方没照做时会不
/// 写 `EncodingType`，那就是原文，不能再解。
fn decode(raw: &str, encoded: bool) -> Option<String> {
    if !encoded {
        return Some(raw.to_owned());
    }
    percent_decode_str(&raw.replace('+', " ")).decode_utf8().ok().map(|t| t.into_owned())
}
