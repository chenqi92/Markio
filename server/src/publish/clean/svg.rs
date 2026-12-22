//! SVG 是一段能执行的 XML，所以只放行画图用得着的，其余的要么去掉，要么整个不许公开。
//!
//! 会改变画面的不能悄悄去掉，否则公开出去的和作者看到的不一样；有危险的就直接说不行。看不见的
//! （注释、标题、制图软件自己记的文件位置、手写的原始数据）去掉，里面常有电脑用户名这类东西。

use std::borrow::Cow;

use base64::Engine as _;
use base64::engine::general_purpose::STANDARD;
use markio_base::{Error, Result};
use quick_xml::escape::{escape, resolve_predefined_entity};
use quick_xml::events::{BytesEnd, BytesRef, BytesStart, BytesText, Event};
use quick_xml::{Reader, Writer, XmlVersion};

use super::{broken, clean as clean_picture, sniff};
use crate::link::FileKind;

const NAMESPACE: &str = "http://www.w3.org/2000/svg";

/// 静态图形用得着的。
const DRAWS: &[&str] = &[
    "a",
    "circle",
    "clipPath",
    "defs",
    "ellipse",
    "feBlend",
    "feColorMatrix",
    "feComponentTransfer",
    "feComposite",
    "feConvolveMatrix",
    "feDiffuseLighting",
    "feDisplacementMap",
    "feDistantLight",
    "feDropShadow",
    "feFlood",
    "feFuncA",
    "feFuncB",
    "feFuncG",
    "feFuncR",
    "feGaussianBlur",
    "feImage",
    "feMerge",
    "feMergeNode",
    "feMorphology",
    "feOffset",
    "fePointLight",
    "feSpecularLighting",
    "feSpotLight",
    "feTile",
    "feTurbulence",
    "filter",
    "g",
    "image",
    "line",
    "linearGradient",
    "marker",
    "mask",
    "path",
    "pattern",
    "polygon",
    "polyline",
    "radialGradient",
    "rect",
    "stop",
    "svg",
    "switch",
    "symbol",
    "text",
    "textPath",
    "tspan",
    "use",
    "view",
];
pub(super) fn is_svg(bytes: &[u8]) -> bool {
    let text = without_mark(bytes).trim_ascii_start();
    [&b"<svg"[..], b"<?xml", b"<!--", b"<!DOCTYPE svg"].iter().any(|head| text.starts_with(head))
}

fn without_mark(bytes: &[u8]) -> &[u8] {
    bytes.strip_prefix(b"\xEF\xBB\xBF").unwrap_or(bytes)
}

pub(super) fn clean(bytes: &[u8]) -> Result<Vec<u8>> {
    let text = std::str::from_utf8(without_mark(bytes)).map_err(|_| Error::invalid("要存成 UTF-8 编码"))?;
    let mut reader = Reader::from_str(text);
    let mut out = Writer::new(Vec::with_capacity(bytes.len()));
    let mut depth = 0_usize;
    let mut drawn = false;
    loop {
        match reader.read_event().map_err(|_| broken())? {
            // 最外面只能有一个。
            Event::Start(_) | Event::Empty(_) if drawn && depth == 0 => return Err(broken()),
            Event::Start(tag) if depth > 0 && tag.name().as_ref() == "style" => style(&mut reader, &tag, &mut out)?,
            Event::Start(tag) => {
                let Some(kept) = element(&tag, depth == 0)? else {
                    reader.read_to_end(tag.name()).map_err(|_| broken())?;
                    continue;
                };
                (depth, drawn) = (depth + 1, true);
                put(&mut out, Event::Start(kept))?;
            }
            Event::Empty(tag) => {
                if let Some(kept) = element(&tag, depth == 0)? {
                    drawn = true;
                    put(&mut out, Event::Empty(kept))?;
                }
            }
            Event::End(tag) => {
                depth = depth.checked_sub(1).ok_or_else(broken)?;
                put(&mut out, Event::End(tag))?;
            }
            Event::Text(words) if depth > 0 => put(&mut out, Event::Text(words))?,
            Event::CData(words) if depth > 0 => put(&mut out, Event::CData(words))?,
            Event::GeneralRef(name) if depth > 0 => {
                letter(&name)?;
                put(&mut out, Event::GeneralRef(name))?;
            }
            // 方括号里能自己定义符号，定义成什么都行。
            Event::DocType(declared) if declared.contains('[') => return Err(Error::invalid("里面有自定义的符号")),
            Event::PI(asks) if asks.target() == "xml-stylesheet" => return Err(outward()),
            Event::Eof if drawn && depth == 0 => return Ok(out.into_inner()),
            Event::Eof => return Err(broken()),
            _ => {}
        }
    }
}

