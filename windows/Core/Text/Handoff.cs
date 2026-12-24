using static Markio.Text.Ascii;

namespace Markio.Text;

/// <summary>带走几篇：抄出去的有哪些文件、各放在哪里、链接怎么写，离开这个资料库也看得到。</summary>
/// <remarks>只算，不碰磁盘。原来的一个字都不动，改的都是抄出去的那份。</remarks>
public sealed class Handoff
{
    public enum Why
    {
        /// <summary>找不到这个文件。</summary>
        Missing,
        /// <summary>网上的图片，不去下载。</summary>
        Network,
        /// <summary>指着一篇没有一起带走的。</summary>
        Doc,
        /// <summary>新的写法写进去就不成链接了，留着原样。</summary>
        Unwritable,
    }

    /// <summary>没带上的一处。</summary>
    /// <param name="Path">写在哪一篇里。</param>
    /// <param name="Link">原文怎么写的。</param>
    public sealed record Left(string Path, string Link, Why Why);

    /// <summary>要抄的一个文件。</summary>
    public sealed record Copy(string From, string To, bool IsDoc);

    /// <summary>要带的一篇。</summary>
    private sealed record Page(string Text, Analysis Found, HeadingIndex Headings);

    private readonly Dictionary<string, Page> pages = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> goals = new(StringComparer.Ordinal);
    private readonly List<Copy> copies = [];
    private readonly Catalog files;

    /// <param name="docs">选中的几篇。嵌在里面的文档总是一起带。</param>
    /// <param name="withLinked">它们链接到的也带上，只带一层。</param>
    /// <param name="read">给一篇的全文，读不到就是空的，当作没有。</param>
    public Handoff(IEnumerable<string> docs, bool withLinked, Catalog files, Func<string, string?> read)
    {
        this.files = files;
        var (order, assets) = (new List<string>(), new List<string>());
        var rest = new Stack<(string Path, bool IsChosen)>(docs.Reverse().Select(path => (path, true)));
        while (rest.TryPop(out var one))
        {
            var (path, isChosen) = one;
            if (pages.ContainsKey(path) || read(path) is not { } text) continue;
            var found = Analysis.Analyze(text);
            pages.Add(path, new Page(text, found, new HeadingIndex(found.Headings)));
            order.Add(path);
            var next = new List<(string, bool)>();
            foreach (var link in found.Links)
            {
                if (link.IsExternal || link.Target.Length == 0 || GoalOf(link, path) is not { } goal) continue;
                if (!Links.IsDoc(goal))
                {
                    if (!assets.Contains(goal)) assets.Add(goal);
                }
                else if (link.Kind == LinkKind.Embed || withLinked && isChosen)
                {
                    next.Add((goal, link.Kind == LinkKind.Embed && isChosen));
                }
            }
            foreach (var goal in Enumerable.Reverse(next)) rest.Push(goal);
        }
        Place(order, assets);
        Missed = [.. order.SelectMany(path => Rewrite(path, new HashSet<string>()).Left)];
        Secrets = pages.Values.Sum(page => Credentials(page).Count());
    }

    /// <summary>文档在前，照给出来的次序；然后是附件。</summary>
    public IReadOnlyList<Copy> Copies => copies;
    public IReadOnlyList<Left> Missed { get; }

    /// <summary>去掉了几块账号。</summary>
    public int Secrets { get; }

    /// <summary>抄出去的这一篇写成什么样。</summary>
    /// <param name="without">去掉不带的附件，指着它的留着原样。</param>
    public string TextOf(string path, IReadOnlySet<string>? without = null) => Rewrite(path, without ?? new HashSet<string>()).Text;

    private static IEnumerable<Block> Credentials(Page page) => page.Found.Blocks.Where(block => block.Kind == BlockKind.Credential);

    /// <summary>有几个同名的，带走眼前看到的那一个。</summary>
    private string? GoalOf(Link link, string path) => Links.Resolve(link.Target, path, files).FirstOrDefault();

    // 放在哪里

    /// <summary>选中的几篇共同的那一层往下照原样放，外面的附件放进一个文件夹。</summary>
    private void Place(List<string> docs, List<string> assets)
    {
        var (top, used) = (docs.Count > 0 ? Links.Folder(docs[0]) : "", new HashSet<string>(Fold.Comparer.It));
        foreach (var path in docs) while (top.Length > 0 && !Words.Starts(path, top + "/")) top = Links.Folder(top);
        foreach (var path in docs) Put(path, Inside(path)!, isDoc: true);
        // 照原样放得下的先放，外面来的再去找空名字。
        foreach (var path in assets) if (Inside(path) is { } goal) Put(path, goal, isDoc: false);
        foreach (var path in assets) if (Inside(path) is null) Put(path, "附件/" + Links.Name(path), isDoc: false);

        string? Inside(string path) => top.Length == 0 ? path : Words.Starts(path, top + "/") ? path[(top.Length + 1)..] : null;

        void Put(string path, string goal, bool isDoc)
        {
            var (folder, name) = (Links.Folder(goal), Links.Name(goal));
            var dot = Words.FindLast(name, '.') is >= 0 and var found ? found : name.Length;
            var now = goal;
            for (var serial = 2; !used.Add(Links.Key(now)); serial++)
            {
                var next = $"{name[..dot]} {serial}{name[dot..]}";
                now = folder.Length == 0 ? next : $"{folder}/{next}";
            }
            goals[path] = now;
            copies.Add(new Copy(path, now, isDoc));
        }
    }

