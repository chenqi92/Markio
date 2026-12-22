//! 链接和图片：站内的去问调用方，站外的只放行认得的协议。

use super::secret::Secret;
use super::walk::Walker;
use super::writer::Attributes;
use super::{Address, Language, LinkRequest, raw};
use crate::LinkKind;
use crate::anchor;
use crate::syntax::target::Target;
use crate::syntax::tree::LinkNode;
use crate::syntax::{url, wiki};

/// 站外链接只放行这些。别的软件的私有协议能在本机上打开程序，`javascript:` 能执行脚本。
const LINK_SCHEMES: &[&str] = &["http", "https", "mailto", "tel", "sms", "ftp"];
const IMAGE_SCHEMES: &[&str] = &["http", "https"];

/// 嵌入时直接显示成图片的扩展名，其余的显示成链接。
const PICTURES: &[&str] = &["png", "jpg", "jpeg", "gif", "webp", "svg", "avif", "bmp", "ico", "heic", "tif", "tiff"];

/// 一个目标落到页面上是什么。
pub(super) enum Place {
    Outside(String),
    Inside {
        url: String,
        title: Option<String>,
    },
    /// 同一篇里，值是 `id`，空的是页首。
    Here(String),
    /// 去不了，值是说明原因的 `class`。
    Nowhere(&'static str),
}

/// 打开一个链接时，地址以外的部分。
#[derive(Default, Clone, Copy)]
pub(super) struct Opening<'t> {
    /// 原文里的目标。
    pub written: &'t str,
    pub title: Option<&'t str>,
    pub id: Option<&'t str>,
    /// 用户自己写的 `<a>`，由他写的 `</a>` 来关。
    pub by_user: bool,
    /// 嵌进来的文档。
    pub embed: bool,
}

/// 图片除了地址以外的部分。
#[derive(Default)]
pub(super) struct Picture {
    pub alt: String,
    pub title: Option<String>,
    pub width: Option<String>,
    pub height: Option<String>,
    pub align: Option<String>,
}

