using Markio.Design;
using Markio.Text;

namespace Markio;

/// <summary>能做的事，一件一个。</summary>
public enum Does
{
    NewDoc, Today, FromTemplate, FromClipboard, QuickNote, ImportNotes, ClipWeb, NewFolder, OpenFile, OpenFolder,
    Save, SaveAs, Export, ExportPdf, ExportDocx, ExportEpub, PublishPreview, ServerPublishNote, GraphNear, SendMail, DocStats, CopyRich, CopyHtml, CopyPlain, CopyWeChat, HandOff, History, Print, RenameDoc, Retitle,
    Undo, Redo, PastePlain, CjkSpacing, Find, Replace, FindNext, FindBefore, PickHits,
    Quick, Commands, GoLine, GoSection, Back, Ahead,
    NewWindow, Apart, CloseTab, ReopenTab, CloseRest, CloseAll, NextUsed, LastUsed, LeftTab, RightTab, Tab,
    Shelf, Calendar, PinTodoWindow, LibraryStats, Feeds, ExportSite, ServerPublishBook, ServerQuestions, GraphFull, Files, FindAll, ReplaceAll, Tags, Todos, Bin, Settings,
    Side, Outline, Focus, Wrap, Blanks, ZoomIn, ZoomOut, ZoomBack,
    Source, Both, Page,
    NextSame, AllSame, CaretAbove, CaretBelow, SplitCarets, Tool, DropMarked, KeepMarked,
    Fold, FoldAll, UnfoldAll, Bookmark, NextBookmark, LastBookmark, ForgetBookmarks,
    Format, Underline, QueryBuilder, Picture, Ink,
    Chat, Task,
}

/// <summary>要有什么才做得了。用不上的在菜单里是灰的，在快速打开里不出现。</summary>
public enum Need
{
    Nothing,

    /// <summary>有标签开着；正看着一个标签；有刚关掉的；后面、前面有看过的。</summary>
    Tabs, Tab, Closed, Back, Ahead,

    /// <summary>开着一篇能写字的；还能改；是 Markdown，还能改；有这种看法。</summary>
    Editor, Writing, Page, Mode,

    /// <summary>看得到源码；看得到，还能改；带着书签。</summary>
    Coding, Lines, Marked,

    /// <summary>找到了几处，变得成几个光标。</summary>
    Hits,

    /// <summary>有面板；选好了模型，正开着一篇。</summary>
    Chat, Model,
}

/// <summary>键盘要停在哪里，这个快捷键才算数。停在搜索框里的时候，正文的键不归它管。</summary>
public enum Reaches { Anywhere, Text, Code }

/// <summary>能做的一件事。菜单、快速打开、快捷键用的是同一份，名字和键只写这一处。</summary>
public sealed record Act(string Name, Does Does, Need Need = Need.Nothing, Reaches Reaches = Reaches.Anywhere)
{
    public Chord? Key { get; init; }

    /// <summary>别的软件里的老习惯，也认，菜单上不写。</summary>
    public Chord? Also { get; init; }

    public LineTool? Tool { get; init; }
    public TextKey? Format { get; init; }

    /// <summary>让模型做的一件。</summary>
    public Chat.ChatTask? Job { get; init; }
    public Glyph? Glyph { get; init; }

    /// <summary>在行首打 <c>/</c> 时，拼音、英文怎么找得到它。</summary>
    public string Aliases { get; init; } = "";

    public bool IsLike(string words) => words.Length == 0 || Name.Contains(words, StringComparison.OrdinalIgnoreCase) || Aliases.Split(' ').Any(it => it.StartsWith(words, StringComparison.OrdinalIgnoreCase));

    /// <summary>说的正好就是它。</summary>
    public bool IsExactly(string words) => Name == words || Aliases.Split(' ').Contains(words, StringComparer.OrdinalIgnoreCase);

    /// <summary>第几个标签。</summary>
    public int At { get; init; }

    public string? Label => Key?.Label;

    /// <summary>带在提示后面的写法：<c>加粗（Ctrl+B）</c>。</summary>
    public string Tip => Label is { } label ? $"{Name}（{label}）" : Name;
}

