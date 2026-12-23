using Markio.Tests.Library;
using Markio.Text;
using Markio.Writing;
using Xunit;
using Bullet = Markio.Writing.Bullet;

namespace Markio.Tests.Writing;

/// <summary>在假的文本框里打字。</summary>
public class EditorTests : DesktopBench
{
    [Fact]
    public void 打着打着就成了标题() => Writing("", open =>
    {
        open.Paper.Type("## 标题");
        Assert.Equal(new PaintKind.Heading(2), open.Paper.Look(0).Kind);
        Assert.Empty(open.Paper.Hidden());
        open.Paper.Type("\n正文");
        Assert.Equal("## 标题\n\n正文", open.Paper.Text);
        Assert.IsType<PaintKind.Body>(open.Paper.Look(open.Paper.Text.Length).Kind);
        // 光标走开，井号就收起来。
        Assert.Contains("## ", open.Paper.Hidden());
    });

    [Fact]
    public void 列表接着往下写也能停() => Writing("- [ ] 一", open =>
    {
        open.Paper.Choose(7);
        open.Paper.Type("\n二\n");
        Assert.Equal("- [ ] 一\n- [ ] 二\n- [ ] ", open.Paper.Text);
        open.Paper.Type("\n");
        Assert.Equal("- [ ] 一\n- [ ] 二", open.Paper.Text.TrimEnd('\n'));
        Assert.Null(open.Paper.Look(open.Paper.Text.Length).Bullet);
    });

    [Fact]
    public void 退格先去掉圆点() => Writing("- 一", open =>
    {
        open.Paper.Choose(2);
        open.Paper.Erase();
        Assert.Equal("一", open.Paper.Text);
    });

    [Fact]
    public void 打拼音的时候不乱动字() => Writing("**粗**。", open =>
    {
        open.Paper.Choose(6);
        foreach (var part in (string[])["n", "ni", "nih", "niha", "nihao"])
        {
            open.Paper.Compose(part);
            Assert.Equal(open.Paper.Text, open.Editor.Draft.Text);
        }
        open.Paper.Commit("你好");
        Assert.Equal("**粗**。你好", open.Paper.Text);
        Assert.Equal(open.Paper.Text, open.Editor.Draft.Text);
        // 打拼音的过程不算，一步就回到打之前。
        open.Editor.Undo();
        Assert.Equal("**粗**。", open.Paper.Text);
        open.Editor.RedoStep();
        Assert.Equal("**粗**。你好", open.Paper.Text);
    });

    [Fact]
    public void 记号只在光标那里露出来() => Writing("一段**粗**字\n\n另一段", open =>
    {
        open.Paper.Choose(4);
        Assert.Empty(open.Paper.Hidden());
        open.Paper.Choose(open.Paper.Text.Length);
        Assert.Equal(["**", "**"], open.Paper.Hidden());
        // 不写了，哪里都收着。
        open.Paper.Choose(4);
        open.Editor.Write(false);
        Assert.Equal(["**", "**"], open.Paper.Hidden());
    });

    [Fact]
    public void 加粗选中的字() => Writing("先停写再恢复", open =>
    {
        open.Paper.Choose(1, 3);
        open.Editor.Press(TextKey.Strong);
        Assert.Equal("先**停写**再恢复", open.Paper.Text);
        Assert.Equal("停写", open.Paper.Text[open.Paper.Selection.Start..open.Paper.Selection.End]);
    });

    [Fact]
    public void 点方框不动光标() => Writing("# 清单\n\n- [ ] 一\n- [ ] 二", open =>
    {
        open.Paper.Choose(2);
        var place = open.Paper.Text.IndexOf("- [ ] 二", StringComparison.Ordinal);
        open.Editor.Check(place);
        Assert.Equal("# 清单\n\n- [ ] 一\n- [x] 二", open.Paper.Text);
        Assert.Equal(new Bullet.Task(true), open.Paper.Look(place).Bullet);
        Assert.Equal(Span.At(2), open.Paper.Selection);
        open.Editor.Undo();
        Assert.Equal(new Bullet.Task(false), open.Paper.Look(place).Bullet);
    });

