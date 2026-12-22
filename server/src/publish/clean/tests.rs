//! 用到的图片都按格式一个字节一个字节拼出来，都是真能打开的最小图片，再塞进不该公开的东西。

use base64::Engine as _;
use base64::engine::general_purpose::STANDARD;

use super::*;

/// 塞进各种附加信息里的话。公开出去的内容里一个都不许有。
const SECRETS: [&str; 3] = ["金丝雀拍摄地点", "Canon EOS", "GPSLatitude"];

fn secret() -> Vec<u8> {
    SECRETS.concat().into_bytes()
}

fn is_clean(bytes: &[u8]) {
    for secret in SECRETS {
        assert!(!bytes.windows(secret.len()).any(|w| w == secret.as_bytes()), "还留着“{secret}”");
    }
}

fn why(kind: FileKind, bytes: &[u8]) -> String {
    clean(kind, bytes).unwrap_err().message().to_owned()
}

/// 相机写的那种 Exif：小端，有厂商、方向和拍摄地点。
fn exif(turn: u8) -> Vec<u8> {
    let mut exif = b"II*\0\x08\0\0\0\x03\0".to_vec();
    exif.extend([0x0F, 0x01, 2, 0, 9, 0, 0, 0, 50, 0, 0, 0]);
    exif.extend([0x12, 0x01, 3, 0, 1, 0, 0, 0, turn, 0, 0, 0]);
    exif.extend([0x25, 0x88, 4, 0, 1, 0, 0, 0, 60, 0, 0, 0]);
    exif.extend([0; 4]);
    exif.extend(secret());
    exif
}

// ---------- JPEG ----------

fn part(kind: u8, body: &[u8]) -> Vec<u8> {
    let length = u16::try_from(body.len() + 2).unwrap().to_be_bytes();
    [&[0xFF, kind][..], &length, body].concat()
}

/// 一个像素的灰度图，`more` 插在开头标记后面。
fn jpeg(more: &[u8]) -> Vec<u8> {
    let table = |class: u8| {
        let mut counts = [0; 16];
        counts[0] = 1;
        part(0xC4, &[&[class][..], &counts, &[0]].concat())
    };
    [
        &[0xFF, 0xD8][..],
        more,
        &part(0xDB, &[&[0][..], &[1; 64]].concat()),
        &part(0xC0, &[8, 0, 1, 0, 1, 1, 1, 0x11, 0]),
        &table(0x00),
        &table(0x10),
        &part(0xDA, &[1, 1, 0, 0, 63, 0]),
        // 直流和交流各一位零，后面用一补齐。
        &[0x3F, 0xFF, 0xD9],
    ]
    .concat()
}

fn camera(turn: u8) -> Vec<u8> {
    let jfif = [&b"JFIF\0\x01\x01\x01\0\x48\0\x48\x04\x04"[..], &secret()].concat();
    let more = [
        part(0xE0, &jfif),
        part(0xE0, &[&b"JFXX\0\x10"[..], &secret()].concat()),
        part(0xE1, &[&b"Exif\0\0"[..], &exif(turn)].concat()),
        part(0xE1, &[&b"http://ns.adobe.com/xap/1.0/\0"[..], &secret()].concat()),
        part(0xE2, b"ICC_PROFILE\0\x01\x01profile"),
        part(0xE2, &[&b"MPF\0"[..], &secret()].concat()),
        part(0xED, &[&b"Photoshop 3.0\x008BIM"[..], &secret()].concat()),
        part(0xEE, &[&b"Adobe\0\x64\0\0\0\0\0"[..], &secret()].concat()),
        part(0xFE, &secret()),
    ];
    let mut photo = jpeg(&more.concat());
    photo.extend(b"\0\0\0\x18ftypmp42");
    photo.extend(secret());
    photo
}

