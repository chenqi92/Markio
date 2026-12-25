using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace Markio.Ui;

/// <summary>正本端直连服务与六位码配对管理页：二维码、局域网地址、六位短认证码核对与已配对设备移除。</summary>
internal sealed class PeerHostDialog
{
    private readonly XamlRoot root;
    private readonly AppModel model;
    private readonly Place place;
    private readonly ContentDialog dialog;
    private readonly StackPanel container = new() { Spacing = 12 };
    private readonly ToggleSwitch runningSwitch;
    private readonly DispatcherTimer timer;

    private PeerHostSnapshot snapshot = new();
    private string? trouble;
    private bool isBusy;
    private bool isSyncingToggle;
    private bool isClosed;

    public static Task Show(XamlRoot root, AppModel model, Place place) =>
        Menus.Show(new PeerHostDialog(root, model, place).dialog);

    private PeerHostDialog(XamlRoot root, AppModel model, Place place)
    {
        (this.root, this.model, this.place) = (root, model, place);

        runningSwitch = new ToggleSwitch
        {
            OnContent = "已开启",
            OffContent = "已关闭",
            MinWidth = 0,
        };
        runningSwitch.Toggled += (_, _) =>
        {
            if (!isSyncingToggle) _ = ToggleHostAsync(runningSwitch.IsOn);
        };

        container.Width = Menus.Wide(root, 440, 14);
        dialog = Menus.Dialog(root, $"让别的设备连“{place.Name}”", Rows.Scroll(container.With(it => it.Margin = new Thickness(0, 0, 14, 0))));
        dialog.CloseButtonText = "完成";

        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        timer.Tick += (_, _) => _ = PollStatusAsync();

        dialog.Opened += (_, _) =>
        {
            _ = InitAsync();
            timer.Start();
        };
        dialog.Closed += (_, _) =>
        {
            isClosed = true;
            timer.Stop();
            _ = model.Attempt(() => model.Library.ClosePeerPairing(place.Id));
        };

        Render();
    }

    private async Task InitAsync()
    {
        isBusy = true;
        trouble = null;
        Render();
        try
        {
            snapshot = await model.Library.OpenPeerPairing(place.Id);
        }
        catch (Exception error)
        {
            trouble = error.Message;
            try
            {
                snapshot = await model.Library.PeerHostStatus(place.Id);
            }
            catch
            {
            }
        }
        isBusy = false;
        if (!isClosed) Render();
    }

    private async Task PollStatusAsync()
    {
        if (isClosed || isBusy) return;
        try
        {
            var fresh = await model.Library.PeerHostStatus(place.Id);
            if (!isClosed && fresh != snapshot)
            {
                snapshot = fresh;
                Render();
            }
        }
        catch
        {
        }
    }

    private async Task ToggleHostAsync(bool turnOn)
    {
        isBusy = true;
        trouble = null;
        Render();
        try
        {
            snapshot = turnOn
                ? await model.Library.OpenPeerPairing(place.Id)
                : await model.Library.StopPeerHost(place.Id);
        }
        catch (Exception error)
        {
            trouble = error.Message;
        }
        isBusy = false;
        if (!isClosed) Render();
    }

    private async Task RefreshQrAsync()
    {
        isBusy = true;
        trouble = null;
        try
        {
            snapshot = await model.Library.OpenPeerPairing(place.Id);
        }
        catch (Exception error)
        {
            trouble = error.Message;
        }
        isBusy = false;
        if (!isClosed) Render();
    }

    private async Task AnswerPairingAsync(string session, bool matched)
    {
        isBusy = true;
        trouble = null;
        Render();
        try
        {
            snapshot = await model.Library.ApprovePeerPairing(place.Id, session, matched);
        }
        catch (Exception error)
        {
            trouble = error.Message;
        }
        isBusy = false;
        if (!isClosed) Render();
    }

    private async Task RemovePeerAsync(string spki)
    {
        isBusy = true;
        trouble = null;
        try
        {
            snapshot = await model.Library.RemovePairedPeer(spki, place.Id);
        }
        catch (Exception error)
        {
            trouble = error.Message;
        }
        isBusy = false;
        if (!isClosed) Render();
    }

    private void DetachSwitch()
    {
        if (runningSwitch.Parent is Panel panel) panel.Children.Remove(runningSwitch);
    }

