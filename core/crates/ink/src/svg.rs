//! 存成 SVG，再从 SVG 读回来。
//!
//! 一行一笔，外形和原始数据都在同一行里。别处看到的永远是浅纸深墨：颜色写在每一笔自己
//! 身上，最底下垫一层纸色。样式表、跟着系统明暗切换都不用，很多看图的地方不认，画出来
//! 会是一片黑。
//!
//! 别的软件改写过的文件可能少几笔、多出我们不认识的东西。[`Drawing::from_svg`] 只认完全
//! 读得懂的，拿来接着写、拿来合并都只能用它：读漏了还存回去，别的设备上的笔迹会一起没掉。
//! 只是要看，用 [`Drawing::salvage`]。

use std::fmt::Write as _;

use markio_base::{Code, Error, Result};
use quick_xml::events::{BytesStart, Event};
use quick_xml::{Reader, XmlVersion, escape::escape};

use crate::model::SheetId;
use crate::outline::{Outline, outline};
use crate::{Color, Drawing, Recognized, Stroke, Tool, codec};

const FORMAT: &str = "1";

/// 文件里的一个单位分成这么多格，外形的坐标就全是整数。
const GRID: f32 = 20.0;

/// 别处看到的颜色。
const PAPER: &str = "#fffefb";
const INK: &str = "#1f1f1f";
const ACCENT: &str = "#2f6f5e";
const ALERT: &str = "#b3261e";
const MARKER: &str = "#ffd84d";

/// 比这还大就不读了，免得一个坏文件把手机的内存吃光。
const LARGEST_FILE: usize = 64 * 1024 * 1024;

/// 读回来的结果。
struct Reading {
    drawing: Drawing,
    /// 有看不懂的东西：别的软件加的，或者有几笔读不出来。
    puzzles: bool,
}

impl Drawing {
    /// 是不是我们写的手写块。只看开头，不解析全文。
    pub fn is_ink(bytes: &[u8]) -> bool {
        let head = String::from_utf8_lossy(&bytes[..bytes.len().min(4096)]);
        let root = head.find("<svg").map(|at| &head[at..]);
        root.is_some_and(|root| root[..root.find('>').unwrap_or(root.len())].contains("data-markio="))
    }

    pub fn to_svg(&self) -> Result<String> {
        self.check()?;
        let mut out = self.head(&format!(
            " data-markio=\"{FORMAT}\" data-sheet=\"{}\" data-dpi=\"{}\"",
            self.sheet,
            short(self.per_inch)
        ));
        if let Some(Recognized { text, by, stale }) = &self.recognized {
            let stale = if *stale { " data-stale=\"1\"" } else { "" };
            let _ = writeln!(out, "<desc data-by=\"{}\"{stale}>{}</desc>", escape(clean(by)), escape(clean(text)));
        }
        for stroke in &self.strokes {
            // 按存进去的精度算外形，打开再保存才会一个字节都不变。
            let kept = stroke.kept();
            let kind = match kept.tool {
                Tool::Pen => "pen",
                Tool::Pencil => "pencil",
                Tool::Marker => "marker",
            };
            let color = match kept.color {
                Color::Ink => "ink".to_owned(),
                Color::Accent => "accent".to_owned(),
                Color::Alert => "alert".to_owned(),
                Color::Fixed(rgb) => hex(rgb),
            };
            let _ = writeln!(
                out,
                "<path data-i=\"{}\" data-k=\"{kind} {color}\"{} data-w=\"{}\" data-p=\"{}\"/>",
                kept.id,
                shape(&kept, self.per_inch),
                short(kept.width),
                codec::encode(&kept.points)
            );
        }
        out.push_str("</svg>\n");
        Ok(out)
    }

    /// 给外面的人看的一份：只有画出来的样子，没有落笔的快慢轻重和时间，也没有认出来的字。
    pub fn to_picture(&self) -> Result<String> {
        self.check()?;
        let mut out = self.head("");
        for stroke in &self.strokes {
            let _ = writeln!(out, "<path{}/>", shape(&stroke.kept(), self.per_inch));
        }
        out.push_str("</svg>\n");
        Ok(out)
    }

