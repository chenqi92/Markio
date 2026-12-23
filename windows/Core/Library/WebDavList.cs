namespace Markio;

/// <summary>列目录：一层一层地问，几个文件夹同时问。</summary>
internal sealed partial class WebDav
{
    /// <summary>一个文件夹里看到的。</summary>
    private sealed record Level(string Folder)
    {
        public List<RemoteFile> Files { get; } = [];
        public List<string> Folders { get; } = [];

        /// <summary>说不清的，和原因。</summary>
        public Dictionary<string, string> Unclear { get; } = [];
    }

    /// <summary>哪一个文件夹没问清楚就记下哪一个，其余照常。</summary>
    public async Task<RemoteListing> List(CancellationToken cancel)
    {
        var (listing, waiting, known) = (new RemoteListing(), new Stack<string>([""]), 0);
        await Crowd.Run<(Level, string?)>(width, () =>
        {
            while (waiting.TryPop(out var folder))
            {
                // 链接绕了圈的，文件夹会没完没了。
                if (++known <= 20_000 && folder.Count(unit => unit == '/') < 64) return token => Open(folder, token);
                listing.Unseen[folder] = "文件夹套得太深";
            }
            return null;
        }, one =>
        {
            var (level, why) = one;
            listing.Files.AddRange(level.Files);
            foreach (var folder in level.Folders) waiting.Push(folder);
            foreach (var (path, reason) in level.Unclear) listing.Unseen[path] = reason;
            if (why is not null) listing.Unseen[level.Folder] = why;
        }, cancel);
        return listing;
    }

    private async Task<(Level, string?)> Open(string folder, CancellationToken cancel)
    {
        try
        {
            return (await Enter(folder, cancel), null);
        }
        catch (Exception error) when (folder.Length > 0 && error is Trouble or Refused)
        {
            // 最外面都列不出来，或者账号不对、网断了，别的也不用问了。
            var trouble = Trouble.Of(error, "文件夹");
            if (trouble.Code is TroubleCode.Offline or TroubleCode.BadCredentials) throw trouble;
            return (new Level(folder), trouble.Message);
        }
    }

    private async Task<Level> Enter(string folder, CancellationToken cancel)
    {
        var doing = folder.Length == 0 ? "打开这个地址" : $"打开文件夹“{folder}”";
        var reply = await Ask(Url(folder, isFolder: true), 1, cancel);
        // 200 多半是登录页，或者根本不是 WebDAV。
        if (reply.Status != 207) throw reply.IsDone ? Bad("对面不是 WebDAV，看看地址对不对") : reply.Refusal(doing);
        var all = (DavXml.Read(reply.Body) ?? throw Bad("服务器的回应不完整")).ConvertAll(entry => (Entry: entry, Parts: Split(entry.Href)));
        // 自己那一条最短。前面有代理的，路径开头可能和我们问的不一样，只看最后一级。
        var own = all.MinBy(one => one.Parts.Count);
        var isIt = folder.Length == 0 || Paths.Same(own.Parts.LastOrDefault(), Paths.Name(folder));
        if (!isIt || !own.Entry.IsFolder && all.Count == 1) throw Bad("服务器列出来的不是这个文件夹");
        folders[folder] = true;
        var level = new Level(folder);
        foreach (var (entry, parts) in all)
        {
            if (parts.Count != own.Parts.Count + 1 || !parts.Take(own.Parts.Count).SequenceEqual(own.Parts, Paths.It)) continue;
            var name = parts[^1];
            if (Paths.IsHidden(name) || name.Contains('/')) continue;
            var path = Paths.Join(folder, name);
            if (!Paths.IsSound(name)) level.Unclear[path] = $"“{name}”这个名字放不进文件夹";
            else if (!entry.IsFine) level.Unclear[path] = $"服务器没说清楚（{entry.Status}）";
            else if (entry.IsFolder) level.Folders.Add(path);
            else level.Files.Add(new RemoteFile(path, Version(entry, reply.Date)));
        }
        return level;

        Trouble Bad(string why) => new(TroubleCode.BadServer, $"{doing}：{why}");
    }

    /// <summary>
    /// 网址里的路径拆成一级一级的名字。<c>%2F</c> 是名字里的斜杠，要先拆再解码；没编码的 <c>%</c> 原样留着。
    /// </summary>
    private static List<string> Split(string href)
    {
        if (href.IndexOf("://", StringComparison.Ordinal) is >= 0 and var scheme) href = href.IndexOf('/', scheme + 3) is >= 0 and var slash ? href[slash..] : "";
        return [.. href.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(part => Percent.Decode(part) ?? part)];
    }
}
