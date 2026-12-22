//! 给回答找出处。

use markio_doc::BlockKind;
use markio_index::{Index, Passage, Scope};

use crate::common::{doc, index};
use crate::notes::NOTES;

/// 上层照这条线分“写过”和“没写过”。
const ENOUGH: f32 = 0.45;

fn ask(index: &Index, question: &str) -> Vec<Passage> {
    index.passages(question, 5, &Scope::all()).unwrap()
}

fn show(passages: &[Passage]) -> String {
    let line = |p: &Passage| format!("\n  {:.2} {:.2} {}：{}", p.cover, p.score, p.doc.title, p.text);
    passages.iter().map(line).collect()
}

#[test]
fn 写过的问题_答案在前三处里() {
    let index = index(NOTES);
    for (question, answer) in [
        ("绿茶用多少度的水泡？", "八十到八十五度的水"),
        ("绿茶怎么保存", "放冰箱冷藏"),
        ("绿茶能泡几次", "能泡三次"),
        ("新买的紫砂壶怎么开壶", "小火煮一个小时"),
        ("NAS 上的文件怎么恢复？", "恢复到原来的位置"),
        ("备份保留多久", "保留三十天"),
        ("怎么重启 Docker 容器", "docker restart"),
        ("端口被占用了怎么办", "ss -ltnp"),
        ("登录页为什么延期了", "微信扫码接口还没批下来"),
        ("住宿能报销多少钱", "不超过五百元"),
        ("发票多久之内要提交", "三个月内提交"),
        ("从机场怎么去京都", "Haruka"),
        ("红烧肉什么时候放盐", "盐在收汁前放"),
        ("孩子发烧什么时候要去医院", "马上去医院"),
        ("布洛芬和对乙酰氨基酚能一起吃吗", "两种不要一起吃"),
        ("陆羽写茶经花了多少年", "将近三十年"),
        ("提前退租押金退吗", "押金不退"),
        ("物业费谁付", "物业费\t房东"),
        ("机油多久换一次", "一年换一次"),
        ("车险什么时候到期", "十月二十号到期"),
        ("什么是互惠原则", "互惠"),
        ("展会去哪几场", "只去上海那一场"),
        ("How do I restore a PostgreSQL database?", "pg_restore"),
        ("how long are backups kept", "thirty days"),
        (
            "你好，我想请问一下，家里的 NAS 如果硬盘坏了，应该怎么把之前备份的照片恢复出来呢？谢谢！",
            "照片和文档备份到移动硬盘",
        ),
    ] {
        let passages = ask(&index, question);
        let found = passages.iter().take(3).find(|passage| passage.text.contains(answer));
        assert!(found.is_some_and(|p| p.cover >= ENOUGH), "{question}{}", show(&passages));
    }
}

#[test]
fn 没写过的问题_要么没有要么覆盖率低() {
    let index = index(NOTES);
    for question in [
        "量子计算机的原理是什么",
        "今天股票为什么跌了",
        "怎么给猫剪指甲",
        "公司年会在哪里开",
        "如何学习钢琴",
        "Kubernetes 集群怎么扩容",
        "微信小程序怎么上架",
        "What is the capital of France?",
        "美国总统是谁",
        "怎么申请护照",
        "水的沸点是多少",
        "房贷利率什么时候降",
        "how to learn to play the piano",
    ] {
        let passages = ask(&index, question);
        assert!(passages.iter().all(|passage| passage.cover < ENOUGH), "{question}{}", show(&passages));
    }
}

#[test]
fn 问的什么都没说就是空的() {
    let index = index(NOTES);
    for question in ["", "   ", "？？？", "怎么？", "请问一下，为什么呢", "how do I", "🍵", "\"", "tag:读书 OR *", "\0"]
    {
        let passages = ask(&index, question);
        assert!(passages.iter().all(|passage| passage.cover < 1.0), "{question}{}", show(&passages));
        assert!(question.contains("tag") || passages.is_empty(), "{question}{}", show(&passages));
    }
    assert!(index.passages("绿茶", 0, &Scope::all()).unwrap().is_empty());
    assert!(Index::in_memory().unwrap().passages("绿茶怎么保存", 5, &Scope::all()).unwrap().is_empty());
}

#[test]
fn 带着文档_小节和原文的位置() {
    let index = index(NOTES);
    let passage = &ask(&index, "绿茶怎么保存")[0];
    assert_eq!(passage.doc.path.as_str(), "生活/绿茶冲泡.md");
    assert_eq!(passage.block.section, ["绿茶冲泡笔记", "保存"]);
    let (_, source) = NOTES.iter().find(|(at, _)| *at == passage.doc.path.as_str()).unwrap();
    assert_eq!(passage.block.span.of(source).trim_end(), passage.text);
    assert_eq!((passage.cover, passage.block.kind), (1.0, BlockKind::Paragraph));
}

#[test]
fn 标题讲到的也算_标题自己不算答案() {
    let index = index(&[
        ("a.md", "# 相机\n\n## 清洁镜头\n\n先用气吹，再用镜头纸从中间往外擦。\n\n## 存放\n\n放干燥箱。"),
        ("b.md", "# 杂记\n\n镜头很贵。\n\n每周清洁一次地板。"),
    ]);
    let passages = ask(&index, "相机镜头怎么清洁");
    assert!(passages[0].text.starts_with("先用气吹"), "{}", show(&passages));
    assert!(passages.iter().all(|passage| passage.block.kind != BlockKind::Heading));
    let passages = ask(&index, "相机");
    assert!(passages[0].cover > 0.9 && passages[0].doc.title == "相机", "只有题目提到时，给出开头几块");
}

#[test]
fn 挨得近的在前() {
    let far = format!("备份很重要。{}数据库也要管。", "别的话说了很多。".repeat(30));
    let index = index(&[
        ("a.md", &format!("# 甲\n\n{far}")),
        ("b.md", "# 乙\n\n数据库每天备份一次。"),
        ("c.md", "# 丙\n\n备份。"),
    ]);
    let passages = ask(&index, "数据库怎么备份");
    let order: Vec<_> = passages.iter().map(|passage| passage.doc.title.as_str()).collect();
    assert_eq!(order, ["乙", "甲", "丙"], "{}", show(&passages));
}

#[test]
fn 同一段话只给一处() {
    let index = index(&[("a.md", "绿茶要冷藏。"), ("b.md", "绿茶要冷藏。"), ("c.md", "绿茶要密封。")]);
    assert_eq!(ask(&index, "绿茶").len(), 2);
}

#[test]
fn 很长的文档里也能找到那一段() {
    let filler: String = (0..2000).map(|at| format!("第{at}段，说的是别的事情，天气、吃饭、走路。\n\n")).collect();
    let text = format!("# 流水账\n\n{filler}\n\n网关的管理密码贴在机柜背面。\n\n{filler}");
    let index = index(NOTES);
    index.put(&[doc("流水账.md", &text)]).unwrap();
    assert_eq!(ask(&index, "网关密码贴在哪里")[0].text, "网关的管理密码贴在机柜背面。");
}
