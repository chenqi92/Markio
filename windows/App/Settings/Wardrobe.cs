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

    public void Wear(Skin skin) => Change(() => memory.Skin = skin.Id);

    /// <summary>从白天改成跟随系统，这会儿看着一样，窗口也要知道：它听系统的，才知道系统其实是夜里。</summary>
    public void Light(Shade shade)
    {
        if (shade == Shade) return;
        memory.Shade = shade;
        Changed?.Invoke();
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
