//! 字节和文字之间的转换。
//!
//! 只有一条规矩：没改过的内容，读成文字再写回去必须逐字节相同。做不到的一律报
//! `Unsupported`，由上层按只读处理。带 BOM 的按 BOM 来；没有 BOM 又不是 UTF-8 的，
//! 只有确实像中文的 GB18030 才认，其余不猜。

use encoding_rs::GB18030;
use markio_base::{Error, Result};
use serde::{Deserialize, Serialize};

const UTF8_BOM: &[u8] = &[0xEF, 0xBB, 0xBF];
const UTF16_LE_BOM: &[u8] = &[0xFF, 0xFE];
const UTF16_BE_BOM: &[u8] = &[0xFE, 0xFF];
const UTF32_LE_BOM: &[u8] = &[0xFF, 0xFE, 0x00, 0x00];
const GB18030_BOM: &[u8] = &[0x84, 0x31, 0x95, 0x33];

/// 找空字节时最多看这么多，和 Git 判断二进制的做法一样。
const BINARY_PROBE: usize = 8000;

/// 开头几个字节就能认出来的常见二进制文件，补上可能不含空字节的。`GIF89a`、`RIFF` 这种全是
/// 字母的不放进来：它们的文件头里总有空字节，而笔记可能正好以这几个字开头。
const BINARY_HEADS: &[&[u8]] = &[
    b"%PDF-",
    b"PK\x03\x04",
    b"\x1F\x8B",
    b"\xFF\xD8\xFF",
    b"\x89PNG",
    b"7z\xBC\xAF",
    b"Rar!\x1A\x07",
    b"BZh91AY&SY",
    b"\xD0\xCF\x11\xE0",
];

#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Encoding {
    #[default]
    Utf8,
    Utf8Bom,
    Utf16Le,
    Utf16Be,
    Gb18030,
}

/// 原文用的换行符。文字里保留着原来的换行符，这里只说明新加的行该用哪种。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[serde(rename_all = "snake_case")]
pub enum Newline {
    #[default]
    Lf,
    CrLf,
    /// 两种都有，或者有单独的回车。
    Mixed,
}

impl Newline {
    /// 一处换行都没有时按 LF 算。
    pub fn of(text: &str) -> Self {
        let bytes = text.as_bytes();
        let (mut lf, mut crlf, mut cr) = (false, false, false);
        let mut at = 0;
        while at < bytes.len() {
            match bytes[at] {
                b'\r' if bytes.get(at + 1) == Some(&b'\n') => {
                    crlf = true;
                    at += 1;
                }
                b'\r' => cr = true,
                b'\n' => lf = true,
                _ => {}
            }
            at += 1;
        }
        match (lf, crlf, cr) {
            (_, false, false) => Newline::Lf,
            (false, true, false) => Newline::CrLf,
            _ => Newline::Mixed,
        }
    }

    /// 加新行时用的换行符。
    pub fn as_str(self) -> &'static str {
        match self {
            Newline::CrLf => "\r\n",
            Newline::Lf | Newline::Mixed => "\n",
        }
    }
}