    [Fact]
    public void 别处改了就合进来() => Writing("第一段。\n\n第二段。\n", async open =>
    {
        open.Paper.Choose(4);
        open.Paper.Type("我加的。");
        open.Desk.Folder.Put("第一段。\n\n第二段，别处改的。\n", "记.md");
        await open.Editor.Save();
        Assert.Equal("第一段。我加的。\n\n第二段，别处改的。\n", open.Paper.Text);
        Assert.Equal(open.Paper.Text, open.Disk);
        Assert.Equal(Span.At("第一段。我加的。".Length), open.Paper.Selection);
        Assert.Equal(["记.md"], await open.Desk.All());
    });

    [Fact]
    public void 合不到一起两份都留着() => Writing("第一段。\n", async open =>
    {
        open.Paper.Choose(3);
        open.Paper.Type("甲");
        open.Desk.Folder.Put("第一段乙。\n", "记.md");
        await open.Editor.Save();
        Assert.Equal("第一段甲。\n", open.Paper.Text);
        Assert.Equal("第一段甲。\n", open.Disk);
        var copy = Assert.Single(await open.Desk.Library.Docs(), it => it.Original is not null);
        Assert.Equal("第一段乙。\n", (await open.Desk.Library.Open(copy.Id)).Text);
    });

    [Fact]
    public void 正打着拼音不许换掉字() => Writing("第一段。\n\n第二段。\n", async open =>
    {
        open.Paper.Choose(4);
        open.Paper.Compose("wo");
        open.Desk.Folder.Put("第一段。\n\n别处改的。\n", "记.md");
        await open.Editor.Save();
        Assert.Equal("第一段。wo\n\n第二段。\n", open.Paper.Text);
        open.Paper.Commit("我");
        await open.Editor.Save();
        Assert.Equal("第一段。我\n\n别处改的。\n", open.Paper.Text);
        Assert.Equal(open.Paper.Text, open.Disk);
    });

    [Fact]
    public void 双链给出名字() => Writing("", async open =>
    {
        open.Paper.Type("看[[备");
        Assert.Equal("备", open.Editor.Linking);
        open.Editor.Link(await open.Desk.Card("数据库备份.md"));
        Assert.Equal("看[[数据库备份]]", open.Paper.Text);
        Assert.Equal(Span.At(open.Paper.Text.Length), open.Paper.Selection);
        Assert.Null(open.Editor.Linking);
        Assert.Single(open.Paper.Look(0).Leads);
    }, others: ("数据库备份.md", "# 备份"));

    [Fact]
    public void 刚打的才问要连哪一篇() => Writing("看[[备\n\n```\n码\n```\n", open =>
    {
        open.Paper.Choose(4);
        Assert.Null(open.Editor.Linking);
        open.Paper.Type("份");
        Assert.Equal("备份", open.Editor.Linking);
        open.Paper.Choose(4);
        Assert.Equal("备", open.Editor.Linking);
        open.Paper.Choose(1);
        Assert.Null(open.Editor.Linking);
        open.Paper.Choose(4);
        Assert.Null(open.Editor.Linking);
        open.Paper.Choose(open.Paper.Text.IndexOf('码') + 1);
        open.Paper.Type("[[");
        Assert.Null(open.Editor.Linking);
    });

    [Fact]
    public void 连着几个一样的字中间插一个() => Writing("啊啊啊", open =>
    {
        open.Paper.Choose(1);
        open.Paper.Type("啊");
        open.Editor.Undo();
        Assert.Equal(Span.At(1), open.Paper.Selection);
    });

    [Fact]
    public void 表情不会剩半个() => Writing("😀😁", open =>
    {
        open.Paper.Choose(0, 2);
        open.Paper.Put("😂");
        Assert.Equal("😂😁", open.Editor.Draft.Text);
        open.Editor.Undo();
        Assert.Equal("😀😁", open.Paper.Text);
        open.Paper.Choose(2, 4);
        open.Paper.Put("😀");
        Assert.Equal("😀😀", open.Editor.Draft.Text);
    });

    [Fact]
    public void 粘贴的回车都换成一种() => Writing("头尾", open =>
    {
        open.Paper.Choose(1);
        open.Editor.Insert("一\r\n二\r三");
        Assert.Equal("头一\n二\n三尾", open.Paper.Text);
        Assert.Equal(open.Paper.Text, open.Editor.Draft.Text);
        Assert.Equal(3, open.Paper.Sheet.Rows.Count);
    });

