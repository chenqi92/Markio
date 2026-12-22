//! 造一批中文文档，量建索引和查询要多久、库文件多大。要用发布构建：
//!
//! `cargo run -p markio-index --release --example speed -- 10000 2048 /tmp/speed.db`
//!
//! 三个参数是篇数、每篇多少字节、库文件放哪里，都可以省略。用词的多少按齐夫定律分布，和真实
//! 的文章接近：少数词到处都是，多数词只在几篇里出现。

use std::env;
use std::path::{Path, PathBuf};
use std::time::{Duration, Instant};

use markio_base::{ContentHash, DocId, Error, RelPath, Result};
use markio_index::{Document, Index, Place, Scope, Visibility};

fn main() -> Result<()> {
    let mut args = env::args().skip(1);
    let mut number = |default: usize| args.next().and_then(|arg| arg.parse().ok()).unwrap_or(default);
    let (count, size) = (number(10_000), number(2048));
    let file = args.next().map_or_else(|| env::temp_dir().join("markio-index-speed.db"), PathBuf::from);
    for suffix in ["", "-wal", "-shm"] {
        drop(std::fs::remove_file(format!("{}{suffix}", file.display())));
    }

    let mut author = Author::new(42);
    let start = Instant::now();
    let texts: Vec<String> = (0..count).map(|at| author.article(at, count, size)).collect();
    let bytes: usize = texts.iter().map(String::len).sum();
    println!("{count} 篇，共 {:.1} MB，造数据用了 {:.1?}", mb(bytes as u64), start.elapsed());

    let start = Instant::now();
    let documents = texts.iter().enumerate().map(|(at, text)| document(at, text)).collect::<Result<Vec<_>>>()?;
    println!("解析 {:.1?}", start.elapsed());

    let index = Index::open(&file)?;
    let start = Instant::now();
    let mut slowest = Duration::ZERO;
    for batch in documents.chunks(200) {
        let start = Instant::now();
        index.put(batch)?;
        slowest = slowest.max(start.elapsed());
    }
    println!("建索引 {:.1?}，最慢的一批（200 篇）{slowest:.1?}", start.elapsed());
    println!("库文件 {:.1} MB，日志 {:.1} MB", mb(length(&file)), mb(length(&file.with_extension("db-wal"))));
    drop(index);
    let start = Instant::now();
    let index = Index::open(&file)?;
    println!("重新打开 {:.1?}", start.elapsed());

    find(&index)?;
    walk(&index, &documents)?;
    change(&index, &texts, &documents)
}

/// 搜索和找出处。
fn find(index: &Index) -> Result<()> {
    for (kind, query) in QUERIES {
        measure(&format!("搜索 {kind} {query}"), || Ok(index.search(query, 20, &Scope::all())?.len()))?;
    }
    measure("只看公开的 备份", || Ok(index.search("备份", 20, &Scope::public())?.len()))?;
    let folder = Scope::within(Visibility::Internal, [Place::under("本机", RelPath::parse("工作/2024")?)]);
    measure("限定文件夹 备份", || Ok(index.search("备份", 20, &folder)?.len()))?;
    for question in QUESTIONS {
        measure(&format!("找出处 {question}"), || Ok(index.passages(question, 8, &Scope::all())?.len()))?;
    }
    Ok(())
}

/// 链接图和清单。
fn walk(index: &Index, documents: &[Document]) -> Result<()> {
    let one = documents.first().ok_or_else(|| Error::invalid("一篇也没有"))?;
    let common = Document { title: "茶叶".into(), ..document(documents.len(), "一篇题目很常见的文档。")? };
    index.put(std::slice::from_ref(&common))?;
    measure("出链", || Ok(index.links_from(one.id, &Scope::all())?.len()))?;
    measure("反向链接", || Ok(index.links_to(one.id, 50, &Scope::all())?.len()))?;
    measure("提到了“茶叶”的", || Ok(index.mentions(common.id, 50, &Scope::all())?.len()))?;
    measure("断链", || Ok(index.broken_links(50, &Scope::all())?.len()))?;
    measure("只看公开的 断链", || Ok(index.broken_links(50, &Scope::public())?.len()))?;
    measure("所有标签", || Ok(index.tags(&Scope::all())?.len()))?;
    measure("某个标签的文档", || Ok(index.tagged("读书", 50, &Scope::all())?.len()))?;
    measure("没做完的任务", || Ok(index.open_tasks(50, &Scope::all())?.len()))?;
    measure("对一遍有哪些文件", || Ok(index.known("本机")?.len()))
}