impl Walker<'_> {
    pub(super) fn place(&mut self, kind: LinkKind, target: &Target, url: &str) -> Place {
        let image = is_shown_as_picture(kind, target);
        if target.external {
            return self.outside(url, image);
        }
        if target.path.is_empty() {
            return if image { self.nowhere("mk-missing") } else { self.here(kind, target.anchor.as_deref(), url) };
        }
        let request = LinkRequest { kind, target: &target.path, anchor: target.anchor.as_deref() };
        match (self.options.resolve)(&request) {
            Address::Found { url, title } if may_open(&url, image) => {
                self.schemes.extend(clean_scheme(&url));
                Place::Inside { url: self.with_anchor(url, target.anchor.as_deref()), title }
            }
            Address::Found { .. } => self.nowhere("mk-blocked"),
            Address::Missing => self.nowhere("mk-missing"),
            Address::Hidden => self.nowhere("mk-hidden"),
        }
    }

    fn nowhere(&self, reason: &'static str) -> Place {
        Place::Nowhere(if self.options.public { "mk-unavailable" } else { reason })
    }

    fn outside(&self, url: &str, image: bool) -> Place {
        let allowed = if image { IMAGE_SCHEMES } else { LINK_SCHEMES };
        let known = match clean_scheme(url) {
            Some(scheme) => allowed.contains(&scheme.as_str()) || (image && is_image_data(url)),
            None => url.starts_with("//"),
        };
        match known {
            false => Place::Nowhere("mk-blocked"),
            true if image && !self.options.remote_images && !is_image_data(url) => Place::Nowhere("mk-remote-image"),
            true => Place::Outside(url.to_owned()),
        }
    }

    fn here(&self, kind: LinkKind, wanted: Option<&str>, url: &str) -> Place {
        match wanted {
            None if url == "#" => Place::Here(String::new()),
            None => self.nowhere("mk-missing"),
            Some(wanted) => match self.index.find(wanted) {
                Some(at) => Place::Here(self.headings[at].anchor.clone()),
                // 不是标题，可能是自己写的 `<a id>`。双链只能指标题。
                None if kind != LinkKind::Wiki && raw::is_id(wanted) => Place::Here(wanted.to_owned()),
                None => self.nowhere("mk-missing"),
            },
        }
    }

    /// 另一篇里的标题看不到，按同样的规则算出锚点。那一页上有没有加前缀这里不知道，不加。
    fn with_anchor(&self, url: String, wanted: Option<&str>) -> String {
        let last = wanted.filter(|wanted| !wanted.starts_with('^') && !url.contains('#'));
        let slug = last.and_then(|wanted| wanted.rsplit('#').next()).map(|part| anchor::slug(part.trim()));
        match slug.filter(|slug| !slug.is_empty()) {
            Some(slug) => format!("{url}#{slug}"),
            None => url,
        }
    }

    /// 打开一个链接，显示文字由调用方接着写。
    pub(super) fn open_link(&mut self, place: Place, opening: Opening<'_>) {
        let Opening { written, title, id, .. } = opening;
        let user = opening.by_user.then_some("a");
        // 公开时去不了的链接，悬停说明也可能写着那篇的名字。
        let title = title.filter(|_| !(self.options.public && matches!(place, Place::Nowhere(_))));
        let attributes = Attributes::default().maybe("id", id).maybe("title", title);
        let secret = self.secret(written, &place);
        match place {
            Place::Outside(url) => {
                let attributes = attributes.set("href", &url).set("rel", "noopener noreferrer");
                self.out.open_link("a", user, attributes, None);
            }
            Place::Inside { url, .. } => {
                let class = if opening.embed { "mk-link mk-embed" } else { "mk-link" };
                self.out.open_link("a", user, attributes.set("class", class).set("href", &url), None);
            }
            Place::Here(id) => {
                let id = if id.is_empty() { "#".to_owned() } else { format!("#{}{id}", self.options.id_prefix) };
                self.out.open_link("a", user, attributes.set("href", &id), secret);
            }
            Place::Nowhere(class) => {
                let shows = !self.options.public && class != "mk-blocked";
                let attributes = attributes.set("class", class).maybe("data-target", shows.then_some(written));
                self.out.open_link("span", user, attributes, secret);
            }
        }
    }

    /// 代替不能公开的名字。
    fn unavailable(&self) -> &'static str {
        match self.options.language {
            Language::Chinese => "未公开的内容",
            Language::English => "unavailable content",
        }
    }

    /// 返回接下来看哪个节点。
    pub(super) fn link(&mut self, at: usize, link: &LinkNode) -> usize {
        let place = self.place(link.kind, &link.target, &link.url);
        let text_only = !self.may_nest(&place);
        match link.kind {
            _ if is_shown_as_picture(link.kind, &link.target) => self.image(at, link, place),
            LinkKind::Markdown | LinkKind::Auto if text_only => return at + 1,
            LinkKind::Markdown | LinkKind::Auto => {
                let title = Some(link.title.as_str()).filter(|title| !title.is_empty());
                self.open_link(place, Opening { written: &link.target.path, title, ..Opening::default() });
                self.enter(at, 1);
                return at + 1;
            }
            _ => {
                let name = self.name(link, &place);
                if text_only {
                    self.out.text(&name);
                } else {
                    let embed = link.kind == LinkKind::Embed;
                    self.open_link(place, Opening { written: &link.target.path, embed, ..Opening::default() });
                    self.out.text(&name);
                    self.out.close();
                }
            }
        }
        self.doc.nodes[at].end
    }

    /// 链接里面不能再有链接，只留文字。去不了的写成 `<span>`，不受影响。
    pub(super) fn may_nest(&self, place: &Place) -> bool {
        !self.out.is_in_link() || matches!(place, Place::Nowhere(_))
    }

    /// 双链和嵌入的文档显示成什么字：依次用写明的、那篇的题目、目标本身。
    pub(super) fn name(&self, link: &LinkNode, place: &Place) -> String {
        let public = self.options.public;
        let name = match place {
            // 目标和标题都不能公开。
            Place::Nowhere(_) if public && link.label.is_none() => return self.unavailable().to_owned(),
            Place::Inside { title: Some(title), .. } => title,
            // 文件夹的名字不公开。
            Place::Inside { .. } if public => file_stem(&link.target.path),
            _ => &link.target.path,
        };
        let shown = link.label.clone().unwrap_or_else(|| wiki::display(name, link.target.anchor.as_deref()));
        self.censored(&link.target, place, &shown).unwrap_or(shown)
    }

    /// 公开时，链接的显示文字里不许有什么。
    fn secret(&self, target: &str, place: &Place) -> Option<Secret> {
        match place {
            Place::Nowhere(_) if self.options.public => Some(Secret::document(target, self.unavailable())),
            Place::Here(id) => self.censored_headings.get(id).cloned(),
            _ => None,
        }
    }

    /// 写明的文字也可能就是不能公开的名字，那就给出代替的字。
    pub(super) fn censored(&self, target: &Target, place: &Place, shown: &str) -> Option<String> {
        self.secret(&target.path, place).filter(|secret| secret.shows_in(shown)).map(|secret| secret.instead)
    }

    fn image(&mut self, at: usize, link: &LinkNode, place: Place) {
        let label = match link.kind {
            LinkKind::Embed => link.label.clone().unwrap_or_default(),
            _ => self.plain(at, true),
        };
        let (alt, width, height) = split_size(&label);
        let (title, wide) = split_width(&link.title);
        let shown = Picture { alt, title, width: width.or(wide), height, align: None };
        self.picture(place, &link.target, &link.url, &shown);
    }

    pub(super) fn picture(&mut self, place: Place, target: &Target, url: &str, shown: &Picture) {
        let attributes = Attributes::default().maybe("title", shown.title.as_deref());
        let class = match place {
            Place::Outside(url) | Place::Inside { url, .. } => {
                let attributes = attributes
                    .set("src", &url)
                    .set("alt", &shown.alt)
                    .maybe("width", shown.width.as_deref())
                    .maybe("height", shown.height.as_deref())
                    .maybe("align", shown.align.as_deref());
                self.out.void("img", attributes);
                return;
            }
            Place::Here(_) => "mk-missing",
            Place::Nowhere(class) => class,
        };
        let public = self.options.public;
        let secret = Secret::document(&target.path, "");
        let attributes = match class {
            "mk-remote-image" => attributes.set("class", class).set("data-src", url),
            "mk-blocked" => attributes.set("class", class),
            _ if public => Attributes::class(class),
            _ => attributes.set("class", class).set("data-target", &target.path),
        };
        self.out.open_link("span", None, attributes, public.then_some(secret));
        let name = if public || target.external { "" } else { target.path.as_str() };
        self.out.text(if shown.alt.is_empty() { name } else { &shown.alt });
        self.out.close();
    }
}

