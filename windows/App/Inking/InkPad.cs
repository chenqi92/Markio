using Markio.Design;
using Markio.Handwriting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Markio.Ui;

/// <summary>写一张手写。走开就存，和写字一样，不用想着存没存。换主题时纸重搭，<see cref="Sheet"/> 交给新的接着写。</summary>
internal sealed partial class InkPad : Grid
{
    private readonly Action close;
    private readonly AppModel model;
    private readonly StackPanel pens = new() { Orientation = Orientation.Horizontal, Spacing = 2 };
    private readonly Flat undo, redo;
    private bool isLeaving;

    public InkSheet Sheet { get; }

    private InkBoard Board => Sheet.Board;

    public InkPad(AppModel model, InkSheet sheet, Action close)
    {
        (this.model, Sheet, this.close) = (model, sheet, close);
        Background = Worn.Brush(Use.Page);
        undo = Flat.Icon(Glyph.Undo, "撤销（Ctrl+Z）", Board.Undo);
        redo = Flat.Icon(Glyph.Redo, "重做（Ctrl+Y）", Board.Redo);
        var bar = new Bar("", undo, redo);
        bar.Fit([Flat.Icon(Glyph.Back, "写好了（Esc）", Leave)], isAtEdge: false);
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        RowDefinitions.Add(new RowDefinition());
        var canvas = new InkCanvas(Board);
        SetRow(canvas, 1);
        var tray = new Border
        {
            Child = pens, Background = Worn.Brush(Use.Raised), BorderBrush = Worn.Brush(Use.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(24), Padding = new Thickness(5, 4, 5, 4),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 18),
        };
        SetRow(tray, 1);
        foreach (var part in (UIElement[])[canvas, bar, tray]) Children.Add(part);
        KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        KeyboardAccelerators.Add(Menus.Key(VirtualKey.Z, VirtualKeyModifiers.Control, Board.Undo));
        KeyboardAccelerators.Add(Menus.Key(VirtualKey.Y, VirtualKeyModifiers.Control, Board.Redo));
        KeyboardAccelerators.Add(Menus.Key(VirtualKey.Escape, default, Leave));
        Board.Changed += Pens;
        Pens();
        Loaded += (_, _) =>
        {
            canvas.Focus(FocusState.Programmatic);
            _ = model.Attempt(Load);
        };
        // 不管怎么走的，都存一份：换了一篇、换了主题、关了窗口。
        Unloaded += (_, _) =>
        {
            Board.Changed -= Pens;
            canvas.Leave();
            model.Finish(sheet.Save);
        };
    }

    private async Task Load()
    {
        if (!Sheet.IsLoaded && !await Sheet.Load()) close();
    }

    /// <summary>存不下来就不关，笔画还都在。</summary>
    private void Leave() => _ = model.Attempt(async () =>
    {
        if (isLeaving) return;
        isLeaving = true;
        try
        {
            if (await Sheet.Save()) close();
        }
        finally
        {
            isLeaving = false;
        }
    });

    private void Pens()
    {
        (undo.IsEnabled, redo.IsEnabled) = (Board.CanUndo, Board.CanRedo);
        pens.Children.Clear();
        foreach (var (pen, name, glyph) in (IEnumerable<(Pen?, string, Glyph)>)[(Pen.Ink, "笔", Glyph.InkPen), (Pen.Red, "红笔", Glyph.InkPen), (Pen.Marker, "荧光笔", Glyph.Marker), (null, "橡皮", Glyph.Eraser)])
        {
            var isOn = Board.Pen == pen;
            Add(name, glyph, isOn, pen == Pen.Red ? Use.Need : isOn ? Use.Accent : Use.Ink2, () => Board.Pen = pen);
        }
        pens.Children.Add(Make.Upright(Use.Edge).With(it => it.Margin = new Thickness(5, 8, 5, 8)));
        Add("手指也能写", Glyph.Finger, Board.UsesFinger, Board.UsesFinger ? Use.Accent : Use.Ink2, () => Board.UsesFinger = !Board.UsesFinger);
    }

    private void Add(string name, Glyph glyph, bool isOn, Use use, Action act)
    {
        var button = Flat.Icon(glyph, name, () =>
        {
            act();
            Pens();
        }, 23, use);
        (button.Width, button.Height, button.CornerRadius, button.AllowFocusOnInteraction) = (50, 40, new CornerRadius(20), false);
        if (isOn) button.Background = Worn.Brush(Worn.Look[Use.Ink].Faded(0.08));
        AutomationProperties.SetItemStatus(button, isOn ? "正在用" : "");
        pens.Children.Add(button);
    }
}
