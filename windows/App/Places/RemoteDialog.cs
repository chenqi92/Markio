using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.System;

namespace Markio.Ui;

internal enum RemoteKind { Peer, Git, OneDrive, Dropbox, Baidu, Alipan, WebDav, S3 }

/// <summary>统一的远端连接页与改地址/重新登录页：一排图标加名字，粘地址自动认，连好可一层一层点着挑文件夹。</summary>
internal sealed class RemoteDialog
{
    private readonly XamlRoot root;
    private readonly AppModel model;
    private readonly Place? mending;
    private readonly ContentDialog dialog;
    private readonly StackPanel container = new() { Spacing = 12 };
    private readonly StackPanel notes = new() { Spacing = 8 };

    private RemoteKind kind;
    private readonly TextBox nameField, peerHostField, gitAddressField, gitBranchField, gitFolderField, gitAuthorField, gitMailField;
    private readonly TextBox customAppField, addressField, bucketField, prefixField, regionField, userField;
    private readonly PasswordBox secretBox;
    private readonly ComboBox davKindBox, gitBranchPicker;
    private readonly CheckBox chinaCheck, gitUseTokenCheck;

    private GitRepo? surveyedRepo;
    private (string? Id, string? Name) lastGitHost;
    private DavKind davKind = DavKind.All[0];
    private string grantSecret = "";
    private DeviceCode? deviceCode;
    private Origin? cloudOrigin;
    private string cloudFolderLabel = "";
    private string? peerExpectedSpki;
    private string peerTicket = "";
    private PeerPairingSession? pairingSession;
    private Origin.Peer? pairedPeerOrigin;
    private CancellationTokenSource? authCancel;
    private CancellationTokenSource? pairingCancel;
    private bool isTrying;
    private bool isRebuilding;

    public static Task Show(XamlRoot root, AppModel model, bool isS3, Place? mending = null) =>
        Show(root, model, isS3 ? RemoteKind.S3 : RemoteKind.WebDav, mending);

    public static Task Show(XamlRoot root, AppModel model, RemoteKind initialKind, Place? mending = null) =>
        Menus.Show(new RemoteDialog(root, model, initialKind, mending, initialLink: null).dialog);

    public static Task Show(XamlRoot root, AppModel model, ConnectLink link) =>
        Menus.Show(new RemoteDialog(
            root,
            model,
            link is ConnectLink.Peer ? RemoteKind.Peer : RemoteKind.WebDav,
            mending: null,
            initialLink: link).dialog);

    private RemoteDialog(XamlRoot root, AppModel model, RemoteKind initialKind, Place? mending, ConnectLink? initialLink)
    {
        (this.root, this.model, this.mending) = (root, model, mending);
        kind = mending is not null ? KindOf(mending.Origin) : initialKind;

        TextBox Field(string title, string text = "", string placeholder = "")
        {
            var field = new TextBox { Header = title, Text = text, PlaceholderText = placeholder, IsSpellCheckEnabled = false };
            field.TextChanged += (_, _) =>
            {
                if (!isRebuilding) Check();
            };
            return field;
        }

        nameField = Field("名字（可不填）");
        peerHostField = Field("对面设备地址", placeholder: "192.168.1.18:48721");
        peerHostField.TextChanged += (_, _) =>
        {
            if (isRebuilding) return;
            var text = peerHostField.Text.Trim();
            if (ConnectLink.Parse(text) is { } parsed)
            {
                ApplyConnectLink(parsed);
                return;
            }
            if (pairedPeerOrigin is { } existing && text.Length > 0)
            {
                pairedPeerOrigin = existing with { Address = text };
                Check();
            }
        };
        gitAddressField = Field("仓库地址", placeholder: "https://github.com/user/notes");
        gitAddressField.TextChanged += (_, _) =>
        {
            if (isRebuilding) return;
            var host = DetectedGitHost;
            var hostKey = (host?.Id, host?.Name);
            var hadSurvey = surveyedRepo is not null;
            surveyedRepo = null;
            if (hostKey != lastGitHost || hadSurvey)
            {
                var wasFocused = gitAddressField.FocusState != FocusState.Unfocused;
                var (caret, selLen) = (gitAddressField.SelectionStart, gitAddressField.SelectionLength);
                RebuildForm();
                if (wasFocused)
                {
                    gitAddressField.Focus(FocusState.Programmatic);
                    gitAddressField.Select(caret, selLen);
                }
            }
        };
        gitBranchField = Field("分支（空着用默认）");
        gitFolderField = Field("文件夹（空着同步整个仓库）");
        gitAuthorField = Field("提交名字（可不填）");
        gitMailField = Field("提交邮箱（可不填）");

        customAppField = Field("应用编号");
        addressField = Field("地址");
        bucketField = Field("桶");
        prefixField = Field("文件夹（可不填）");
        regionField = Field("区域", "us-east-1");
        userField = Field("用户名");

        secretBox = new PasswordBox { Header = "密码" };
        secretBox.PasswordChanged += (_, _) =>
        {
            if (!isRebuilding) Check();
        };

        davKindBox = new ComboBox { Header = "种类", HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var item in DavKind.All) davKindBox.Items.Add(item.Name);
        davKindBox.SelectedIndex = 0;
        davKindBox.SelectionChanged += (_, _) =>
        {
            if (isRebuilding || davKindBox.SelectedIndex < 0) return;
            davKind = DavKind.All[davKindBox.SelectedIndex];
            RebuildForm();
        };

        gitBranchPicker = new ComboBox { Header = "分支", HorizontalAlignment = HorizontalAlignment.Stretch };
        gitBranchPicker.SelectionChanged += (_, _) =>
        {
            if (!isRebuilding && gitBranchPicker.SelectedItem is string picked)
            {
                gitBranchField.Text = picked;
                Check();
            }
        };

        chinaCheck = new CheckBox { Content = "世纪互联" };
        chinaCheck.Click += (_, _) =>
        {
            grantSecret = "";
            cloudOrigin = null;
            cloudFolderLabel = "";
            RebuildForm();
        };

        gitUseTokenCheck = new CheckBox { Content = "直接填令牌" };
        gitUseTokenCheck.Click += (_, _) => RebuildForm();

        if (mending is not null) FillFromExisting(mending);
        else if (initialLink is not null) ApplyConnectLink(initialLink, rebuild: false);

        container.Width = Menus.Wide(root, 440, 14);
        dialog = Menus.Dialog(root, mending?.Name ?? TitleOf(kind), Rows.Scroll(container.With(it => it.Margin = new Thickness(0, 0, 14, 0))));
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = (mending is null ? "连接" : "保存", "取消");
        dialog.Closed += (_, _) =>
        {
            authCancel?.Cancel();
            pairingCancel?.Cancel();
        };
        dialog.PrimaryButtonClick += (sender, args) =>
        {
            args.Cancel = true;
            _ = ConnectAsync();
        };

        RebuildForm();
    }

