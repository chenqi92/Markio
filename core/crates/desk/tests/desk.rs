#![allow(clippy::unwrap_used, clippy::panic)]

use markio_desk::{Finder, Match, Private, Support, alike, check, closest, draft, redact, sentences};

fn cut(text: &str) -> Vec<&str> {
    sentences(text).into_iter().map(|r| &text[r]).collect()
}

#[test]
fn 中英文都断得对() {
    assert_eq!(
        cut("坚果云限制次数。所以每 15 分钟检查一次！好吗？"),
        ["坚果云限制次数。", "所以每 15 分钟检查一次！", "好吗？"]
    );
    assert_eq!(cut("他说：“稍后再试。”然后就好了。"), ["他说：“稍后再试。”", "然后就好了。"]);
    assert_eq!(
        cut("Version 2.0.1 reads SMB. It works, e.g. on a.md files. Done?"),
        ["Version 2.0.1 reads SMB.", "It works, e.g. on a.md files.", "Done?"]
    );
    assert_eq!(cut("第一行\n第二行\n\n- 第三行"), ["第一行", "第二行", "- 第三行"]);
    assert_eq!(cut("真的吗？！……算了"), ["真的吗？！……", "算了"]);
    assert_eq!(cut("k 约 0.06。水温 85 ℃"), ["k 约 0.06。", "水温 85 ℃"]);
    assert!(cut("  \n 。。。 \n").is_empty());
}

const SYNC: &str = "第三方应用访问坚果云有次数限制。为了不把次数用完，Markio 在后台每 15 分钟检查一次变化，打开文档时会单独检查这一篇。";
const STATE: &str = "稍后再试：这段时间的请求次数用完了，下拉刷新不会生效，恢复后自动继续。";

fn kinds(reply: &str, sources: &[&str]) -> Vec<&'static str> {
    let name = |s: &Support| match s {
        Support::Backed { source: 0, .. } => "一",
        Support::Backed { .. } => "二",
        Support::Courtesy => "客气",
        Support::Bare => "没有",
    };
    check(reply, sources).iter().map(|c| name(&c.support)).collect()
}

#[test]
fn 每一句都指到原文或者标出没有依据() {
    let reply = "你好。坚果云限制请求次数，所以 Markio 在后台每 15 分钟检查一次。下拉刷新不会生效，是这段时间的请求次数用完了。专业版的次数会多一些。";
    assert_eq!(kinds(reply, &[SYNC, STATE]), ["客气", "一", "二", "没有"]);
    let claims = check(reply, &[SYNC, STATE]);
    let Support::Backed { source, span } = &claims[2].support else { panic!() };
    assert_eq!((*source, STATE[span.clone()].contains("请求次数用完了")), (1, true));
}

#[test]
fn 数字不对或者说反了都不算有依据() {
    assert_eq!(kinds("Markio 在后台每 15 分钟检查一次变化。", &[SYNC]), ["一"]);
    assert_eq!(kinds("Markio 在后台每 5 分钟检查一次变化。", &[SYNC]), ["没有"]);
    assert_eq!(kinds("Markio 在后台每 15 小时检查一次变化。", &[SYNC]), ["没有"]);
    assert_eq!(kinds("下拉刷新会生效，恢复后自动继续。", &[STATE]), ["没有"]);
    let price = "个人使用免费。团队版按人收费，每人每年 200 元。";
    assert_eq!(kinds("团队版按人收费，每人每年 300 元。", &[price]), ["没有"]);
    assert_eq!(kinds("The Windows app reads SMB shares.", &["The Windows app does not read SMB shares."]), ["没有"]);
    assert_eq!(kinds("The Windows app reads SMB shares.", &["The Windows app reads SMB shares directly."]), ["一"]);
}

#[test]
fn 夹在客气话里的事实也要依据() {
    assert_eq!(kinds("谢谢，明天之前给你退款。", &[SYNC]), ["没有"]);
    assert_eq!(kinds("好的，3 天内寄出。", &[SYNC]), ["没有"]);
    assert_eq!(kinds("还有问题随时告诉我。", &[SYNC]), ["客气"]);
}

#[test]
fn 草稿只摘原句而且自己核得过() {
    let question = "坚果云改了文件，手机多久能看到？下拉也没反应";
    let picked = draft(question, &[SYNC, STATE]);
    let text: String = picked.iter().map(|(i, r)| &[SYNC, STATE][*i][r.clone()]).collect();
    assert!(text.contains("15 分钟"), "{text}");
    assert!(check(&text, &[SYNC, STATE]).iter().all(|c| matches!(c.support, Support::Backed { .. })), "{text}");
    assert!(draft("飞书怎么导入", &[SYNC, STATE]).is_empty(), "没写过就是空的，不硬凑");
    assert!(draft("你好", &[SYNC]).is_empty());
}