    private void Render()
    {
        container.Children.Clear();
        DetachSwitch();

        isSyncingToggle = true;
        runningSwitch.IsOn = snapshot.IsRunning;
        runningSwitch.IsEnabled = !isBusy;
        isSyncingToggle = false;

        container.Children.Add(Make.Line(
            "*,Auto", 12,
            Make.Words("允许别的设备连接", Voice.Ui, 14.5, 500),
            runningSwitch));

        if (snapshot.CooldownSeconds > 0)
        {
            container.Children.Add(Card(
                Make.Words($"配对连续三次不一致，冷却 {snapshot.CooldownSeconds} 秒后再试", Voice.Ui, 13.5, use: Use.Bad, lines: 2)));
        }

        if (snapshot.PendingSession is { } session && snapshot.PendingCode is { } code)
        {
            var peerName = string.IsNullOrWhiteSpace(snapshot.PendingPeerName) ? "另一台设备" : snapshot.PendingPeerName;
            var codeCard = Make.Column(
                10,
                Make.Words($"核对与“{peerName}”的六位数字", Voice.Ui, 13.5, 600),
                Make.Words(PeerSAS.Grouped(code), Voice.Mono, 28, 700, Use.Accent).With(it => it.HorizontalAlignment = HorizontalAlignment.Center),
                Make.Row(
                    10,
                    Press.Of("两边数字一样", () => _ = AnswerPairingAsync(session, true), isMain: true, isEnabled: !isBusy),
                    Press.Of("不一样", () => _ = AnswerPairingAsync(session, false), isEnabled: !isBusy)));
            container.Children.Add(Card(codeCard));
        }

        if (snapshot.IsRunning)
        {
            var qrColumn = new StackPanel { Spacing = 10 };
            if (snapshot.QrLink is { } qrLink && BuildQrElement(qrLink, 212) is { } qrBox)
            {
                qrBox.HorizontalAlignment = HorizontalAlignment.Center;
                qrColumn.Children.Add(qrBox);
                qrColumn.Children.Add(Make.Row(
                    8,
                    Press.Of("换一张二维码", () => _ = RefreshQrAsync(), isEnabled: !isBusy),
                    Press.Of("复制连接码", () => Copier.Put(qrLink, isSecret: true))));
            }
            else if (snapshot.CooldownSeconds == 0)
            {
                qrColumn.Children.Add(Press.Of("显示配对二维码", () => _ = RefreshQrAsync(), isEnabled: !isBusy));
            }

            foreach (var addr in snapshot.HostAddresses)
            {
                var copyAddr = addr;
                qrColumn.Children.Add(Make.Line(
                    "*,Auto", 8,
                    Make.Words(addr, Voice.Mono, 13).With(it => it.IsTextSelectionEnabled = true),
                    Press.Of("复制", () => Copier.Put(copyAddr))));
            }
            container.Children.Add(Card(qrColumn));
        }

        if (snapshot.Spki.Length >= 16)
        {
            var shortFp = $"{snapshot.Spki[..8]}…{snapshot.Spki[^8..]}";
            container.Children.Add(Make.Line(
                "Auto,*", 10,
                Make.Words("本机指纹", Voice.Ui, 13, use: Use.Ink3),
                Make.Words(shortFp, Voice.Mono, 12.5, use: Use.Ink2).With(it => it.IsTextSelectionEnabled = true)));
        }

        var peersCol = new StackPanel { Spacing = 8 };
        peersCol.Children.Add(Make.Words("已配对的设备", Voice.Ui, 13.5, 600, Use.Ink2));
        if (snapshot.PairedPeers.Count == 0)
        {
            peersCol.Children.Add(Make.Words("还没有配对过的设备", Voice.Ui, 13.5, use: Use.Ink3));
        }
        else
        {
            foreach (var peer in snapshot.PairedPeers)
            {
                var spki = peer.Spki;
                var fp = spki.Length >= 16 ? $"{spki[..8]}…{spki[^8..]}" : spki;
                peersCol.Children.Add(Make.Line(
                    "*,Auto", 10,
                    Make.Column(2, Make.Words(peer.Name, Voice.Ui, 14, 500), Make.Words(fp, Voice.Mono, 12, use: Use.Ink3)),
                    Press.Of("移除", () => _ = RemovePeerAsync(spki), isEnabled: !isBusy)));
            }
        }
        container.Children.Add(Card(peersCol));

        if (trouble is { Length: > 0 } err)
        {
            container.Children.Add(Make.Words(err, Voice.Ui, 13.5, use: Use.Bad, lines: 4));
        }
    }

    private static Border Card(UIElement child) => new()
    {
        Child = child,
        Padding = new Thickness(12),
        Background = Worn.Brush(Use.Sunk),
        CornerRadius = new CornerRadius(Worn.Skin.Radius),
    };

    private static Border? BuildQrElement(string text, double targetSize)
    {
        QrCode qr;
        try
        {
            qr = QrCode.Encode(text);
        }
        catch
        {
            return null;
        }
        var totalModules = qr.Size + 8;
        var cell = Math.Max(2, Math.Floor(targetSize / totalModules));
        var actualSize = cell * totalModules;
        var geo = new PathGeometry();
        for (var y = 0; y < qr.Size; y++)
        {
            var x = 0;
            while (x < qr.Size)
            {
                if (!qr[x, y])
                {
                    x++;
                    continue;
                }
                var start = x;
                while (x < qr.Size && qr[x, y]) x++;
                var left = (start + 4) * cell;
                var right = (x + 4) * cell;
                var top = (y + 4) * cell;
                var bottom = (y + 5) * cell;
                var fig = new PathFigure { StartPoint = new Point(left, top), IsClosed = true, IsFilled = true };
                fig.Segments.Add(new LineSegment { Point = new Point(right, top) });
                fig.Segments.Add(new LineSegment { Point = new Point(right, bottom) });
                fig.Segments.Add(new LineSegment { Point = new Point(left, bottom) });
                geo.Figures.Add(fig);
            }
        }
        var path = new Path
        {
            Data = geo,
            Fill = Worn.Brush(Tone.Black),
            Width = actualSize,
            Height = actualSize,
        };
        return new Border
        {
            Child = path,
            Background = Worn.Brush(Tone.White),
            CornerRadius = new CornerRadius(Worn.Skin.Radius),
            Width = actualSize,
            Height = actualSize,
        };
    }
}