#[test]
fn 照片去掉拍摄信息但方向和颜色还在() {
    let photo = camera(6);
    let cleaned = clean(FileKind::Jpeg, &photo).unwrap();
    is_clean(&cleaned);
    let kept = [&b"Exif\0\0"[..], &turn::only(6)].concat();
    let whole = [
        part(0xE0, b"JFIF\0\x01\x01\x01\0\x48\0\x48\0\0"),
        part(0xE1, &kept),
        part(0xE2, b"ICC_PROFILE\0\x01\x01profile"),
        part(0xEE, b"Adobe\0\x64\0\0\0\0\0"),
    ];
    assert_eq!(cleaned, jpeg(&whole.concat()), "画面那几段一个字节不差，后面拖着的短片也没了");
    assert_eq!(turn::turned(&turn::only(6)), Some(6));
    assert_eq!(clean(FileKind::Jpeg, &cleaned).unwrap(), cleaned, "再去一遍还是一样");
}

#[test]
fn 不用转的照片不留方向() {
    let cleaned = clean(FileKind::Jpeg, &camera(1)).unwrap().into_owned();
    assert!(!cleaned.windows(4).any(|w| w == b"Exif"));
    for turn in 2..=8 {
        assert_eq!(turn::turned(&exif(turn)), Some(turn));
    }
    for (what, bad) in [
        ("空的", &b""[..]),
        ("不是", b"XX*\0\x08\0\0\0"),
        ("指到外面", b"II*\0\xFF\xFF\xFF\xFF"),
        ("只有一半", &exif(6)[..20]),
        ("没有这种", &exif(9)),
    ] {
        assert_eq!(turn::turned(bad), None, "{what}");
    }
}

#[test]
fn 画面数据里的特殊字节不会被当成结尾() {
    let mut photo = jpeg(&[]);
    let end = photo.len() - 2;
    photo.splice(end..end, [0xFF, 0x00, 0xFF, 0xD0, 0x12, 0xFF, 0x00]);
    assert_eq!(clean(FileKind::Jpeg, &photo).unwrap(), photo);
    let cut = &photo[..photo.len() - 2];
    assert_eq!(clean(FileKind::Jpeg, cut).unwrap(), photo, "少了结尾标记的补上");
}

#[test]
fn 坏照片不放行() {
    let photo = camera(6);
    for cut in [3, 10, 40, 200] {
        assert_eq!(why(FileKind::Jpeg, &photo[..cut]), "读不完整，可能已经损坏", "只剩 {cut} 个字节");
    }
    assert!(clean(FileKind::Jpeg, b"\xFF\xD8\xFF\xD9").is_err(), "没有画面");
    assert!(clean(FileKind::Jpeg, b"\xFF\xD8\xFF\xE0\0\x01").is_err(), "长度不可能是 1");
    for unknown in [0xC8, 0xF0] {
        assert!(clean(FileKind::Jpeg, &jpeg(&part(unknown, &secret()))).is_err(), "不认识的一段");
    }
}

// ---------- PNG ----------

fn block(name: &[u8; 4], body: &[u8]) -> Vec<u8> {
    let sum = !name.iter().chain(body).fold(u32::MAX, |sum, byte| {
        (0..8).fold(sum ^ u32::from(*byte), |sum, _| if sum & 1 == 1 { (sum >> 1) ^ 0xEDB8_8320 } else { sum >> 1 })
    });
    [&u32::try_from(body.len()).unwrap().to_be_bytes()[..], name, body, &sum.to_be_bytes()].concat()
}

/// 一个灰色像素。
fn png(more: &[u8]) -> Vec<u8> {
    let head = block(b"IHDR", &[0, 0, 0, 1, 0, 0, 0, 1, 8, 0, 0, 0, 0]);
    let pixel = block(b"IDAT", &[0x78, 0x01, 1, 2, 0, 0xFD, 0xFF, 0, 0x80, 0, 0x82, 0, 0x81]);
    [&b"\x89PNG\r\n\x1a\n"[..], &head, more, &pixel, &block(b"IEND", &[])].concat()
}