/// <summary>全部能做的事。</summary>
public static class Acts
{
    private static Act Of(string name, Does does, string? key = null, Need need = Need.Nothing, Reaches reaches = Reaches.Anywhere, string? also = null, Glyph? glyph = null) =>
        new(name, does, need, reaches) { Key = key is null ? null : Chord.Parse(key), Also = also is null ? null : Chord.Parse(also), Glyph = glyph };

    private static Act Code(string name, Does does, string? key = null, Need need = Need.Coding) => Of(name, does, key, need, Reaches.Code);

    /// <summary>带快捷键的只管光标在的行，键盘得在源码里；别的在哪种看法里都能用。</summary>
    private static Act Line(string name, LineTool tool, string? key = null) =>
        (key is null ? Of(name, Does.Tool, null, Need.Writing) : Code(name, Does.Tool, key, Need.Lines)) with { Tool = tool };

    private static Act Shape(string name, Glyph glyph, TextKey format, string? key = null, string aliases = "") => Of(name, Does.Format, key, Need.Page, Reaches.Text, glyph: glyph) with { Format = format, Aliases = aliases };

    public static readonly IReadOnlyList<Act> Make =
    [
        Of("新建文档", Does.NewDoc, "Ctrl+N", glyph: Glyph.Add), Of("今日笔记", Does.Today, "Ctrl+Shift+D", glyph: Glyph.Today),
        Of("从模板新建…", Does.FromTemplate, glyph: Glyph.Doc), Of("从剪贴板新建", Does.FromClipboard, "Ctrl+Shift+B", glyph: Glyph.Copy),
        Of("随手记", Does.QuickNote, "Ctrl+Shift+U", glyph: Glyph.Flash),
        Of("剪藏网页…", Does.ClipWeb, glyph: Glyph.Globe), Of("导入别的笔记…", Does.ImportNotes, glyph: Glyph.PutDown),
        Of("新建文件夹", Does.NewFolder, glyph: Glyph.Folder),
        Of("打开文件…", Does.OpenFile, "Ctrl+O"), Of("打开文件夹…", Does.OpenFolder, "Ctrl+Shift+O"),
    ];

    public static readonly IReadOnlyList<Act> Doc =
    [
        Of("存", Does.Save, "Ctrl+S", Need.Editor), Of("另存为…", Does.SaveAs, "Ctrl+Shift+S", Need.Editor),
        Of("公开到网站…", Does.ServerPublishNote, need: Need.Editor, glyph: Glyph.Globe),
        Of("发布预览…", Does.PublishPreview, need: Need.Editor, glyph: Glyph.Share),
        Of("导出网页…", Does.Export, "Ctrl+E", Need.Editor, glyph: Glyph.Share),
        Of("直接导出 PDF…", Does.ExportPdf, need: Need.Editor, glyph: Glyph.Print),
        Of("导出 Word（.docx）…", Does.ExportDocx, need: Need.Editor, glyph: Glyph.Doc),
        Of("导出电子书（.epub）…", Does.ExportEpub, need: Need.Editor, glyph: Glyph.Shelf),
        Of("打印或存成 PDF", Does.Print, need: Need.Editor, glyph: Glyph.Print),
        Of("这一篇附近的关系图…", Does.GraphNear, need: Need.Editor, glyph: Glyph.Diagram),
        Of("发邮件", Does.SendMail, need: Need.Editor, glyph: Glyph.Mail), Of("字数统计", Does.DocStats, need: Need.Editor, glyph: Glyph.Chart),
        Of("拷成带样式", Does.CopyRich, need: Need.Editor, glyph: Glyph.Copy), Of("拷成 HTML", Does.CopyHtml, need: Need.Editor, glyph: Glyph.Code),
        Of("拷成纯文字", Does.CopyPlain, need: Need.Editor, glyph: Glyph.Lines), Of("拷成微信公众号", Does.CopyWeChat, need: Need.Editor, glyph: Glyph.Share),
        Of("带走一份…", Does.HandOff, need: Need.Tab, glyph: Glyph.Share), Of("以前的版本", Does.History, "Ctrl+Shift+Y", Need.Editor, glyph: Glyph.History),
        Of("改名", Does.RenameDoc, need: Need.Writing, glyph: Glyph.Edit), Of("改这一节的标题…", Does.Retitle, need: Need.Page, glyph: Glyph.Heading),
    ];

