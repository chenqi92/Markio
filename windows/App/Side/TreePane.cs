using Markio.Design;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace Markio.Ui.Side;

/// <summary>文件树：收藏、最近打开、一层一层的文件夹。点、选、就地起名、拖着挪都在这里，规矩在 <see cref="TreeState"/>。</summary>
internal sealed partial class TreePane : UserControl, IPart
{
    private const string Parcel = "Markio.Files";

    private readonly AppModel model;
    private readonly Hands hands;
    private readonly FixedRows rows = new(SideRow.High);
    private readonly TreeMenu menu;

    /// <summary>正拖着的几个，和要放进去的那个文件夹。</summary>
    private IReadOnlyList<Where> dragging = [];
    private Where? goal;

    /// <summary>连着打的几个字，和上一个是什么时候打的。</summary>
    private (string Letters, long At) typed = ("", 0);

    private readonly Taps taps;

    private TreeState Tree => model.Side.Tree;

    public TreePane(AppModel model, Hands hands)
    {
        (this.model, this.hands, menu, taps) = (model, hands, new TreeMenu(model, hands), new Taps(this));
        (Content, IsTabStop, UseSystemFocusVisuals, TabFocusNavigation) = (rows, true, false, KeyboardNavigationMode.Once);
        (HorizontalContentAlignment, VerticalContentAlignment) = (HorizontalAlignment.Stretch, VerticalAlignment.Stretch);
        this.Named("文件");
        Tree.Changed += Build;
        model.Moved += Build;
        Loaded += (_, _) => Build();
        CharacterReceived += (_, args) => Type(args);
        GotFocus += (_, _) => Ring(FocusState == FocusState.Keyboard || isRinged);
        LostFocus += (_, _) => Ring(false);
        Drops();
        Menus.Context(rows, menu.Blank);
    }

    public void Leave()
    {
        Tree.Changed -= Build;
        model.Moved -= Build;
    }

    /// <summary>键盘停在这里，F2 是改名。</summary>
    public bool IsHeld => FocusManager.GetFocusedElement(XamlRoot) is DependencyObject at && (ReferenceEquals(at, this) || at is TextBox { Tag: Naming });

    public void Enter() => Focus(FocusState.Programmatic);

    // 摆

    private void Build()
    {
        var all = Tree.Rows;
        rows.Show(all.Count, at => Key(all[at]), at => Ringed(all[at]));
        if (Tree.Goal is not { } to) return;
        for (var at = 0; at < all.Count; at++)
        {
            if (all[at].Key != to) continue;
            rows.Reveal(at);
            Tree.Arrived();
            break;
        }
    }

    /// <summary>键盘走到了树里，停着的那一行描一圈。鼠标点的不描。</summary>
    private bool isRinged;

    private void Ring(bool isOn)
    {
        if (isRinged == isOn) return;
        isRinged = isOn;
        Build();
    }

    /// <summary>看得见的样子。和上次一样的行不重搭。</summary>
    private object Key(TreeRow row) => (Face(row), isRinged && Tree.Lead == row.Key);

    private object Face(TreeRow row) => row switch
    {
        TreeRow.Head head => (row, Tree.IsShut(head.Part)),
        TreeRow.OfRecent recent => (row.Key, recent.Recent.Path, Tree.IsPicked(row), model.Doc == recent.Recent.Id, Tree.Twins.Contains(row.Name)),
        TreeRow.OfStar star => (row, Tree.IsPicked(row), Tree.Twins.Contains(row.Name)),
        TreeRow.OfFile file => (row.Key, file.Depth, file.IsOpen, file.Node.IsAway || file.Node.IsLater, Tree.IsPicked(row), IsNamed(row), IsHere(file), goal == row.Where, DocMeta(file)),
        TreeRow.OfPlace place => (place.Place, place.IsOpen, Tree.IsPicked(row), goal == row.Where),
        _ => (row, Tree.Naming),
    };

    private bool IsNamed(TreeRow row) => Tree.Naming is Naming.Old old && old.Where == row.Where;

