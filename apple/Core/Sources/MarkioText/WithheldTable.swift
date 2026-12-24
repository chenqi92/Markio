extension Withheld {
    /// 抄自 `ai/secrets.json`，几端同一张表，有测试看着两份一样。写在代码里，就不会有读不到它、没洗就发出去的时候。
    static let table = ##"""
    {
      "about": "什么算密钥，几端照同一张表认。pattern 里不用前后查看，几种正则都认得；“至少几个”写成先数够、再一口吃完，不写 {16,}：有的正则每多吃一个记一笔，一行上百万字的图会把它撑爆；hide 是要换掉的那一组，0 是整个。needs 是换掉的字里至少要有几个数字、大写、小写，不够的不算；stop 是后面紧跟着这些字符的不算。换掉的几处叠着的并成一处。永远照整篇来认，再取要发的那一段。columns 是表格里哪些列名的整列要换掉，照列名里有没有这几个字，不分大小写；一格里至少四个西文字符才换。",
      "rules": [
        {"name": "私钥", "pattern": "-----BEGIN [A-Z0-9 ]{0,40}PRIVATE KEY(?: BLOCK)?-----[\\s\\S]*?(?:-----END [A-Z0-9 ]{0,40}PRIVATE KEY(?: BLOCK)?-----|\\z)", "hide": 0},
        {"name": "看开头就认得", "pattern": "(?:^|[^A-Za-z0-9_])(sk-[A-Za-z0-9_-]{16}[A-Za-z0-9_-]*|[srp]k_(?:live|test)_[A-Za-z0-9]{16}[A-Za-z0-9]*|gh[opusr]_[A-Za-z0-9]{20}[A-Za-z0-9]*|github_pat_[A-Za-z0-9_]{20}[A-Za-z0-9_]*|glpat-[A-Za-z0-9_-]{16}[A-Za-z0-9_-]*|A[KS]IA[A-Z0-9]{16}|LTAI[A-Za-z0-9]{12}[A-Za-z0-9]*|AKID[A-Za-z0-9]{13}[A-Za-z0-9]*|xox[a-z]-[A-Za-z0-9-]{10}[A-Za-z0-9-]*|AIza[A-Za-z0-9_-]{30}[A-Za-z0-9_-]*|ya29\\.[A-Za-z0-9_-]{20}[A-Za-z0-9_-]*|npm_[A-Za-z0-9]{30}[A-Za-z0-9]*|hf_[A-Za-z0-9]{20}[A-Za-z0-9]*|gsk_[A-Za-z0-9]{20}[A-Za-z0-9]*|r8_[A-Za-z0-9]{20}[A-Za-z0-9]*|xai-[A-Za-z0-9]{20}[A-Za-z0-9]*|nvapi-[A-Za-z0-9_-]{20}[A-Za-z0-9_-]*|pplx-[A-Za-z0-9]{20}[A-Za-z0-9]*|tvly-[A-Za-z0-9_-]{20}[A-Za-z0-9_-]*|tskey-[A-Za-z0-9-]{16}[A-Za-z0-9-]*|SG\\.[A-Za-z0-9_-]{16}[A-Za-z0-9_-]*\\.[A-Za-z0-9_-]{16}[A-Za-z0-9_-]*|eyJ[A-Za-z0-9_-]{8}[A-Za-z0-9_-]*\\.[A-Za-z0-9_-]{8}[A-Za-z0-9_-]*\\.[A-Za-z0-9_-]{5}[A-Za-z0-9_-]*)", "hide": 1, "needs": {"digit": 1}},
        {"name": "网址里的密码", "pattern": "://[^ \\t\\r\\n/:@]{0,256}:([^ \\t\\r\\n/@［］]{1,256})@", "hide": 1},
        {"name": "网址里的钥匙", "pattern": "(?i)[?&](?:access[_-]?token|auth[_-]?token|token|api[_-]?key|key|secret|sig|signature|password|passwd|pwd|x-amz-signature)=([A-Za-z0-9._~%+/=-]{8}[A-Za-z0-9._~%+/=-]*)", "hide": 1, "needs": {"digit": 1}},
        {"name": "写明了是密码", "pattern": "(?i)(?:password|passwd|passphrase|passcode|pwd|密码|口令|密钥|秘钥|令牌|授权码|助记词|恢复码|备用码|api[ _-]?key|secret[ _-]?key|private[ _-]?key|secret[ _-]?id|access[ _-]?key(?:[ _-]?(?:id|secret))?|(?:access|auth|refresh)[ _-]?token|(?:client|app|consumer)[ _-]?secret)[\"'`*_”]{0,3}(?:[ \\t]?[(（][^)）\\r\\n]{0,20}[)）])?[ \\t\u3000]*[:：=＝][ \\t\u3000]*(\"[^\"\\r\\n]+\"|'[^'\\r\\n]+'|“[^”\\r\\n]+”|「[^」\\r\\n]+」|`[^`\\r\\n]+`|[!-~][ \\t]*[!-~][ \\t]*[!-~][ \\t]*[!-~](?:[ \\t!-~]*[!-~])?)", "hide": 1},
        {"name": "可能是密码", "pattern": "(?i)(?:^|[^A-Za-z?&])(?:secret|token|pass|auth)[\"'`*_”]{0,3}[ \\t\u3000]*[:：=＝][ \\t\u3000]*(\"[^\"\\r\\n]{6}[^\"\\r\\n]*\"|'[^'\\r\\n]{6}[^'\\r\\n]*'|[!-~]{6}[!-~]*)", "hide": 1, "needs": {"digit": 1}},
        {"name": "请求头", "pattern": "(?i)(?:^|[^A-Za-z])(?:bearer|basic)[ \\t]+([A-Za-z0-9._~+/=-]{16}[A-Za-z0-9._~+/=-]*)", "hide": 1, "needs": {"digit": 1}},
        {"name": "说出来的密码", "pattern": "(?:密码|口令|密钥|秘钥|令牌|授权码|助记词|恢复码)(?:[ \\t\u3000]*(?:是|为|就是|改成|改为|换成|设成|设为))?[ \\t\u3000|]*[\"'`*“]{0,3}([!-\\{\\}~][ \\t]*[!-\\{\\}~][ \\t]*[!-\\{\\}~][ \\t]*[!-\\{\\}~](?:[ \\t!-\\{\\}~]*[!-\\{\\}~])?)", "hide": 1, "needs": {"digit": 1}},
        {"name": "表格里左右挨着的", "pattern": "(?i)(?:password|passwd|passphrase|pwd|api[ _-]?key|secret|token)[*`]{0,2}[ \\t]*\\|[ \\t]*([!-\\{\\}~][ \\t]*[!-\\{\\}~][ \\t]*[!-\\{\\}~][ \\t]*[!-\\{\\}~](?:[ \\t!-\\{\\}~]*[!-\\{\\}~])?)", "hide": 1, "needs": {"digit": 1}},
        {"name": "大小写和数字混着的一长串", "pattern": "(?:^|[^A-Za-z0-9_/+=.:%?&#-])([A-Za-z0-9_+=-]{32}[A-Za-z0-9_+=-]*)", "hide": 1, "needs": {"digit": 4, "upper": 1, "lower": 1}, "stop": "/."}
      ],
      "columns": ["密码", "口令", "密钥", "秘钥", "令牌", "授权码", "助记词", "恢复码", "password", "passwd", "passphrase", "passcode", "pwd", "api key", "apikey", "api_key", "access key", "accesskey", "access_key", "secret key", "secretkey", "secret_key", "access token", "api token"]
    }
    """##
}
