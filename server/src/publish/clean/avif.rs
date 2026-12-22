//! AVIF 里的 Exif 和 XMP 用偏移量指来指去，摘掉一块，其他的位置都要重算，算错了图就坏了。所以这里
//! 只检查，带着的请作者自己去掉。

use markio_base::{Error, Result};

use super::{Reader, broken};

pub(super) fn is_avif(bytes: &[u8]) -> bool {
    let mut input = Reader(bytes);
    let Ok(Some((kind, body))) = next_box(&mut input) else { return false };
    // 四个字节一个：主要的品牌、版本号、兼容的品牌。
    kind == b"ftyp" && body.chunks(4).any(|brand| brand == b"avif" || brand == b"avis")
}

/// Exif 和 XMP 开头的样子。有的软件只是不再列出来，内容还留在画面数据中间。
const MARKS: [&[u8]; 5] = [b"Exif\0\0", b"II*\0\x08\0\0\0", b"MM\0*\0\0\0\x08", b"http://ns.adobe.com/", b"<x:xmpmeta"];

pub(super) fn check(bytes: &[u8]) -> Result<()> {
    if MARKS.iter().any(|mark| holds(bytes, mark)) {
        return Err(carries());
    }
    let mut input = Reader(bytes);
    let mut pictures = 0;
    while let Some((kind, body)) = next_box(&mut input)? {
        match kind {
            b"meta" => {
                pictures += 1;
                check_items(body)?;
            }
            // 会动的图：里面只该有时间表，说明文字放在这两种盒子里。
            b"moov" if [b"udta", b"uuid", b"mett"].iter().any(|name| holds(body, *name)) => return Err(carries()),
            b"ftyp" | b"mdat" | b"moov" => {}
            // 留着占位的空地。
            b"free" | b"skip" if body.iter().all(|byte| *byte == 0) => {}
            _ => return Err(carries()),
        }
    }
    if pictures == 0 { Err(broken()) } else { Ok(()) }
}

/// 尺寸、颜色、编码、透明、裁剪和转向。别的属性能写题目、说明、创建时间。
const PROPERTIES: [&[u8; 4]; 16] = [
    b"a1lx", b"a1op", b"amve", b"auxC", b"av1C", b"cclv", b"clap", b"clli", b"colr", b"imir", b"irot", b"ispe",
    b"lsel", b"mdcv", b"pasp", b"pixi",
];

/// `meta` 里列着这个文件有哪些东西、每样是什么。
fn check_items(meta: &[u8]) -> Result<()> {
    let mut input = Reader(meta.get(4..).ok_or_else(broken)?);
    while let Some((kind, body)) = next_box(&mut input)? {
        match kind {
            b"iinf" => {
                // 版本 0 的个数是两个字节，后来的是四个。
                let skip = if body.first() == Some(&0) { 6 } else { 8 };
                let mut items = Reader(body.get(skip..).ok_or_else(broken)?);
                while let Some((_, item)) = next_box(&mut items)? {
                    check_item(item)?;
                }
            }
            b"iprp" => check_properties(body)?,
            b"hdlr" | b"pitm" | b"iloc" | b"iref" | b"idat" | b"dinf" | b"grpl" => {}
            _ => return Err(carries()),
        }
    }
    Ok(())
}

fn check_properties(all: &[u8]) -> Result<()> {
    let mut input = Reader(all);
    while let Some((kind, body)) = next_box(&mut input)? {
        let mut properties = Reader(if kind == b"ipco" { body } else { &[] });
        while let Some((kind, _)) = next_box(&mut properties)? {
            if !PROPERTIES.contains(&kind) {
                return Err(carries());
            }
        }
    }
    Ok(())
}

fn check_item(item: &[u8]) -> Result<()> {
    let at = match item.first() {
        Some(2) => 8,
        Some(3) => 10,
        _ => return Err(broken()),
    };
    match item.get(at..at + 4).ok_or_else(broken)? {
        b"Exif" | b"mime" | b"uri " => Err(carries()),
        _ => Ok(()),
    }
}

/// 一个盒子：长度、名字、内容。读完了是 `None`。
fn next_box<'a>(input: &mut Reader<'a>) -> Result<Option<(&'a [u8; 4], &'a [u8])>> {
    if input.0.is_empty() {
        return Ok(None);
    }
    let whole = input.0.len();
    let short = input.size()?;
    let kind: &[u8; 4] = input.take(4)?.try_into().map_err(|_| broken())?;
    let length = match short {
        0 => whole,
        1 => usize::try_from(u64::from_be_bytes(input.array()?)).map_err(|_| broken())?,
        length => length,
    };
    let head = whole - input.0.len();
    Ok(Some((kind, input.take(length.checked_sub(head).ok_or_else(broken)?)?)))
}

fn holds(body: &[u8], words: &[u8]) -> bool {
    body.windows(words.len()).any(|here| here == words)
}

fn carries() -> Error {
    Error::invalid("可能带着拍摄地点、设备这些信息，AVIF 没法可靠地去掉。导出时不带这些信息，或者换成 JPEG、PNG、WebP")
}
