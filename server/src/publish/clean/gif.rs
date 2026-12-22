//! GIF：留下画面和循环次数，注释、文字和 XMP 都不要。

use markio_base::Result;

use super::{Reader, broken};

const EXTENSION: u8 = 0x21;
const IMAGE: u8 = 0x2C;
const END: u8 = 0x3B;
/// 每一帧停多久、哪种颜色透明。
const TIMING: u8 = 0xF9;
const APPLICATION: u8 = 0xFF;
/// 循环几遍。两个名字都有软件在用。
const LOOPS: [&[u8]; 2] = [b"NETSCAPE2.0", b"ANIMEXTS1.0"];

pub(super) fn clean(bytes: &[u8]) -> Result<Vec<u8>> {
    let mut input = Reader(bytes);
    let mut out = Vec::with_capacity(bytes.len());
    let head = input.take(13)?;
    out.extend(head);
    out.extend(input.take(palette(head[10]))?);
    let mut drawn = false;
    loop {
        // 有的软件不写结尾，浏览器照样能看，这里替它补上。
        if drawn && input.0.is_empty() {
            out.push(END);
            return Ok(out);
        }
        let whole = input.0;
        match input.byte()? {
            EXTENSION => {
                let label = input.byte()?;
                let first = input.0.get(1..12).unwrap_or_default();
                let kept = label == TIMING || (label == APPLICATION && LOOPS.contains(&first));
                skip_blocks(&mut input)?;
                if kept {
                    out.extend(&whole[..whole.len() - input.0.len()]);
                }
            }
            IMAGE => {
                let about = input.take(9)?;
                input.take(palette(about[8]))?;
                input.byte()?;
                skip_blocks(&mut input)?;
                out.extend(&whole[..whole.len() - input.0.len()]);
                drawn = true;
            }
            END if drawn => {
                out.push(END);
                return Ok(out);
            }
            _ => return Err(broken()),
        }
    }
}

/// 颜色表有多长，写在一个字节的最高位和最低三位里。
fn palette(flags: u8) -> usize {
    if flags & 0x80 == 0 { 0 } else { 3 << ((flags & 0x07) + 1) }
}

/// 数据分成小块，每块开头是长度，长度为零就完了。
fn skip_blocks(input: &mut Reader<'_>) -> Result<()> {
    loop {
        match input.byte()? {
            0 => return Ok(()),
            length => input.take(usize::from(length))?,
        };
    }
}
