using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Markio.Ui;

/// <summary>连一个 WebDAV 或者 S3，或者给连着的换地址、换密码。连得上才算数，连不上就说清楚差在哪里。</summary>
internal sealed class RemoteDialog
{
    private readonly AppModel model;
    private readonly bool isS3;

    /// <summary>正给哪一处改地址、换密码。空的是新添一处。</summary>
    private readonly Place? mending;

    /// <summary>存着的密码还能用，空着就是不改。没存着，或者已经知道不对，得重新填。</summary>
    private readonly bool keepsSecret;
    private readonly ContentDialog dialog;
    private readonly TextBox name, address, bucket, prefix, region, user;
    private readonly PasswordBox secret;
    private readonly StackPanel notes = new() { Spacing = 8 };
    private bool isTrying;

    public static Task Show(XamlRoot root, AppModel model, bool isS3, Place? mending = null) => Menus.Show(new RemoteDialog(root, model, isS3, mending).dialog);

    private RemoteDialog(XamlRoot root, AppModel model, bool isS3, Place? mending)
    {
        (this.model, this.isS3, this.mending) = (model, isS3, mending);
        keepsSecret = mending is not null && model.Status.GetValueOrDefault(mending.Id)?.Kind != TroubleCode.BadCredentials;
        TextBox Field(string title, string text = "")
        {
            var field = new TextBox { Header = title, Text = text, IsSpellCheckEnabled = false };
            field.TextChanged += (_, _) => Check();
            return field;
        }
        name = Field("名字");
        address = Field(isS3 ? "服务地址" : "地址");
        address.PlaceholderText = isS3 ? "" : "https://nas.local/dav/笔记";
        (bucket, prefix, region) = (Field("桶"), Field("文件夹（可不填）"), Field("区域", "us-east-1"));
        user = Field(isS3 ? "Access Key" : "用户名");
        secret = new PasswordBox { Header = (isS3 ? "Secret Key" : "密码") + (keepsSecret ? "（空着就不改）" : "") };
        secret.PasswordChanged += (_, _) => Check();
        switch (mending?.Origin)
        {
            case Origin.WebDav dav:
                (address.Text, user.Text) = (dav.Address, dav.User);
                break;
            case Origin.S3 s3:
                (address.Text, region.Text, bucket.Text, prefix.Text, user.Text) = (s3.Endpoint, s3.Region, s3.Bucket, s3.Prefix, s3.KeyId);
                break;
        }
        var form = Make.Column(12, mending is null ? name : null, address, isS3 ? bucket : null, isS3 ? prefix : null, isS3 ? region : null, user, secret, notes);
        form.Width = Menus.Wide(root, 380, 14);
        dialog = Menus.Dialog(root, mending?.Name ?? (isS3 ? "S3" : "WebDAV"), Rows.Scroll(form.With(it => it.Margin = new Thickness(0, 0, 14, 0))));
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("连接", "取消");
        dialog.PrimaryButtonClick += (sender, args) =>
        {
            // 连上了才关，连不上留在这里改。
            args.Cancel = true;
            _ = model.Attempt(Connect);
        };
        // 差的就是密码，直接填。
        if (mending is not null && !keepsSecret) dialog.Opened += (_, _) => secret.Focus(FocusState.Programmatic);
        Check();
    }

    /// <summary>没写协议就当 https。</summary>
    private Uri? Link => address.Text.Trim() is { Length: > 0 } text && Uri.TryCreate(text.Contains("://") ? text : $"https://{text}", UriKind.Absolute, out var link)
        && link.Scheme is "http" or "https" && link.Host.Length > 0 ? link : null;

    private void Check(string? trouble = null)
    {
        var isReady = Link is not null && user.Text.Trim().Length > 0 && (keepsSecret || secret.Password.Length > 0) && (!isS3 || bucket.Text.Trim().Length > 0);
        dialog.IsPrimaryButtonEnabled = isReady && !isTrying;
        dialog.PrimaryButtonText = isTrying ? "正在连接" : "连接";
        notes.Children.Clear();
        if (Link?.Scheme == "http") Note(Glyph.Unlocked, "这个地址没有加密，密码会被同一网络里的人看到", Use.Need);
        if (trouble is not null) Note(Glyph.Trouble, trouble, Use.Bad);
    }

    private void Note(Glyph glyph, string text, Use use) =>
        notes.Children.Add(Make.Line("19,*", 9, Make.Icon(glyph, 18, use).With(it => it.VerticalAlignment = VerticalAlignment.Top), Make.Words(text, Voice.Ui, 13.5, use: use, leading: 1.4, lines: 5)));

    private async Task Connect()
    {
        if (Link is not { } link || !dialog.IsPrimaryButtonEnabled) return;
        isTrying = true;
        Check();
        string? trouble = null;
        try
        {
            Origin origin = isS3
                ? new Origin.S3(link.OriginalString, region.Text.Trim(), bucket.Text.Trim(), prefix.Text.Trim(), user.Text.Trim())
                : new Origin.WebDav(link.OriginalString, user.Text.Trim());
            if (mending is { } place) await model.Library.Reconnect(place.Id, origin, secret.Password);
            else await model.Library.AddRemote(name.Text.Trim() is { Length: > 0 } own ? own : isS3 ? bucket.Text.Trim() : link.Host, origin, secret.Password);
            await model.Refresh();
            Menus.Close(dialog);
        }
        catch (Exception error)
        {
            trouble = error is Trouble ? error.Message : $"连不上：{error.Message}";
        }
        isTrying = false;
        Check(trouble);
    }
}