#[test]
fn 同一个问题换个说法认得出() {
    assert!(alike("坚果云多久同步一次", "请问坚果云多久同步一次？") > 0.95);
    assert!(alike("导出 PDF 怎么指定字体", "PDF 导出能不能指定字体") > 0.6);
    assert!(alike("导出 PDF 怎么指定字体", "坚果云的密码填哪个") < 0.1);
    assert!(alike("怎么办", "怎么办") < 0.01, "全是问话的词，没有内容");
    let known = [(1, "飞书文档能不能导进来"), (2, "导出 PDF 怎么指定字体"), (3, "两台 iPad 怎么共用离线内容")];
    assert_eq!(
        closest("飞书 wiki 可以同步吗", known, 0.15).first().map(|f| f.0),
        Some(1),
        "不够像就只当线索，排在最前面"
    );
}

#[test]
fn 隐私都遮掉而且不误伤() {
    let cases = [
        ("我手机是 13812345678，微信同号", Private::Phone),
        ("打 +86 138-1234-5678 找我", Private::Phone),
        ("发到 lin.wang+a@mail.example.com 就行", Private::Email),
        ("身份证 11010519491231002X", Private::IdCard),
        ("卡号 4111 1111 1111 1111 扣了两次", Private::BankCard),
        ("密码：abc123!@#", Private::Secret),
        ("api_key = sk-abcdefghijklmnopqrst", Private::Secret),
        ("curl https://me:hunter22@nas.example.com/dav", Private::Secret),
        ("token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0In0.abc_def", Private::Secret),
        ("-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1r\n-----END OPENSSH PRIVATE KEY-----", Private::Secret),
    ];
    for (text, kind) in cases {
        let (out, found) = redact(text);
        assert!(found.contains(&kind), "{text} → {out} {found:?}");
        for leak in [
            "12345678",
            "1234-5678",
            "lin.wang",
            "19491231",
            "1111 1111",
            "abc123",
            "sk-abc",
            "hunter22",
            "eyJzdWIi",
            "b3BlbnNz",
        ] {
            assert!(!out.contains(leak), "{text} 漏了 {leak}：{out}");
        }
    }
    for fine in [
        "每 15 分钟检查一次，2026-12-22 14:02",
        "订单 2026122200001234567890123",
        "版本 2.0.1，端口 8750",
        "密码填哪个？",
        "token 是什么意思？",
        "192.168.1.3",
    ] {
        assert_eq!(redact(fine), (fine.to_owned(), vec![]), "{fine}");
    }
    assert_eq!(redact("密码：abc123").0, "密码：〔密钥〕", "看得出原来有什么");
}

#[test]
fn 帮助中心里找得到也知道没写过() {
    let finder = Finder::build([
        ["坚果云多久同步一次", "", SYNC],
        ["来源旁边的状态是什么意思", "稍后再试", STATE],
        ["来源旁边的状态是什么意思", "没写回", "群晖连不上时，改动先存在这台设备上，连上以后自动写回。"],
        ["导出 PDF 时的字体", "", "导出时会把主题里的字体嵌进 PDF。系统里没有对应的宋体时，会先下载思源宋体。"],
        ["不登录也能写", "", "双击一个 md 文件就能打开，不需要账号，也不扫描旁边的文件。"],
    ]);
    for (question, want, how) in [
        ("坚果云里改了文件，手机多久能看到？", 0, Match::Maybe),
        ("坚果云同步要多久", 0, Match::Clear),
        ("下拉刷新没反应", 1, Match::Clear),
        ("NAS 断网了，群晖上的会丢吗", 2, Match::Maybe),
        ("PDF 里宋体变黑体", 3, Match::Maybe),
        ("要不要注册账号才能用", 4, Match::Maybe),
    ] {
        let found = finder.find(question, 3);
        assert_eq!((found.first().map(|f| f.passage), Match::of(&found)), (Some(want), how), "{question} → {found:?}");
    }
    for question in ["怎么退款", "支持 Linux 吗", "iPad 怎么分屏"] {
        assert_eq!(Match::of(&finder.find(question, 3)), Match::Nothing, "{question}");
    }
    assert_ne!(Match::of(&finder.find("飞书文档能不能导进来", 3)), Match::Clear, "只有“文档”两个字对上，不能当答案");
    assert!(Finder::default().find("随便", 3).is_empty());

    let english = Finder::build([
        ["Which NAS works", "SMB", "The Windows app reads SMB shares. Synology and QNAP both work over WebDAV."],
        ["Themes", "", "Eight themes, each with a light and a dark version."],
    ]);
    let found = english.find("Does the Windows app read SMB shares?", 3);
    assert_eq!((found[0].passage, Match::of(&found)), (0, Match::Clear), "{found:?}");
}

#[test]
fn 什么输入都不会崩() {
    for odd in ["", "。", "a.", "...", "\u{0}", "１５分钟", "é̂́ é", "👨‍👩‍👧 家", "[[", "。”。”", "1.", "15"]
    {
        let _ = (sentences(odd), redact(odd), alike(odd, odd), draft(odd, &[odd]), check(odd, &[odd]));
    }
}