    fn head(&self, ours: &str) -> String {
        let (w, h) = (short(self.width), short(self.height));
        let (columns, rows) = (grid(self.width), grid(self.height));
        format!(
            "<svg xmlns=\"http://www.w3.org/2000/svg\"{ours} width=\"{w}\" height=\"{h}\" \
             viewBox=\"0 0 {columns} {rows}\" fill=\"{INK}\">\n\
             <rect data-k=\"paper\" width=\"{columns}\" height=\"{rows}\" fill=\"{PAPER}\"/>\n"
        )
    }

    /// 读回来接着写。有一处看不懂就不给，免得存回去时弄丢。
    pub fn from_svg(bytes: &[u8]) -> Result<Self> {
        let Reading { drawing, puzzles } = read(bytes)?;
        if puzzles {
            return Err(Error::unsupported("这一页被别的软件改过，里面有看不懂的内容，只能看"));
        }
        Ok(drawing)
    }

    /// 能读出多少算多少，只用来看，或者另存成新的一张。
    pub fn salvage(bytes: &[u8]) -> Result<Self> {
        let mut drawing = read(bytes)?.drawing;
        drawing.sheet = SheetId::generate();
        Ok(drawing)
    }
}

fn read(bytes: &[u8]) -> Result<Reading> {
    if bytes.len() > LARGEST_FILE {
        return Err(Error::new(Code::TooLarge, "手写块太大"));
    }
    if !Drawing::is_ink(bytes) {
        return Err(Error::unsupported("不是 Markio 的手写块"));
    }
    let text = std::str::from_utf8(bytes).map_err(|_| Error::corrupt("手写块的编码不对"))?;
    let text = without_conflict_marks(text.trim_start_matches('\u{feff}'));
    let mut reader = Reader::from_str(&text);
    let (mut drawing, mut puzzles) = (None::<Drawing>, false);
    // 正在哪个元素里面。只有说明文字和别的软件的附注会有下一层。
    let mut inside: Vec<String> = Vec::new();
    loop {
        let event = reader.read_event().map_err(|_| Error::corrupt("手写块不完整"))?;
        let in_desc = inside.last().is_some_and(|name| name == "desc");
        match event {
            Event::Start(tag) | Event::Empty(tag) if inside.iter().any(|name| is_note(name)) => {
                // 附注里面的不管，但要数清楚层数。
                let _ = tag;
            }
            Event::Start(tag) => {
                let name = tag.name().as_ref().to_owned();
                puzzles |= !read_element(&name, &tag, &mut drawing)?;
                if name != "svg" {
                    inside.push(name);
                }
            }
            Event::Empty(tag) => puzzles |= !read_element(tag.name().as_ref(), &tag, &mut drawing)?,
            Event::End(tag) => {
                if inside.last().is_some_and(|name| *name == tag.name().as_ref()) {
                    inside.pop();
                }
            }
            Event::Text(words) if in_desc => push_text(&mut drawing, &words)?,
            Event::CData(words) if in_desc => push_text(&mut drawing, &words)?,
            Event::GeneralRef(entity) if in_desc => push_text(&mut drawing, &unescape_ref(&entity)?)?,
            Event::Text(words) => puzzles |= inside.is_empty() && !words.trim().is_empty(),
            Event::Eof => break,
            _ => {}
        }
    }
    let mut drawing = drawing.ok_or_else(|| Error::corrupt("手写块不完整"))?;
    drawing.strokes.sort_by_key(|s| s.id);
    drawing.strokes.dedup_by_key(|s| s.id);
    drawing.check()?;
    Ok(Reading { drawing, puzzles })
}

/// 画图软件自己记的东西，丢了不影响画面。
fn is_note(name: &str) -> bool {
    matches!(name, "metadata" | "title" | "sodipodi:namedview")
}

/// 读一个元素。返回假就是看不懂。
fn read_element(name: &str, tag: &BytesStart<'_>, drawing: &mut Option<Drawing>) -> Result<bool> {
    match name {
        "svg" => {
            let (root, is_ours) = read_root(tag)?;
            match drawing {
                // Git 把两边的头一行都留下了，取大的。
                Some(first) => {
                    first.width = first.width.max(root.width);
                    first.height = first.height.max(root.height);
                }
                None => *drawing = Some(root),
            }
            Ok(is_ours)
        }
        "desc" => {
            let stale = attribute(tag, "data-stale")?.is_some();
            let by = attribute(tag, "data-by")?.unwrap_or_default();
            page(drawing)?.recognized = Some(Recognized { text: String::new(), by, stale });
            Ok(true)
        }
        "path" | "rect" => {
            // 有的软件会把矩形也改写成路径。
            if attribute(tag, "data-k")?.as_deref() == Some("paper") {
                return Ok(true);
            }
            let Some(stroke) = read_stroke(tag).ok().flatten().filter(|_| name == "path") else { return Ok(false) };
            page(drawing)?.strokes.push(stroke);
            only(tag, &["data-i", "data-k", "data-w", "data-p", "d", "fill", "opacity", "fill-opacity", "id"])
        }
        _ => Ok(is_note(name)),
    }
}

