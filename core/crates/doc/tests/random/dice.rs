//! 造随机输入。

use markio_doc::Value;

/// 容易互相影响的写法。中文、标记、换行、没写完的开头都有。
pub const PIECES: &[&str] = &[
    "茶",
    "经",
    "a",
    "b1",
    " ",
    "  ",
    "\n",
    "\n\n",
    "\r\n",
    "\r",
    "\t",
    "    ",
    "，",
    "。",
    "**",
    "*",
    "_",
    "__",
    "~",
    "~~",
    "==",
    "`",
    "``",
    "```",
    "```\n",
    "~~~",
    "```server\n",
    "```mermaid\n",
    "```js title=\"x\"\n",
    "$",
    "$$",
    "$$\n",
    "\\",
    "\\#",
    "\\|",
    "#",
    "# ",
    "## ",
    "#茶",
    "#fff",
    "#12",
    "[",
    "]",
    "[[",
    "]]",
    "![[",
    "![",
    "](",
    ")",
    "(",
    "|",
    "\n| a | b |\n| - | - |\n",
    "[[茶#源|经]]",
    "[a](b.md#c)",
    "![x](<a b.png> 't')",
    "[r]",
    "[r]: x.md\n",
    "[^1]",
    "[^1]: 注\n",
    "https://a.com/x",
    "www.a.com",
    "a@b.com",
    "<https://a.com>",
    "<",
    ">",
    "> ",
    ">",
    "- ",
    "- [ ] ",
    "- [x] ",
    "1. ",
    "* ",
    "+ ",
    "> [!note] ",
    "> [!tip]- 题\n",
    "<!--",
    "-->",
    "<b>",
    "</b>",
    "<img src=\"a.png\">",
    "<a href='x.md'>",
    "<div>\n",
    "</div>\n",
    "<br>",
    "&amp;",
    "&#35;",
    "---\n",
    "===\n",
    "---",
    "k: v\n",
    "tags: [茶, #水]\n",
    "\u{1}",
    "\0",
    "\u{E000}",
    "\u{FEFF}",
    "\0",
    "\u{1F375}",
    "e\u{301}",
    "\u{A0}",
    "3~5",
    "8~10",
    "x==1",
];

/// 文件名里可能出现、写进链接时又容易出事的字。
pub const NAMES: &[&str] = &[
    "茶",
    "a",
    "b.md",
    ".md",
    "/",
    " ",
    "  ",
    "(",
    ")",
    "[",
    "]",
    "#",
    "?",
    "%",
    "%20",
    "%E8",
    "&",
    "&amp;",
    "&#35;",
    "`",
    "$",
    "*",
    "_",
    "~",
    "=",
    "==",
    "|",
    "\"",
    "'",
    "<",
    ">",
    "<b>",
    "!",
    ":",
    "://",
    "+",
    ",",
    "\u{3000}",
    "\u{A0}",
    "\u{1F375}",
    "e\u{301}",
    "^",
    "{",
    "}",
];

/// 够用的小随机数生成器，固定种子，失败时能重现。
pub struct Dice(u64);

impl Dice {
    pub fn next(&mut self) -> u64 {
        self.0 ^= self.0 << 13;
        self.0 ^= self.0 >> 7;
        self.0 ^= self.0 << 17;
        self.0
    }

    pub fn below(&mut self, limit: usize) -> usize {
        (self.next() % limit as u64) as usize
    }

    pub fn of(seed: u64) -> Self {
        Self(seed.wrapping_mul(0x9E37_79B9_7F4A_7C15))
    }

    pub fn pick<'a>(&mut self, from: &[&'a str]) -> &'a str {
        from[self.below(from.len())]
    }

    pub fn join(&mut self, from: &[&str], most: usize) -> String {
        let count = 1 + self.below(most);
        (0..count).map(|_| self.pick(from)).collect()
    }

    pub fn document(&mut self) -> String {
        self.join(PIECES, 40)
    }
}

/// 直接写的 HTML 里容易骗过净化的写法。
pub const MARKUP: &[&str] = &[
    "<script>",
    "</script>",
    "<style>",
    "</style>",
    "<svg>",
    "<svg",
    "<math>",
    "<mtext>",
    "</math>",
    "<iframe src=x>",
    " onerror=alert(1)",
    " onclick='x'",
    " style=\"x\"",
    "<a href=\"javascript:alert(1)\">",
    "<a href=x",
    "</a>",
    "<img src=x",
    "<img src=\"data:text/html,x\">",
    "\"",
    "'",
    "=",
    "/",
    "<table>",
    "<tr>",
    "<td>",
    "</td>",
    "</table>",
    "<ul>",
    "<li>",
    "</li>",
    "</ul>",
    "<ol start=2>",
    "<dl>",
    "<dt>",
    "<details>",
    "<summary>",
    "</details>",
    "<p>",
    "</p>",
    "<p align=center>",
    "<h1 id=x>",
    "</h1>",
    "<!-->",
    "<!--",
    "--!>",
    "-->",
    "<![CDATA[",
    "]]>",
    "<?x",
    "?>",
    "<!x",
    "<textarea>",
    "</textarea>",
    "<title>",
    "</title>",
    "<noscript>",
    "</noscript>",
    "<template>",
    "<form>",
    "<input>",
    "<button formaction=x>",
    "&lt;",
    "&#60;",
    "&quot;",
    "&",
    "<x-y>",
    "</",
    "/>",
    "<b title='\">'>",
    "<font color=red>",
    "<a name=n id=m>",
    "<pre>",
    "</pre>",
    "<code>",
    "<ruby>",
    "\n\n",
    "\n",
    "    ",
    "茶",
    "x",
    " ",
    "[a](javascript:x)",
    "![x](data:image/svg+xml,x)",
    "<javascript:x>",
    "[[javascript:x]]",
    "[[秘密]]",
    "![](没有.png)",
];

/// 属性里容易出事的写法。
pub const PROPERTIES: &[&str] = &[
    "a: 1",
    "b: \"x\"",
    "c: 'y' # 注",
    "tags: [茶, 'b']",
    "list:",
    "  - x",
    "  - \"y\" # 注",
    "- z",
    "# 说明",
    "",
    "  ",
    "d: |",
    "  多行",
    "e: {x: 1}",
    "f:",
    "g:   空格  ",
    "a: 重复",
    "h: - x",
    "看不懂的一行",
    "  k: 嵌套",
    "\t",
    "i: [没写完",
];

pub fn random_value(dice: &mut Dice) -> Value {
    let words = &[
        "茶", "a: b", "", " x", "#", "- x", "true", "12", "\"", "'", "a, b", "]", "\n", "---", "水", "null", "\\", "|",
    ];
    match dice.below(5) {
        0 => Value::Bool(dice.below(2) == 0),
        1 => Value::Number(dice.below(100) as f64 / 4.0),
        2 | 3 => Value::Text(dice.join(words, 3)),
        _ => Value::List((0..dice.below(4)).map(|_| dice.join(words, 2)).collect()),
    }
}

/// 每项测试跑几篇。
pub fn rounds() -> u64 {
    std::env::var("MARKIO_RANDOM_ROUNDS").ok().and_then(|n| n.parse().ok()).unwrap_or(4000)
}