    private static RemoteKind KindOf(Origin origin) => origin switch
    {
        Origin.Peer => RemoteKind.Peer,
        Origin.Git => RemoteKind.Git,
        Origin.OneDrive => RemoteKind.OneDrive,
        Origin.Dropbox => RemoteKind.Dropbox,
        Origin.Baidu => RemoteKind.Baidu,
        Origin.Alipan => RemoteKind.Alipan,
        Origin.S3 => RemoteKind.S3,
        _ => RemoteKind.WebDav,
    };

    private static string TitleOf(RemoteKind k) => k switch
    {
        RemoteKind.Peer => "另一台设备",
        RemoteKind.Git => "Git",
        RemoteKind.OneDrive => "OneDrive",
        RemoteKind.Dropbox => "Dropbox",
        RemoteKind.Baidu => "百度网盘",
        RemoteKind.Alipan => "阿里云盘",
        RemoteKind.WebDav => "WebDAV",
        RemoteKind.S3 => "S3",
        _ => "连接",
    };

    private static Glyph GlyphOf(RemoteKind k) => k switch
    {
        RemoteKind.Peer => Glyph.Share,
        RemoteKind.Git => Glyph.Code,
        RemoteKind.OneDrive => Glyph.Layers,
        RemoteKind.Dropbox => Glyph.PutDown,
        RemoteKind.S3 => Glyph.Bucket,
        _ => Glyph.Drive,
    };

    private void FillFromExisting(Place place)
    {
        isRebuilding = true;
        switch (place.Origin)
        {
            case Origin.Peer peer:
                peerHostField.Text = peer.Address;
                peerExpectedSpki = peer.Spki;
                pairedPeerOrigin = peer;
                break;
            case Origin.WebDav dav:
                davKind = DavKind.Of(dav.Address);
                davKindBox.SelectedIndex = DavKind.All.ToList().FindIndex(it => it.Id == davKind.Id);
                addressField.Text = davKind.Fixed is not null ? "" : dav.Address;
                userField.Text = dav.User;
                break;
            case Origin.S3 s3:
                (addressField.Text, regionField.Text, bucketField.Text, prefixField.Text, userField.Text) =
                    (s3.Endpoint, s3.Region, s3.Bucket, s3.Prefix, s3.KeyId);
                break;
            case Origin.Git git:
                (gitAddressField.Text, gitBranchField.Text, gitFolderField.Text, userField.Text, gitAuthorField.Text, gitMailField.Text) =
                    (git.Address, git.Branch, git.Path, git.User, git.Author, git.Mail);
                gitUseTokenCheck.IsChecked = GitHost.Of(git.Address)?.Login is null;
                break;
            case Origin.OneDrive one:
                chinaCheck.IsChecked = one.IsChina;
                cloudOrigin = one;
                cloudFolderLabel = one.Path;
                break;
            case Origin.Dropbox box:
                cloudOrigin = box;
                cloudFolderLabel = box.Path;
                break;
            case Origin.Baidu baidu:
                cloudOrigin = baidu;
                cloudFolderLabel = baidu.Path;
                break;
            case Origin.Alipan ali:
                cloudOrigin = ali;
                cloudFolderLabel = ali.Path;
                break;
        }
        isRebuilding = false;
    }

    private void ApplyConnectLink(ConnectLink link, bool rebuild = true)
    {
        isRebuilding = true;
        switch (link)
        {
            case ConnectLink.Peer peer:
                kind = RemoteKind.Peer;
                peerHostField.Text = peer.Host;
                peerExpectedSpki = peer.Spki;
                peerTicket = peer.Ticket;
                pairingSession = null;
                pairedPeerOrigin = null;
                break;
            case ConnectLink.WebDav dav:
                kind = RemoteKind.WebDav;
                davKind = DavKind.Of(dav.Address);
                davKindBox.SelectedIndex = DavKind.All.ToList().FindIndex(it => it.Id == davKind.Id);
                addressField.Text = davKind.Fixed is not null ? "" : dav.Address;
                userField.Text = dav.User;
                break;
        }
        isRebuilding = false;
        if (rebuild)
        {
            dialog.Title = Make.Words(TitleOf(kind), Voice.Heading, 19, Math.Max(500, Worn.Skin.Type.HeadingWeight), Use.Heading, lines: 3);
            RebuildForm();
            if (link is ConnectLink.Peer)
            {
                _ = BeginPeerPairingAsync();
            }
        }
    }