/// 笔画上多出来的属性会改变它的样子，例如整体挪了位置，而原始数据还在老地方。
fn only(tag: &BytesStart<'_>, known: &[&str]) -> Result<bool> {
    for attribute in tag.attributes() {
        let attribute = attribute.map_err(|_| Error::corrupt("手写块不完整"))?;
        if !known.contains(&attribute.key.as_ref()) {
            return Ok(false);
        }
    }
    Ok(true)
}

/// 用 Git 管理的文件夹里，两边都在末尾加了笔画时会留下冲突标记。去掉标记，两边的都在，
/// 重复的按编号去掉。
fn without_conflict_marks(text: &str) -> std::borrow::Cow<'_, str> {
    if !text.contains("\n<<<<<<< ") {
        return text.into();
    }
    let mut in_base = false;
    let keep = |line: &&str| {
        if line.starts_with("||||||| ") {
            in_base = true;
        } else if line.starts_with("=======") {
            in_base = false;
            return false;
        }
        !in_base && !line.starts_with("<<<<<<< ") && !line.starts_with(">>>>>>> ")
    };
    text.split_inclusive('\n').filter(keep).collect::<String>().into()
}

fn page(drawing: &mut Option<Drawing>) -> Result<&mut Drawing> {
    drawing.as_mut().ok_or_else(|| Error::corrupt("手写块不完整"))
}

fn push_text(drawing: &mut Option<Drawing>, words: &str) -> Result<()> {
    if let Some(recognized) = &mut page(drawing)?.recognized {
        recognized.text.push_str(words);
    }
    Ok(())
}

fn unescape_ref(name: &str) -> Result<String> {
    let whole = format!("&{name};");
    quick_xml::escape::unescape(&whole).map(Into::into).map_err(|_| Error::corrupt("手写块里有不认识的符号"))
}

/// 返回的真假是头一行有没有缺东西。
fn read_root(tag: &BytesStart<'_>) -> Result<(Drawing, bool)> {
    match attribute(tag, "data-markio")?.as_deref() {
        Some(FORMAT) => {}
        Some(_) => return Err(Error::unsupported("手写块是更新版本的应用写的，请先升级")),
        None => return Err(Error::unsupported("不是 Markio 的手写块")),
    }
    let number = |name| -> Result<f32> {
        let text = attribute(tag, name)?.unwrap_or_default();
        text.trim_end_matches("px").parse().map_err(|_| Error::corrupt("手写块的大小不对"))
    };
    let mut drawing = Drawing::new(number("width")?, number("height")?, number("data-dpi")?);
    let sheet = attribute(tag, "data-sheet")?.and_then(|id| id.parse().ok());
    if let Some(sheet) = sheet {
        drawing.sheet = sheet;
    }
    Ok((drawing, sheet.is_some() && attribute(tag, "transform")?.is_none()))
}

/// 没有原始数据的 `path` 是别的软件加的，不是一笔。
fn read_stroke(tag: &BytesStart<'_>) -> Result<Option<Stroke>> {
    let broken = || Error::corrupt("有一笔的数据读不出来");
    let (Some(id), Some(points)) = (attribute(tag, "data-i")?, attribute(tag, "data-p")?) else { return Ok(None) };
    let kind = attribute(tag, "data-k")?.unwrap_or_default();
    let (tool, color) = kind.split_once(' ').ok_or_else(broken)?;
    let tool = match tool {
        "pen" => Tool::Pen,
        "pencil" => Tool::Pencil,
        "marker" => Tool::Marker,
        _ => return Err(broken()),
    };
    let color = match color {
        "ink" => Color::Ink,
        "accent" => Color::Accent,
        "alert" => Color::Alert,
        fixed => Color::Fixed(from_hex(fixed).ok_or_else(broken)?),
    };
    let width = attribute(tag, "data-w")?.and_then(|w| w.parse().ok()).ok_or_else(broken)?;
    Ok(Some(Stroke { id: id.parse()?, tool, color, width, points: codec::decode(&points)? }))
}