    // 链接怎么写

    private (string Text, List<Left> Left) Rewrite(string path, IReadOnlySet<string> without)
    {
        var (page, here) = (pages[path], goals[path]);
        var (text, links) = (page.Text, page.Found.Links);
        // 第几个链接改成指向哪里。
        var (left, wanted) = (new List<Left>(), new SortedDictionary<int, string>());
        for (var at = 0; at < links.Count; at++)
        {
            var link = links[at];
            if (link.IsExternal)
            {
                if (link.Kind is LinkKind.Image or LinkKind.Embed) Leave(link, Why.Network);
            }
            else if (link.Target.Length == 0)
            {
                if (link.Kind is LinkKind.Wiki or LinkKind.Embed) wanted[at] = path;
            }
            else if (GoalOf(link, path) is not { } goal) Leave(link, Why.Missing);
            else if (!goals.ContainsKey(goal)) Leave(link, Links.IsDoc(goal) ? Why.Doc : Why.Missing);
            else if (!without.Contains(goal)) wanted[at] = goal;
        }
        var cuts = AccountBlocks.Cuts(page.Found, text);
        var all = wanted.Keys.ToHashSet();
        foreach (var isCareful in (bool[])[false, true])
        {
            var now = Edits.Put(Changes(isCareful, all), text);
            if (IsRight(now, all)) return (now, left);
        }
        // 有一处写进去就不成链接了，那就一处处来，写不了的留着原样。
        var good = new HashSet<int>();
        foreach (var at in wanted.Keys)
        {
            good.Add(at);
            if (IsRight(Edits.Put(Changes(true, good), text), good)) continue;
            good.Remove(at);
            Leave(links[at], Why.Unwritable);
        }
        return (Edits.Put(Changes(true, good), text), left);

        void Leave(Link link, Why why) => left.Add(new Left(path, text[link.Range.Start..link.Range.End], why));

        List<TextEdit> Changes(bool isCareful, HashSet<int> only)
        {
            var edits = new Dictionary<Span, TextEdit>();
            foreach (var (at, goal) in wanted)
            {
                if (!only.Contains(at)) continue;
                var fresh = EditOf(links[at], goal, here, text, isCareful);
                edits[fresh.Range] = fresh;
            }
            return [.. edits.Values.Concat(cuts).OrderByDescending(edit => edit.Range.Start)];
        }

        // 该指到的都指到了，别的一个没变。
        bool IsRight(string text, HashSet<int> only)
        {
            var now = Analysis.Analyze(text).Links;
            if (now.Count != links.Count) return false;
            for (var at = 0; at < now.Count; at++)
            {
                if (!only.Contains(at))
                {
                    if (!Fold.Same(now[at].Target, links[at].Target) || !Fold.Same(now[at].Anchor, links[at].Anchor)) return false;
                }
                else if ((wanted[at] != path || now[at].Target.Length > 0) && Links.Join(Links.Folder(here), Target.Decode(now[at].Target)) != goals[wanted[at]]) return false;
            }
            return true;
        }
    }

    private TextEdit EditOf(Link link, string goal, string here, string text, bool isCareful)
    {
        var (place, relative) = (LinkWriter.PlaceOf(link, text), Links.Relative(goals[goal], here));
        var safe = Target.HasScheme(relative) ? "./" + relative : relative;
        if (place != LinkPlace.Wiki) return new TextEdit(link.TargetRange, LinkWriter.Write(safe, place, text[link.TargetRange.Start..link.TargetRange.End], isCareful));
        // 双链别的软件不一定认，写成普通的链接。
        var (isPicture, isSelf) = (link.Kind == LinkKind.Embed && !Links.IsDoc(goal), link.Target.Length == 0);
        var label = link.Label ?? (isPicture ? "" : isSelf ? link.Anchor ?? "" : link.Target + (link.Anchor is null ? "" : "#" + link.Anchor));
        // `|300` 是多宽，不是说明。
        if (isPicture && label.All(letter => char.IsAsciiDigit(letter) || letter == 'x')) label = "";
        var to = isSelf ? "" : LinkWriter.Write(safe, LinkPlace.Bare, "", isCareful);
        if (!isPicture && link.Anchor is { } anchor && !Words.Starts(anchor, "^"))
        {
            var known = pages.TryGetValue(goal, out var page) && page.Headings.Find(anchor) is { } at ? page.Found.Headings[at].Anchor : Anchors.Slug(anchor);
            to += "#" + LinkWriter.Write(known, LinkPlace.Bare, "", isCareful);
        }
        return new TextEdit(link.Range, $"{(isPicture ? "!" : "")}[{Links.Caption(label)}]({to})");
    }
}