    private async Task PasteConnectLinkAsync()
    {
        var raw = (await Copier.Get())?.Trim() ?? "";
        if (raw.Length == 0)
        {
            Check("剪贴板里还没有连接码或地址");
            return;
        }
        if (ConnectLink.Parse(raw) is { } link)
        {
            ApplyConnectLink(link);
            return;
        }
        if (kind == RemoteKind.Peer && ConnectLink.IsValidHostPort(raw))
        {
            peerHostField.Text = raw;
            return;
        }
        if (kind == RemoteKind.WebDav && Uri.TryCreate(raw, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
        {
            davKind = DavKind.All[^1];
            davKindBox.SelectedIndex = DavKind.All.Count - 1;
            addressField.Text = raw;
            RebuildForm();
            return;
        }
        Check("剪贴板里的内容不是有效的连接码或设备地址");
    }

    private bool KeepsSecret => mending is not null
        && KindOf(mending.Origin) == kind
        && model.Status.GetValueOrDefault(mending.Id)?.Kind != TroubleCode.BadCredentials;

    private GitHost? DetectedGitHost => GitHost.Of(gitAddressField.Text);

    private Service? ActiveOAuthService => kind switch
    {
        RemoteKind.OneDrive => chinaCheck.IsChecked == true ? Services.China : Services.Find("onedrive"),
        RemoteKind.Dropbox => Services.Find("dropbox"),
        RemoteKind.Baidu => Services.Find("baidu"),
        RemoteKind.Alipan => Services.Find("alipan"),
        RemoteKind.Git when gitUseTokenCheck.IsChecked != true => DetectedGitHost?.Login,
        _ => null,
    };

    private string? ActiveSecret => kind switch
    {
        RemoteKind.Peer => pairedPeerOrigin is not null ? "" : null,
        RemoteKind.OneDrive or RemoteKind.Dropbox or RemoteKind.Baidu or RemoteKind.Alipan => grantSecret.Length > 0 ? grantSecret : null,
        RemoteKind.Git when ActiveOAuthService is not null => grantSecret.Length > 0 ? grantSecret : null,
        _ => secretBox.Password.Length > 0 ? secretBox.Password : null,
    };

    private string? ResolvedWebDavAddress
    {
        get
        {
            try
            {
                return davKind.Address(addressField.Text, userField.Text);
            }
            catch
            {
                return null;
            }
        }
    }

    private Uri? S3Link => addressField.Text.Trim() is { Length: > 0 } text
        && Uri.TryCreate(text.Contains("://") ? text : $"https://{text}", UriKind.Absolute, out var link)
        && link.Scheme is "http" or "https" && link.Host.Length > 0
        ? link
        : null;

    private Origin? CurrentOrigin => kind switch
    {
        RemoteKind.Peer => pairedPeerOrigin is { } peer && peerHostField.Text.Trim().Length > 0
            ? peer with { Address = peerHostField.Text.Trim() }
            : null,
        RemoteKind.Git => DetectedGitHost is null ? null : new Origin.Git(
            surveyedRepo?.Origin.Address ?? gitAddressField.Text.Trim(),
            gitBranchField.Text.Trim(),
            gitFolderField.Text.Trim().Trim('/'),
            userField.Text.Trim(),
            gitAuthorField.Text.Trim(),
            gitMailField.Text.Trim()),
        RemoteKind.OneDrive => cloudOrigin ?? new Origin.OneDrive(IsChina: chinaCheck.IsChecked == true),
        RemoteKind.Dropbox => cloudOrigin ?? new Origin.Dropbox(),
        RemoteKind.Baidu => cloudOrigin ?? new Origin.Baidu(),
        RemoteKind.Alipan => cloudOrigin ?? new Origin.Alipan(),
        RemoteKind.WebDav => ResolvedWebDavAddress is { } addr && userField.Text.Trim().Length > 0
            ? new Origin.WebDav(addr, userField.Text.Trim())
            : null,
        RemoteKind.S3 => S3Link is { } link && userField.Text.Trim().Length > 0 && bucketField.Text.Trim().Length > 0
            ? new Origin.S3(link.OriginalString, regionField.Text.Trim(), bucketField.Text.Trim(), prefixField.Text.Trim(), userField.Text.Trim())
            : null,
        _ => null,
    };

    private void DetachReusedControls()
    {
        FrameworkElement[] reused =
        [
            nameField, peerHostField, gitAddressField, gitBranchField, gitFolderField, gitAuthorField, gitMailField,
            customAppField, addressField, bucketField, prefixField, regionField, userField,
            secretBox, davKindBox, gitBranchPicker, chinaCheck, gitUseTokenCheck, notes,
        ];
        foreach (var item in reused)
        {
            if (item.Parent is Panel panel) panel.Children.Remove(item);
        }
    }

    private void RebuildForm()
    {
        isRebuilding = true;
        container.Children.Clear();
        DetachReusedControls();
        if (mending is null)
        {
            container.Children.Add(ProviderRow());
            container.Children.Add(nameField);
        }

        switch (kind)
        {
            case RemoteKind.Peer:
                BuildPeerForm();
                break;
            case RemoteKind.Git:
                BuildGitForm();
                break;
            case RemoteKind.OneDrive:
            case RemoteKind.Dropbox:
            case RemoteKind.Baidu:
            case RemoteKind.Alipan:
                BuildDriveForm();
                break;
            case RemoteKind.WebDav:
                BuildWebDavForm();
                break;
            case RemoteKind.S3:
                BuildS3Form();
                break;
        }

        container.Children.Add(notes);
        isRebuilding = false;
        Check();
    }

    /// <summary>两排四列图标加名字，不写副标题。</summary>
    private StackPanel ProviderRow()
    {
        var all = Enum.GetValues<RemoteKind>();
        UIElement Cell(RemoteKind item)
        {
            var isOn = item == kind;
            var label = Make.Column(
                4,
                Make.Icon(GlyphOf(item), 19, isOn ? Use.Accent : Use.Ink2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center),
                Make.Words(TitleOf(item), Voice.Ui, 11.5, isOn ? 600 : 450, isOn ? Use.Accent : Use.Ink2).With(it => it.HorizontalAlignment = HorizontalAlignment.Center));
            return new Border
            {
                Child = new Flat(label.With(it => it.Padding = new Thickness(4, 7, 4, 7)), TitleOf(item), () =>
                {
                    if (kind == item) return;
                    authCancel?.Cancel();
                    pairingCancel?.Cancel();
                    deviceCode = null;
                    kind = item;
                    dialog.Title = Make.Words(TitleOf(kind), Voice.Heading, 19, Math.Max(500, Worn.Skin.Type.HeadingWeight), Use.Heading, lines: 3);
                    RebuildForm();
                }),
                Background = Worn.Brush(isOn ? Use.Wash : Use.Page),
                BorderBrush = Worn.Brush(isOn ? Use.Accent : Use.Line),
                BorderThickness = new Thickness(isOn ? 1.5 : 1),
                CornerRadius = new CornerRadius(Worn.Skin.Radius),
            };
        }
        return Make.Column(
            6,
            Make.Line("*,*,*,*", 6, Cell(all[0]), Cell(all[1]), Cell(all[2]), Cell(all[3])),
            Make.Line("*,*,*,*", 6, Cell(all[4]), Cell(all[5]), Cell(all[6]), Cell(all[7])));
    }

    private void BuildPeerForm()
    {
        var pasteBtn = Press.Of("粘贴连接码", () => _ = PasteConnectLinkAsync());
        pasteBtn.VerticalAlignment = VerticalAlignment.Bottom;
        container.Children.Add(Make.Line("*,Auto", 8, peerHostField, pasteBtn));

        if (pairedPeerOrigin is { } paired)
        {
            var shortFp = paired.Spki.Length >= 16 ? $"{paired.Spki[..8]}…{paired.Spki[^8..]}" : paired.Spki;
            var label = paired.Device.Length > 0 ? $"{paired.Device}（{shortFp}）" : shortFp;
            container.Children.Add(Make.Row(
                10,
                Make.Icon(Glyph.Check, 18, Use.Ok),
                Make.Words($"已配对：{label}", Voice.Ui, 13.5, 500, Use.Ink2),
                Press.Of("挑文件夹…", () => _ = BrowseFoldersAsync(paired)),
                mending is null ? Press.Of("重新配对", () =>
                {
                    pairedPeerOrigin = null;
                    pairingSession = null;
                    RebuildForm();
                }) : null));
            return;
        }

        if (pairingSession is { } session)
        {
            var card = new Border
            {
                Child = Make.Column(
                    10,
                    Make.Words($"核对与“{session.ServerName}”上的六位数字", Voice.Ui, 13.5, 600),
                    Make.Words(PeerSAS.Grouped(session.Code), Voice.Mono, 28, 700, Use.Accent).With(it => it.HorizontalAlignment = HorizontalAlignment.Center),
                    Make.Row(
                        10,
                        Press.Of("两边数字一样", () => _ = ConfirmPeerPairingAsync(session, true), isMain: true, isEnabled: !isTrying),
                        Press.Of("不一样", () => _ = ConfirmPeerPairingAsync(session, false), isEnabled: !isTrying))),
                Padding = new Thickness(12),
                Background = Worn.Brush(Use.Sunk),
                CornerRadius = new CornerRadius(Worn.Skin.Radius),
            };
            container.Children.Add(card);
        }
        else
        {
            container.Children.Add(Make.Row(
                10,
                Press.Of(
                    "发起六位码配对",
                    () => _ = BeginPeerPairingAsync(),
                    isMain: true,
                    isEnabled: !isTrying && peerHostField.Text.Trim().Length > 0)));
        }
    }

    private async Task BeginPeerPairingAsync()
    {
        var host = peerHostField.Text.Trim();
        if (host.Length == 0)
        {
            Check("请先填对面设备的地址和端口，或粘贴连接码");
            return;
        }
        pairingCancel?.Cancel();
        using var cts = new CancellationTokenSource();
        pairingCancel = cts;
        isTrying = true;
        Check();
        string? trouble = null;
        try
        {
            var session = await model.Library.BeginPeerPairing(host, peerExpectedSpki, peerTicket, cts.Token);
            peerTicket = "";
            pairingSession = session;
            if (nameField.Text.Trim().Length == 0 && session.PlaceName.Length > 0)
            {
                isRebuilding = true;
                nameField.Text = session.PlaceName;
                isRebuilding = false;
            }
            RebuildForm();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            trouble = error.Message;
        }
        finally
        {
            if (ReferenceEquals(pairingCancel, cts)) pairingCancel = null;
        }
        isTrying = false;
        Check(trouble);
    }

    private async Task ConfirmPeerPairingAsync(PeerPairingSession session, bool matched)
    {
        pairingCancel?.Cancel();
        using var cts = new CancellationTokenSource();
        pairingCancel = cts;
        isTrying = true;
        Check();
        string? trouble = null;
        try
        {
            var origin = await model.Library.ConfirmPeerPairing(session, matched, cts.Token);
            pairingSession = null;
            pairedPeerOrigin = origin;
            if (!matched) trouble = "已取消这次配对";
            RebuildForm();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            pairingSession = null;
            RebuildForm();
            trouble = error.Message;
        }
        finally
        {
            if (ReferenceEquals(pairingCancel, cts)) pairingCancel = null;
        }
        isTrying = false;
        Check(trouble);
    }

    private void BuildGitForm()
    {
        var host = DetectedGitHost;
        lastGitHost = (host?.Id, host?.Name);
        if (host is not null)
        {
            container.Children.Add(Make.Line("*,Auto", 8, gitAddressField, Make.Words(host.Name, Voice.Ui, 12.5, 550, Use.Ink2).With(it => it.VerticalAlignment = VerticalAlignment.Bottom)));
        }
        else
        {
            container.Children.Add(gitAddressField);
        }

        if (host?.Login is not null) container.Children.Add(gitUseTokenCheck);

        if (ActiveOAuthService is { } service)
        {
            AddOAuthBlock(service);
        }
        else
        {
            if (host?.NeedsUser == true || host?.Id == "own")
            {
                userField.Header = "用户名";
                container.Children.Add(userField);
            }
            secretBox.Header = "令牌" + (KeepsSecret ? "（空着就不改）" : "");
            if (host?.TokenPage is { } tokenPage)
            {
                var openToken = Press.Of("新建令牌", () => _ = Launcher.LaunchUriAsync(tokenPage));
                openToken.VerticalAlignment = VerticalAlignment.Bottom;
                container.Children.Add(Make.Line("*,Auto", 8, secretBox, openToken));
            }
            else
            {
                container.Children.Add(secretBox);
            }
        }

        if (surveyedRepo is { Branches.Count: > 0 } repo)
        {
            gitBranchPicker.Items.Clear();
            foreach (var b in repo.Branches) gitBranchPicker.Items.Add(b);
            gitBranchPicker.SelectedItem = gitBranchField.Text.Length > 0 ? gitBranchField.Text : repo.Origin.Branch;
            container.Children.Add(gitBranchPicker);
        }
        else
        {
            var surveyBtn = Press.Of("查看分支", () => _ = SurveyGitAsync());
            surveyBtn.VerticalAlignment = VerticalAlignment.Bottom;
            container.Children.Add(Make.Line("*,Auto", 8, gitBranchField, surveyBtn));
        }

        var pickGitFolder = Press.Of("挑…", () => _ = BrowseFoldersAsync(new Origin.Git(
            gitAddressField.Text.Trim(),
            gitBranchField.Text.Trim(),
            "",
            userField.Text.Trim(),
            gitAuthorField.Text.Trim(),
            gitMailField.Text.Trim())));
        pickGitFolder.VerticalAlignment = VerticalAlignment.Bottom;
        container.Children.Add(Make.Line("*,Auto", 8, gitFolderField, pickGitFolder));
        container.Children.Add(gitAuthorField);
        container.Children.Add(gitMailField);
    }

    private void BuildDriveForm()
    {
        if (kind == RemoteKind.OneDrive) container.Children.Add(chinaCheck);
        if (kind is RemoteKind.Baidu or RemoteKind.Alipan)
        {
            container.Children.Add(Make.Words("只读来源（只收不往网盘写回）", Voice.Ui, 13, use: Use.Ink3));
        }
        if (ActiveOAuthService is { } service) AddOAuthBlock(service);
        if (grantSecret.Length > 0 || KeepsSecret)
        {
            var labelText = cloudFolderLabel.Length == 0 ? "整个网盘" : cloudFolderLabel;
            Origin rootOrigin = kind switch
            {
                RemoteKind.OneDrive => new Origin.OneDrive(IsChina: chinaCheck.IsChecked == true),
                RemoteKind.Baidu => new Origin.Baidu(),
                RemoteKind.Alipan => new Origin.Alipan(),
                _ => new Origin.Dropbox(),
            };
            container.Children.Add(Make.Line(
                "*,Auto", 10,
                Make.Words($"文件夹：{labelText}", Voice.Ui, 13.5, use: Use.Ink2),
                Press.Of("挑文件夹…", () => _ = BrowseFoldersAsync(rootOrigin))));
        }
    }

    private void BuildWebDavForm()
    {
        container.Children.Add(Make.Line("*,Auto", 8, davKindBox, Press.Of("粘贴连接码", () => _ = PasteConnectLinkAsync()).With(it => it.VerticalAlignment = VerticalAlignment.Bottom)));
        if (davKind.Fixed is null)
        {
            addressField.Header = davKind.Id == "other" ? "地址" : "主机或地址";
            addressField.PlaceholderText = davKind.Id == "other" ? "https://nas.local/dav/笔记" : "nas.example.com";
            container.Children.Add(addressField);
        }
        userField.Header = "用户名";
        container.Children.Add(userField);
        secretBox.Header = "密码" + (KeepsSecret ? "（空着就不改）" : "");
        if (davKind.PasswordPage is { } page)
        {
            var openPass = Press.Of("应用密码", () => _ = Launcher.LaunchUriAsync(page));
            openPass.VerticalAlignment = VerticalAlignment.Bottom;
            container.Children.Add(Make.Line("*,Auto", 8, secretBox, openPass));
        }
        else
        {
            container.Children.Add(secretBox);
        }
        var browseBtn = Press.Of("挑文件夹…", () =>
        {
            if (CurrentOrigin is { } origin) _ = BrowseFoldersAsync(origin);
        });
        container.Children.Add(Make.Row(8, browseBtn));
    }

    private void BuildS3Form()
    {
        addressField.Header = "服务地址";
        addressField.PlaceholderText = "";
        container.Children.Add(addressField);
        container.Children.Add(bucketField);
        var pickS3 = Press.Of("挑…", () =>
        {
            if (S3Link is { } link && bucketField.Text.Trim().Length > 0 && userField.Text.Trim().Length > 0)
            {
                _ = BrowseFoldersAsync(new Origin.S3(link.OriginalString, regionField.Text.Trim(), bucketField.Text.Trim(), "", userField.Text.Trim()));
            }
        });
        pickS3.VerticalAlignment = VerticalAlignment.Bottom;
        container.Children.Add(Make.Line("*,Auto", 8, prefixField, pickS3));
        container.Children.Add(regionField);
        userField.Header = "Access Key";
        container.Children.Add(userField);
        secretBox.Header = "Secret Key" + (KeepsSecret ? "（空着就不改）" : "");
        container.Children.Add(secretBox);
    }

    private void AddOAuthBlock(Service service)
    {
        if (service.App.Length == 0)
        {
            var registerBtn = Press.Of("去登记", () => _ = Launcher.LaunchUriAsync(new Uri(service.Register)));
            registerBtn.VerticalAlignment = VerticalAlignment.Bottom;
            container.Children.Add(Make.Line("*,Auto", 8, customAppField, registerBtn));
        }

        if (deviceCode is { } code)
        {
            var codeWords = Make.Words(code.Words, Voice.Mono, 20, 700, Use.Accent).With(it => it.IsTextSelectionEnabled = true);
            var copyAndOpen = Press.Of("复制并打开网页", () =>
            {
                Copier.Put(code.Words);
                _ = Launcher.LaunchUriAsync(code.Page);
            }, isMain: true);
            var cancelCode = Press.Of("取消", () =>
            {
                authCancel?.Cancel();
                deviceCode = null;
                RebuildForm();
            });
            var card = new Border
            {
                Child = Make.Column(8, codeWords, Make.Row(8, copyAndOpen, cancelCode)),
                Padding = new Thickness(12),
                Background = Worn.Brush(Use.Sunk),
                CornerRadius = new CornerRadius(Worn.Skin.Radius),
            };
            container.Children.Add(card);
        }
        else
        {
            var signInBtn = Press.Of(
                grantSecret.Length > 0 ? "重新登录" : $"登录 {service.Name}",
                () => _ = StartSignInAsync(service),
                isMain: grantSecret.Length == 0);
            UIElement? badge = grantSecret.Length > 0 ? Make.Icon(Glyph.Check, 18, Use.Ok) : null;
            container.Children.Add(Make.Row(10, signInBtn, badge));
        }
    }

    private bool IsPlainHttp => kind switch
    {
        RemoteKind.WebDav => ResolvedWebDavAddress?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true,
        RemoteKind.S3 => S3Link?.Scheme == "http",
        RemoteKind.Git => gitAddressField.Text.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    private void Check(string? trouble = null)
    {
        var needsGitUser = kind == RemoteKind.Git && ActiveOAuthService is null && DetectedGitHost?.NeedsUser == true && userField.Text.Trim().Length == 0;
        var isReady = CurrentOrigin is not null && !needsGitUser && (KeepsSecret || ActiveSecret is not null);
        dialog.IsPrimaryButtonEnabled = isReady && !isTrying;
        dialog.PrimaryButtonText = isTrying ? "正在连接" : (mending is null ? "连接" : "保存");
        notes.Children.Clear();
        if (IsPlainHttp) Note(Glyph.Unlocked, "这个地址没有加密，密码会被同一网络里的人看到", Use.Need);
        if (trouble is not null) Note(Glyph.Trouble, trouble, Use.Bad);
    }

    private void Note(Glyph glyph, string text, Use use) =>
        notes.Children.Add(Make.Line("19,*", 9, Make.Icon(glyph, 18, use).With(it => it.VerticalAlignment = VerticalAlignment.Top), Make.Words(text, Voice.Ui, 13.5, use: use, leading: 1.4, lines: 5)));

    private async Task StartSignInAsync(Service service)
    {
        var appArg = service.App.Length > 0 ? null : customAppField.Text.Trim();
        if (service.App.Length == 0 && string.IsNullOrEmpty(appArg))
        {
            Check($"请先填 {service.Name} 的应用编号");
            return;
        }
        authCancel?.Cancel();
        using var cts = new CancellationTokenSource();
        authCancel = cts;
        Check();
        try
        {
            Grant grant;
            if (service.Authorize is null && service.Device is not null)
            {
                deviceCode = await model.Library.AskCode(service, appArg, cts.Token);
                RebuildForm();
                grant = await model.Library.SignIn(deviceCode, cts.Token);
                deviceCode = null;
            }
            else
            {
                grant = await model.Library.SignIn(service, appArg, uri => Launcher.LaunchUriAsync(uri).AsTask(), cts.Token);
            }
            grantSecret = grant.Secret;
            RebuildForm();
            if (kind == RemoteKind.Git && DetectedGitHost is not null)
            {
                await SurveyGitAsync();
            }
        }
        catch (OperationCanceledException)
        {
            deviceCode = null;
            RebuildForm();
        }
        catch (Exception error)
        {
            deviceCode = null;
            RebuildForm();
            Check(error.Message);
        }
        finally
        {
            if (ReferenceEquals(authCancel, cts)) authCancel = null;
        }
    }

    private async Task SurveyGitAsync()
    {
        if (ActiveSecret is not { } secret)
        {
            Check("请先登录或填令牌");
            return;
        }
        isTrying = true;
        Check();
        string? trouble = null;
        try
        {
            var gitOrigin = new Origin.Git(
                gitAddressField.Text.Trim(),
                gitBranchField.Text.Trim(),
                gitFolderField.Text.Trim(),
                userField.Text.Trim(),
                gitAuthorField.Text.Trim(),
                gitMailField.Text.Trim());
            surveyedRepo = await model.Library.Survey(gitOrigin, secret);
            if (gitBranchField.Text.Trim().Length == 0) gitBranchField.Text = surveyedRepo.Origin.Branch;
            RebuildForm();
        }
        catch (Trouble t) when (t.Code == TroubleCode.Untrusted && t.Certificate is { } cert)
        {
            isTrying = false;
            if (await CertificateDialog.Show(root, model, cert, mending?.Id))
            {
                await SurveyGitAsync();
                return;
            }
        }
        catch (Exception error)
        {
            trouble = error.Message;
        }
        isTrying = false;
        Check(trouble);
    }

    private async Task BrowseFoldersAsync(Origin rootOrigin)
    {
        if (ActiveSecret is null && !KeepsSecret)
        {
            Check("请先填密码或登录，再挑文件夹");
            return;
        }
        var picked = await CloudFolderDialog.Show(root, model, rootOrigin, (KeepsSecret && ActiveSecret is null) || (mending is not null && rootOrigin is Origin.Peer) ? mending?.Id : null, ActiveSecret ?? "");
        if (picked is null) return;
        isRebuilding = true;
        switch (picked)
        {
            case Origin.Peer peer:
                pairedPeerOrigin = peer;
                peerHostField.Text = peer.Address;
                break;
            case Origin.WebDav dav:
                davKind = DavKind.All[^1];
                davKindBox.SelectedIndex = DavKind.All.Count - 1;
                addressField.Text = dav.Address;
                break;
            case Origin.S3 s3:
                prefixField.Text = s3.Prefix;
                break;
            case Origin.Git git:
                gitFolderField.Text = git.Path;
                break;
            case Origin.OneDrive one:
                cloudOrigin = one;
                cloudFolderLabel = one.Path;
                break;
            case Origin.Dropbox box:
                cloudOrigin = box;
                cloudFolderLabel = box.Path;
                break;
            case Origin.Baidu baidu:
                cloudOrigin = baidu;
                cloudFolderLabel = baidu.Path;
                break;
            case Origin.Alipan ali:
                cloudOrigin = ali;
                cloudFolderLabel = ali.Path;
                break;
        }
        isRebuilding = false;
        RebuildForm();
    }

    private string DefaultPlaceName()
    {
        if (nameField.Text.Trim() is { Length: > 0 } own) return own;
        return kind switch
        {
            RemoteKind.Peer => pairedPeerOrigin?.Device is { Length: > 0 } dev ? dev : "另一台设备",
            RemoteKind.Git => gitFolderField.Text.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
                ?? gitAddressField.Text.Trim().Replace(".git", "").Split(['/', ':'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
                ?? "Git",
            RemoteKind.OneDrive => cloudFolderLabel.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
                ?? (chinaCheck.IsChecked == true ? "OneDrive（世纪互联）" : "OneDrive"),
            RemoteKind.Dropbox => cloudFolderLabel.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
                ?? "Dropbox",
            RemoteKind.Baidu => cloudFolderLabel.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
                ?? "百度网盘",
            RemoteKind.Alipan => cloudFolderLabel.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()
                ?? "阿里云盘",
            RemoteKind.S3 => bucketField.Text.Trim(),
            _ => davKind.Id != "other" ? davKind.Name : (Uri.TryCreate(ResolvedWebDavAddress, UriKind.Absolute, out var u) ? u.Host : "WebDAV"),
        };
    }

    private async Task ConnectAsync()
    {
        if (kind == RemoteKind.WebDav)
        {
            try
            {
                _ = davKind.Address(addressField.Text, userField.Text);
            }
            catch (Exception err)
            {
                Check(err.Message);
                return;
            }
        }
        if (CurrentOrigin is not { } origin || !dialog.IsPrimaryButtonEnabled) return;
        isTrying = true;
        Check();
        string? trouble = null;
        try
        {
            var secretArg = ActiveSecret;
            if (mending is { } place)
            {
                var like = await model.Library.Compare(place.Id, origin, secretArg);
                if (like.IsDoubtful)
                {
                    isTrying = false;
                    var confirmed = await Menus.Ask(
                        root,
                        $"这里只找得到 {like.Known} 篇里的 {like.Found} 篇，确定换到这里吗？",
                        "换过去后会把两边合在一起，不会删除任何文件。",
                        "换过去");
                    if (!confirmed)
                    {
                        Check();
                        return;
                    }
                    isTrying = true;
                    Check();
                }
                await model.Library.Reconnect(place.Id, origin, secretArg);
            }
            else
            {
                if (secretArg is null)
                {
                    isTrying = false;
                    Check("请先登录或填密码");
                    return;
                }
                await model.Library.AddRemote(DefaultPlaceName(), origin, secretArg);
            }
            await model.Refresh();
            Menus.Close(dialog);
            return;
        }
        catch (Trouble t) when (t.Code == TroubleCode.Untrusted && t.Certificate is { } cert)
        {
            isTrying = false;
            if (await CertificateDialog.Show(root, model, cert, mending?.Id))
            {
                await ConnectAsync();
                return;
            }
        }
        catch (Exception error)
        {
            trouble = error is Trouble ? error.Message : $"连不上：{error.Message}";
        }
        isTrying = false;
        Check(trouble);
    }
}

/// <summary>一层一层点着挑远端文件夹，并可在当前层新建文件夹。</summary>
internal static class CloudFolderDialog
{
    public static async Task<Origin?> Show(XamlRoot root, AppModel model, Origin rootOrigin, PlaceId? place, string secret)
    {
        var stack = new List<(string Name, Origin Origin)>();
        IReadOnlyList<CloudFolder> children = [];
        string? trouble = null;
        var list = new StackPanel { Spacing = 8 };
        Origin? chosen = null;

        var dialog = Menus.Dialog(root, "挑文件夹", Rows.Scroll(list.With(it => it.Margin = new Thickness(0, 0, 14, 0))));
        list.Width = Menus.Wide(root, 400, 14);
        (dialog.PrimaryButtonText, dialog.CloseButtonText) = ("用整个目录", "取消");

        Origin Current() => stack.Count > 0 ? stack[^1].Origin : rootOrigin;

        async Task LoadLevelAsync()
        {
            trouble = null;
            list.Children.Clear();
            list.Children.Add(Make.Words("正在读取…", Voice.Ui, 13.5, use: Use.Ink3));
            var title = stack.Count > 0 ? stack[^1].Name : "挑文件夹";
            dialog.Title = Make.Words(title, Voice.Heading, 19, Math.Max(500, Worn.Skin.Type.HeadingWeight), Use.Heading, lines: 2);
            dialog.PrimaryButtonText = stack.Count == 0 ? "用整个目录" : $"就用“{title}”";
            try
            {
                var target = Current();
                children = place is { } p
                    ? await model.Library.Folders(target, p)
                    : await model.Library.Folders(target, secret);
            }
            catch (Trouble t) when (t.Code == TroubleCode.Untrusted && t.Certificate is { } cert)
            {
                if (await CertificateDialog.Show(root, model, cert, place))
                {
                    await LoadLevelAsync();
                    return;
                }
                trouble = t.Message;
                children = [];
            }
            catch (Exception error)
            {
                trouble = error.Message;
                children = [];
            }
            Render();
        }

        void Render()
        {
            list.Children.Clear();
            var barButtons = new List<UIElement>();
            if (stack.Count > 0)
            {
                barButtons.Add(Press.Of("上一层", () =>
                {
                    stack.RemoveAt(stack.Count - 1);
                    _ = LoadLevelAsync();
                }));
            }
            if (!Current().IsAlwaysReadOnly)
            {
                barButtons.Add(Press.Of("新建文件夹…", () => _ = CreateSubfolderAsync()));
            }
            if (barButtons.Count > 0) list.Children.Add(Make.Row(8, [.. barButtons]));

            if (trouble is not null)
            {
                list.Children.Add(Make.Words(trouble, Voice.Ui, 13, use: Use.Bad, lines: 3));
            }

            if (children.Count == 0 && trouble is null)
            {
                list.Children.Add(Make.Words("这一层没有子文件夹", Voice.Ui, 13.5, use: Use.Ink3));
                return;
            }

            foreach (var item in children)
            {
                var folder = item;
                var row = new Flat(
                    Make.Line(
                        "22,*,16", 10,
                        Make.Icon(Glyph.Folder, 19, Use.Accent),
                        Make.Words(folder.Name, Voice.Ui, 14.5),
                        Make.Icon(Glyph.Next, 15, Use.Ink3))
                    .With(it => it.Padding = new Thickness(8, 8, 8, 8)),
                    folder.Name,
                    () =>
                    {
                        stack.Add((folder.Name, folder.Origin));
                        _ = LoadLevelAsync();
                    });
                list.Children.Add(row);
            }
        }

        async Task CreateSubfolderAsync()
        {
            if (await Menus.AskName(root, "新建文件夹", "") is not { } name) return;
            try
            {
                var target = Current();
                var made = place is { } p
                    ? await model.Library.MakeFolder(name, target, p)
                    : await model.Library.MakeFolder(name, target, secret);
                stack.Add((made.Name, made.Origin));
                await LoadLevelAsync();
            }
            catch (Exception error)
            {
                trouble = error.Message;
                Render();
            }
        }

        dialog.Opened += (_, _) => _ = LoadLevelAsync();
        dialog.PrimaryButtonClick += (_, _) => chosen = Current();
        return await Menus.Show(dialog) == ContentDialogResult.Primary ? chosen : null;
    }
}