/// 写回去要用到的一切。新建文档用默认值：不带 BOM 的 UTF-8、LF。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
pub struct Format {
    pub encoding: Encoding,
    pub newline: Newline,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Decoded {
    /// 不含 BOM，换行符保持原样。
    pub text: String,
    pub format: Format,
}

/// 把文件内容读成文字。二进制文件和认不准的编码报 `Unsupported`。
pub fn decode(bytes: &[u8]) -> Result<Decoded> {
    if bytes.starts_with(UTF32_LE_BOM) {
        return Err(unknown_encoding());
    }
    if let Some(rest) = bytes.strip_prefix(UTF8_BOM) {
        return std::str::from_utf8(rest)
            .map(|text| decoded(text.to_owned(), Encoding::Utf8Bom))
            .map_err(|_| unknown_encoding());
    }
    if let Some(rest) = bytes.strip_prefix(UTF16_LE_BOM) {
        return decode_utf16(rest, u16::from_le_bytes).map(|text| decoded(text, Encoding::Utf16Le));
    }
    if let Some(rest) = bytes.strip_prefix(UTF16_BE_BOM) {
        return decode_utf16(rest, u16::from_be_bytes).map(|text| decoded(text, Encoding::Utf16Be));
    }
    if is_binary(bytes) {
        return Err(Error::unsupported("这是二进制文件，不能当文字打开"));
    }
    if let Ok(text) = std::str::from_utf8(bytes) {
        return Ok(decoded(text.to_owned(), Encoding::Utf8));
    }
    decode_gb18030(bytes).map(|text| decoded(text, Encoding::Gb18030))
}

/// 按原来的格式写回。文字里的换行符原样写出，不做转换。
pub fn encode(text: &str, format: &Format) -> Result<Vec<u8>> {
    match format.encoding {
        Encoding::Utf8 => Ok(text.as_bytes().to_vec()),
        Encoding::Utf8Bom => Ok([UTF8_BOM, text.as_bytes()].concat()),
        Encoding::Utf16Le => Ok(encode_utf16(text, UTF16_LE_BOM, u16::to_le_bytes)),
        Encoding::Utf16Be => Ok(encode_utf16(text, UTF16_BE_BOM, u16::to_be_bytes)),
        Encoding::Gb18030 => encode_gb18030(text),
    }
}

/// 看起来是不是二进制文件。带 UTF-16 BOM 的文本不算。
pub fn is_binary(bytes: &[u8]) -> bool {
    if bytes.starts_with(UTF16_LE_BOM) || bytes.starts_with(UTF16_BE_BOM) {
        return false;
    }
    let head = &bytes[..bytes.len().min(BINARY_PROBE)];
    head.contains(&0) || BINARY_HEADS.iter().any(|magic| bytes.starts_with(magic))
}

fn decoded(text: String, encoding: Encoding) -> Decoded {
    let newline = Newline::of(&text);
    Decoded { text, format: Format { encoding, newline } }
}

fn unknown_encoding() -> Error {
    Error::unsupported("认不出这个文件的编码")
}

fn decode_utf16(bytes: &[u8], read: fn([u8; 2]) -> u16) -> Result<String> {
    let (units, rest) = bytes.as_chunks::<2>();
    if !rest.is_empty() {
        return Err(unknown_encoding());
    }
    // 落单的代理项存不进 UTF-8，读进来就写不回去了，所以整篇拒绝。
    let text: String = char::decode_utf16(units.iter().map(|&unit| read(unit)))
        .collect::<Result<_, _>>()
        .map_err(|_| unknown_encoding())?;
    if text.contains('\0') {
        return Err(unknown_encoding());
    }
    Ok(text)
}

fn encode_utf16(text: &str, bom: &[u8], write: fn(u16) -> [u8; 2]) -> Vec<u8> {
    let mut out = Vec::with_capacity(bom.len() + text.len() * 2);
    out.extend_from_slice(bom);
    for unit in text.encode_utf16() {
        out.extend_from_slice(&write(unit));
    }
    out
}

fn decode_gb18030(bytes: &[u8]) -> Result<String> {
    if !bytes.starts_with(GB18030_BOM) && !looks_chinese(bytes) {
        return Err(unknown_encoding());
    }
    let text = GB18030.decode_without_bom_handling_and_without_replacement(bytes).ok_or_else(unknown_encoding)?;
    // 有几个字节组合解得开、写回去却是另一种写法，所以必须真的写一遍来比。
    let (written, _, failed) = GB18030.encode(&text);
    if failed || *written != *bytes {
        return Err(unknown_encoding());
    }
    Ok(text.into_owned())
}

fn encode_gb18030(text: &str) -> Result<Vec<u8>> {
    let (bytes, _, failed) = GB18030.encode(text);
    let same = GB18030.decode_without_bom_handling_and_without_replacement(&bytes).is_some_and(|back| back == text);
    if failed || !same {
        return Err(Error::unsupported("有的字写不进 GB18030，请改存为 UTF-8"));
    }
    Ok(bytes.into_owned())
}

/// 解得开不等于就是 GB18030：西欧、韩文、日文、繁体旧编码的字节多半也解得开，
/// 只是变成一堆生僻字。这里按 GB2312 的分区看字的分布，像中文才认。
fn looks_chinese(bytes: &[u8]) -> bool {
    let mut seen = Census::default();
    let mut at = 0;
    while at < bytes.len() {
        let lead = bytes[at];
        if lead < 0x80 {
            // 控制字符说明这不是文字。
            if lead < 0x20 && !matches!(lead, b'\t' | b'\n' | b'\r' | 0x0C) {
                return false;
            }
            at += 1;
            continue;
        }
        let Some(&trail) = bytes.get(at + 1) else { return false };
        if trail.is_ascii_digit() {
            at += 4;
            continue;
        }
        seen.count(lead, trail);
        at += 2;
    }
    seen.is_chinese()
}

/// 双字节字符落在 GB2312 各分区的数量。
#[derive(Default)]
struct Census {
    total: usize,
    symbols: usize,
    /// 一级汉字：最常用的 3755 个，按拼音排。
    common: usize,
    rare: usize,
    /// 拼音从 S 往后的一级汉字。韩文音节的编码全在这之前。
    late: usize,
}

impl Census {
    fn count(&mut self, lead: u8, trail: u8) {
        self.total += 1;
        if trail < 0xA1 {
            return;
        }
        match lead {
            0xA1..=0xA3 => self.symbols += 1,
            0xB0..=0xD7 => {
                self.common += 1;
                self.late += usize::from(lead >= 0xC9);
            }
            0xD8..=0xF7 => self.rare += 1,
            _ => {}
        }
    }