/// 浏览器会先去掉开头的空白和中间的换行、制表符，再看协议名，这里也这样看。
fn clean_scheme(url: &str) -> Option<String> {
    let url = url.trim_start_matches(|c: char| c <= ' ');
    let clean: String = url.chars().filter(|c| !matches!(c, '\t' | '\n' | '\r')).collect();
    url::scheme(&clean).map(str::to_ascii_lowercase)
}

/// 调用方给的地址可以用任何协议，只有能执行脚本的不行。
fn may_open(url: &str, image: bool) -> bool {
    match clean_scheme(url).as_deref() {
        Some("javascript" | "vbscript") => false,
        Some("data") => image && is_image_data(url),
        _ => true,
    }
}

/// 直接写在地址里的图片。`svg` 不算，别的软件打开时会执行里面的脚本。
pub(super) fn is_image_data(url: &str) -> bool {
    let kinds = ["png", "jpeg", "jpg", "gif", "webp", "avif", "bmp"];
    let head = url.get(..11).unwrap_or_default();
    let rest = url.get(11..).unwrap_or_default().split([';', ',']).next().unwrap_or_default();
    head.eq_ignore_ascii_case("data:image/") && kinds.iter().any(|kind| kind.eq_ignore_ascii_case(rest))
}

/// `![[…]]` 里写的可能是图片，也可能是一篇文档，看扩展名。
pub(super) fn is_shown_as_picture(kind: LinkKind, target: &Target) -> bool {
    let extension = || target.path.rsplit_once('.').map_or("", |(_, end)| end);
    match kind {
        LinkKind::Image => true,
        LinkKind::Embed => PICTURES.iter().any(|known| known.eq_ignore_ascii_case(extension())),
        _ => false,
    }
}

fn file_stem(path: &str) -> &str {
    let name = path.rsplit(['/', '\\']).next().unwrap_or_default();
    match name.rsplit_once('.') {
        Some((stem, "md" | "markdown" | "mdown" | "mkd")) if !stem.is_empty() => stem,
        _ => name,
    }
}

/// `说明|300`、`300x200`：最后一段是尺寸。
fn split_size(label: &str) -> (String, Option<String>, Option<String>) {
    let (before, last) = label.rsplit_once('|').unwrap_or(("", label));
    let (width, height) = match last.trim().split_once(['x', 'X']) {
        Some((width, height)) => (width, Some(height)),
        None => (last.trim(), None),
    };
    let number = |size: &str| raw::is_size(size) && size.bytes().all(|b| b.is_ascii_digit());
    if number(width) && height.is_none_or(number) {
        return (before.trim().to_owned(), Some(width.to_owned()), height.map(str::to_owned));
    }
    (label.trim().to_owned(), None, None)
}

/// 旧版把宽度写在图片标题里：`"题目 width=300"`。
fn split_width(title: &str) -> (Option<String>, Option<String>) {
    let width = |word: &str| {
        let (name, value) = word.split_once('=')?;
        let known = matches!(name, "width" | "w" | "scale" | "zoom") && raw::is_size(value);
        known.then(|| value.trim_end_matches("px").to_owned())
    };
    let found = title.split_whitespace().find_map(width);
    let rest = match found {
        Some(_) => title.split_whitespace().filter(|word| width(word).is_none()).collect::<Vec<_>>().join(" "),
        None => title.to_owned(),
    };
    (Some(rest).filter(|title| !title.is_empty()), found)
}
