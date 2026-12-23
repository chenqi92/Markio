# 方言用例

Markio 的 Markdown 是什么样，以这里为准。Swift、Kotlin、C# 和 Go 都读这一份做测试，保证几端看到的是同一种结果。改规则先改用例。

每个文件是 `{"about": "说明", "cases": [...]}`，每条用例都有 `name`。读到不认识的字段要报错，免得名字写错了、其实没检查。

## markdown/：解析和渲染

| 字段 | 意思 |
| --- | --- |
| `text` | 输入 |
| `analysis` | 分析结果，字段名和 `Analysis` 一样。比之前先把每个位置 `{start, end}` 换成从原文切出来的那段文字。写了的字段要相等，没写的不检查；列表的个数和顺序要一致 |
| `aliases` | 属性里写的别名 |
| `html` | 给自己人看的 HTML。`is` 是整段相等（不比末尾的换行），`has` 是要有的片段，`lacks` 是不许有的片段 |
| `public_html` | 公开发布的 HTML，写法同上 |

渲染时站内目标的地址这样回答：目标里有“没有”两个字的找不到，有“内部”的不可见，其余是 `/` 加目标。别的选项都用默认值。

## 其余文件

| 文件 | 内容 |
| --- | --- |
| `resolve.json` | 链接指到哪里。`files` 是全部文件，`aliases` 是哪个文件有哪些别名，`from` 是链接所在的文档。`targets` 里每个目标对应找到的路径：一个是唯一，几个是有歧义（近的在前），空的是找不到 |
| `rename.json` | 从 `from` 改名到 `to` 以后链接怎么写。`documents` 的键是改名前的路径，值是改动前后的全文 |
| `edit.json` | 最小改动。`do` 是一个动作：`set_field`、`remove_field`、`set_task`、`set_link_target`；`task` 和 `link` 是第几个，从 0 数起。`result` 是改完的全文，`error` 是应当拒绝时的错误码 |
| `anchors.json` | 同一篇里依次出现的标题 `headings`，和它们的锚点 `anchors` |
| `encoding.json` | `bytes` 是十六进制，认得出的要能逐字节编码回去。`encoding` 有 `utf8`、`utf8_bom`、`utf16_le`、`utf16_be`、`gb18030`；`newline` 有 `lf`、`cr_lf`、`mixed` |
| `skipped.json` | 不归知识库管的文件。`paths` 是一个来源里的全部文件，`hidden` 是当作没有、也不同步的，`aside` 是照样同步、但不进书架和搜索的 |