/// 打开着的一篇改了又改，和把正文里的密码挪进账号块。
fn change(index: &Index, texts: &[String], documents: &[Document]) -> Result<()> {
    let mut round = 0;
    let mut save = |ending: &str| -> Result<usize> {
        round += 1;
        let changed = format!("{}\n\n第{round}次改。{ending}", texts[0]);
        let id = documents[0].id;
        index.put(&[Document { id, ..document(0, &changed)? }])
    };
    measure("改一篇", || save(""))?;
    save("\n\n密码 hunter2")?;
    let start = Instant::now();
    save("\n\n```server\npassword: hunter2\n```\n")?;
    println!("密码挪进账号块，旧的字去干净 {:.1?}", start.elapsed());
    Ok(())
}

const QUESTIONS: &[&str] = &[
    "怎么备份服务器的数据库",
    "绿茶用多少度的水泡",
    "茶是什么味道",
    "请问 Docker 容器的日志在哪里看，端口和证书要怎么设置才比较稳定",
    "鳀鲲怎么养",
];

const QUERIES: &[(&str, &str)] = &[
    ("常见词", "备份"),
    ("最常见的词", "我们"),
    ("少见的词", "天地"),
    ("两个词", "备份 方案"),
    ("三个词", "茶叶 水温 冲泡"),
    ("短语", "\"服务器备份\""),
    ("没加空格", "绿茶水温"),
    ("排除", "备份 -方案"),
    ("单个字", "茶"),
    ("到处都是的字", "的"),
    ("英文开头", "dock"),
    ("标签", "tag:读书"),
    ("标签加词", "tag:读书 备份"),
    ("路径加词", "path:工作/2024 备份"),
    ("没有的词", "鳀鲲"),
];

/// 跑二十遍，报中间的和最慢的。
fn measure(name: &str, mut work: impl FnMut() -> Result<usize>) -> Result<()> {
    let mut times = Vec::new();
    let mut found = 0;
    for _ in 0..20 {
        let start = Instant::now();
        found = work()?;
        times.push(start.elapsed());
    }
    times.sort();
    println!("{name}：{found} 条，中位 {:.1?}，最慢 {:.1?}", times[times.len() / 2], times[times.len() - 1]);
    Ok(())
}

fn length(file: &Path) -> u64 {
    std::fs::metadata(file).map_or(0, |found| found.len())
}

fn mb(bytes: u64) -> f64 {
    bytes as f64 / 1_000_000.0
}

fn path(at: usize) -> String {
    format!("{}/{}/笔记{at}.md", ["工作", "读书", "生活", "项目"][at % 4], 2020 + at % 7)
}

fn document(at: usize, text: &str) -> Result<Document> {
    let analysis = markio_doc::analyze(text);
    Ok(Document {
        id: DocId::generate(),
        source: "本机".into(),
        path: RelPath::parse(&path(at))?,
        title: analysis.title.clone().unwrap_or_default(),
        hash: ContentHash::of(text.as_bytes()),
        modified_ms: i64::try_from(at).map_err(|_| Error::invalid("篇数太多"))?,
        visibility: if at.is_multiple_of(5) { Visibility::Public } else { Visibility::Internal },
        analysis,
    })
}

/// 常用词。排在越前面用得越多。
const WORDS: &str = "我们 可以 没有 一个 问题 时候 需要 使用 如果 因为 这样 已经 现在 进行 工作 时间 开始 文件 设置 \
    系统 服务 项目 方案 计划 数据 用户 内容 选择 打开 关闭 检查 修改 删除 保存 发布 讨论 确认 安排 重要 简单 稳定 \
    同步 备份 服务器 文件夹 硬盘 网络 端口 证书 容器 镜像 日志 数据库 索引 搜索 链接 标题 段落 编辑器 快捷键 主题 \
    会议 需求 进度 客户 合同 报价 预算 版本 测试 上线 回滚 监控 告警 权限 账号 登录 界面 按钮 手机 电脑 平板 手写笔 \
    茶叶 绿茶 红茶 乌龙茶 普洱 水温 冲泡 茶具 紫砂壶 盖碗 味道 香气 产地 采摘 发酵 陆羽 唐代 宋代 历史 文献 研究 \
    旅行 机票 酒店 菜谱 食材 牛肉 番茄 鸡蛋 孩子 学校 老师 医院 医生 天气 下雨 周末 早上 晚上 公园 地铁 开车 \
    阅读 笔记 作者 章节 观点 原文 翻译 引用 总结 复习 考试 练习 音乐 电影 照片 视频 声音 颜色 设计 图标 排版";
