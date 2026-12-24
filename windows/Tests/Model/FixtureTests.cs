using Markio.Tests.Library;
using Markio.Tests.Text;
using Markio.Tests.Writing;
using Markio.Text;
using Markio.Writing;
using Xunit;

namespace Markio.Tests.Model;

/// <summary>
/// 拿一套编码、换行各不相同的样本，走真的打开、编辑、保存，再在外面逐个字节去比。
/// </summary>
/// <remarks>
/// <c>MARKIO_CASES</c> 是放样本的文件夹，里面有 <c>sample-U</c>、<c>sample-E</c>、<c>sample-R</c>、<c>sample-K</c>。没给就跳过。
/// </remarks>
public class FixtureTests : DesktopBench
{
    [AttributeUsage(AttributeTargets.Method)]
    private sealed class SampledAttribute : FactAttribute
    {
        public SampledAttribute() => Skip = Root is null ? "要设 MARKIO_CASES 才跑" : null;
    }

    private static string? Root => Environment.GetEnvironmentVariable("MARKIO_CASES");

    private static string At(string stage, string path) => Path.Combine(Root!, $"sample-{stage}", path);

    private AppModel Fresh() => new(Library(Scratch()), new Memory()) { IsDesk = true };

    /// <summary>照窗口里的样子打开一个从系统来的文件，两面都摆上，关掉时存好，再关上整个应用。</summary>
    private static async Task Work(AppModel model, string file, Func<Editor, CodePaper, Paper?, Task> change)
    {
        await model.Open(file);
        await Work(model, change);
    }

    private static async Task Work(AppModel model, Func<Editor, CodePaper, Paper?, Task> change)
    {
        await Handy.Until(() => Task.FromResult(model.Doc is not null), "打开");
        var id = model.Doc!.Value;
        var editor = await model.Edit(id, Skins.Page(), new EvenRuler()) ?? throw new InvalidOperationException("没打开");
        var code = new CodePaper(editor);
        editor.Attach(code);
        Paper? paper = null;
        if (editor.Modes.Contains(ViewMode.Page))
        {
            paper = new Paper(editor);
            editor.Attach(paper);
        }
        await change(editor, code, paper);
        Assert.Empty(await model.CloseTabs([id]));
        await model.Finished();
        Assert.Empty(model.Editors);
    }

    [Sampled]
    public void U_打开换着看翻来翻去什么都不改() => Loop.Run(async () =>
    {
        var (model, told) = (Fresh(), new List<string>());
        model.Troubled += told.Add;
        var opened = 0;
        foreach (var file in Directory.GetFiles(At("U", "散件")).Append(At("U", "库/项目/周报.md")).Order(StringComparer.Ordinal))
        {
            var before = told.Count;
            await model.Open(file);
            if (told.Count > before)
            {
                Assert.Null(model.Doc);
                continue;
            }
            opened++;
            await Work(model, async (editor, code, paper) =>
            {
                for (var turn = 0; turn < 10; turn++)
                {
                    foreach (var mode in editor.Modes)
                    {
                        editor.Turn(mode);
                        editor.Lead(mode != ViewMode.Page);
                        editor.Write(turn % 2 == 0);
                        editor.Act(new CaretAction.Move((CaretStep)(turn % 10)));
                        paper?.Choose(turn % (paper.Text.Length + 1));
                    }
                    editor.Finding.Open(isReplacing: false);
                    editor.Finding.Query = new Query("原稿");
                    await editor.Finding.Look(isMoving: true, 0);
                    editor.Finding.Close();
                }
                Assert.True(editor.IsSaved);
                await editor.Save();
            });
        }
        Assert.Equal(["“不可解码.txt”认不出是什么编码，硬打开会写坏", "“二进制.txt”不是文字文件"], told.Order(StringComparer.Ordinal));
        Assert.Equal(9, opened);
        await model.Quit();
    });

    [Sampled]
    public void E_第一行的原稿改成已校对() => Loop.Run(async () =>
    {
        var model = Fresh();
        var codings = new List<string>();
        foreach (var name in (string[])["UTF8", "BOM", "LE", "BE", "GB", "mixed"])
        {
            await Work(model, At("E", $"散件/{name}.txt"), async (editor, code, _) =>
            {
                codings.Add($"{name} {Coding.Name(editor.Coding.Encoding)} {Coding.Name(editor.Coding.Newline)}");
                var first = editor.Draft.Lines.Range(0);
                var at = editor.Draft.Words(first).IndexOf("原稿", StringComparison.Ordinal);
                // 像人那样：选中，用输入法打上去，中间撤销重做一回。
                code.Choose(new Span(at, at + 2));
                editor.IsComposing = true;
                editor.Wrote(new Span(at, at + 2), "yi jiao dui");
                editor.Wrote(new Span(at, at + 11), "已校对");
                editor.IsComposing = false;
                editor.Undo();
                editor.RedoStep();
                Assert.Equal("第一行已校对", editor.Draft.Words(editor.Draft.Lines.Range(0)).TrimEnd('\r', '\n'));
                Assert.True(await editor.Save());
            });
        }
        Assert.Equal(["UTF8 UTF-8 LF", "BOM UTF-8 带 BOM CRLF", "LE UTF-16 LE CRLF", "BE UTF-16 BE LF", "GB GB18030 CRLF", "mixed UTF-8 混着"], codings);
        await model.Quit();
    });