fn put(out: &mut Writer<Vec<u8>>, event: Event<'_>) -> Result<()> {
    out.write_event(event).map_err(Error::from)
}

/// 留下来的样子；`None` 是连同里面的一起去掉。
fn element(tag: &BytesStart<'_>, root: bool) -> Result<Option<BytesStart<'static>>> {
    let name = tag.name().as_ref().to_owned();
    if root && name != "svg" {
        return Err(Error::invalid("不是 SVG 图形"));
    }
    if !is_wanted(&name)? {
        return Ok(None);
    }
    let mut kept = BytesStart::new(name);
    let mut named = false;
    for attribute in tag.attributes() {
        let attribute = attribute.map_err(|_| broken())?;
        let value = attribute.normalized_value(XmlVersion::Implicit1_0).map_err(|_| broken())?;
        let key = attribute.key.as_ref();
        named |= key == "xmlns";
        if let Some(value) = check_attribute(key, &value)? {
            kept.push_attribute((key, value.as_ref()));
        }
    }
    if root && !named {
        return Err(Error::invalid("开头没有写 xmlns，浏览器显示不出来"));
    }
    Ok(Some(kept))
}

/// 这一种要不要留。不留的连同里面的一起去掉。
fn is_wanted(name: &str) -> Result<bool> {
    let (prefix, local) = name.split_once(':').unwrap_or(("", name));
    let draws = DRAWS.contains(&local);
    let why = match local {
        "script" => "里面有脚本",
        "foreignObject" => "里面嵌着网页",
        "animate" | "animateMotion" | "animateTransform" | "set" => "里面有动画",
        // 前缀指的要是图形的命名空间，浏览器照画不误，不能悄悄去掉。
        _ if !prefix.is_empty() && (draws || local == "style") => "图形的名字带着前缀，导出成普通的 SVG 再用",
        // 别的带前缀的是制图软件自己记的，和说明一样不显示出来。
        _ if !prefix.is_empty() => return Ok(false),
        "title" | "desc" | "metadata" | "style" => return Ok(false),
        _ if draws => return Ok(true),
        _ => return Err(Error::invalid(format!("里面有不能公开的 <{name}>"))),
    };
    Err(Error::invalid(why))
}

/// 返回公开出去的值；`None` 是不要这一项。
fn check_attribute<'a>(key: &str, value: &'a str) -> Result<Option<Cow<'a, str>>> {
    match key {
        "href" | "xlink:href" => return reference(value).map(Some),
        // 换了命名空间，同一个名字就是另一种东西。
        "xmlns" if value != NAMESPACE => return Err(Error::invalid("里面混着别的格式")),
        "xml:space" | "xml:lang" => return Ok(Some(value.into())),
        // 改掉以后，里面写的地址都指到别处去。
        "xml:base" | "src" => return Err(outward()),
        _ => {}
    }
    if key.get(..2).is_some_and(|start| start.eq_ignore_ascii_case("on")) {
        return Err(Error::invalid(format!("里面有脚本（{key}）")));
    }
    if let Some((prefix, name)) = key.split_once(':') {
        return match name {
            "href" => Err(outward()),
            _ => Ok((prefix == "xmlns").then(|| value.into())),
        };
    }
    if key.starts_with("data-") {
        return Ok(None);
    }
    check_css(value)?;
    Ok(Some(value.into()))
}

