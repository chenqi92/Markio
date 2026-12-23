using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

public sealed partial class MarkioApp : Application
{
    private MainWindow? window;

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Resources.MergedDictionaries.Add(new XamlControlsResources());
        var design = Path.Combine(AppContext.BaseDirectory, "design");
        var skins = Directory.GetFiles(Path.Combine(design, "themes"), "*.json").Select(it => Skin.Parse(File.ReadAllText(it))).OrderBy(it => it.Order).ToList();
        Worn.Covers = new CoverArt(File.ReadAllText(Path.Combine(design, "covers.json")));
        var memory = new SavedMemory(Path.Combine(Platform.Home, "memory.json"));
        window = new MainWindow(new Wardrobe(skins, memory), memory);
        window.Activate();
    }
}