    public static readonly IReadOnlyList<Act> Edit =
    [
        Of("撤销", Does.Undo, "Ctrl+Z", Need.Writing, Reaches.Text, glyph: Glyph.Undo), Of("重做", Does.Redo, "Ctrl+Y", Need.Writing, Reaches.Text, glyph: Glyph.Redo, also: "Ctrl+Shift+Z"),
        Of("只贴纯文字", Does.PastePlain, "Ctrl+Shift+V", Need.Writing, Reaches.Text), Of("中英文之间加空格", Does.CjkSpacing, need: Need.Writing, glyph: Glyph.Lines),
        Of("在这一篇里查找", Does.Find, "Ctrl+F", Need.Editor, glyph: Glyph.Search), Of("在这一篇里替换", Does.Replace, "Ctrl+H", Need.Writing),
        Of("下一处", Does.FindNext, "F3", Need.Editor), Of("上一处", Does.FindBefore, "Shift+F3", Need.Editor), Of("找到的都选上", Does.PickHits, need: Need.Hits),
    ];

    public static readonly IReadOnlyList<Act> Go =
    [
        Of("快速打开", Does.Quick, "Ctrl+K", also: "Ctrl+P"), Of("命令", Does.Commands, "Ctrl+Shift+P"), Of("跳到第几行", Does.GoLine, "Ctrl+G", Need.Editor), Of("跳到哪一节", Does.GoSection, need: Need.Editor),
        Of("后退", Does.Back, "Alt+Left", Need.Back), Of("前进", Does.Ahead, "Alt+Right", Need.Ahead),
    ];

    public static readonly IReadOnlyList<Act> Tabs =
    [
        Of("新窗口", Does.NewWindow, "Ctrl+Shift+N", glyph: Glyph.Window), Of("在新窗口打开", Does.Apart, need: Need.Tab, glyph: Glyph.Window),
        Of("关掉标签", Does.CloseTab, "Ctrl+W", also: "Ctrl+F4", glyph: Glyph.Close), Of("恢复关掉的标签", Does.ReopenTab, "Ctrl+Shift+T", Need.Closed),
        Of("关掉别的标签", Does.CloseRest, need: Need.Tab), Of("全部关掉", Does.CloseAll, need: Need.Tabs),
        Of("上一个用过的标签", Does.NextUsed, "Ctrl+Tab", Need.Tabs), Of("倒着换标签", Does.LastUsed, "Ctrl+Shift+Tab", Need.Tabs),
        Of("左边的标签", Does.LeftTab, "Ctrl+Shift+[", Need.Tabs, also: "Ctrl+PageUp"), Of("右边的标签", Does.RightTab, "Ctrl+Shift+]", Need.Tabs, also: "Ctrl+PageDown"),
    ];

    /// <summary>按第几个换标签，不进快速打开的名单。</summary>
    public static readonly IReadOnlyList<Act> Numbers = [.. Enumerable.Range(1, 9).Select(at => Of(at == 9 ? "最后一个标签" : $"第 {at} 个标签", Does.Tab, $"Alt+{at}", Need.Tabs) with { At = at })];

    public static readonly IReadOnlyList<Act> Places =
    [
        Of("书架", Does.Shelf, glyph: Glyph.Shelf), Of("日记月历", Does.Calendar, glyph: Glyph.Today),
        Of("钉在角上的待办", Does.PinTodoWindow, glyph: Glyph.Pin), Of("资料库统计", Does.LibraryStats, glyph: Glyph.Chart),
        Of("订阅", Does.Feeds, glyph: Glyph.Bell), Of("全库关系图…", Does.GraphFull, glyph: Glyph.Diagram),
        Of("导出静态网站…", Does.ExportSite, glyph: Glyph.Globe),
        Of("网站文集公开…", Does.ServerPublishBook, glyph: Glyph.Globe), Of("访客问题…", Does.ServerQuestions, glyph: Glyph.Chat),
        Of("文件树", Does.Files, "Ctrl+Shift+E", glyph: Glyph.Folder), Of("在全部文件里查找", Does.FindAll, "Ctrl+Shift+F", glyph: Glyph.Search), Of("在全部文件里替换", Does.ReplaceAll),
        Of("全部标签", Does.Tags, glyph: Glyph.Tag), Of("全部待办", Does.Todos, glyph: Glyph.Todo), Of("回收站", Does.Bin, glyph: Glyph.Bin), Of("设置", Does.Settings, "Ctrl+,", glyph: Glyph.Settings),
    ];