/// 只能指向自己里面的一块，或者直接写在里面的照片。照片也一样要去掉拍摄信息。
fn reference(value: &str) -> Result<Cow<'_, str>> {
    let value = value.trim();
    if value.starts_with('#') {
        return Ok(value.into());
    }
    let picture = value.strip_prefix("data:image/").and_then(|rest| rest.split_once(";base64,"));
    let (_, body) = picture.ok_or_else(outward)?;
    // 有的软件每 76 个字换一行。
    let body: String = body.split_ascii_whitespace().collect();
    let bytes = STANDARD.decode(body).map_err(|_| broken())?;
    let kind = sniff(&bytes).filter(|kind| !matches!(kind, FileKind::Svg | FileKind::Pdf));
    let kind = kind.ok_or_else(|| Error::invalid("里面嵌着不认识的图片"))?;
    let cleaned = clean_picture(kind, &bytes)?;
    Ok(format!("data:{};base64,{}", kind.mime(), STANDARD.encode(cleaned)).into())
}

/// 样式可以拆成几段写，合起来再看。
fn style(reader: &mut Reader<&[u8]>, tag: &BytesStart<'_>, out: &mut Writer<Vec<u8>>) -> Result<()> {
    let mut css = String::new();
    loop {
        match reader.read_event().map_err(|_| broken())? {
            Event::Text(words) => css.push_str(&words),
            Event::CData(words) => css.push_str(&words),
            Event::GeneralRef(name) => css.push(letter(&name)?),
            Event::Comment(_) => {}
            Event::End(_) => break,
            _ => return Err(broken()),
        }
    }
    check_css(&css)?;
    let mut kept = BytesStart::new("style");
    let media = tag.try_get_attribute("media").map_err(|_| broken())?;
    if let Some(media) = media {
        kept.push_attribute(("media", media.normalized_value(XmlVersion::Implicit1_0).map_err(|_| broken())?.as_ref()));
    }
    put(out, Event::Start(kept))?;
    put(out, Event::Text(BytesText::from_escaped(escape(css.as_str()))))?;
    put(out, Event::End(BytesEnd::new("style")))
}

/// 样式里不许引用外面的东西。属性的值也按样式看，`fill`、`filter` 里都能写 `url(…)`。
fn check_css(css: &str) -> Result<()> {
    if !css.contains(['\\', '@', '(']) {
        return Ok(());
    }
    let css = without_escapes(css).to_ascii_lowercase();
    if ["@import", "image(", "image-set(", "src("].iter().any(|word| css.contains(word)) {
        return Err(outward());
    }
    let own = |rest: &str| {
        let target = rest.trim_start().trim_start_matches(['"', '\'']);
        ["#", "data:font/", "data:application/font", "data:application/x-font"].iter().any(|ok| target.starts_with(ok))
    };
    if css.split("url(").skip(1).all(own) { Ok(()) } else { Err(outward()) }
}

/// 样式里 `\5B8B` 这样的写法代表一个字。先还原，免得 `\75rl(…)` 躲过按字面的检查。
fn without_escapes(css: &str) -> String {
    let mut out = String::with_capacity(css.len());
    let mut rest = css;
    while let Some((before, after)) = rest.split_once('\\') {
        out.push_str(before);
        let digits = after.bytes().take(6).take_while(u8::is_ascii_hexdigit).count();
        match u32::from_str_radix(&after[..digits], 16) {
            Ok(code) => {
                out.push(char::from_u32(code).unwrap_or('\u{FFFD}'));
                // 后面跟着的一个空白只用来隔开。
                rest = &after[digits..];
                rest = rest.strip_prefix([' ', '\n', '\t', '\r', '\u{C}']).unwrap_or(rest);
            }
            Err(_) => rest = after,
        }
    }
    out.push_str(rest);
    out
}

/// `&lt;`、`&#160;` 这类代表的那个字。别的符号要靠外面的定义才知道是什么。
fn letter(name: &BytesRef<'_>) -> Result<char> {
    let given = name.resolve_char_ref().map_err(|_| broken())?;
    let known = || resolve_predefined_entity(name).and_then(|text| text.chars().next());
    given.or_else(known).ok_or_else(|| Error::invalid("里面有自定义的符号"))
}

fn outward() -> Error {
    Error::invalid("里面引用了外面的内容")
}