    /// <summary>正开着的就是它。文字文件在书架里没有编号，照位置认。</summary>
    private bool IsHere(TreeRow.OfFile file) => model.Doc is { } id && (file.Node.Doc == id || model.Known(id) is { } card && card.Place == file.Place && card.Path == file.Node.Path);

    private (DocColor?, bool) DocMeta(TreeRow.OfFile file) =>
        file.Node.Doc is { } id && model.Card(id) is { } card ? (card.Color, card.IsPinned) : (null, false);

    private Grid Ringed(TreeRow own)
    {
        var row = Row(own);
        if (isRinged && Tree.Lead == own.Key) row.Children.Add(Frame());
        return row;
    }

    private static Border Frame() => new()
    {
        BorderBrush = Worn.Brush(Use.Accent), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(Math.Min(Worn.Skin.Radius, 7)), Margin = new Thickness(8, 0.5, 8, 0.5), IsHitTestVisible = false,
    };

    private Grid Row(TreeRow row)
    {
        var isOn = Tree.IsPicked(row);
        switch (row)
        {
            case TreeRow.Head head:
                var words = Make.Words(head.Part switch { TreePart.Stars => "收藏", TreePart.Recents => "最近", _ => "文件" }, Voice.Ui, 12, 600, Use.SideInk2);
                var line = Make.Row(3, words, SideRow.Arrow(!Tree.IsShut(head.Part), size: 13));
                (line.Margin, line.VerticalAlignment) = (new Thickness(16, 6, 0, 0), VerticalAlignment.Center);
                var title = new Grid { Children = { line }, Background = Worn.Brush(Tone.White.Faded(0)) };
                title.Tapped += (_, _) => Tree.Toggle(head.Part);
                return title.Told(words.Text, Tree.IsShut(head.Part) ? "收着" : "展开着");
            case TreeRow.OfStar star:
                return Wired(SideRow.Of(SideRow.Mark(star.Star.IsFolder ? Glyph.Folder : SideRow.GlyphOf(FileNode.KindOf(star.Star.Path)), isOn), Names(star.Name, isOn, false, star.Star.Path), isOn: isOn, end: Make.Icon(Glyph.Star, 11, Use.SideInk2)), row, () => Open(star));
            case TreeRow.OfRecent recent:
                return Wired(SideRow.Of(SideRow.Mark(SideRow.GlyphOf(FileNode.KindOf(recent.Recent.Path)), isOn), Names(recent.Name, isOn, model.Doc == recent.Recent.Id, recent.Recent.Path), isOn: isOn), row, () => model.Glance(recent.Recent.Id));
            case TreeRow.OfPlace own:
                return Goal(Wired(SideRow.Of(SideRow.Mark(PlaceViews.Glyph(own.Place), isOn), SideRow.Name(own.Place.Name, isOn, isStrong: true), isOn: isOn, end: new PlaceMark(model, own.Place.Id), arrow: SideRow.Arrow(own.IsOpen)), row, () => Tree.Toggle(row.Where!)), row);
            case TreeRow.OfFile file:
                var isFolder = file.Node.Kind == FileKind.Folder;
                var name = IsNamed(row) ? Field(model.NameToEdit(row.Where!), isFolder) : (FrameworkElement)SideRow.Name(file.Name, isOn, IsHere(file));
                if (file.Node.IsAway || file.Node.IsLater) name.Opacity = 0.55;
                var cardMeta = file.Node.Doc is { } docId ? model.Card(docId) : null;
                FrameworkElement? endBadge = cardMeta is { Color: not null } or { IsPinned: true }
                    ? Make.Row(4, cardMeta.IsPinned ? Make.Icon(Glyph.Pin, 11, Use.SideInk2) : null, DocColorVisuals.Dot(cardMeta.Color, 6))
                    : null;
                return Goal(Wired(SideRow.Of(SideRow.Mark(SideRow.GlyphOf(file.Node.Kind), isOn), name, file.Depth, isOn, end: endBadge, arrow: isFolder ? SideRow.Arrow(file.IsOpen) : null), row, isFolder ? () => Tree.Toggle(row.Where!) : () => _ = hands.Open(row.Where!, isPassing: true)), row);
            default:
                var isNew = Tree.Naming is Naming.New { IsFolder: true };
                return SideRow.Of(SideRow.Mark(isNew ? Glyph.Folder : Glyph.Doc), Field(isNew ? "新建文件夹" : "未命名", isFolder: true), row is TreeRow.Fresh fresh ? fresh.Depth : 0, isOn: true);
        }
    }