#[test]
fn 截图里的文字时间和裁掉的部分都不留() {
    assert_eq!(block(b"IEND", &[])[8..], [0xAE, 0x42, 0x60, 0x82], "标准里写着的校验值");
    let text = |name: &[u8; 4]| block(name, &secret());
    let more = [
        block(b"pHYs", &[0, 0, 0, 1, 0, 0, 0, 1, 0]),
        text(b"tEXt"),
        text(b"zTXt"),
        text(b"iTXt"),
        text(b"tIME"),
        text(b"prVW"),
        block(b"eXIf", &exif(1)),
    ];
    let mut shot = png(&more.concat());
    shot.extend(secret());
    let cleaned = clean(FileKind::Png, &shot).unwrap();
    is_clean(&cleaned);
    assert_eq!(cleaned, png(&more[0]));
    let turned = clean(FileKind::Png, &png(&block(b"eXIf", &exif(8)))).unwrap().into_owned();
    is_clean(&turned);
    assert_eq!(turned, png(&block(b"eXIf", &turn::only(8))), "要转的留下方向，校验值也对");
}

#[test]
fn 坏截图不放行() {
    let shot = png(&[]);
    assert_eq!(why(FileKind::Png, &shot[..shot.len() - 5]), "读不完整，可能已经损坏");
    assert!(why(FileKind::Png, &png(&block(b"ABCD", b"?"))).contains("不认识"));
    let mut lying = shot;
    lying[8..12].copy_from_slice(&u32::MAX.to_be_bytes());
    assert!(clean(FileKind::Png, &lying).is_err(), "声明的长度比文件还长");
}

// ---------- WebP 和 GIF ----------

fn piece(name: &[u8; 4], body: &[u8]) -> Vec<u8> {
    let length = u32::try_from(body.len()).unwrap().to_le_bytes();
    [&name[..], &length, body, if body.len() % 2 == 1 { &[0] } else { &[] }].concat()
}

fn riff(pieces: &[Vec<u8>]) -> Vec<u8> {
    let body = pieces.concat();
    [&b"RIFF"[..], &u32::try_from(body.len() + 4).unwrap().to_le_bytes(), b"WEBP", &body].concat()
}

/// 一个像素。
fn pixel() -> Vec<u8> {
    piece(b"VP8L", &[0x2F, 0, 0, 0, 0x10, 0x07, 0x10, 0x11, 0x11, 0x88, 0x88, 0xFE, 0x07])
}

fn canvas(flags: u8) -> Vec<u8> {
    piece(b"VP8X", &[flags, 0, 0, 0, 0, 0, 0, 0, 0, 0])
}

#[test]
fn webp_去掉信息以后开头的记号也跟着改() {
    let color = piece(b"ICCP", b"color");
    let mut photo = riff(&[
        canvas(0x2C),
        color.clone(),
        pixel(),
        piece(b"EXIF", &exif(1)),
        piece(b"XMP ", &secret()),
        piece(b"ABCD", &secret()),
    ]);
    photo.extend(secret());
    let cleaned = clean(FileKind::Webp, &photo).unwrap();
    is_clean(&cleaned);
    assert_eq!(cleaned, riff(&[canvas(0x20), color, pixel()]));

    let photo = riff(&[canvas(0x08), pixel(), piece(b"EXIF", &[&b"Exif\0\0"[..], &exif(3)].concat())]);
    let kept = clean(FileKind::Webp, &photo).unwrap();
    is_clean(&kept);
    assert_eq!(kept, riff(&[canvas(0x08), pixel(), piece(b"EXIF", &turn::only(3))]));
    assert_eq!(clean(FileKind::Webp, &riff(&[pixel()])).unwrap(), riff(&[pixel()]));
    assert!(clean(FileKind::Webp, &photo[..photo.len() - 3]).is_err());
    assert!(clean(FileKind::Webp, &riff(&[canvas(0)])).is_err(), "没有画面");

    let frame = |more: &[u8]| piece(b"ANMF", &[&[0; 16][..], more, &pixel()].concat());
    let moving = |more: &[u8]| riff(&[canvas(0x02), piece(b"ANIM", &[0; 6]), frame(more), frame(&[])]);
    let noisy = moving(&piece(b"XMP ", &secret()));
    assert_eq!(clean(FileKind::Webp, &noisy).unwrap(), moving(&[]), "动画的每一帧里也看");
}

