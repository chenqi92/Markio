//! PNG 是一块接一块的，每块开头写着名字。只留画面、颜色和动画要用的，文字、时间、Exif 和各家
//! 软件自己加的都不要。
//!
//! 结束块后面的也不要。有的截图工具裁剪以后不截断文件，后面还拖着裁掉的那部分。

use markio_base::{Error, Result};

use super::{Reader, broken, turn};

const HEAD: usize = 8;
/// 画面本身。
const PICTURE: [&[u8]; 4] = [b"IHDR", b"PLTE", b"IDAT", b"IEND"];
/// 透明、颜色、尺寸和动画。
const NEEDED: [&[u8]; 14] = [
    b"tRNS", b"gAMA", b"cHRM", b"sRGB", b"iCCP", b"cICP", b"mDCV", b"cLLI", b"sBIT", b"bKGD", b"pHYs", b"acTL",
    b"fcTL", b"fdAT",
];

pub(super) fn clean(bytes: &[u8]) -> Result<Vec<u8>> {
    let mut input = Reader(bytes);
    let mut out = Vec::with_capacity(bytes.len());
    out.extend(input.take(HEAD)?);
    loop {
        let whole = input.0;
        let length = input.size()?;
        let name = input.take(4)?;
        let body = input.take(length)?;
        input.take(4)?;
        if PICTURE.contains(&name) || NEEDED.contains(&name) {
            out.extend(&whole[..length + 12]);
        } else if name == b"eXIf" {
            turn::turned(body).into_iter().for_each(|turn| chunk(name, &turn::only(turn), &mut out));
        } else if name.first().is_some_and(u8::is_ascii_uppercase) {
            // 名字大写开头的，不认识就画不出来。
            return Err(Error::invalid("里面有不认识的内容，浏览器显示不出来"));
        }
        if name == b"IEND" {
            return if out.len() > HEAD + 12 { Ok(out) } else { Err(broken()) };
        }
    }
}

fn chunk(name: &[u8], body: &[u8], out: &mut Vec<u8>) {
    let length = u32::try_from(body.len()).unwrap_or(u32::MAX);
    out.extend(length.to_be_bytes());
    let start = out.len();
    out.extend(name);
    out.extend(body);
    let sum = checksum(&out[start..]);
    out.extend(sum.to_be_bytes());
}

/// 每块末尾的 CRC-32，对不上时整张图都不显示。
fn checksum(bytes: &[u8]) -> u32 {
    let step = |sum: u32, byte: &u8| {
        (0..8).fold(sum ^ u32::from(*byte), |sum, _| if sum & 1 == 1 { (sum >> 1) ^ 0xEDB8_8320 } else { sum >> 1 })
    };
    !bytes.iter().fold(u32::MAX, step)
}
