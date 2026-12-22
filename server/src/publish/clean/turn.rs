//! 照片该怎么转。手机横着存、靠一个数字说明要转几度，这个数字和拍摄地点写在同一块 Exif 里。
//! 所以整块去掉之前，先把方向挑出来，另写一块只有方向的。

const TAG: u16 = 0x0112;
/// 一个 16 位的数。
const SHORT: u16 = 3;

/// `exif` 从字节序标记开始。1 是不用转，2 到 8 是各种转和翻；没写或者写错了是 `None`。
pub(super) fn turned(exif: &[u8]) -> Option<u8> {
    let little = match exif.get(..4)? {
        b"II*\0" => true,
        b"MM\0*" => false,
        _ => return None,
    };
    let u16_at = |at: usize| {
        let two: [u8; 2] = exif.get(at..at.checked_add(2)?)?.try_into().ok()?;
        Some(if little { u16::from_le_bytes(two) } else { u16::from_be_bytes(two) })
    };
    let start: [u8; 4] = exif.get(4..8)?.try_into().ok()?;
    let start = usize::try_from(if little { u32::from_le_bytes(start) } else { u32::from_be_bytes(start) }).ok()?;
    let entries = usize::from(u16_at(start)?);
    let entry = |i: usize| start.checked_add(2 + i * 12);
    let found = (0..entries).filter_map(entry).find(|&at| u16_at(at) == Some(TAG) && u16_at(at + 2) == Some(SHORT))?;
    u8::try_from(u16_at(found + 8)?).ok().filter(|turn| (2..=8).contains(turn))
}

/// 只写着方向的一块 Exif，别的什么都没有。
pub(super) fn only(turn: u8) -> Vec<u8> {
    let mut exif = b"MM\0*\0\0\0\x08\0\x01".to_vec();
    exif.extend(TAG.to_be_bytes());
    exif.extend(SHORT.to_be_bytes());
    exif.extend([0, 0, 0, 1, 0, turn, 0, 0]);
    // 后面没有别的了。
    exif.extend([0; 4]);
    exif
}
