using System.Globalization;
using Markio.Writing;

namespace Markio.Handwriting;

/// <summary>一张手写从文件里读出来，再存回去。</summary>
/// <param name="path">已经有的那一张，空的就是新的一张。</param>
public sealed class InkSheet(Editor editor, string? path)
{
    private readonly SemaphoreSlim writing = new(1, 1);
    private string? path = path;
    private IReadOnlyList<InkStroke> saved = [];

    public InkBoard Board { get; } = new();

    /// <summary>旧的那张没读出来就不许存，不然一张空白会盖掉它。</summary>
    public bool IsLoaded { get; private set; } = path is null;

    /// <summary>读不出来返回假。</summary>
    public async Task<bool> Load()
    {
        if (path is not { } old) return true;
        if (await editor.Model.Attempt(() => editor.Model.Library.Read(old, editor.Card.Place)) is not { } data) return false;
        if (await Task.Run(() => InkFile.Parse(data)) is not { } file)
        {
            editor.Model.Say("这张图里没有能接着写的笔画");
            return false;
        }
        Board.Load(file);
        saved = Board.Strokes;
        IsLoaded = true;
        return true;
    }

    /// <summary>存不下来返回假，这时候别关，笔画还都在屏幕上。</summary>
    public async Task<bool> Save()
    {
        await writing.WaitAsync();
        try
        {
            var strokes = Board.Strokes;
            // 新的一张什么都没写，就当没来过。
            if (!IsLoaded || ReferenceEquals(strokes, saved) || path is null && strokes.Count == 0) return true;
            return await editor.Model.Attempt(async () =>
            {
                var file = Board.File();
                var svg = await Task.Run(file.Svg);
                if (path is { } old)
                {
                    await editor.Model.Library.Write(svg, old, editor.Card.Place);
                    editor.RefreshPictures();
                }
                else
                {
                    path = await editor.Attach(svg, $"手写 {DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}.svg", "手写");
                }
                saved = strokes;
            });
        }
        finally
        {
            writing.Release();
        }
    }
}
