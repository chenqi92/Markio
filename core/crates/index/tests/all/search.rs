//! 全文检索。

use markio_doc::{BlockKind, Span};
use markio_index::{Document, Hit, Index, Scope, Snippet};

use crate::common::{self, HOME, doc, index};
use crate::notes::NOTES;

fn search(index: &Index, query: &str) -> Vec<Hit> {
    index.search(query, 20, &Scope::all()).unwrap()
}

/// 搜到的题目，用空格隔开。
fn titles(index: &Index, query: &str) -> String {
    search(index, query).iter().map(|hit| hit.doc.title.clone()).collect::<Vec<_>>().join(" ")
}

/// 搜到的题目，不管先后。
fn found(index: &Index, query: &str) -> Vec<String> {
    let mut titles: Vec<_> = search(index, query).into_iter().map(|hit| hit.doc.title).collect();
    titles.sort();
    titles
}

/// 把要标的地方用方括号框出来。
fn marked(snippet: &Snippet) -> String {
    show(&snippet.text, &snippet.marks)
}

fn show(text: &str, marks: &[Span]) -> String {
    let mut out = String::new();
    let mut last = 0;
    for mark in marks {
        assert!(last <= mark.start && mark.start < mark.end, "标的地方要有先后、不重叠、不是空的：{marks:?}");
        out += &format!("{}[{}]", &text[last..mark.start], &text[mark.start..mark.end]);
        last = mark.end;
    }
    out + &text[last..]
}

#[test]
fn 中文词语都找得到() {
    let index = index(&[
        ("a.md", "# 甲\n\n数据库每天自动备份到移动硬盘。"),
        ("b.md", "# 乙\n\n中文全文检索把汉字切成两字组。"),
        ("c.md", "# 丙\n\n茶，要趁热喝；备用钥匙在份子钱旁边。"),
    ]);
    for (query, expected) in [
        ("备份", "甲"),
        ("数据", "甲"),
        ("据库", "甲"),
        ("数据库每天自动备份到移动硬盘", "甲"),
        ("移动硬盘", "甲"),
        ("检索", "乙"),
        ("两字组", "乙"),
        ("茶", "丙"),
        ("钱旁边", "丙"),
        ("硬", "甲"),
        ("盘", "甲"),
        ("边", "丙"),
        ("备份 检索", ""),
        ("鳀", ""),
    ] {
        assert_eq!(titles(&index, query), expected, "{query}");
    }
    assert_eq!(found(&index, "备"), ["丙", "甲"], "单个字在哪个位置都找得到");
}

#[test]
fn 不会把不挨着的字当成一个词() {
    let index = index(&[("a.md", "# 甲\n\n备用的份额。\n\n前面是数\n\n据说后面是库。")]);
    assert_eq!(titles(&index, "备份"), "");
    assert_eq!(titles(&index, "\"数据\""), "", "两段之间不连着");
    assert_eq!(titles(&index, "用份"), "");
}

#[test]
fn 一段里换行的汉字是连着的() {
    let index = index(&[("a.md", "# 甲\n\n服务器放在书\n房的角落。")]);
    let hits = search(&index, "书房");
    assert_eq!(marked(&hits[0].snippet), "服务器放在[书房]的角落。");
}

#[test]
fn 英文不分大小写_全角_重音() {
    let index = index(&[("a.md", "# 甲\n\n去 Café Zürich 用 ｉＰｈｏｎｅ 查 docker-compose.yml")]);
    for query in ["cafe", "CAFÉ", "zurich", "iphone", "ＩＰＨＯＮＥ", "docker compose", "Docker-Compose", "yml"]
    {
        assert_eq!(titles(&index, query), "甲", "{query}");
    }
    assert_eq!(titles(&index, "phone"), "", "英文要从词头对起");
    assert_eq!(titles(&index, "dock"), "甲", "还没打完的词");
    assert_eq!(titles(&index, "dock yml"), "", "前面的词已经打完了");
}

#[test]
fn 几个词都要有_但可以分散在各处() {
    let index = index(&[
        ("工作/备份.md", "---\ntags: [运维]\n---\n\n# 硬盘方案\n\n## 频率\n\n每天凌晨。"),
        ("工作/网络.md", "# 网络\n\n每天检查。"),
    ]);
    assert_eq!(titles(&index, "每天 凌晨"), "硬盘方案");
    assert_eq!(titles(&index, "硬盘 频率 凌晨 运维 备份 工作"), "硬盘方案", "题目、小节、正文、标签、文件名、文件夹");
    assert_eq!(titles(&index, "每天 凌晨 网络"), "");
}