fn gif(more: &[u8]) -> Vec<u8> {
    [
        &b"GIF89a\x01\0\x01\0\x80\0\0\0\0\0\xFF\xFF\xFF"[..],
        more,
        b"\x2C\0\0\0\0\x01\0\x01\0\0\x02\x02\x44\x01\0",
        b"\x3B",
    ]
    .concat()
}

#[test]
fn 动图去掉注释留下循环() {
    let loops = b"\x21\xFF\x0BNETSCAPE2.0\x03\x01\0\0\0";
    let timing = b"\x21\xF9\x04\0\x0A\0\0\0";
    let length = [u8::try_from(secret().len()).unwrap()];
    let comment = [&b"\x21\xFE"[..], &length, &secret(), b"\0"].concat();
    let words = [&b"\x21\x01"[..], &length, &secret(), b"\0"].concat();
    let about = [&b"\x21\xFF\x0BXMP DataXMP"[..], &length, &secret(), b"\0"].concat();
    let mut moving = gif(&[&loops[..], &comment, &about, &words, timing].concat());
    moving.extend(secret());
    let cleaned = clean(FileKind::Gif, &moving).unwrap();
    is_clean(&cleaned);
    assert_eq!(cleaned, gif(&[&loops[..], timing].concat()));
    let whole = gif(&[]);
    assert_eq!(clean(FileKind::Gif, &whole[..whole.len() - 1]).unwrap(), whole, "少了结尾的补上");
    assert!(clean(FileKind::Gif, &whole[..whole.len() - 4]).is_err());
}

// ---------- AVIF 和 PDF ----------

fn boxed(name: &[u8; 4], body: &[u8]) -> Vec<u8> {
    [&u32::try_from(body.len() + 8).unwrap().to_be_bytes()[..], name, body].concat()
}

fn avif(items: &[&[u8; 4]], more: &[u8]) -> Vec<u8> {
    let item = |(id, kind): (usize, &&[u8; 4])| {
        boxed(b"infe", &[&[2, 0, 0, 0, 0, u8::try_from(id + 1).unwrap(), 0, 0][..], &kind[..], b"\0"].concat())
    };
    let count = [0, u8::try_from(items.len()).unwrap()];
    let list = [&[0; 4][..], &count, &items.iter().enumerate().map(item).collect::<Vec<_>>().concat()].concat();
    let meta = [&[0; 4][..], &boxed(b"hdlr", &[0; 24]), &boxed(b"iinf", &list)].concat();
    let head = boxed(b"ftyp", b"avif\0\0\0\0mif1avif");
    [head, boxed(b"meta", &meta), more.to_vec(), boxed(b"mdat", b"....")].concat()
}

