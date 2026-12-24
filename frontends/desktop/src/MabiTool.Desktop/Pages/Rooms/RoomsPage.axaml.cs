using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using MabiTool.Desktop.Localization;

namespace MabiTool.Desktop.Pages.Rooms;

public sealed partial class RoomsPage : UserControl, MabiTool.Desktop.Infrastructure.IReleasablePageView
{
    /// <summary>外框保留模型、释放界面前：解除本界面对模型的订阅与交给模型的回调。</summary>
    public void ReleaseView()
    {
        if (model is not null) model.PickRequested -= OnPickRequested;
        model = null;
    }

    private TopLevel? host;
    private RoomsPageModel? model;

    public RoomsPage()
    {
        InitializeComponent();
        RosterReorder.Attach(EnsembleRows.List, () => DataContext as RoomsPageModel);
        // 成员表按成员标识恢复所选行；行上右键先给行菜单（合奏且房主连接时），其余时候是表格的复制菜单。
        EnsembleRows.RowKey = row => (row as RosterRow)?.Id;
        EmoteRows.RowKey = row => (row as RosterRow)?.Id;
        EnsembleRows.RowContextRequested += OnRowContext;
        // 输入框在按回车或离开时提交（昵称、地址、倒计时、时长、尾音、时间微调）。
        foreach (var (box, commit) in new (TextBox, Action<RoomsPageModel, TextBox>)[]
                 {
                     (NicknameBox, (page, _) => page.CommitConnection()), (InvitationBox, (_, _) => { }),
                     (EndpointBox, (page, _) => page.CommitConnection()),
                     (CountdownBox, (page, _) => page.CommitNumber("countdown")), (DurationBox, (page, _) => page.CommitNumber("duration")),
                     (TailBox, (page, _) => page.CommitNumber("tail")), (OffsetBox, (page, box) => page.OffsetText = box.Text ?? string.Empty)
                 })
        {
            box.LostFocus += (_, _) => { if (DataContext is RoomsPageModel page) commit(page, box); };
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter || DataContext is not RoomsPageModel page) return;
                e.Handled = true;
                commit(page, box);
            };
        }
        LanAddressBox.LostFocus += (_, _) => (DataContext as RoomsPageModel)?.CommitConnection();
        // 状态卡的详情区按页面高度给出上限（原工具状态卡最多占窗口一半），矮窗口里成员与设置卡片仍有空间。
        SizeChanged += (_, e) => StatusDetails.MaxHeight = Math.Clamp(e.NewSize.Height * 0.2, 60, 260);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (model is not null) model.PickRequested -= OnPickRequested;
        model = DataContext as RoomsPageModel;
        if (model is not null) model.PickRequested += OnPickRequested;
    }

    // 录入按键时在窗口层先于其他控件拿到按键，空格、回车也不会被当成点击；Esc 关闭打开的二级层。
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        host = TopLevel.GetTopLevel(this);
        host?.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        host?.RemoveHandler(KeyDownEvent, OnKeyDown);
        host = null;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not RoomsPageModel page) return;
        if (page.OnKey(e.Key, e.KeyModifiers)) e.Handled = true;
        else if (e.Key == Key.Escape && (page.LanGuideOpen || page.AdvancedOpen))
        {
            page.CloseLayerCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnLayerBackdrop(object? sender, PointerPressedEventArgs e) => (DataContext as RoomsPageModel)?.CloseLayerCommand.Execute(null);

    private async void OnPickRequested(object? sender, string slot)
    {
        if (DataContext is not RoomsPageModel page) return;
        var hint = this.TryFindResource("R.PickOverlay", ActualThemeVariant, out var text) ? text as string ?? string.Empty : string.Empty;
        await page.PickAsync(slot, area => ButtonPickerWindow.PickAsync(area, hint, this));
    }

    private void OnRowMenu(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: RosterRow row } control) OpenMenu(control, row);
    }

    private void OnRowContext(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is Control { DataContext: RosterRow row } control && OpenMenu(control, row)) e.Handled = true;
    }

    // 行菜单（原工具 RosterMenuOpening）：只在合奏且房主连接时出现。
    private bool OpenMenu(Control anchor, RosterRow row)
    {
        if (DataContext is not RoomsPageModel page || !page.IsEnsemble || !page.IsHost || !page.Data.RoomConnected) return false;
        var editable = page.CanEditRoster;
        string Text(string key) => this.TryFindResource(key, ActualThemeVariant, out var value) ? value as string ?? key : key;
        MenuItem Item(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            item.Click += (_, _) => action();
            return item;
        }
        var items = new List<Control>
        {
            Item(Text(row.Selected ? "R.MenuDeselect" : "R.MenuSelect"), () => page.EditCell(row, "selected", row.Selected ? "false" : "true"), page.CanSelect),
            Item(Text("R.MenuConductor"), () => page.SetConductor(row), page.CanSelectConductor && row.Id != page.Data.Room?.LeaderId)
        };
        var characters = new MenuItem { Header = Text("R.MenuCharacter") };
        var choices = page.Characters.Select(character => (Control)Item(UiText.Pick($"{character.Nickname} · 区服 {character.RealmId}",
            $"{character.Nickname} · 區服 {character.RealmId}"), () => page.BindCharacter(row, character))).ToList();
        if (choices.Count == 0) choices.Add(new MenuItem { Header = Text("R.MenuNoCharacter"), IsEnabled = false });
        choices.Add(Item(Text("R.MenuUnbind"), () => page.BindCharacter(row, null)));
        characters.ItemsSource = choices;
        items.Add(characters);
        // 加入同一个人的几位之间可以调整先后。
        var same = page.Rows.Where(item => item.Member.Group == row.Member.Group && !item.Member.Initiator).OrderBy(item => item.Member.Order).ToList();
        var index = same.FindIndex(item => item.Id == row.Id);
        if (index > 0) items.Add(Item(Text("R.MenuUp"), () => page.MoveInGroup(row, -1), editable));
        if (index >= 0 && index < same.Count - 1) items.Add(Item(Text("R.MenuDown"), () => page.MoveInGroup(row, 1), editable));
        if (!row.IsSelf)
        {
            items.Add(new Separator());
            items.Add(Item(Text("R.MenuKick"), () => page.Kick(row)));
        }
        var menu = new ContextMenu { ItemsSource = items, Placement = PlacementMode.Pointer };
        menu.Open(anchor);
        return true;
    }
}