fn attribute(tag: &BytesStart<'_>, name: &str) -> Result<Option<String>> {
    let found = tag.try_get_attribute(name).map_err(|_| Error::corrupt("手写块不完整"))?;
    let value = found.map(|a| {
        a.normalized_value(XmlVersion::Implicit1_0).map(Into::into).map_err(|_| Error::corrupt("手写块不完整"))
    });
    value.transpose()
}

fn hex([r, g, b]: [u8; 3]) -> String {
    format!("#{r:02x}{g:02x}{b:02x}")
}

fn from_hex(text: &str) -> Option<[u8; 3]> {
    let digits = text.strip_prefix('#').filter(|d| d.len() == 6 && d.is_ascii())?;
    let part = |at: usize| u8::from_str_radix(&digits[at..at + 2], 16).ok();
    Some([part(0)?, part(2)?, part(4)?])
}

/// 控制字符在 XML 里不合法，写进去整个文件就打不开了。
fn clean(text: &str) -> String {
    text.chars().filter(|c| !c.is_control() || matches!(c, '\n' | '\t')).collect()
}

/// 别处画这一笔要用的属性：颜色和外形。
fn shape(stroke: &Stroke, per_inch: f32) -> String {
    let fill = match (stroke.tool, stroke.color) {
        (Tool::Marker, Color::Ink) => Some(MARKER.to_owned()),
        (_, Color::Ink) => None,
        (_, Color::Accent) => Some(ACCENT.to_owned()),
        (_, Color::Alert) => Some(ALERT.to_owned()),
        (_, Color::Fixed(rgb)) => Some(hex(rgb)),
    };
    let fill = fill.map(|fill| format!(" fill=\"{fill}\"")).unwrap_or_default();
    let clear = if stroke.tool == Tool::Marker { " opacity=\".45\"" } else { "" };
    format!("{fill}{clear} d=\"{}\"", draw(&outline(stroke, per_inch)))
}

/// 外形写成相邻中点之间的二次曲线，每段的控制点正好是上一段的镜像，只要写终点。
///
/// 控制点落在两格一个的网格上，中点就落在整格上，一路镜像过去没有误差。
fn draw(shape: &Outline) -> String {
    let halves = |v: f32| (f64::from(v) * f64::from(GRID) / 2.0).round() as i64;
    let mut points: Vec<(i64, i64)> = Vec::with_capacity(shape.0.len());
    for &(x, y) in &shape.thinned(0.08).0 {
        let at = (halves(x), halves(y));
        if points.last() != Some(&at) {
            points.push(at);
        }
    }
    while points.len() > 1 && points.first() == points.last() {
        points.pop();
    }
    let Some(&first) = points.first() else { return String::new() };
    if points.len() < 3 {
        return format!("M{} {}h2v2h-2z", first.0 * 2, first.1 * 2);
    }
    let middle = |i: usize| {
        let (a, b) = (points[i], points[(i + 1) % points.len()]);
        (a.0 + b.0, a.1 + b.1)
    };
    let start = middle(points.len() - 1);
    let mut out = Numbers(format!("M{} {}q", start.0, start.1));
    let mut last = middle(0);
    for value in [first.0 * 2 - start.0, first.1 * 2 - start.1, last.0 - start.0, last.1 - start.1] {
        out.push(value);
    }
    out.0.push('t');
    for i in 1..points.len() {
        let end = middle(i);
        out.push(end.0 - last.0);
        out.push(end.1 - last.1);
        last = end;
    }
    out.0.push('z');
    out.0
}

/// 一串数。负号本身就能隔开两个数。
struct Numbers(String);

impl Numbers {
    fn push(&mut self, value: i64) {
        if value >= 0 && self.0.ends_with(|c: char| c.is_ascii_digit()) {
            self.0.push(' ');
        }
        let _ = write!(self.0, "{value}");
    }
}

fn grid(value: f32) -> i64 {
    (f64::from(value) * f64::from(GRID)).round() as i64
}

pub(crate) fn short(value: f32) -> String {
    let text = format!("{value:.2}");
    text.trim_end_matches('0').trim_end_matches('.').to_owned()
}