    public static readonly IReadOnlyList<Act> Show =
    [
        Of("侧栏", Does.Side, "Ctrl+Shift+L", also: "Ctrl+\\"), Of("大纲和链接", Does.Outline, "Ctrl+Shift+R", Need.Editor, glyph: Glyph.Outline), Of("专注", Does.Focus, "Ctrl+.", Need.Editor),
        Of("自动换行", Does.Wrap, "Alt+Z"), Of("空格和制表符", Does.Blanks), Of("放大", Does.ZoomIn, "Ctrl+="), Of("缩小", Does.ZoomOut, "Ctrl+-"), Of("原来大小", Does.ZoomBack, "Ctrl+0"),
    ];

    /// <summary>面板，和让模型在这一篇里做的几件。名字、找得到的写法都照几端共用的那一份。</summary>
    public static readonly Act Chat = Of("问一问", Does.Chat, "Ctrl+J", Need.Chat, glyph: Glyph.Chat);

    public static readonly IReadOnlyList<Act> Jobs = [.. Markio.Chat.Shared.Tasks.Select(job => Of(job.NeedsWords ? job.Name + "…" : job.Name, Does.Task, need: Need.Model, glyph: Glyph.Chat) with { Job = job, Aliases = job.Keys })];

    public static readonly IReadOnlyList<Act> Views = [Of("源码", Does.Source, "Ctrl+1", Need.Editor, glyph: Glyph.Code), Of("对照", Does.Both, "Ctrl+2", Need.Mode), Of("排版", Does.Page, "Ctrl+3", Need.Mode)];

    public static readonly IReadOnlyList<Act> Carets =
    [
        Code("下一处一样的也选上", Does.NextSame, "Ctrl+D"), Code("一样的全选上", Does.AllSame, "Ctrl+Shift+G"), Code("上一行也加一个光标", Does.CaretAbove, "Alt+Shift+Up"),
        Code("下一行也加一个光标", Does.CaretBelow, "Alt+Shift+Down"), Code("选中的每行一个光标", Does.SplitCarets, "Alt+Shift+I"),
    ];

    public static readonly IReadOnlyList<Act> Moves =
    [
        Line("上移", LineTool.MoveUp, "Alt+Up"), Line("下移", LineTool.MoveDown, "Alt+Down"), Line("再来一行", LineTool.Duplicate, "Alt+Shift+D"), Line("删掉这一行", LineTool.Delete, "Ctrl+Shift+K"),
        Line("接成一行", LineTool.Join, "Alt+J"), Line("加上或去掉注释", LineTool.Comment, "Ctrl+/"),
    ];

    public static readonly IReadOnlyList<Act> Sorts =
    [
        Line("从小到大排", LineTool.Sort), Line("从大到小排", LineTool.SortDown), Line("按数字从小到大排", LineTool.SortNumber), Line("按数字从大到小排", LineTool.SortNumberDown),
        Line("短的在前", LineTool.SortLength), Line("长的在前", LineTool.SortLengthDown), Line("倒过来", LineTool.Reverse),
    ];

    public static readonly IReadOnlyList<Act> Tidies =
    [
        Line("去掉重复的行", LineTool.Unique), Line("去掉空行", LineTool.DropBlank), Line("去掉行尾的空格", LineTool.Trim), Line("制表符换成空格", LineTool.TabsToSpaces), Line("空格换成制表符", LineTool.SpacesToTabs),
    ];

