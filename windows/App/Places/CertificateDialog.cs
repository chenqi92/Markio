using System.Globalization;
using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>系统不信对面的证书时弹出的核对对话框：连接已在握手阶段断开，密码未发出。新旧公钥不一致时并排展示两张指纹。</summary>
internal sealed class CertificateDialog
{
    private readonly AppModel model;
    private readonly CertificateQuestion question;
    private readonly PlaceId? place;
    private readonly ContentDialog dialog;
    private readonly StackPanel notes = new() { Spacing = 6 };
    private bool isTrusting;
    private bool trusted;

    public static async Task<bool> Show(XamlRoot root, AppModel model, CertificateQuestion question, PlaceId? place = null)
    {
        var box = new CertificateDialog(root, model, question, place);
        await Menus.Show(box.dialog);
        return box.trusted;
    }

    private CertificateDialog(XamlRoot root, AppModel model, CertificateQuestion question, PlaceId? place)
    {
        (this.model, this.question, this.place) = (model, question, place);
        var wide = Menus.Wide(root, question.IsChanged ? 600 : 440, 14);
        var address = Make.Words(question.Address, Voice.Mono, 15, 600, lines: 2).With(it => it.IsTextSelectionEnabled = true);
        var reasons = question.Reasons.Count > 0
            ? Make.Words(string.Join('、', question.Reasons), Voice.Ui, 13.5, use: question.IsChanged ? Use.Bad : Use.Need, leading: 1.4, lines: 3)
            : null;

        UIElement cards = question.Known is { } known
            ? (wide >= 500
                ? Make.Line("*,*", 12, Card("现在这张", question.Now, Use.Bad), Card("以前认的", known, Use.Ink2))
                : Make.Column(12, Card("现在这张", question.Now, Use.Bad), Card("以前认的", known, Use.Ink2)))
            : Card(null, question.Now, Use.Ink);

        var body = Make.Column(12, address, reasons, cards, notes);
        body.Width = wide;
        dialog = Menus.Dialog(root, question.IsChanged ? "证书变了" : "核对证书", Rows.Scroll(body.With(it => it.Margin = new Thickness(0, 0, 14, 0))));
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("就认这一张", "断开");
        dialog.PrimaryButtonClick += (sender, args) =>
        {
            args.Cancel = true;
            _ = Accept();
        };
    }

    private static Border Card(string? title, ServerCertificate cert, Use tint)
    {
        var hostText = cert.Hosts.Count > 0 ? string.Join(", ", cert.Hosts) : "";
        var copyButton = Press.Of("复制指纹", () => Copier.Put(cert.Fingerprint));
        var fpBlock = Make.Words(cert.Fingerprint, Voice.Mono, 12.5, 500, tint, leading: 1.45, lines: 4)
            .With(it => it.IsTextSelectionEnabled = true);
        var inner = Make.Column(
            8,
            title is not null ? Make.Words(title, Voice.Ui, 13, 600, tint) : null,
            cert.Name.Length > 0 ? Field("名称", cert.Name, isMono: false) : null,
            hostText.Length > 0 ? Field("主机", hostText, isMono: true) : null,
            Make.Column(3, Make.Line("*,Auto", 8, Make.Words("SHA-256 指纹", Voice.Ui, 12, use: Use.Ink3), copyButton), fpBlock),
            Field("有效期", $"{Day(cert.From)} 至 {Day(cert.Until)}", isMono: true));
        return new Border
        {
            Child = inner,
            Padding = new Thickness(14),
            Background = Worn.Brush(Use.Page),
            BorderBrush = Worn.Brush(Use.Line),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(Worn.Skin.RadiusLarge),
        };
    }

    private static StackPanel Field(string label, string value, bool isMono) => Make.Column(
        2,
        Make.Words(label, Voice.Ui, 12, use: Use.Ink3),
        Make.Words(value, isMono ? Voice.Mono : Voice.Ui, 13, leading: 1.4, lines: 3).With(it => it.IsTextSelectionEnabled = true));

    private static string Day(DateTimeOffset date) => date.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private async Task Accept()
    {
        if (isTrusting) return;
        isTrusting = true;
        dialog.IsPrimaryButtonEnabled = false;
        notes.Children.Clear();
        try
        {
            await model.Library.Trust(question, place);
            await model.Refresh();
            trusted = true;
            Menus.Close(dialog);
            return;
        }
        catch (Exception error)
        {
            notes.Children.Add(Make.Line(
                "19,*", 9,
                Make.Icon(Glyph.Trouble, 18, Use.Bad).With(it => it.VerticalAlignment = VerticalAlignment.Top),
                Make.Words(error.Message, Voice.Ui, 13.5, use: Use.Bad, leading: 1.4, lines: 4)));
        }
        finally
        {
            isTrusting = false;
            dialog.IsPrimaryButtonEnabled = true;
        }
    }
}
