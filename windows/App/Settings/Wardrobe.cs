using Markio.Design;

namespace Markio.Ui;

/// <summary>有哪些主题，穿着哪一套，白天还是夜里。</summary>
internal sealed class Wardrobe(IReadOnlyList<Skin> all, IMemory memory)
{
    private bool isSystemDark;

    public IReadOnlyList<Skin> All => all;
    public Shade Shade => memory.Shade;
    public Skin Skin => all.FirstOrDefault(it => it.Id == memory.Skin) ?? all[0];
    public Look Look => new(Skin, memory.Shade switch { Shade.Light => false, Shade.Dark => true, _ => isSystemDark });

    /// <summary>换了一套，界面要重搭。</summary>
    public event Action? Changed;

    /// <summary>窗口挂上的过场：先拍下旧画面，再执行换主题，最后从点击处晕开（0.42 秒）。</summary>
    public Func<Windows.Foundation.Point?, Action, Task>? Transition { get; set; }

    public void Wear(Skin skin) => Change(() => memory.Skin = skin.Id);

    public Task WearAsync(Skin skin, Windows.Foundation.Point? origin = null)
    {
        if (skin == Skin) return Task.CompletedTask;
        if (Transition is { } run) return run(origin, () => Wear(skin));
        Wear(skin);
        return Task.CompletedTask;
    }

    /// <summary>从白天改成跟随系统，这会儿看着一样，窗口也要知道：它听系统的，才知道系统其实是夜里。</summary>
    public void Light(Shade shade)
    {
        if (shade == Shade) return;
        memory.Shade = shade;
        Changed?.Invoke();
    }

    public Task LightAsync(Shade shade, Windows.Foundation.Point? origin = null)
    {
        if (shade == Shade) return Task.CompletedTask;
        if (Transition is { } run) return run(origin, () => Light(shade));
        Light(shade);
        return Task.CompletedTask;
    }

    /// <summary>系统从白天换到了夜里，或者反过来。</summary>
    public void FollowSystem(bool isDark) => Change(() => isSystemDark = isDark);

    private void Change(Action change)
    {
        var old = Look;
        change();
        if (old != Look) Changed?.Invoke();
    }
}