    /// <summary>取消、执行、撤销、重做，每一步都存下去，<c>MARKIO_STAGE</c> 是停在哪一步。</summary>
    [Sampled]
    public void R_正则换编号() => Loop.Run(async () =>
    {
        var (model, stage) = (Fresh(), Environment.GetEnvironmentVariable("MARKIO_STAGE") ?? "redo");
        await Work(model, At("R", "散件/批次.txt"), async (editor, _, _) =>
        {
            var finding = editor.Finding;
            finding.Open(isReplacing: true);
            (finding.Query, finding.Filler) = (new Query("ID-([0-9]{3})(?![0-9])", IsRegex: true, IsCaseSensitive: true), "NO-$1");
            await finding.Look(isMoving: true, 0);
            Assert.Equal("1 / 2", finding.Summary);
            if (stage == "cancel")
            {
                finding.Close();
                Assert.True(editor.IsSaved);
                return;
            }
            Assert.Equal(2, await finding.ReplaceAll());
            Assert.True(await editor.Save());
            if (stage == "replace") return;
            // 一次就全回去。
            editor.Undo();
            Assert.False(editor.Draft.CanUndo);
            Assert.True(await editor.Save());
            if (stage == "undo") return;
            editor.RedoStep();
            Assert.True(await editor.Save());
        });
        await model.Quit();
    });

    [Sampled]
    public void K_找到决定_改名_回来_勾掉_扔了还原() => Loop.Run(async () =>
    {
        var folder = At("K", "库");
        var archive = File.ReadAllBytes(Path.Combine(folder, "归档/周报.md"));
        var hidden = new[] { ".隐藏/周报.md", "node_modules/示例.md", "项目/只读样本.md" }.ToDictionary(path => path, path => File.ReadAllBytes(Path.Combine(folder, path)));
        var model = Fresh();
        await model.Refresh();
        var place = (await model.Library.AddFolder(folder)).Id;
        await model.Library.Refresh(place);
        await model.Refresh();
        await model.ShowTrees();

        // 搜得到的只有项目里的那一篇；藏着的、依赖里的、账号块里的都没有。
        foreach (var words in (string[])["松针航线", "春季复盘"]) Assert.Equal(["项目/周报.md"], (await model.Library.Search(words)).Select(found => found.Card.Path));
        foreach (var words in (string[])["FICTIONALHIDDEN7391", "虚构示例"]) Assert.Empty(await model.Library.Search(words));
        Assert.Equal(["项目/周报.md"], await Literal("松针航线"));
        Assert.Empty(await Literal("FICTIONALHIDDEN7391"));

        // 首页上的两处链接都指到“决定”那一节。
        var home = model.Docs.Single(card => card.Path == "首页.md").Id;
        var report = model.Docs.Single(card => card.Path == "项目/周报.md").Id;
        await Follow("## 决定");

        // 改名，两处链接跟着，回来看反向链接。
        model.StartRenaming(new Where(place, "项目/周报.md"));
        Assert.True(await model.Named("十二月周报"));
        Assert.Equal("# 首页\n\n[[项目/十二月周报#决定]]\n\n[行动](项目/十二月周报.md#决定)\n\n- [ ] 整理书单 #工作/本周\n", File.ReadAllText(Path.Combine(folder, "首页.md")));
        await Follow("## 决定");
        Assert.Equal(2, (await model.Library.Backlinks(report)).Count(found => found.Card.Id == home));
        Assert.Empty(await model.Library.Backlinks(model.Docs.Single(card => card.Path == "归档/周报.md").Id));

        // 待办只改方括号里那一个字。
        var before = File.ReadAllBytes(Path.Combine(folder, "首页.md"));
        await model.Complete(Assert.Single(await model.Library.Todos()));
        var after = File.ReadAllBytes(Path.Combine(folder, "首页.md"));
        Assert.Equal((byte)'x', Assert.Single(before.Zip(after), it => it.First != it.Second).Second);
        Assert.Equal(before.Length, after.Length);
        Assert.Empty(await model.Library.Todos());

        // 扔了再还原，还是那一篇。
        var words_ = File.ReadAllBytes(Path.Combine(folder, "项目/十二月周报.md"));
        Assert.Equal(0, await model.Trash([new Where(place, "项目/十二月周报.md")]));
        Assert.False(File.Exists(Path.Combine(folder, "项目/十二月周报.md")));
        await model.Library.Restore(Assert.Single(await model.Library.Binned()));
        await model.Refresh();
        Assert.Equal(words_, File.ReadAllBytes(Path.Combine(folder, "项目/十二月周报.md")));
        Assert.Equal(report, model.Docs.Single(card => card.Path == "项目/十二月周报.md").Id);
        await Follow("## 决定");
        Assert.Equal(archive, File.ReadAllBytes(Path.Combine(folder, "归档/周报.md")));
        foreach (var (path, data) in hidden) Assert.Equal(data, File.ReadAllBytes(Path.Combine(folder, path)));
        await model.Quit();

        async Task<List<string>> Literal(string words)
        {
            var paths = new List<string>();
            await foreach (var one in model.Library.Grep(new Query(words))) paths.Add(one.Path);
            return paths;
        }

        async Task Follow(string line)
        {
            var links = Analysis.Analyze((await model.Library.Open(home, isQuiet: true)).Text).Links.ToArray();
            Assert.Equal(2, links.Length);
            foreach (var link in links)
            {
                Assert.Equal(report, Assert.Single(await model.Library.Follow(link.Target, home)).Id);
                model.Show(report, link.Anchor);
                await Work(model, (editor, code, paper) =>
                {
                    editor.Arrive();
                    var at = editor.Mode == ViewMode.Page ? paper!.Selection.Start : code.Carets.Ranges[0].Start;
                    Assert.Equal(line, editor.Draft.Words(editor.Draft.Lines.Range(editor.Draft.Lines.LineAt(at))).TrimEnd('\n'));
                    return Task.CompletedTask;
                });
            }
        }
    });
}
