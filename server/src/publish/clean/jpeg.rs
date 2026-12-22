//! JPEG 是一段接一段的：留下解码和颜色要用的，其余的附加信息都不要。
//!
//! 结束标记后面的也不要。有的手机把几秒短片接在照片后面，里面又有一份拍摄地点。

use std::borrow::Cow;

use markio_base::Result;

use super::{Reader, broken, turn};

const END: u8 = 0xD9;
const SCAN: u8 = 0xDA;
const COMMENT: u8 = 0xFE;
const EXIF: &[u8] = b"Exif\0\0";
/// JFIF 段里到缩略图尺寸为止的长度。
const JFIF: usize = 12;
/// Adobe 段有用的只有这么长。
const ADOBE: usize = 12;

pub(super) fn clean(bytes: &[u8]) -> Result<Vec<u8>> {
    let mut input = Reader(bytes);
    let mut out = Vec::with_capacity(bytes.len());
    out.extend(input.take(2)?);
    let mut turned = false;
    let mut drawn = false;
    loop {
        // 有的软件不写结束标记，浏览器照样能看，这里替它补上。
        if drawn && input.0.is_empty() {
            out.extend([0xFF, END]);
            return Ok(out);
        }
        match marker(&mut input)? {
            END if drawn => {
                out.extend([0xFF, END]);
                return Ok(out);
            }
            // 有的只该出现在画面数据里面，有的谁都不认识，浏览器遇到就不往下看了。
            0x01..=0xBF | 0xC8 | 0xD0..=END | 0xDE | 0xDF | 0xF0..=0xFD => return Err(broken()),
            kind => {
                let length = usize::from(u16::from_be_bytes(input.array()?)).checked_sub(2).ok_or_else(broken)?;
                let kept = keep(kind, input.take(length)?, &mut turned);
                if let Some(body) = kept {
                    segment(kind, &body, &mut out)?;
                }
                if kind == SCAN {
                    out.extend(input.take(scan_length(input.0))?);
                    drawn = true;
                }
            }
        }
    }
}

/// 下一个标记。前面允许垫几个 `FF`。
fn marker(input: &mut Reader<'_>) -> Result<u8> {
    if input.byte()? != 0xFF {
        return Err(broken());
    }
    loop {
        match input.byte()? {
            0xFF => {}
            0x00 => return Err(broken()),
            kind => return Ok(kind),
        }
    }
}

/// 留下来的样子。附加信息只留认得的，因为每家相机都有自己的一套，数不过来。
fn keep<'a>(kind: u8, body: &'a [u8], turned: &mut bool) -> Option<Cow<'a, [u8]>> {
    match kind {
        // 缩略图可能是裁剪之前的原图，把它的尺寸改成零。
        0xE0 if body.starts_with(b"JFIF\0") && body.len() >= JFIF + 2 => {
            Some(Cow::Owned([&body[..JFIF], &[0, 0]].concat()))
        }
        0xE1 if body.starts_with(EXIF) && !*turned => {
            let turn = turn::turned(&body[EXIF.len()..])?;
            *turned = true;
            Some(Cow::Owned([EXIF, &turn::only(turn)].concat()))
        }
        // 没有这两样，颜色会不对。
        0xE2 if body.starts_with(b"ICC_PROFILE\0") => Some(Cow::Borrowed(body)),
        0xEE if body.starts_with(b"Adobe") => Some(Cow::Borrowed(body.get(..ADOBE).unwrap_or(body))),
        0xE0..=0xEF | COMMENT => None,
        _ => Some(Cow::Borrowed(body)),
    }
}

fn segment(kind: u8, body: &[u8], out: &mut Vec<u8>) -> Result<()> {
    let length = u16::try_from(body.len() + 2).map_err(|_| broken())?;
    out.extend([0xFF, kind]);
    out.extend(length.to_be_bytes());
    out.extend(body);
    Ok(())
}

/// 画面数据到哪里为止。里面的 `FF` 后面跟着 `00` 或者重新同步的标记，都还算画面。
fn scan_length(data: &[u8]) -> usize {
    let ends = |pair: &[u8]| pair[0] == 0xFF && !matches!(pair[1], 0x00 | 0xD0..=0xD7 | 0xFF);
    data.windows(2).position(ends).unwrap_or(data.len())
}