    /// <summary>只有头的 PNG，量大小够了。</summary>
    private static byte[] Png(byte width, byte height) => [0x89, .. "PNG\r\n"u8, 0x1A, 0x0A, 0, 0, 0, 13, .. "IHDR"u8, 0, 0, 0, width, 0, 0, 0, height, 8, 6, 0, 0, 0, 0, 0, 0, 0];

    [Fact]
    public void 图片取来以后照原来的大小排() => Writing("![说明](附件/图.png)\n\n后面\n", async open =>
    {
        open.Desk.Folder.Put(Png(120, 80), "附件/图.png");
        open.Editor.RefreshPictures();
        open.Paper.Choose(open.Paper.Text.Length);
        await Handy.Until(() => Task.FromResult(open.Paper.Look(0).Picture is { Width: 60, Height: 40 }), "图排好");
        Assert.True(open.Paper.Look(0).Above > 40);
        Assert.NotNull(open.Editor.Pictures.Find("附件/图.png"));
    });

    /// <summary>两份样子差在哪几项。</summary>
    private static string Odd(LineLook want, LineLook got) => string.Join('\n', typeof(LineLook).GetProperties().Where(it => !Equals(it.GetValue(want), it.GetValue(got)))
        .Select(it => $"{it.Name}：要 {it.GetValue(want)}，是 {it.GetValue(got)}"));

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    public void 随手乱改和从头排的一样(int seed)
    {
        const string wide = "一个很长很长放不下的格子还要更长一个很长很长放不下的格子还要更长";
        const string start = "# 标题\n\n一段**粗**字和`代码`。\n\n- [ ] 一\n- 二\n  1. 三\n\n> 引用\n> [!tip] 提示\n\n| 甲 | 乙 |\n| --- | --- |\n| 1 | 2 |\n| " + wide + " | 2 |\n\n```js\nlet a\n```\n";
        string[] bits = ["\n", "\n\n", "**", "`", "- ", "> ", "# ", "|", "字", "ab", " ", "```\n", "[[", "]]", "| 三 |\n", wide, $"| {wide} | 四 |\n"];
        Writing(start, open =>
        {
            var dice = new Random(seed);
            for (var turn = 0; turn < 600; turn++)
            {
                var text = open.Paper.Text;
                var from = dice.Next(text.Length + 1);
                open.Paper.Choose(from, dice.Next(3) == 0 ? Math.Min(text.Length, from + dice.Next(6)) : null);
                if (dice.Next(12) == 0) open.Editor.Undo();
                else if (dice.Next(8) == 0)
                {
                    // 整行地删。
                    var row = open.Paper.Sheet.Rows[dice.Next(open.Paper.Sheet.Rows.Count)];
                    open.Paper.Choose(row.Start, row.Start + row.Length);
                    open.Paper.Put("");
                }
                else open.Paper.Put(dice.Next(4) == 0 ? "" : bits[dice.Next(bits.Length)]);
                Assert.Equal(open.Paper.Text, open.Editor.Draft.Text);
                if (turn % 5 != 0) continue;
                var (now, page) = (open.Paper.Text, Skins.Page());
                var fresh = new Sheet();
                fresh.Renew(now);
                new Styler(page, new EvenRuler(), it => new Picture(it)).Lay(new Draft(now).Paint(0, open.Paper.Selection).Lines, fresh, now, open.Paper.Selection);
                Assert.Equal(fresh.Rows.Select(it => (it.Start, it.Length)), open.Paper.Sheet.Rows.Select(it => (it.Start, it.Length)));
                var odd = Enumerable.Range(0, fresh.Rows.Count).Where(it => fresh.Rows[it].Look != open.Paper.Sheet.Rows[it].Look)
                    .Select(it => $"第 {it} 行 {Odd(fresh.Rows[it].Look, open.Paper.Sheet.Rows[it].Look)}").ToList();
                if (odd.Count > 0) Assert.Fail($"第 {turn} 次，光标在 {open.Paper.Selection}：\n{now}\n{string.Join('\n', odd)}");
            }
        });
    }
}
