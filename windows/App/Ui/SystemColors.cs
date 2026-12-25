using Markio.Design;
using Microsoft.UI.Xaml;

namespace Markio.Ui;

/// <summary>菜单、对话框、输入框是系统的控件，颜色也跟着主题走。</summary>
internal static class SystemColors
{
    public static void Dress(Look look)
    {
        var all = Application.Current.Resources;
        void Put(Tone tone, params string[] keys)
        {
            foreach (var key in keys) all[key] = Worn.Brush(tone);
        }
        var (ink, ink2, ink3) = (look[Use.Ink], look[Use.Ink2], look[Use.Ink3]);
        var clear = look[Use.Raised].Faded(0);
        Put(look[Use.Raised], "MenuFlyoutPresenterBackground", "ContentDialogBackground", "ContentDialogTopOverlay", "FlyoutPresenterBackground", "ToolTipBackground");
        Put(look[Use.Line], "MenuFlyoutPresenterBorderBrush", "ContentDialogBorderBrush", "ContentDialogSeparatorBorderBrush", "FlyoutBorderThemeBrush", "MenuFlyoutSeparatorBackground", "ToolTipBorderBrush");
        Put(ink, "MenuFlyoutItemForeground", "MenuFlyoutItemForegroundPointerOver", "MenuFlyoutItemForegroundPressed", "MenuFlyoutSubItemForeground", "MenuFlyoutSubItemForegroundPointerOver",
            "MenuFlyoutSubItemForegroundPressed", "MenuFlyoutSubItemForegroundSubMenuOpened", "ContentDialogForeground", "ToolTipForeground");
        Put(ink3, "MenuFlyoutItemForegroundDisabled", "MenuFlyoutSubItemForegroundDisabled");
        Put(ink2, "MenuFlyoutItemKeyboardAcceleratorTextForeground", "MenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver", "MenuFlyoutSubItemChevron", "ToggleMenuFlyoutItemCheckGlyphForeground");
        Put(ink.Faded(0.07), "MenuFlyoutItemBackgroundPointerOver", "MenuFlyoutSubItemBackgroundPointerOver", "MenuFlyoutSubItemBackgroundSubMenuOpened", "ToggleMenuFlyoutItemBackgroundPointerOver");
        Put(ink.Faded(0.11), "MenuFlyoutItemBackgroundPressed", "MenuFlyoutSubItemBackgroundPressed", "ToggleMenuFlyoutItemBackgroundPressed");

        Put(look[Use.Accent], "AccentButtonBackground", "AccentButtonBorderBrush");
        Put(look[Use.Accent].Mixed(look[Use.OnAccent], 0.1), "AccentButtonBackgroundPointerOver", "AccentButtonBorderBrushPointerOver");
        Put(look[Use.Accent].Mixed(look[Use.OnAccent], 0.2), "AccentButtonBackgroundPressed", "AccentButtonBorderBrushPressed");
        Put(look[Use.OnAccent], "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed");
        Put(look[Use.Sunk], "ButtonBackground", "AccentButtonBackgroundDisabled", "ButtonBackgroundDisabled");
        Put(look[Use.Sunk].Mixed(ink, 0.05), "ButtonBackgroundPointerOver");
        Put(look[Use.Sunk].Mixed(ink, 0.1), "ButtonBackgroundPressed");
        Put(ink, "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed");
        Put(ink3, "ButtonForegroundDisabled", "AccentButtonForegroundDisabled");
        Put(look[Use.Line], "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed", "ButtonBorderBrushDisabled", "AccentButtonBorderBrushDisabled");

        Put(look[Use.Page], "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused");
        Put(ink, "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused", "TextControlHeaderForeground");
        Put(ink3, "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver", "TextControlPlaceholderForegroundFocused", "TextControlHeaderForegroundDisabled");
        Put(look[Use.Edge], "TextControlBorderBrush", "TextControlBorderBrushPointerOver");
        Put(look[Use.Accent], "TextControlBorderBrushFocused");
        Put(look[Use.Sel], "TextControlSelectionHighlightColor");
        Put(ink2, "TextControlButtonForeground", "TextControlButtonForegroundPointerOver", "TextControlButtonForegroundPressed");
        Put(clear, "TextControlButtonBackground", "TextControlButtonBackgroundPointerOver", "TextControlButtonBackgroundPressed", "TextControlButtonBorderBrush");

        Put(look[Use.Accent], "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundStrokeChecked", "ProgressBarForeground", "ProgressBarIndeterminateForeground");
        Put(look[Use.Accent].Mixed(look[Use.OnAccent], 0.1), "CheckBoxCheckBackgroundFillCheckedPointerOver", "CheckBoxCheckBackgroundStrokeCheckedPointerOver");
        Put(look[Use.Accent].Mixed(look[Use.OnAccent], 0.2), "CheckBoxCheckBackgroundFillCheckedPressed", "CheckBoxCheckBackgroundStrokeCheckedPressed");
        Put(look[Use.OnAccent], "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver", "CheckBoxCheckGlyphForegroundCheckedPressed");
        Put(look[Use.Edge], "CheckBoxCheckBackgroundStrokeUnchecked", "CheckBoxCheckBackgroundStrokeUncheckedPointerOver");
        Put(look[Use.Page], "CheckBoxCheckBackgroundFillUnchecked");
        Put(look[Use.Sunk], "ProgressBarBackground");

        all["ScrollBarSize"] = 6.0;
        all["ScrollBarVerticalThumbMinWidth"] = 3.0;
        all["ScrollBarHorizontalThumbMinHeight"] = 3.0;
        all["ScrollBarPanningThumbMinWidth"] = 2.5;
        all["ScrollBarPanningThumbMinHeight"] = 2.5;
        Put(clear,
            "ScrollBarBackground", "ScrollBarBackgroundPointerOver", "ScrollBarBackgroundDisabled",
            "ScrollBarTrackFill", "ScrollBarTrackFillPointerOver", "ScrollBarTrackFillDisabled",
            "ScrollBarTrackStroke", "ScrollBarTrackStrokePointerOver", "ScrollBarTrackStrokeDisabled",
            "ScrollBarButtonBackground", "ScrollBarButtonBackgroundPointerOver", "ScrollBarButtonBackgroundPressed", "ScrollBarButtonBackgroundDisabled",
            "ScrollBarButtonBorderBrush", "ScrollBarButtonBorderBrushPointerOver", "ScrollBarButtonBorderBrushPressed", "ScrollBarButtonBorderBrushDisabled",
            "ScrollBarButtonArrowForeground", "ScrollBarButtonArrowForegroundPointerOver", "ScrollBarButtonArrowForegroundPressed", "ScrollBarButtonArrowForegroundDisabled");
        Put(ink3.Faded(0.36), "ScrollBarThumbFill", "ScrollBarPanningThumbBackground");
        Put(ink3.Faded(0.64), "ScrollBarThumbFillPointerOver", "ScrollBarThumbFillPressed");
        all["ContentControlThemeFontFamily"] = Worn.Family(Voice.Ui);
        var corner = new CornerRadius(Math.Min(look.Skin.RadiusLarge, 12));
        all["OverlayCornerRadius"] = corner;
        all["ControlCornerRadius"] = new CornerRadius(Math.Min(look.Skin.Radius, 6));
    }
}