#[test]
fn avif_带着拍摄信息就不放行() {
    let plain = avif(&[b"av01", b"grid"], &boxed(b"free", &[0; 8]));
    assert_eq!(clean(FileKind::Avif, &plain).unwrap(), plain);
    for items in [&[b"av01", b"Exif"][..], &[b"av01", b"mime"]] {
        assert!(why(FileKind::Avif, &avif(items, &[])).contains("AVIF 没法可靠地去掉"));
    }
    let property =
        |name: &[u8; 4]| boxed(b"meta", &[&[0; 4][..], &boxed(b"iprp", &boxed(b"ipco", &boxed(name, b"x")))].concat());
    assert!(clean(FileKind::Avif, &avif(&[b"av01"], &property(b"ispe"))).is_ok());
    for name in [b"udes", b"crtt", b"uuid"] {
        assert!(clean(FileKind::Avif, &avif(&[b"av01"], &property(name))).is_err(), "说明和时间也能写在属性里");
    }
    for more in [boxed(b"uuid", &secret()), boxed(b"free", &secret()), boxed(b"moov", &boxed(b"udta", &secret()))] {
        assert!(clean(FileKind::Avif, &avif(&[b"av01"], &more)).is_err());
    }
    let left = boxed(b"mdat", &[&b"....\0\0\0\0"[..], &exif(6)].concat());
    assert!(why(FileKind::Avif, &avif(&[b"av01"], &left)).contains("AVIF"), "清单里没列，内容还在");
    assert!(clean(FileKind::Avif, &plain[..plain.len() - 2]).is_err());
    assert!(clean(FileKind::Avif, &boxed(b"ftyp", b"avif\0\0\0\0avif")).is_err(), "没有画面");
}

#[test]
fn 名字和内容对不上就不放行() {
    assert!(why(FileKind::Png, &jpeg(&[])).contains("它其实是 .jpg"));
    assert!(why(FileKind::Jpeg, b"<svg xmlns=\"http://www.w3.org/2000/svg\"/>").contains("它其实是 .svg"));
    assert!(why(FileKind::Svg, &png(&[])).contains("它其实是 .png"));
    assert!(why(FileKind::Avif, &boxed(b"ftyp", b"heic\0\0\0\0mif1heic")).contains("内容不像 .avif"));
    assert!(why(FileKind::Pdf, b"").contains("内容不像 .pdf"));
    let paper = b"%PDF-1.7\n%%EOF";
    assert_eq!(clean(FileKind::Pdf, paper).unwrap(), &paper[..], "PDF 原样放行，由预览提醒");
}

// ---------- SVG ----------

fn svg(inside: &str) -> String {
    format!(
        "<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"9\">{inside}</svg>"
    )
}

fn drawn(inside: &str) -> String {
    String::from_utf8(clean(FileKind::Svg, svg(inside).as_bytes()).unwrap().into_owned()).unwrap()
}

#[test]
fn 静态图形照旧看不见的去掉() {
    let plain = "<defs><linearGradient id=\"a\"><stop offset=\"0\"/></linearGradient></defs>\
        <style>.k{fill:url(#a);font-family:'\\5B8B\\4F53'}@media(prefers-color-scheme:dark){.k{fill:#eee}}</style>\
        <path class=\"k\" d=\"M0 0L9 9\" style=\"stroke:#000\" transform=\"translate(1 2)\"/>\
        <text x=\"1\">甲 &amp; 乙<tspan>&#20057;</tspan></text><use xlink:href=\"#a\"/>";
    let expected = svg(plain).replace('\'', "&apos;");
    assert_eq!(drawn(plain), expected);

    let noisy = "<!-- /Users/chen/金丝雀 --><metadata><rdf:RDF>金丝雀</rdf:RDF></metadata><title>金丝雀</title>\
        <desc>金丝雀</desc><sodipodi:namedview inkscape:cx=\"1\"/><path d=\"M0 0\" inkscape:label=\"金丝雀\" data-p=\"金丝雀\"/>";
    let whole = format!(
        "\u{FEFF}<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE svg PUBLIC \"-//W3C//DTD SVG 1.1//EN\" \"\">\n{}\n",
        svg(noisy)
    );
    let cleaned = clean(FileKind::Svg, whole.as_bytes()).unwrap();
    assert_eq!(String::from_utf8(cleaned.into_owned()).unwrap(), svg("<path d=\"M0 0\"/>"));
}

