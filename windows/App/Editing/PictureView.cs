using Markio.Design;
using Markio.Writing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Markio.Ui.Editing;

/// <summary>在标签里看一张图。放得下就照原样，放不下就缩到放得下；点两下看原来大小。</summary>
internal sealed partial class PictureView : IPane
{
    private readonly Grid body = new() { Background = Worn.Brush(Use.Page) };
    private readonly Image image = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
    private bool isWhole = true;

    public Bar Bar { get; }
    public UIElement Body => body;

    public PictureView(AppModel model, Hands hands, DocCard card)
    {
        Bar = new Bar("", Flat.Icon(Glyph.Folder, "在资源管理器里显示", () => _ = hands.Reveal(new Where(card.Place, card.Path))));
        var scroll = new ScrollViewer { HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        body.Children.Add(image.Named(card.File));
        image.DoubleTapped += (_, _) =>
        {
            isWhole = !isWhole;
            body.Children.Clear();
            scroll.Content = null;
            image.Stretch = isWhole ? Stretch.Uniform : Stretch.None;
            if (isWhole)
            {
                body.Children.Add(image);
                return;
            }
            (scroll.HorizontalScrollMode, scroll.VerticalScrollMode, scroll.HorizontalScrollBarVisibility, scroll.VerticalScrollBarVisibility) = (ScrollMode.Auto, ScrollMode.Auto, ScrollBarVisibility.Auto, ScrollBarVisibility.Auto);
            scroll.Content = image;
            body.Children.Add(scroll);
        };
        _ = model.Attempt(async () =>
        {
            var data = await model.Library.Read(card.Path, card.Place);
            try
            {
                image.Source = await Images.Load(data, card.Path);
                // 小图照原样大小，不放大。
                if (image.Source is Microsoft.UI.Xaml.Media.Imaging.BitmapImage { PixelWidth: > 0 } bitmap) (image.MaxWidth, image.MaxHeight) = (bitmap.PixelWidth, bitmap.PixelHeight);
            }
            catch (Exception)
            {
                body.Children.Clear();
                body.Children.Add(Make.Empty(Glyph.Image, "这张图打不开"));
            }
        });
    }

    public void Leave()
    {
    }
}
