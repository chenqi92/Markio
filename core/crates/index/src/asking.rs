//! 问句里只表示“这是在问”的字，和到处都有的虚字。找出处时都不算数。

/// 问法和客套。先长后短，去掉时才不会剩半截。
const ASKING: &[&str] = &[
    "是怎么回事",
    "怎么回事",
    "多长时间",
    "多長時間",
    "什么时候",
    "什麼時候",
    "什么原因",
    "什么意思",
    "什么地方",
    "什么区别",
    "可不可以",
    "能不能够",
    "请告诉我",
    "请帮我",
    "我想知道",
    "想请教",
    "为什么",
    "為什麼",
    "是什么",
    "什么是",
    "有什么",
    "用什么",
    "做什么",
    "叫什么",
    "怎么样",
    "怎么办",
    "怎么做",
    "怎么弄",
    "怎么用",
    "怎么说",
    "有哪些",
    "是不是",
    "能不能",
    "会不会",
    "有没有",
    "要不要",
    "该不该",
    "告诉我",
    "请问",
    "請問",
    "你好",
    "您好",
    "谢谢",
    "謝謝",
    "麻烦",
    "帮我",
    "帮忙",
    "怎么",
    "怎麼",
    "怎样",
    "怎樣",
    "如何",
    "为何",
    "為何",
    "什么",
    "什麼",
    "哪里",
    "哪裡",
    "哪儿",
    "多少",
    "多久",
    "可以",
    "可否",
    "能否",
    "是否",
    "应该",
    "應該",
    "一下",
    "我想",
    "想要",
    "想问",
    "如果",
    "因为",
    "因為",
    "所以",
    "但是",
    "或者",
    "关于",
    "關於",
];

/// 怎么用都没有实在意思的字。
const EMPTY: &str = "的了吗呢吧啊呀哦嘛么是就也又很以于这那此我你您他她它们咱些谁哪啥嗎麼們這";

/// 多半没有意思，但也常是词的一部分：“都有”“京都”，“能去”“功能”。
const HALF: &str = "之在和与都还把被让给到从而且或但则个几何能会要该有没不還與從會沒讓給個";

/// 带着 [`HALF`] 里的字，但整个是实在的词。没列在这里的也找得到，只是那个字不计分量。
const WHOLE: &str = "目的 的确 了解 在线 存在 现在 总和 参与 就业 就绪 就诊 成就 首都 成都 都市 还款 还原 归还 偿还 \
                     退还 转让 被子 供给 到期 到达 到账 签到 迟到 从业 规则 原则 法则 个人 个税 个性 个体 几何 \
                     功能 性能 能力 能源 能量 智能 技能 节能 职能 核能 才能 会议 开会 社会 会员 会计 机会 聚会 \
                     年会 会话 会诊 晚会 大会 协会 会场 例会 周会 约会 需要 重要 主要 要求 要点 摘要 纪要 概要 \
                     必要 要素 简要 有效 有限 有机 私有 拥有 持有 有毒 有氧 會議 開會 社會 會員 會計 機會 紀要 \
                     現在 個人 規則 原則 還款 還原 歸還 償還 轉讓";

const ENGLISH: &str = "a an the is are was were be been do does did done have has had how what why when where which who \
                       whom whose can could should would will shall may might must i you he she it we they me my your \
                       his her its our their this that these those there here to of in on at for from with without by \
                       about into and or but if so as than then not no yes any some please tell want need help get long \
                       much many often";

/// 去掉问法。`text` 已经折叠过。
pub(crate) fn without_asking(text: &str) -> String {
    ASKING.iter().fold(text.to_owned(), |text, phrase| text.replace(phrase, " "))
}

pub(crate) fn is_empty_english(word: &str) -> bool {
    ENGLISH.split_whitespace().any(|empty| empty == word)
}

/// 可能是旁边那个词的一部分。
pub(crate) fn is_half(c: char) -> bool {
    HALF.contains(c)
}

/// 每个字是不是实在的字。
pub(crate) fn solid(letters: &[char]) -> Vec<bool> {
    let mut solid: Vec<bool> = letters.iter().map(|c| !EMPTY.contains(*c) && !is_half(*c)).collect();
    for word in WHOLE.split_whitespace() {
        let word: Vec<char> = word.chars().collect();
        for (at, window) in letters.windows(word.len()).enumerate() {
            if window == word {
                solid[at..at + word.len()].fill(true);
            }
        }
    }
    solid
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 问法先长后短() {
        for (at, long) in ASKING.iter().enumerate() {
            let hidden = ASKING[..at].iter().find(|short| long.contains(*short));
            assert_eq!(hidden, None, "{long} 排在后面就永远对不上了");
        }
    }

    #[test]
    fn 虚字在实在的词里不算虚字() {
        let read = |text: &str| -> String {
            let letters: Vec<char> = text.chars().collect();
            letters.iter().zip(solid(&letters)).map(|(c, solid)| if solid { *c } else { '_' }).collect()
        };
        assert_eq!(read("茶的味道和产地"), "茶_味道_产地");
        assert_eq!(read("会议的纪要能给我吗"), "会议_纪要____");
        assert_eq!(read("性能优化有效吗"), "性能优化有效_");
    }
}