    /// <summary>名字一样的两个，后面跟上在哪个文件夹。</summary>
    private FrameworkElement Names(string name, bool isOn, bool isStrong, string path)
    {
        var words = SideRow.Name(name, isOn, isStrong);
        if (!Tree.Twins.Contains(name) || Path.GetDirectoryName(path)?.Replace('\\', '/') is not { Length: > 0 } folder) return words;
        return Make.Line("Auto,*", 6, words, Make.Words(folder, Voice.Ui, 12, use: isOn ? Use.SideWashInk : Use.SideInk2));
    }

    /// <summary>要放进去的那个文件夹，描一圈。</summary>
    private Grid Goal(Grid row, TreeRow own)
    {
        if (goal is null || goal != own.Where) return row;
        row.Children.Add(Frame());
        return row;
    }

    // 点

    private static bool IsHeldDown(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    private Grid Wired(Grid row, TreeRow own, Action open)
    {
        row.Hovers().Told(own.Name, Status(own));
        taps.Wire(row, () =>
        {
            if (IsNamed(own)) return;
            Focus(FocusState.Pointer);
            var isAlt = IsHeldDown(VirtualKey.Menu);
            var reach = IsHeldDown(VirtualKey.Control) ? Reach.Toggle : IsHeldDown(VirtualKey.Shift) ? Reach.Extend : Reach.Only;
            Tree.Pick(own, reach);
            // 按住 Alt 准备双击开新窗口时，第一下只选中，不换掉当前窗口正看着的那篇。
            if (reach == Reach.Only && !isAlt) open();
        }, () =>
        {
            if (IsHeldDown(VirtualKey.Menu))
            {
                switch (own)
                {
                    case TreeRow.OfFile { Node.Kind: not FileKind.Folder }: hands.Apart(own.Where!); break;
                    case TreeRow.OfStar { Star.IsFolder: false } star: hands.Apart(new Where(star.Star.Place, star.Star.Path)); break;
                    case TreeRow.OfRecent recent: hands.Apart(recent.Recent.Id); break;
                }
                return;
            }
            // 点第一下已经打开了，再点一下是把它固定住。
            if (own is TreeRow.OfFile { Node.Kind: not FileKind.Folder }) hands.KeepOpen(own.Where!);
            else if (own is TreeRow.OfRecent && model.Doc is { } id) model.Tabs.Keep(id);
        });
        Menus.Context(row, () =>
        {
            // 菜单收起来以后，键盘还在树里。
            Focus(FocusState.Pointer);
            if (!Tree.IsPicked(own)) Tree.Pick(own);
            return menu.Of(own);
        });
        if (own is TreeRow.OfFile && !IsNamed(own)) Carry(row, own);
        return row;
    }

    private string Status(TreeRow row) => string.Join('，', ((string?[])[Tree.IsPicked(row) ? "选中" : null, row switch
    {
        TreeRow.OfFile { Node.Kind: FileKind.Folder, IsOpen: var isOpen } => isOpen ? "展开着" : "收着",
        TreeRow.OfPlace place => place.IsOpen ? "展开着" : "收着",
        TreeRow.OfFile { Node.IsAway: true } or TreeRow.OfFile { Node.IsLater: true } => "还没下载",
        _ => null,
    }]).OfType<string>());

    private void Open(TreeRow.OfStar star)
    {
        var own = new Where(star.Star.Place, star.Star.Path);
        if (!star.Star.IsFolder)
        {
            _ = hands.Open(own, isPassing: true);
            return;
        }
        Tree.Reveal(own);
        Tree.Set(own, true);
    }

    // 键盘

    protected override void OnKeyDown(KeyRoutedEventArgs args)
    {
        base.OnKeyDown(args);
        if (args.Handled || args.OriginalSource is TextBox) return;
        var isShift = IsHeldDown(VirtualKey.Shift);
        if (IsHeldDown(VirtualKey.Control) || IsHeldDown(VirtualKey.Menu)) return;
        args.Handled = true;
        switch (args.Key)
        {
            case VirtualKey.Down: Tree.Move(1, isShift); break;
            case VirtualKey.Up: Tree.Move(-1, isShift); break;
            case VirtualKey.Right: Tree.GoIn(); break;
            case VirtualKey.Left: Tree.GoOut(); break;
            case VirtualKey.Home: Tree.MoveToEnd(isBottom: false); break;
            case VirtualKey.End: Tree.MoveToEnd(isBottom: true); break;
            case VirtualKey.PageDown or VirtualKey.PageUp:
                for (var step = 0; step < rows.Page; step++) Tree.Move(args.Key == VirtualKey.PageDown ? 1 : -1);
                break;
            case VirtualKey.Enter when Tree.LeadRow is { } row: this.After(() => Enter(row)); break;
            case VirtualKey.F2 when Tree.LeadRow?.Where is { } own: model.StartRenaming(own); break;
            case VirtualKey.Delete when Tree.Picked is { Count: > 0 } picked: _ = hands.Trash(picked); break;
            case VirtualKey.Application or VirtualKey.F10 when Tree.LeadRow is { } row: menu.Of(row)?.ShowAt(this); break;
            default: args.Handled = false; return;
        }
        Ring(true);
        if (Tree.LeadRow is { } lead) Read($"{lead.Name} {Status(lead)}");
    }

    private void Enter(TreeRow row)
    {
        switch (row)
        {
            case TreeRow.OfFile { Node.Kind: not FileKind.Folder }: _ = hands.Open(row.Where!); break;
            case TreeRow.OfStar star: Open(star); break;
            case TreeRow.OfRecent recent: model.Show(recent.Recent.Id); break;
            case TreeRow.OfFile or TreeRow.OfPlace: Tree.Toggle(row.Where!); break;
        }
    }

    /// <summary>键盘停在整棵树上，停到了哪一行要另外念。</summary>
    private void Read(string words) =>
        FrameworkElementAutomationPeer.FromElement(this)?.RaiseNotificationEvent(AutomationNotificationKind.ActionCompleted, AutomationNotificationProcessing.MostRecent, words, "tree");

    /// <summary>打字跳到以它开头的那一个，停久了从头打。</summary>
    private void Type(CharacterReceivedRoutedEventArgs args)
    {
        if (args.OriginalSource is TextBox || char.IsControl(args.Character) || IsHeldDown(VirtualKey.Control) || IsHeldDown(VirtualKey.Menu)) return;
        var now = Environment.TickCount64;
        typed = (now - typed.At > 1000 ? args.Character.ToString() : typed.Letters + args.Character, now);
        Tree.Jump(typed.Letters);
        args.Handled = true;
    }

    // 就地起名

    private TextBox Field(string name, bool isFolder)
    {
        var naming = Tree.Naming;
        var field = new Platform.Field
        {
            Text = name, FontSize = SideRow.Size, FontFamily = Worn.Family(Voice.Ui), Padding = new Thickness(5, 2, 5, 2), MinHeight = 0, Height = 25, MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, IsSpellCheckEnabled = false,
            BorderThickness = new Thickness(1), Margin = new Thickness(-6, 0, -4, 0), Tag = naming,
        }.Named("名字");
        var isDone = false;
        field.Loaded += (_, _) =>
        {
            field.Focus(FocusState.Programmatic);
            // 带扩展名的只选前面，直接打字不会把扩展名冲掉。
            var stem = isFolder ? name.Length : Math.Max(0, name.LastIndexOf('.'));
            field.Select(0, stem == 0 ? name.Length : stem);
        };
        field.PreviewKeyDown += (_, args) =>
        {
            // 正拼着的回车、退出是输入法的。
            if (args.Key is not (VirtualKey.Enter or VirtualKey.Escape)) return;
            args.Handled = true;
            if (args.Key == VirtualKey.Enter)
            {
                _ = Finish(isLeaving: false);
                return;
            }
            isDone = true;
            Tree.Naming = null;
            Focus(FocusState.Programmatic);
        };
        field.LostFocus += (_, _) => _ = Finish(isLeaving: true);
        return field;

        async Task Finish(bool isLeaving)
        {
            if (isDone || Tree.Naming != naming) return;
            isDone = true;
            // 没起成的留着再改；点到别处去了还没起成，就算了。
            if (!await model.Named(field.Text))
            {
                isDone = false;
                if (isLeaving && Tree.Naming == naming) Tree.Naming = null;
                return;
            }
            if (!isLeaving && naming is Naming.Old or Naming.New { IsFolder: true }) Focus(FocusState.Programmatic);
        }
    }

    // 拖

    private void Carry(Grid row, TreeRow own)
    {
        row.CanDrag = true;
        row.DragStarting += (_, args) =>
        {
            if (!Tree.IsPicked(own)) Tree.Pick(own);
            dragging = Tree.Picked;
            args.Data.SetData(Parcel, string.Join('\n', dragging.Select(it => it.Path)));
            args.Data.RequestedOperation = DataPackageOperation.Move;
            args.AllowedOperations = DataPackageOperation.Move;
        };
        row.DropCompleted += (_, _) =>
        {
            dragging = [];
            Aim(null);
        };
    }

    private void Aim(Where? now)
    {
        if (goal == now) return;
        goal = now;
        Build();
    }

    /// <summary>鼠标在哪个文件夹上。放在文件上，就是它在的那个文件夹；空着的地方是正看着的来源。</summary>
    private Where? Room(DragEventArgs args)
    {
        var at = rows.At(args.GetPosition(rows.Floor).Y);
        if (at < 0) return Tree.Place is { } place ? new Where(place, "") : null;
        return Tree.Rows[at] switch
        {
            TreeRow.OfFile { Node.Kind: not FileKind.Folder } file => file.Where!.Above,
            var row => row.Where,
        };
    }

    private void Drops()
    {
        AllowDrop = true;
        DragOver += (_, args) =>
        {
            var room = Room(args);
            var isMine = dragging.Count > 0 && args.DataView.Contains(Parcel);
            var operation = room is null ? DataPackageOperation.None
                : isMine ? model.CanMove(dragging, room) ? DataPackageOperation.Move : DataPackageOperation.None
                : args.DataView.Contains(StandardDataFormats.StorageItems) && model.CanWrite(room.Place) ? DataPackageOperation.Copy : DataPackageOperation.None;
            args.AcceptedOperation = operation;
            args.Handled = true;
            Aim(operation == DataPackageOperation.None ? null : room);
        };
        DragLeave += (_, _) => Aim(null);
        Drop += (_, args) =>
        {
            args.Handled = true;
            var (room, files) = (Room(args), dragging);
            Aim(null);
            if (room is null) return;
            if (files.Count > 0 && args.DataView.Contains(Parcel))
            {
                dragging = [];
                _ = model.Attempt(() => model.Move(files, room));
                return;
            }
            if (!args.DataView.Contains(StandardDataFormats.StorageItems) || !model.CanWrite(room.Place)) return;
            var wait = args.GetDeferral();
            _ = model.Attempt(async () =>
            {
                try
                {
                    await model.Bring([.. (await args.DataView.GetStorageItemsAsync()).Select(it => it.Path).Where(it => it.Length > 0)], room);
                }
                finally
                {
                    wait.Complete();
                }
            });
        };
    }
}