#[test]
fn 引号里的要一字不差() {
    let index = index(&[("a.md", "# 甲\n\n绿茶的水温要低。"), ("b.md", "# 乙\n\n绿茶水温八十度。")]);
    assert_eq!(titles(&index, "\"绿茶水温\""), "乙");
    assert_eq!(titles(&index, "“绿茶水温”"), "乙");
    assert_eq!(titles(&index, "「绿茶的水温」"), "甲");
    assert_eq!(titles(&index, "\"水温 绿茶\""), "");
}

#[test]
fn 没加空格的长词拆开也找得到_但排在后面() {
    let index = index(&[
        ("a.md", "# 甲\n\n绿茶的水温要低，绿茶、水温。"),
        ("b.md", "# 乙\n\n说到绿茶水温。"),
        ("c.md", "# 丙\n\n绿茶很好。"),
        ("d.md", "# 丁\n\n茶水太烫。"),
    ]);
    assert_eq!(titles(&index, "绿茶水温"), "乙 甲", "每个字都要有着落");
    assert_eq!(marked(&search(&index, "绿茶水温")[1].snippet), "[绿茶]的[水温]要低，[绿茶]、[水温]。");
    assert_eq!(index.search("绿茶水温", 1, &Scope::all()).unwrap().len(), 1);
}

#[test]
fn 横线排除_整篇都算() {
    let index = index(&[
        ("a.md", "# 绿茶\n\n水温低。"),
        ("b.md", "# 红茶\n\n水温高。"),
        ("c.md", "# 花茶\n\n水温高。\n\n比红茶香。"),
    ]);
    assert_eq!(titles(&index, "水温 -红茶"), "绿茶");
    assert_eq!(found(&index, "水温 -低"), ["红茶", "花茶"]);
    assert_eq!(titles(&index, "水温 -\"红茶香\" -低"), "红茶");
    assert_eq!(titles(&index, "-红茶"), "", "只说不要什么，不知道要什么");
}

#[test]
fn 按标签和路径筛() {
    let index = index(&[
        ("读书/茶经.md", "---\ntags: [读书/唐代]\n---\n# 茶经\n\n三卷。"),
        ("读书/红楼梦.md", "# 红楼梦\n\n一百二十回。 #读书 #小说"),
        ("工作/2026/读书会.md", "# 读书会\n\n三次。"),
        ("Work/plan.md", "# Plan\n\n三项。"),
    ]);
    assert_eq!(found(&index, "tag:读书"), ["红楼梦", "茶经"], "下级标签也算");
    assert_eq!(titles(&index, "tag:读书/唐代"), "茶经");
    assert_eq!(titles(&index, "tag:读书 -tag:小说"), "茶经");
    assert_eq!(titles(&index, "#小说"), "红楼梦");
    assert_eq!(titles(&index, "tag:读"), "", "标签要写全");
    assert_eq!(found(&index, "path:读书"), ["红楼梦", "茶经", "读书会"]);
    assert_eq!(found(&index, "path:读书/"), ["红楼梦", "茶经"]);
    assert_eq!(titles(&index, "path:/读书 三卷"), "茶经");
    assert_eq!(titles(&index, "path:工作\\2026"), "读书会");
    assert_eq!(titles(&index, "path:WORK"), "Plan");
    assert_eq!(found(&index, "三 -path:工作 -path:work"), ["茶经"]);
    assert_eq!(titles(&index, "tag:没有 茶经"), "");
    assert_eq!(titles(&index, "tag:"), "");
}

#[test]
fn 只有筛选时按修改时间排() {
    let index = Index::in_memory().unwrap();
    let dated = |at: &str, modified_ms| Document { modified_ms, ..doc(at, "正文 #茶") };
    index.put(&[dated("旧.md", 1), dated("新.md", 3), dated("中.md", 2)]).unwrap();
    assert_eq!(titles(&index, "tag:茶"), "新 中 旧");
    assert_eq!(titles(&index, "tag:茶 -path:中"), "新 旧");
    assert_eq!(titles(&index, "正文"), "新 中 旧", "一样相关的，新的在前");
}

