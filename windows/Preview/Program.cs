using Uno.UI.Hosting;

namespace Markio.Ui;

public static class Program
{
    [STAThread]
    public static void Main(string[] words)
    {
        var files = Inbox.Files(words, Environment.CurrentDirectory);
        using var only = OnlyOne.Enter(Platform.Home, files, MarkioApp.Call, TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        if (only is null) return;
        MarkioApp.Inbox.Put(files);
        Fill().GetAwaiter().GetResult();
        Wear();
        UnoPlatformHostBuilder.Create().App(() => new MarkioApp()).UseX11().UseMacOS().Build().Run();
    }

    /// <summary>挑哪套主题、哪种明暗：<c>MARKIO_SKIN</c>、<c>MARKIO_SHADE</c>。</summary>
    private static void Wear()
    {
        var memory = new SavedMemory(Path.Combine(Platform.Home, "memory.json"));
        if (Environment.GetEnvironmentVariable("MARKIO_SKIN") is { Length: > 0 } skin) memory.Skin = skin;
        if (Enum.TryParse<Shade>(Environment.GetEnvironmentVariable("MARKIO_SHADE"), ignoreCase: true, out var shade)) memory.Shade = shade;
        // 本机的假模型在哪里。只在还没挑过的时候填。
        if (Environment.GetEnvironmentVariable("MARKIO_MODEL") is { Length: > 0 } fake && memory.Talking.Now is null)
        {
            memory.Talking = memory.Talking with { Now = new Markio.Chat.Pick("custom", "cha-large-2026", "", 262144), Bases = new Dictionary<string, string> { ["custom"] = fake }, Allowed = Environment.GetEnvironmentVariable("MARKIO_ALLOWED") is null ? [] : [fake.Replace("/v1", "")] };
        }
    }

    /// <summary>头一次打开时放些东西进去：<c>MARKIO_DEMO</c> 下面每个文件夹当一处来源。</summary>
    private static async Task Fill()
    {
        if (Environment.GetEnvironmentVariable("MARKIO_DEMO") is not { } demo || Directory.Exists(Platform.Home)) return;
        await using var library = new FileLibrary(Platform.Home, Platform.Files, "预览", Platform.Secrets);
        foreach (var folder in Directory.GetDirectories(demo)) await library.AddFolder(folder);
    }
}
