//! 公开之前，去掉图片里带着的拍摄地点、设备、作者这些信息。
//!
//! 只动外面的容器，画面的数据一个字节不改，图不会变糊。读不完整、里面有认不出的东西，一律
//! 不放行：说不清里面有什么，就不能当作已经去掉了。

mod avif;
mod gif;
mod jpeg;
mod png;
mod svg;
mod turn;
mod webp;

use std::borrow::Cow;

use markio_base::{Error, Result};

use crate::link::FileKind;

/// 返回可以公开的内容。拒绝时，说明里写清楚原因，直接给人看。
pub(super) fn clean(kind: FileKind, bytes: &[u8]) -> Result<Cow<'_, [u8]>> {
    match sniff(bytes) {
        Some(real) if real == kind => {}
        Some(real) => {
            let real = real.extension();
            return Err(Error::invalid(format!("扩展名和内容对不上，它其实是 .{real}，改好名字再公开")));
        }
        None => return Err(Error::invalid(format!("内容不像 .{}，可能已经损坏", kind.extension()))),
    }
    match kind {
        FileKind::Jpeg => jpeg::clean(bytes).map(Cow::Owned),
        FileKind::Png => png::clean(bytes).map(Cow::Owned),
        FileKind::Webp => webp::clean(bytes).map(Cow::Owned),
        FileKind::Gif => gif::clean(bytes).map(Cow::Owned),
        FileKind::Svg => svg::clean(bytes).map(Cow::Owned),
        FileKind::Avif => avif::check(bytes).map(|()| Cow::Borrowed(bytes)),
        // 作者信息散在各处，去不干净，由预览提醒。
        FileKind::Pdf => Ok(Cow::Borrowed(bytes)),
    }
}

/// 按文件头认真实的类型。扩展名是人写的，不能信。
pub(super) fn sniff(bytes: &[u8]) -> Option<FileKind> {
    let kind = match bytes {
        [0x89, b'P', b'N', b'G', b'\r', b'\n', 0x1A, b'\n', ..] => FileKind::Png,
        [0xFF, 0xD8, 0xFF, ..] => FileKind::Jpeg,
        [b'G', b'I', b'F', b'8', b'7' | b'9', b'a', ..] => FileKind::Gif,
        [b'R', b'I', b'F', b'F', _, _, _, _, b'W', b'E', b'B', b'P', ..] => FileKind::Webp,
        [b'%', b'P', b'D', b'F', b'-', ..] => FileKind::Pdf,
        _ if avif::is_avif(bytes) => FileKind::Avif,
        _ if svg::is_svg(bytes) => FileKind::Svg,
        _ => return None,
    };
    Some(kind)
}

/// 按顺序往下读的一段字节。读过了头，就是文件不完整。
struct Reader<'a>(&'a [u8]);

impl<'a> Reader<'a> {
    fn take(&mut self, count: usize) -> Result<&'a [u8]> {
        let (head, rest) = self.0.split_at_checked(count).ok_or_else(broken)?;
        self.0 = rest;
        Ok(head)
    }

    fn array<const N: usize>(&mut self) -> Result<[u8; N]> {
        self.take(N)?.try_into().map_err(|_| broken())
    }

    fn byte(&mut self) -> Result<u8> {
        self.array::<1>().map(|[byte]| byte)
    }

    /// 文件里写着的长度，超出内存地址的当作损坏。
    fn size(&mut self) -> Result<usize> {
        usize::try_from(u32::from_be_bytes(self.array()?)).map_err(|_| broken())
    }

    fn size_le(&mut self) -> Result<usize> {
        usize::try_from(u32::from_le_bytes(self.array()?)).map_err(|_| broken())
    }
}

fn broken() -> Error {
    Error::invalid("读不完整，可能已经损坏")
}

#[cfg(test)]
mod tests;