#[test]
fn 题目对得上的排在前面() {
    let index = index(&[
        ("a.md", "# 随笔\n\n茶经，茶经，茶经，还是茶经。\n\n茶经。\n\n茶经。"),
        ("b.md", "# 茶经笔记\n\n陆羽。"),
        ("c.md", "# 茶经\n\n陆羽。"),
        ("d.md", "# 杂记\n\n## 茶经\n\n陆羽。"),
        ("e.md", "# 零碎\n\n提到过一次茶经，别的都是不相干的话，天气、吃饭、走路、睡觉，写了很长很长。"),
    ]);
    assert_eq!(titles(&index, "茶经"), "茶经 茶经笔记 杂记 随笔 零碎");
}

#[test]
fn 别名也算题目() {
    let index = index(&[
        ("a.md", "---\naliases: [NAS, 家庭服务器]\n---\n\n# 群晖\n\n在书房。"),
        ("b.md", "# 杂记\n\nNAS 家庭服务器"),
    ]);
    assert_eq!(titles(&index, "nas"), "群晖 杂记");
    assert_eq!(titles(&index, "家庭服务器"), "群晖 杂记");
}

#[test]
fn 没有标题的用文件名() {
    let index = index(&[("想法/随手记.md", "没有标题的一篇。")]);
    let hits = search(&index, "随手记");
    assert_eq!(hits[0].doc.title, "随手记");
    assert_eq!(show(&hits[0].doc.title, &hits[0].title_marks), "[随手记]");
}

#[test]
fn 给出最相关的一块和它在哪() {
    let text = "# 备份\n\n开头提到方案。\n\n## 方案\n\n每周备份，这个方案最省事。\n\n### 细节\n\n- 恢复\n";
    let index = index(&[("a.md", text)]);
    let hit = &search(&index, "备份 方案")[0];
    let block = hit.block.as_ref().unwrap();
    assert_eq!(block.section, ["备份", "方案"]);
    assert_eq!(block.span.of(text), "每周备份，这个方案最省事。");
    assert_eq!(block.kind, BlockKind::Paragraph);
    assert_eq!(markio_doc::analyze(text).blocks[block.index].text, "每周备份，这个方案最省事。");
    assert_eq!(marked(&hit.snippet), "每周[备份]，这个[方案]最省事。");
    assert_eq!(show(&hit.doc.title, &hit.title_marks), "[备份]");
    let last = &search(&index, "恢复")[0];
    assert_eq!(last.block.as_ref().unwrap().section, ["备份", "方案", "细节"]);
    assert!(last.title_marks.is_empty());
}

#[test]
fn 只有题目对得上时给出正文开头() {
    let index = index(&[("a.md", "# 茶经\n\n## 上卷\n\n一之源，二之具。"), ("空.md", "")]);
    let hit = &search(&index, "茶经")[0];
    assert_eq!(hit.block.as_ref().unwrap().kind, BlockKind::Heading, "题目就写在正文里");
    let index = common::index(&[("茶经.md", "## 上卷\n\n一之源，二之具。"), ("空.md", "")]);
    let hit = &search(&index, "茶经")[0];
    assert_eq!(marked(&hit.snippet), "一之源，二之具。");
    let empty = &search(&index, "空")[0];
    assert_eq!((&empty.block, empty.snippet.text.as_str()), (&None, ""));
}

#[test]
fn 片段截在要找的字附近() {
    let long = format!("# 甲\n\n{}。服务器每天备份到硬盘。{}。", "很长的前文".repeat(60), "很长的后文".repeat(60));
    let index = index(&[("a.md", &long)]);
    let hits = search(&index, "备份");
    let shown = marked(&hits[0].snippet);
    assert!(shown.starts_with("…服务器每天[备份]到硬盘。很长的后文"), "{shown}");
    assert!(shown.ends_with('…') && hits[0].snippet.text.chars().count() < 90, "{shown}");

    let words = format!("# 乙\n\n{} backup {}", "alpha ".repeat(60), "omega ".repeat(60));
    let index = common::index(&[("b.md", &words)]);
    let shown = marked(&search(&index, "backup")[0].snippet);
    assert!(shown.starts_with("…alpha alpha") && shown.contains("alpha [backup] omega"), "{shown}");
    assert!(shown.ends_with("omega…"), "英文单词不从当中截断：{shown}");
}