    public static readonly IReadOnlyList<Act> Cases = [Line("改成大写", LineTool.Upper), Line("改成小写", LineTool.Lower), Line("每个词头大写", LineTool.Title)];

    public static readonly IReadOnlyList<Act> Folds = [Code("折起或打开这一节", Does.Fold, "Alt+["), Of("全部折起", Does.FoldAll, need: Need.Coding), Of("全部打开", Does.UnfoldAll, need: Need.Coding)];

    public static readonly IReadOnlyList<Act> Marks =
    [
        Code("加上或去掉书签", Does.Bookmark, "Ctrl+F2"), Code("下一个书签", Does.NextBookmark, "F2", Need.Marked), Code("上一个书签", Does.LastBookmark, "Shift+F2", Need.Marked),
        Of("删掉带书签的行", Does.DropMarked, need: Need.Marked), Of("只留带书签的行", Does.KeepMarked, need: Need.Marked), Of("去掉全部书签", Does.ForgetBookmarks, need: Need.Marked),
    ];

    // 排版

    public static readonly IReadOnlyList<Act> Headings =
    [
        Shape("正文", Glyph.Menu, TextKey.Body, "Alt+Shift+0"),
        Shape("大标题", Glyph.Heading, TextKey.Heading(1), "Alt+Shift+1", "dabiaoti dbt h1 title"),
        Shape("标题", Glyph.Heading, TextKey.Heading(2), "Alt+Shift+2", "biaoti bt h2 heading"),
        Shape("小标题", Glyph.Heading, TextKey.Heading(3), "Alt+Shift+3", "xiaobiaoti xbt h3"),
        Shape("四级标题", Glyph.Heading, TextKey.Heading(4), "Alt+Shift+4", "sijibiaoti h4"),
        Shape("五级标题", Glyph.Heading, TextKey.Heading(5), "Alt+Shift+5", "wujibiaoti h5"),
        Shape("六级标题", Glyph.Heading, TextKey.Heading(6), "Alt+Shift+6", "liujibiaoti h6"),
    ];

    public static readonly IReadOnlyList<Act> Inks =
    [
        Shape("加粗", Glyph.Bold, TextKey.Strong, "Ctrl+B"), Shape("强调", Glyph.Italic, TextKey.Emphasis, "Ctrl+I"),
        Of("下划线", Does.Underline, "Ctrl+U", Need.Page, Reaches.Text, glyph: Glyph.Underline) with { Aliases = "xiahuaxian xhx u underline" },
        Shape("划重点", Glyph.Mark, TextKey.Highlight, "Ctrl+Shift+H"),
        Shape("删除线", Glyph.Strike, TextKey.Strike, "Ctrl+Shift+X"), Shape("代码", Glyph.Code, TextKey.Code, "Ctrl+`"), Shape("链接", Glyph.Link, TextKey.Link, "Ctrl+L"),
    ];

    public static readonly IReadOnlyList<Act> Blocks =
    [
        Shape("列表", Glyph.Bullets, TextKey.Dots, "Ctrl+Shift+8", "liebiao lb list ul"), Shape("编号", Glyph.Numbers, TextKey.Numbers, "Ctrl+Shift+7", "bianhao bh ol number"), Shape("待办", Glyph.Todo, TextKey.Tasks, "Ctrl+Shift+9", "daiban db todo task"), Shape("引用", Glyph.Quote, TextKey.Quote, "Ctrl+Shift+'", "yinyong yy quote"),
    ];

    /// <summary>另起一段放进去的，光标停在里面接着写。</summary>
    public static readonly IReadOnlyList<Act> Inserts =
    [
        Shape("表格", Glyph.Table, TextKey.Open("|  |  |\n| --- | --- |\n|  |  |", 2), null, "biaoge bg table"),
        Shape("代码块", Glyph.Braces, TextKey.Open("```\n\n```", 3), "Ctrl+Shift+C", "daimakuai dmk code"),
        Shape("公式", Glyph.Formula, TextKey.Open("$$\n\n$$", 3), "Ctrl+Shift+M", "gongshi gs math formula"),
        Shape("图表", Glyph.Diagram, TextKey.Open("```mermaid\nflowchart LR\n  A[开始] --> B[结束]\n```", 28), null, "tubiao tb mermaid chart diagram"),
        Shape("提示块", Glyph.Tip, TextKey.Open("> [!tip] \n> ", 12), null, "tishikuai tsk callout tip note"),
        Shape("分隔线", Glyph.Rule, TextKey.Insert("---"), "Ctrl+Shift+-", "fengexian fgx hr line divider"),
    ];