#[test]
fn 有危险的_svg_整个拒绝() {
    for (inside, reason) in [
        ("<script>alert(1)</script>", "脚本"),
        ("<g><script href=\"#a\"/></g>", "脚本"),
        ("<rect onload=\"alert(1)\"/>", "脚本（onload）"),
        ("<rect ONCLICK=\"alert(1)\"/>", "脚本（ONCLICK）"),
        ("<foreignObject><p xmlns=\"http://www.w3.org/1999/xhtml\">x</p></foreignObject>", "网页"),
        ("<iframe/>", "<iframe>"),
        ("<s:rect xmlns:s=\"http://www.w3.org/2000/svg\" width=\"9\"/>", "带着前缀"),
        ("<h:script xmlns:h=\"http://www.w3.org/1999/xhtml\">alert(1)</h:script>", "脚本"),
        ("<g xmlns=\"http://www.w3.org/1999/xhtml\"/>", "别的格式"),
        ("<animate attributeName=\"href\" to=\"javascript:alert(1)\"/>", "动画"),
        ("<a href=\"javascript:alert(1)\"/>", "外面"),
        ("<a href=\" https://example.com/\"/>", "外面"),
        ("<image href=\"https://example.com/a.png\"/>", "外面"),
        ("<image xlink:href=\"a.png\"/>", "外面"),
        ("<image xmlns:x=\"http://www.w3.org/1999/xlink\" x:href=\"a.png\"/>", "外面"),
        ("<image href=\"data:image/svg+xml;base64,PHN2Zy8+\"/>", "不认识"),
        ("<image href=\"data:text/html;base64,PHN2Zy8+\"/>", "外面"),
        ("<g xml:base=\"https://example.com/\"/>", "外面"),
        ("<rect fill=\"url(https://example.com/a)\"/>", "外面"),
        ("<rect style=\"fill:URL( 'https://example.com/a' )\"/>", "外面"),
        ("<rect style=\"fill:\\75rl(//example.com/a)\"/>", "外面"),
        ("<style>@import 'https://example.com/a.css';</style>", "外面"),
        ("<style>@im<![CDATA[port]]> 'a.css';</style>", "外面"),
        ("<style>@&#105;mport 'a.css';</style>", "外面"),
        ("<style>@\\69 mport 'a.css';</style>", "外面"),
        ("<style>a{background:image-set('a.png' 1x)}</style>", "外面"),
        ("<style>@font-face{src:url(\"https://example.com/a.woff\")}</style>", "外面"),
        ("<text>&secret;</text>", "自定义的符号"),
        ("<text>", "读不完整"),
        ("</g>", "读不完整"),
    ] {
        let got = why(FileKind::Svg, svg(inside).as_bytes());
        assert!(got.contains(reason), "{inside} → {got}");
    }
    let name = "xmlns=\"http://www.w3.org/2000/svg\"";
    for (whole, reason) in [
        (format!("<!DOCTYPE svg [<!ENTITY x \"y\">]><svg {name}/>"), "自定义的符号"),
        (format!("<?xml-stylesheet href=\"a.css\"?><svg {name}/>"), "外面"),
        ("<svg/>".to_owned(), "xmlns"),
        (format!("<!-- --><html {name}/>"), "不是 SVG"),
        (format!("<svg {name}"), "读不完整"),
        (format!("<svg {name}/><svg {name}><path d=\"M0 0\"/></svg>"), "读不完整"),
        ("<!-- 空的 -->".to_owned(), "读不完整"),
    ] {
        let got = why(FileKind::Svg, whole.as_bytes());
        assert!(got.contains(reason), "{whole} → {got}");
    }
}

#[test]
fn svg_里嵌的照片也去掉拍摄信息() {
    let photo = STANDARD.encode(camera(6));
    let inside =
        format!("<image href=\"data:image/jpeg;base64,{}\"/>", photo[..40].to_owned() + "&#10;" + &photo[40..]);
    let cleaned = clean(FileKind::Jpeg, &camera(6)).unwrap().into_owned();
    let expected = format!("<image href=\"data:image/jpeg;base64,{}\"/>", STANDARD.encode(cleaned));
    assert_eq!(drawn(&inside), svg(&expected));
}