    fn is_chinese(&self) -> bool {
        let hanzi = self.common + self.rare;
        let known = hanzi + self.symbols;
        hanzi > 0
            && known * 10 >= self.total * 9
            && self.common * 10 >= hanzi * 7
            && (hanzi < 20 || self.late * 10 >= hanzi)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use markio_base::Code;

    fn round_trip(bytes: &[u8]) -> Decoded {
        let read = decode(bytes).unwrap();
        assert_eq!(encode(&read.text, &read.format).unwrap(), bytes, "写回去要逐字节相同");
        read
    }

    fn refused(bytes: &[u8]) {
        assert_eq!(decode(bytes).unwrap_err().code(), Code::Unsupported, "{bytes:02X?} 应当只读");
    }

    fn utf16(text: &str, little: bool) -> Vec<u8> {
        let bom: &[u8] = if little { UTF16_LE_BOM } else { UTF16_BE_BOM };
        encode_utf16(text, bom, if little { u16::to_le_bytes } else { u16::to_be_bytes })
    }

    #[test]
    fn 各种编码原样往返() {
        let text = "# 茶经\r\n一之源\n\u{1F375} café\r";
        assert_eq!(round_trip(text.as_bytes()).format.encoding, Encoding::Utf8);
        let with_bom = round_trip(&[UTF8_BOM, text.as_bytes()].concat());
        assert_eq!((with_bom.format.encoding, with_bom.text.as_str()), (Encoding::Utf8Bom, text));
        for (little, encoding) in [(true, Encoding::Utf16Le), (false, Encoding::Utf16Be)] {
            let read = round_trip(&utf16(text, little));
            assert_eq!((read.format.encoding, read.text.as_str()), (encoding, text));
        }
        let gb = GB18030.encode("# 茶经\r\n茶者，南方之嘉木也。\u{1F375}\r\n").0;
        let read = round_trip(&gb);
        assert_eq!(read.format, Format { encoding: Encoding::Gb18030, newline: Newline::CrLf });
        assert_eq!(read.text, "# 茶经\r\n茶者，南方之嘉木也。\u{1F375}\r\n");
    }

    #[test]
    fn 空文件和只有标记的文件() {
        for bytes in [&b""[..], UTF8_BOM, UTF16_LE_BOM, UTF16_BE_BOM] {
            assert_eq!(round_trip(bytes).text, "");
        }
        // 开头连着两个 BOM 时只去掉第一个，第二个是内容。
        assert_eq!(round_trip(&[UTF8_BOM, UTF8_BOM].concat()).text, "\u{FEFF}");
    }

    #[test]
    fn 换行符认得准而且不改动() {
        for (text, want) in [
            ("没有换行", Newline::Lf),
            ("a\nb\n", Newline::Lf),
            ("a\r\nb\r\n", Newline::CrLf),
            ("a\r\nb\n", Newline::Mixed),
            ("a\rb", Newline::Mixed),
            ("a\r\r\nb", Newline::Mixed),
        ] {
            let read = round_trip(text.as_bytes());
            assert_eq!((read.format.newline, read.text.as_str()), (want, text), "{text:?}");
        }
        assert_eq!(Newline::CrLf.as_str(), "\r\n");
    }

    #[test]
    fn 二进制文件认得出来() {
        refused(b"\x89PNG\r\n\x1a\n\0\0\0\rIHDR");
        refused(b"%PDF-1.7\nhello");
        refused(b"PK\x03\x04\x14\x00");
        refused(b"text with \0 inside");
        refused(b"GIF89a\x01\x00\x01\x00\x80\x01\x00");
        refused(b"RIFF\x24\x08\x00\x00WAVEfmt ");
        for note in ["GIF89a 是一种图片格式", "RIFF 文件的结构", "BZh 是 bzip2 的开头", "Rar! 开头的是压缩包"]
        {
            assert_eq!(round_trip(note.as_bytes()).text, note, "只是提到这些字，不是那种文件");
        }
        assert!(is_binary(b"\x7FELF\0") && !is_binary("茶".as_bytes()) && !is_binary(&utf16("a", true)));
    }

    #[test]
    fn 坏掉的编码不硬读() {
        // 截断的 UTF-8、奇数长度的 UTF-16、落单的代理项、UTF-32。
        refused(&[UTF8_BOM, &[0xE8, 0x8C]].concat());
        refused(&"茶经之源".as_bytes()[..10]);
        refused(&[0xFF, 0xFE, 0x41]);
        refused(&[0xFF, 0xFE, 0x00, 0xD8]);
        refused(&[0xFF, 0xFE, 0x00, 0x00, 0x41, 0x00, 0x00, 0x00]);
    }

    #[test]
    fn 别的旧编码不当成中文() {
        // 西欧
        refused(b"\xE9t\xE9 \xE0 la plage");
        refused(b"cora\xE7\xE3o e a\xE7\xE3o");
        // 繁体 Big5：「中國人的茶」「我們在這裡」
        refused(b"\xA4\xA4\xB0\xEA\xA4\x48\xAA\xBA\xAF\xF9");
        refused(b"\xA7\xDA\xAD\xCC\xA6\x62\xB3\x6F\xB8\xCC");
        // 日文 Shift_JIS：「お茶の作り方」
        refused(b"\x82\xA8\x92\x83\x82\xCC\x8D\xEC\x82\xE8\x95\xFB");
        // 日文 EUC-JP：同一句
        refused(b"\xA4\xAA\xC3\xE3\xA4\xCE\xBA\xEE\xA4\xEA\xCA\xFD");
        // 俄文 KOI8-R：「привет, мир」
        refused(b"\xD0\xD2\xC9\xD7\xC5\xD4, \xCD\xC9\xD2");
    }

    #[test]
    fn 韩文旧编码不当成中文() {
        let korean = "안녕하세요 오늘은 날씨가 좋아서 친구와 함께 공원에 가서 이야기를 나누었습니다";
        refused(&encoding_rs::EUC_KR.encode(korean).0);
    }

    #[test]
    fn 能解开但写不回原样的字节报只读() {
        // 单字节 0x80 在旧 GBK 里是欧元，写回去会变成别的字节。
        refused(b"\xB2\xE8\x80");
        // 末尾半个字
        refused(b"\xB2\xE8\xBE");
    }

    #[test]
    fn 改过以后写不进的字要报错() {
        let gb = Format { encoding: Encoding::Gb18030, newline: Newline::Lf };
        assert_eq!(encode("\u{E5E5}", &gb).unwrap_err().code(), Code::Unsupported);
        assert!(encode("新加的字：𠮷\u{1F375}", &gb).is_ok());
    }

    #[test]
    fn 格式的写法是稳定的() {
        let format = Format { encoding: Encoding::Utf16Le, newline: Newline::CrLf };
        let json = serde_json::to_string(&format).unwrap();
        assert_eq!(json, r#"{"encoding":"utf16_le","newline":"cr_lf"}"#);
        assert_eq!(serde_json::from_str::<Format>(&json).unwrap(), format);
    }
}
