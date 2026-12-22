//! 提示块的类型。GitHub 的 `> [!NOTE]` 和 Obsidian 的 callout 合成同一套名字。

/// 统一以后的类型名。认不出的原样留着，界面按普通提示画。
pub(crate) fn canonical(kind: &str) -> String {
    let kind = kind.trim().to_lowercase();
    let known = match kind.as_str() {
        "hint" => "tip",
        "check" | "done" => "success",
        "help" | "faq" => "question",
        "attention" => "warning",
        "fail" | "missing" => "failure",
        "error" => "danger",
        "cite" => "quote",
        "summary" | "tldr" => "abstract",
        _ => return kind,
    };
    known.to_owned()
}

/// 没写标题时显示的中文。认不出的类型显示它自己的名字。
pub(crate) fn chinese_title(kind: &str) -> &str {
    match kind {
        "note" => "备注",
        "info" => "信息",
        "todo" => "待办",
        "tip" => "提示",
        "important" => "重要",
        "success" => "成功",
        "question" => "问题",
        "warning" => "警告",
        "caution" => "注意",
        "failure" => "失败",
        "danger" => "危险",
        "bug" => "缺陷",
        "example" => "示例",
        "quote" => "引用",
        "abstract" => "摘要",
        other => other,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn 同义的写法合成一种() {
        for (from, to) in
            [("Hint", "tip"), ("FAQ", "question"), ("NOTE", "note"), ("caution", "caution"), ("自定", "自定")]
        {
            assert_eq!(canonical(from), to);
        }
        assert_eq!((chinese_title("tip"), chinese_title("自定")), ("提示", "自定"));
    }
}
