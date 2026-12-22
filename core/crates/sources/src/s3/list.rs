//! 列对象（ListObjectsV2）。
//!
//! 一页最多一千个，要一页页翻完。翻到一半失败，前面的可以用来发现新增和修改，但
//! 不能说列全了。对方自己都说不圆的，也不能算列全：说列完了却还给下一页的凭据，说有三
//! 个却只列出两个，把下级折叠起来不列，都是漏了东西。

use markio_base::{Error, RelPath, Result};
use percent_encoding::percent_decode_str;
use reqwest::Method;

use super::client::{Ask, Client};
use super::sign::parse_time;
use super::tag_of;
use crate::webdav::http::Answer;
use crate::webdav::pages::Progress;
use crate::webdav::scope::{in_scope, is_litter};
use crate::webdav::xml::{Node, each_child};
use crate::{Entry, Listing, ListingBuilder, Version};

/// 一页最多要一千个，多给这么多的就不对劲了。
const MOST_ON_PAGE: usize = 10_000;

/// 存进这些类别的对象要先取回才能读。
const FROZEN: [&str; 5] = ["GLACIER", "DEEP_ARCHIVE", "ARCHIVE", "COLDARCHIVE", "DEEPCOLDARCHIVE"];

/// 列表里的一个对象，还没核对过。
struct Item {
    /// 原样，可能编码过。
    key: Option<String>,
    size: Option<u64>,
    /// 毫秒。
    modified: Option<i64>,
    tag: Option<String>,
    frozen: bool,
}

impl Item {
    fn read(node: &Node) -> Self {
        let class = node.text_of("StorageClass").unwrap_or_default();
        Self {
            key: node.find("Key").map(|n| n.text.clone()),
            size: node.text_of("Size").and_then(|t| t.parse().ok()),
            modified: node.text_of("LastModified").and_then(parse_time),
            tag: node.text_of("ETag").and_then(tag_of),
            frozen: FROZEN.iter().any(|f| f.eq_ignore_ascii_case(class)),
        }
    }
}

#[derive(Default)]
struct Page {
    /// 对方的钟，Unix 秒。
    date: Option<i64>,
    items: Vec<Item>,
    encoded: bool,
    truncated: Option<bool>,
    next: Option<String>,
    /// 对方自己数的个数。
    count: Option<usize>,
    prefix: Option<String>,
    /// 有的键没有列出来，只给了它们共同的开头。
    folded: bool,
}

impl Client {
    /// 列出全部对象。第二项是以前探测时没来得及收拾的临时对象。
    pub async fn list(&self) -> Result<(Listing, Vec<RelPath>)> {
        let mut litter = Vec::new();
        let mut out = ListingBuilder::new();
        let mut progress = Progress::default();
        let mut token: Option<String> = None;
        for number in 1.. {
            let turn = async {
                let page = self.page(token.as_deref()).await?;
                let next = page.next_token()?;
                Ok((page, next))
            };
            let place = format!("第 {number} 页");
            let (page, next) = match turn.await {
                Ok(turn) => turn,
                Err(e) if number == 1 => return Err(e),
                Err(e) => {
                    out.fail(place, e);
                    break;
                }
            };
            if let Err(e) = page.check(&self.prefix) {
                out.fail(place.clone(), e);
            }
            for item in &page.items {
                if let Some(path) = self.sort_item(item, page.encoded, &mut out) {
                    let age = item.modified.map(|ms| page.date.unwrap_or(self.now()).saturating_sub(ms / 1000));
                    if is_litter(path.as_str(), item.size, age) {
                        litter.push(path);
                    }
                }
            }
            if next.is_none() {
                break;
            }
            if let Err(e) = progress.turn(page.items.iter().filter_map(|item| item.key.as_deref())) {
                out.fail(place, e);
                break;
            }
            token = next;
        }
        Ok((out.finish(), litter))
    }

    /// 桶还在不在、有没有权限。单个对象的“没有”分不清是对象没了还是桶没了。
    pub async fn check_bucket(&self) -> Result<()> {
        self.glance(&self.prefix).await.map(drop)
    }

    /// 问列表要一个对象的标记和大小。没有的话是 `None`。
    pub async fn look_up(&self, path: &RelPath) -> Result<Option<(String, u64)>> {
        let key = self.key(path)?;
        let page = self.glance(&key).await?;
        let found = page.items.first().filter(|i| i.key.as_deref() == Some(&key));
        Ok(found.and_then(|i| i.tag.clone().zip(i.size)))
    }

    /// 只要这个前缀下的第一个，键名不编码。
    async fn glance(&self, prefix: &str) -> Result<Page> {
        self.ask_list(&[("list-type", "2"), ("max-keys", "1"), ("prefix", prefix)]).await
    }

    async fn page(&self, token: Option<&str>) -> Result<Page> {
        let mut query =
            vec![("encoding-type", "url"), ("list-type", "2"), ("max-keys", "1000"), ("prefix", &self.prefix)];
        query.extend(token.map(|t| ("continuation-token", t)));
        self.ask_list(&query).await
    }

    async fn ask_list(&self, query: &[(&str, &str)]) -> Result<Page> {
        let most = self.wire.limits().max_listing;
        let answer =
            self.send(Ask { query, most, ..Ask::new(Method::GET, "") }).await.map_err(|e| e.context("列对象"))?;
        if answer.status == 200 && answer.is_web_page() {
            return Err(Error::corrupt("列对象：服务器给的是网页，不是对象列表。请检查端点地址"));
        }
        if answer.status != 200 {
            return Err(self.refusal(&answer, "列对象"));
        }
        answer.check_plain().and_then(|()| Page::read(&answer)).map_err(|e| e.context("列对象"))
    }

