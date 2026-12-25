# 导入、剪藏、订阅与发布共用用例（`intake/`）

三端（苹果 Swift、安卓 Kotlin、Windows C#）共用这一套输入与期望输出做自动化回归测试。
本目录里的样本均为按 `docs/v2/资料/` 核实过的格式规范构造的拆开小样本（测试运行时在内存中现压成 `.zip`、`.docx`、`.lakebook` `.tar.gz`、嵌套 `Part-*.zip` 等容器），未使用第三方账号导出的真实私人数据包。

## 文件说明

| 文件 | 覆盖内容 |
| --- | --- |
| `imports.json` | 通用 Markdown/苹果备忘录/飞书编码链接、FreeMind `.mm`、TextPack、Bear `.bear2bk`（含加密 0 字节防空文档与回收站跳过）、Obsidian（含 `.canvas` 与行内脚注）、`.docx`（标准样式 + 飞书无样式按字号推标题 + 中文自动编号 + `w:shd` + OMML 公式 + 旧 `.doc` OLE 识别提示）、语雀 `.lakebook`（`body_asl` 卡片与目录树）、Notion（多 Part 嵌套 zip HTML + Markdown/CSV 数据库变查询块）、Evernote `.enex`（MD5 资源匹配、新旧待办、`en-crypt` 占位）与印象笔记 `.notes` 提示、思源 `.sy.zip`、flomo、微信读书、Logseq 文件版（与数据库版提示）、Roam JSON |
| `clipper.json` | 微信公众号（含 `visibility:hidden`、`data-src` `/640`→`/0`、网址归一、验证页识别停下）、知乎（`link.zhihu.com` 还原、公式图转 TeX）、简书、CSDN、中文正文打分器 |
| `feeds.json` | RSS 2.0、RSS 1.0（RDF）、Atom 1.0、JSON Feed 1.1、OPML 2.0 进出、网页 `<link rel="alternate">` 订阅地址发现 |
| `publish.json` | 公众号四种浅色样式（暖橘杂志、清爽科技、墨色经典、极简文章）结构与禁令检查、知乎干净 HTML、掘金/CSDN Markdown、小红书纯文字 |
| `exports.json` | Word（`.docx` OOXML 结构与公式 OMML）、EPUB 3.3（`mimetype` 首项无压缩、OPF/nav/NCX）、静态网站（同名防撞、RFC 3986 逐段编码、离线搜索、`private`/`draft`/账号块剔除）、关系图（1–3 层邻域、孤立节点计数） |