#[test]
fn 片段里挑词最全的一段() {
    let text = format!("# 甲\n\n备份{}方案与备份都在这里", "，这中间隔了很远".repeat(40));
    let index = index(&[("a.md", &text)]);
    let shown = marked(&search(&index, "备份 方案")[0].snippet);
    assert!(shown.contains("[方案]与[备份]都在这里"), "{shown}");
}

#[test]
fn 片段里的空白并成一个_位置还对得上() {
    let index = index(&[(
        "a.md",
        "# 甲\n\n```\nlet  a =\t1;\n\n\n    backup(a);\n```\n\n| 水温 | 茶 |\n| --- | --- |\n| 80 | 绿茶 |\n",
    )]);
    assert_eq!(marked(&search(&index, "backup")[0].snippet), "let a = 1; [backup](a);");
    assert_eq!(marked(&search(&index, "绿茶 80")[0].snippet), "水温 茶 [80] [绿茶]");
}

#[test]
fn 表情和组合字符不会被截成半个() {
    let text = format!("# 甲\n\n{}备份{}", "👨‍👩‍👧‍👦".repeat(50), "🏳️‍🌈é".repeat(80));
    let index = index(&[("a.md", &text)]);
    let hits = search(&index, "备份");
    let shown = marked(&hits[0].snippet);
    assert!(shown.starts_with("…👨‍👩‍👧‍👦") && shown.contains("👨‍👩‍👧‍👦[备份]🏳️‍🌈é"), "{shown}");
}

#[test]
fn 手写的图靠识别出来的字也搜得到() {
    // 手写存成 SVG，识别出来的字写在图片说明里。没有识别能力的设备上也要能搜。
    let index = index(&[("茶.md", "# 冲泡\n\n![先温杯，水要九十度](手写/2026-12-22-1504.svg)\n")]);
    let hits = search(&index, "温杯");
    assert_eq!(marked(&hits[0].snippet), "先[温杯]，水要九十度");
}

#[test]
fn 奇怪的查询不会出错() {
    let index = index(NOTES);
    let odd = [
        "\"",
        "\"\"",
        "'",
        "''",
        "*",
        "^",
        "(",
        ")",
        "AND",
        "OR",
        "NOT",
        "NEAR",
        "NEAR(茶 水)",
        "茶 AND",
        "AND 茶",
        "words:茶",
        "{words}:茶",
        "piece",
        "茶*",
        "^茶",
        "\"茶",
        "茶\"",
        "-",
        "--",
        "-\"",
        "- -",
        "tag:",
        "tag:\"",
        "path:",
        "path:%",
        "path:_",
        "path:'",
        "tag:' OR 1=1 --",
        "'; DROP TABLE doc; --",
        "\0",
        "茶\0水",
        "\u{FEFF}",
        "🍵",
        "\u{E001}茶叶",
        "\u{E000}",
        "%",
        "_",
        "\\",
        "+茶 +水",
        "茶 OR 水",
        "((((((((((",
        "\u{202E}茶",
    ];
    for query in odd {
        let hits = index.search(query, 20, &Scope::all());
        assert!(hits.is_ok(), "{query:?}：{hits:?}");
    }
    let long = "茶叶水温".repeat(5000);
    assert!(index.search(&long, 20, &Scope::all()).unwrap().is_empty());
    let many: String = ('\u{4E00}'..'\u{5000}').flat_map(|c| [c, c, ' ']).collect();
    assert!(index.search(&many, 20, &Scope::all()).unwrap().is_empty());
    assert_eq!(index.search("茶", usize::MAX, &Scope::all()).unwrap().len(), 3);
    assert!(index.search("茶", 0, &Scope::all()).unwrap().is_empty());
    assert_eq!(index.known(HOME).unwrap().len(), NOTES.len(), "库还好好的");
}

#[test]
fn 正文里的记号字符冒充不了标题() {
    let index =
        index(&[("a.md", "# 甲\n\n\u{E001}茶经\u{E001} \u{E004}茶经 \u{E002}读书"), ("b.md", "# 乙\n\n茶经 茶经")]);
    assert_eq!(found(&index, "茶经"), ["乙", "甲"]);
    assert_eq!(titles(&index, "tag:读书"), "");
    let hits = search(&index, "茶经");
    assert!((hits[0].score - hits[1].score).abs() < 1.0, "都只算正文：{} {}", hits[0].score, hits[1].score);
}