    /// 登记一个对象。不归我们管的原样交回去。
    fn sort_item(&self, item: &Item, encoded: bool, out: &mut ListingBuilder) -> Option<RelPath> {
        let Some(raw) = &item.key else {
            out.fail("/", Error::corrupt("列表里有一条没写键名"));
            return None;
        };
        let (key, readable) = decode(raw, encoded);
        let Some(name) = key.strip_prefix(&self.prefix) else {
            // 要的是这个前缀，给的却是别处的，这份列表不可信。
            out.fail(key, Error::corrupt("列表里混进了别处的对象"));
            return None;
        };
        // 控制台“新建文件夹”留下的占位，本身不是文件。
        if name.is_empty() || name.ends_with('/') {
            return None;
        }
        if !readable {
            // 说不出它原来叫什么，也就说不清本机哪个文件对应它，所以不能说列全了。
            let odd = Error::corrupt("键名不是 UTF-8 编码，认不出来。请在控制台上改个名字");
            match RelPath::parse(name) {
                Ok(path) => out.fail_at(path, odd),
                Err(_) => out.fail(name, odd),
            }
            return None;
        }
        match RelPath::parse(name) {
            Ok(path) if in_scope(&path) => self.enlist(path, item, out),
            Ok(path) => return Some(path),
            Err(e) => out.skip(name, e.message()),
        }
        None
    }

    fn enlist(&self, path: RelPath, item: &Item, out: &mut ListingBuilder) {
        if item.frozen {
            return out.skip(path.as_str(), "在归档存储里，要先取回才能读");
        }
        let Some(size) = item.size else {
            return out.fail_at(path, Error::corrupt("列表里没写大小"));
        };
        if size > self.wire.limits().max_file {
            return out.skip(path.as_str(), "文件太大");
        }
        let Some(tag) = item.tag.clone() else {
            return out.skip(path.as_str(), "服务器没有给出版本标记，没法判断有没有变化");
        };
        let (modified_ms, version) = (item.modified, Version::Strong(tag));
        out.push(Entry { path, size, modified_ms, version, id: None, hash: None });
    }
}

impl Page {
    fn read(answer: &Answer) -> Result<Self> {
        let mut page = Self { date: answer.date(), ..Self::default() };
        each_child(
            &answer.body,
            |_, name| name == "ListBucketResult",
            |node| {
                let text = node.text.trim();
                match node.name {
                    "Contents" if page.items.len() >= MOST_ON_PAGE => {
                        return Err(Error::corrupt("一页里的对象多得不像话"));
                    }
                    "Contents" => page.items.push(Item::read(&node)),
                    "EncodingType" => page.encoded = text.eq_ignore_ascii_case("url"),
                    "IsTruncated" => page.truncated = text.to_ascii_lowercase().parse().ok(),
                    "NextContinuationToken" if !text.is_empty() => page.next = Some(text.to_owned()),
                    "KeyCount" => page.count = text.parse().ok(),
                    "Prefix" if !node.text.is_empty() => page.prefix = Some(node.text),
                    "CommonPrefixes" => page.folded = true,
                    "Delimiter" => page.folded |= !text.is_empty(),
                    _ => {}
                }
                Ok(())
            },
        )?;
        Ok(page)
    }

    /// 对方自己说的话前后圆不圆。
    fn check(&self, asked: &str) -> Result<()> {
        if self.folded {
            return Err(Error::corrupt("对方把下级文件夹折叠起来了，没有全列出来"));
        }
        if self.count.is_some_and(|told| told > self.items.len()) {
            return Err(Error::corrupt(format!(
                "对方说有 {} 个，只列出 {} 个",
                self.count.unwrap_or(0),
                self.items.len()
            )));
        }
        // 编没编码各家写法不一，两种都对得上才算。
        let other = |told: &String| told != asked && decode(told, true).0 != asked;
        match &self.prefix {
            Some(told) if other(told) => Err(Error::corrupt("对方列的是另一个前缀")),
            _ => Ok(()),
        }
    }

    /// 下一页的凭据。说不清还有没有的，不能当成到头了；说没有了又给了凭据的，跟过去看看。
    fn next_token(&self) -> Result<Option<String>> {
        match (self.truncated, &self.next) {
            (Some(_), Some(next)) => Ok(Some(next.clone())),
            (Some(false), None) => Ok(None),
            (Some(true), None) => Err(Error::corrupt("说还有下一页，却没说怎么取")),
            (None, _) => Err(Error::corrupt("没说清楚列完了没有")),
        }
    }
}

/// 我们要求对方把键名编码了再放进 XML，免得控制字符弄坏整份回应。对方没照做时会不
/// 写 `EncodingType`，那就是原文，不能再解。第二项是读不读得懂，读不懂的给个勉强能看的样子。
fn decode(raw: &str, encoded: bool) -> (String, bool) {
    if !encoded {
        return (raw.to_owned(), true);
    }
    let plain = raw.replace('+', " ");
    match percent_decode_str(&plain).decode_utf8() {
        Ok(text) => (text.into_owned(), true),
        Err(_) => (percent_decode_str(&plain).decode_utf8_lossy().into_owned(), false),
    }
}