const LETTERS: &str = "天地人山水火木金土石风云雨雪春夏秋冬东西南北前后左右上下大小多少高低长短远近新旧快慢轻重红黄蓝绿黑白\
    心手足头目口耳鼻身体国家城市乡村道路桥梁房屋门窗桌椅书画诗词文字语言思想感情意志力量光明黑暗温暖寒冷甜苦\
    花草树木鸟兽虫鱼牛马羊鸡犬江河湖海田园林泉星月日夜朝暮年岁时分古今中外始终进退出入开合生死成败得失安危\
    学问知识技术科研理论实验观察记录分析判断推理证明计算测量制造修理运输贸易经济政治法律军事教育艺术宗教哲学";
const PARTICLES: &[&str] = &["的", "的", "的", "了", "在", "是", "和", "也", "都", "就", "把", "对", "从", "到", "很"];
const ENGLISH: &[&str] = &["Docker", "NAS", "iPhone", "Markdown", "API", "SQLite", "WebDAV", "Linux", "v2", "2026"];

/// 照着固定的种子写文章，每次跑出来都一样。
struct Author {
    seed: u64,
    words: Vec<String>,
}

impl Author {
    fn new(seed: u64) -> Self {
        let mut author = Self { seed, words: WORDS.split_whitespace().map(str::to_owned).collect() };
        let letters: Vec<char> = LETTERS.chars().filter(|c| !c.is_whitespace()).collect();
        while author.words.len() < 20_000 {
            let length = [2, 2, 2, 2, 3, 3, 4][author.below(7)];
            let word = (0..length).map(|_| letters[author.below(letters.len())]).collect();
            author.words.push(word);
        }
        author
    }

    fn next(&mut self) -> u64 {
        self.seed = self.seed.wrapping_add(0x9E37_79B9_7F4A_7C15);
        let mut mixed = self.seed;
        mixed = (mixed ^ (mixed >> 30)).wrapping_mul(0xBF58_476D_1CE4_E5B9);
        mixed = (mixed ^ (mixed >> 27)).wrapping_mul(0x94D0_49BB_1331_11EB);
        mixed ^ (mixed >> 31)
    }

    fn below(&mut self, end: usize) -> usize {
        usize::try_from(self.next() % end as u64).unwrap_or(0)
    }

    /// 排第 n 的词，用到的机会大约是第一名的 n 分之一。
    fn word(&mut self) -> &str {
        let even = (self.next() >> 11) as f64 / (1u64 << 53) as f64;
        let rank = ((self.words.len() as f64 + 5.0) / 5.0).powf(even) * 5.0 - 5.0;
        &self.words[(rank as usize).min(self.words.len() - 1)]
    }

    fn sentence(&mut self) -> String {
        let mut text = String::new();
        for _ in 0..3 + self.below(5) {
            match self.below(12) {
                0 => text.push_str(ENGLISH[self.below(ENGLISH.len())]),
                1..4 => text.push_str(PARTICLES[self.below(PARTICLES.len())]),
                _ => text.push_str(self.word()),
            }
            if self.below(6) == 0 {
                text.push('，');
            }
        }
        text.push('。');
        text
    }

    fn paragraph(&mut self, sentences: usize) -> String {
        (0..sentences).map(|_| self.sentence()).collect()
    }

    fn title(&mut self) -> String {
        self.word().to_owned() + self.word()
    }

    fn article(&mut self, at: usize, count: usize, size: usize) -> String {
        let mut text = format!(
            "---\ntags: [{}, 读书/{}]\n---\n\n# {} {at}\n\n",
            self.title(),
            self.word().to_owned(),
            self.title()
        );
        while text.len() < size {
            // 十个里有一个还没写。
            let link = self.below(count + count / 10);
            let parts =
                [self.paragraph(3), self.title(), self.paragraph(2), self.sentence(), self.sentence(), self.sentence()];
            let [opening, heading, body, first, second, todo] = parts;
            let tag = self.word();
            text += &format!(
                "{opening}\n\n## {heading}\n\n{body}见 [[笔记{link}]] 和 #{tag}。\n\n- {first}\n- {second}\n- [ ] {todo}\n\n"
            );
        }
        text
    }
}
