//! WebP 也是一块接一块的。去掉 Exif 和 XMP 以后，开头那块里“有 Exif、有 XMP”的记号也要改，否则有的
//! 软件当成坏文件。

use markio_base::Result;

use super::{Reader, broken, turn};

const HEAD: usize = 12;
const HAS_EXIF: u8 = 0x08;
const HAS_XMP: u8 = 0x04;
/// 一帧开头写着位置、大小和停多久，后面也是一块接一块的。
const FRAME: usize = 16;

pub(super) fn clean(bytes: &[u8]) -> Result<Vec<u8>> {
    let mut input = Reader(bytes);
    let mut out = input.take(HEAD)?.to_vec();
    // 声明的长度以外的不看也不要。
    let length = Reader(&bytes[4..]).size_le()?.checked_sub(4).ok_or_else(broken)?;
    let mut input = Reader(input.take(length)?);
    let mut drawn = false;
    let mut turned = None;
    while let Some((name, body)) = next_chunk(&mut input)? {
        match name {
            b"VP8X" => {
                let mut body = body.to_vec();
                *body.first_mut().ok_or_else(broken)? &= !(HAS_EXIF | HAS_XMP);
                chunk(name, &body, &mut out)?;
            }
            b"ICCP" | b"ANIM" => chunk(name, body, &mut out)?,
            b"ANMF" => {
                let mut frame = Reader(body);
                let mut kept = frame.take(FRAME)?.to_vec();
                while let Some((name, body)) = next_chunk(&mut frame)? {
                    drawn |= picture(name, body, &mut kept)?;
                }
                chunk(name, &kept, &mut out)?;
            }
            // 有的软件把 JPEG 里的那个开头也抄了进来。
            b"EXIF" => turned = turn::turned(body.strip_prefix(b"Exif\0\0").unwrap_or(body)),
            _ => drawn |= picture(name, body, &mut out)?,
        }
    }
    if !drawn {
        return Err(broken());
    }
    // 只有开头是 VP8X 的才能带 Exif。
    if let Some(turn) = turned.filter(|_| out[HEAD..].starts_with(b"VP8X")) {
        out[HEAD + 8] |= HAS_EXIF;
        chunk(b"EXIF", &turn::only(turn), &mut out)?;
    }
    let length = u32::try_from(out.len() - 8).map_err(|_| broken())?;
    out[4..8].copy_from_slice(&length.to_le_bytes());
    Ok(out)
}

/// 是画面就留下。返回画没画出东西，只有透明度的不算。
fn picture(name: &[u8], body: &[u8], out: &mut Vec<u8>) -> Result<bool> {
    if matches!(name, b"VP8 " | b"VP8L" | b"ALPH") {
        chunk(name, body, out)?;
    }
    Ok(matches!(name, b"VP8 " | b"VP8L"))
}

/// 名字和内容。读完了是 `None`。
fn next_chunk<'a>(input: &mut Reader<'a>) -> Result<Option<(&'a [u8], &'a [u8])>> {
    if input.0.is_empty() {
        return Ok(None);
    }
    let name = input.take(4)?;
    let length = input.size_le()?;
    let body = input.take(length)?;
    if length % 2 == 1 && !input.0.is_empty() {
        input.byte()?;
    }
    Ok(Some((name, body)))
}

fn chunk(name: &[u8], body: &[u8], out: &mut Vec<u8>) -> Result<()> {
    out.extend(name);
    out.extend(u32::try_from(body.len()).map_err(|_| broken())?.to_le_bytes());
    out.extend(body);
    // 长度是单数时补一个零，下一块才对得齐。
    if body.len() % 2 == 1 {
        out.push(0);
    }
    Ok(())
}