    /// <summary>不是一段文字，要另外去挑、去画的。</summary>
    public static readonly IReadOnlyList<Act> Extras =
    [
        Of("图片", Does.Picture, need: Need.Page, glyph: Glyph.Image) with { Aliases = "tupian tp image picture" },
        Of("手写", Does.Ink, need: Need.Page, glyph: Glyph.InkPen) with { Aliases = "shouxie sx ink draw" },
        Of("查询", Does.QueryBuilder, need: Need.Page, glyph: Glyph.Filter) with { Aliases = "chaxun cx query view" },
    ];

    /// <summary>行首打 <c>/</c> 时列出来的。</summary>
    public static readonly IReadOnlyList<Act> Commands = [.. Headings.Skip(1), .. Blocks, .. Extras, .. Inserts, .. Jobs];

    /// <summary>快速打开里打 <c>&gt;</c> 列的全部，照这个先后。</summary>
    public static readonly IReadOnlyList<Act> All =
    [
        .. Make, .. Doc, .. Edit, .. Go.Skip(2), .. Views, .. Show, .. Places, .. Tabs, .. Carets, .. Moves, .. Sorts, .. Tidies, .. Cases, .. Folds, .. Marks, .. Headings, .. Inks, .. Blocks, .. Extras, .. Inserts, Chat, .. Jobs,
    ];

    /// <summary>有快捷键的全部，键到事。</summary>
    private static readonly Dictionary<Chord, Act> keys = All.Concat(Go.Take(2)).Concat(Numbers).SelectMany(act => new[] { act.Key, act.Also }.OfType<Chord>().Select(key => (key, act))).ToDictionary(it => it.key, it => it.act);

    /// <summary>按的是哪一件。</summary>
    /// <param name="from">键盘停在哪里：正文的源码里、排好的那一面里，还是别处。</param>
    public static Act? Of(Chord key, Reaches from) => keys.TryGetValue(key, out var act) && act.Reaches <= from ? act : null;

    public static Act One(Does does) => All.Concat(Go).First(act => act.Does == does);

    /// <summary>现在做得了吗。</summary>
    public static bool Can(this Act act, AppModel model)
    {
        if (act.Does is Does.ServerPublishBook or Does.ServerQuestions && model.FirstServerPlace is null)
            return false;
        var editor = model.EditorOf(model.Doc);
        if (act.Does == Does.ServerPublishNote && (editor is null || editor.Card.IsLoose || model.ServerSiteOf(editor.Card.Place) is null))
            return false;
        return act.Need switch
        {
            Need.Nothing => true,
            Need.Tabs => model.Tabs.List.Count > 0,
            Need.Tab => model.Doc is not null,
            Need.Closed => model.Tabs.Closed.Count > 0,
            Need.Back => model.CanGoBack,
            Need.Ahead => model.CanGoAhead,
            Need.Chat => model.Assistant is not null,
            _ when editor is null => false,
            Need.Editor => true,
            Need.Writing => !editor.IsLocked,
            Need.Page => !editor.IsLocked && editor.Modes.Contains(ViewMode.Page),
            Need.Mode => editor.Modes.Contains(act.Does == Does.Both ? ViewMode.Both : ViewMode.Page),
            Need.Coding => editor.Mode != ViewMode.Page,
            Need.Lines => editor.Mode != ViewMode.Page && !editor.IsLocked,
            Need.Marked => editor.Mode != ViewMode.Page && editor.Bookmarks.Count > 0,
            Need.Model => model.Assistant?.Now is not null && editor.Card.IsDoc,
            Need.Hits => editor.Mode != ViewMode.Page && editor.Finding.Hits.Count > 0,
            _ => false,
        };
    }
}
