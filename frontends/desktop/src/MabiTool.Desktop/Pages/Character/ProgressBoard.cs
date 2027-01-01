using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using MabiTool.Desktop.Controls;
using static MabiTool.Desktop.Localization.UiText;

namespace MabiTool.Desktop.Pages.Character;

/// <summary>
/// “任务进度”表：第一行是两个重置倒计时；竖排时每个角色一列，行依次为银币、贡品、金币、日常块与周常块，横排时行列对调，一行一个角色。
/// 日常与周常各有底色与图标颜色；完成为绿色实心圆，没做为灰色空心圆，不止一次的任务写还剩几次；
/// 个别项目没读到的写“?”，还没读到的角色写“未读取”。
/// 主次：数字用窄体大号，名称与说明用小号次要色，文字与数字一眼分开。
/// 角色页与浮窗共用，颜色由使用处给出。数据变了才重建，倒计时每秒只改文字。浮窗里玩家改了大小时整张表等比缩放，
/// 并按外框的宽高在竖排与横排之间取放得更大的一种；没改过大小时为竖排。角色页的卡片按宽度选排法，各列铺满卡片。
/// </summary>
public sealed class ProgressBoard : UserControl
{
    private const double TagWidth = 18, TaskHeight = 20, AmountHeight = 22, BlockGap = 6, ColumnWidth = 40, SpreadWidth = 52, IconSize = 19;
    // 横排：角色一行的高度、任务一列的最小宽度、表头（块名一行、图标与最多两行名称）的高度。
    private const double PersonHeight = 22, AcrossWidth = 36, AcrossTitle = 18, AcrossHeader = 48;
    /// <summary>数字的字体：系统自带的窄体，没有时（其他平台）与汉字部分用界面字体。</summary>
    private static readonly FontFamily NumberFont = new("Bahnschrift, fonts:Moongate#Noto Sans SC, Noto Sans TC");

    public static readonly StyledProperty<ProgressBoardData?> DataProperty = AvaloniaProperty.Register<ProgressBoard, ProgressBoardData?>(nameof(Data));
    public static readonly StyledProperty<double> HeaderReserveProperty = AvaloniaProperty.Register<ProgressBoard, double>(nameof(HeaderReserve));
    public static readonly StyledProperty<IBrush> DailyProperty = AvaloniaProperty.Register<ProgressBoard, IBrush>(nameof(Daily), Solid("#FFD08A"));
    public static readonly StyledProperty<IBrush> WeeklyProperty = AvaloniaProperty.Register<ProgressBoard, IBrush>(nameof(Weekly), Solid("#7FB4FF"));
    public static readonly StyledProperty<IBrush> DoneProperty = AvaloniaProperty.Register<ProgressBoard, IBrush>(nameof(Done), Solid("#6EE7B7"));
    public static readonly StyledProperty<IBrush> FullProperty = AvaloniaProperty.Register<ProgressBoard, IBrush>(nameof(Full), Solid("#FF9C7F"));
    public static readonly StyledProperty<IBrush> TextProperty = AvaloniaProperty.Register<ProgressBoard, IBrush>(nameof(Text), Solid("#FFFFFF"));
    public static readonly StyledProperty<IBrush> MutedProperty = AvaloniaProperty.Register<ProgressBoard, IBrush>(nameof(Muted), Solid("#D5DAE8"));

    private static ImmutableSolidColorBrush Solid(string color) => new(Color.Parse(color));

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<(Decorator Host, DateTimeOffset At, AvaloniaProperty<IBrush> Color)> countdowns = [];

    public ProgressBoardData? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    /// <summary>第一行右侧留给浮窗按钮的宽度。</summary>
    public double HeaderReserve { get => GetValue(HeaderReserveProperty); set => SetValue(HeaderReserveProperty, value); }
    public IBrush Daily { get => GetValue(DailyProperty); set => SetValue(DailyProperty, value); }
    public IBrush Weekly { get => GetValue(WeeklyProperty); set => SetValue(WeeklyProperty, value); }
    public IBrush Done { get => GetValue(DoneProperty); set => SetValue(DoneProperty, value); }
    /// <summary>资源已到上限的数量。</summary>
    public IBrush Full { get => GetValue(FullProperty); set => SetValue(FullProperty, value); }
    public IBrush Text { get => GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public IBrush Muted { get => GetValue(MutedProperty); set => SetValue(MutedProperty, value); }
    /// <summary>此刻为横排（一行一个角色）。</summary>
    internal bool Across { get; private set; }

    /// <summary>当前时刻；测试可以替换。</summary>
    internal Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    public ProgressBoard() => timer.Tick += (_, _) => { if (IsEffectivelyVisible) Tick(); };

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DataProperty || change.Property == HeaderReserveProperty) Build();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e) { base.OnAttachedToVisualTree(e); Tick(); timer.Start(); }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) { timer.Stop(); base.OnDetachedFromVisualTree(e); }

    /// <summary>重写各倒计时的文字。</summary>
    internal void Tick()
    {
        var now = Clock();
        foreach (var (host, at, color) in countdowns)
        {
            var value = Remaining(at > now ? at - now : TimeSpan.Zero);
            if (host.Tag is string shown && shown == value) continue;
            host.Tag = value;
            // 一天之内每秒走动，只有数字：改文字就行；带“天、时”的一小时才变一次，重建。
            if (host.Child is TextBlock text && !value.Any(Wide)) text.Text = value;
            else host.Child = Figure(value, 14, color, ticking: true);
        }
    }

    // 浮窗：外框大小由玩家定下时才有确定的宽高，取放得更大的一种；按内容显示（没有改过大小）时保持竖排。
    // 角色页：高度不限，卡片宽度放得下横排就横排；比竖排还窄时整张表缩小。两种排法差不多大时不来回切换。
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Data is { HasColumns: true } data)
        {
            var (down, across) = Natural(data);
            bool wanted, shrink = false;
            if (HeaderReserve > 0) wanted = Prefer(down, across, availableSize);
            else { wanted = double.IsFinite(availableSize.Width) && availableSize.Width >= across.Width * 1.05; shrink = !wanted && availableSize.Width < TagWidth + 100 + SpreadWidth * data.Columns.Count; }
            // 测量过程中不换内容，排版之后再重建。
            if (wanted != Across || shrink != Shrunk)
                Dispatcher.UIThread.Post(() => { if (wanted != Across || shrink != Shrunk) { (Across, Shrunk) = (wanted, shrink); Build(); } }, DispatcherPriority.Loaded);
        }
        return base.MeasureOverride(availableSize);
    }

    private bool Shrunk { get; set; }

    /// <summary>竖排与横排大致的自然大小，只用来挑排法。</summary>
    private static (Size Down, Size Across) Natural(ProgressBoardData data)
    {
        int people = data.Columns.Count, tasks = data.Daily.Count + data.Weekly.Count, blocks = Math.Sign(data.Daily.Count) + Math.Sign(data.Weekly.Count);
        return (new(TagWidth + 86 + ColumnWidth * people, 35 + AmountHeight * data.Resources.Count + blocks * BlockGap + TaskHeight * tasks),
            new(58 + 40 * data.Resources.Count + blocks * BlockGap + AcrossWidth * tasks, AcrossTitle + AcrossHeader + PersonHeight * people));
    }

    private bool Prefer(Size down, Size across, Size area)
    {
        if (!double.IsFinite(area.Width) || !double.IsFinite(area.Height)) return false;
        double Fit(Size size) => Math.Min(area.Width / size.Width, Math.Max(1, area.Height - 24) / size.Height);
        return Across ? Fit(across) * 1.05 > Fit(down) : Fit(across) > Fit(down) * 1.05;
    }

    private void Build()
    {
        countdowns.Clear();
        if (Data is not { } data) { Content = null; return; }
        if (!data.HasColumns)
        {
            var message = Label(data.Message, 12, MutedProperty);
            message.TextWrapping = TextWrapping.Wrap; message.Margin = new Thickness(3, 2, HeaderReserve, 4);
            Content = message; return;
        }
        // 角色少时表格比两个倒计时加按钮还窄：倒计时改为上下两行，浮窗不被第一行撑宽，表格补到与第一行同宽。
        var overlay = HeaderReserve > 0; var narrow = overlay && !Across && data.Columns.Count < 6;
        // 角色页里各列均分卡片宽度；浮窗与缩小显示时按内容宽度，再整体缩放。
        var spread = !overlay && !Shrunk;
        var table = Across ? TableAcross(data, spread) : Table(data, spread);
        if (narrow) table.MinWidth = HeaderReserve + 104;
        Control body = !spread ? new Viewbox { Child = table, Stretch = Stretch.Uniform, StretchDirection = overlay ? StretchDirection.Both : StretchDirection.DownOnly, ClipToBounds = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top } : table;
        var header = Header(data, narrow);
        Grid.SetRow(body, 1);
        Content = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 3, Children = { header, body } };
        Tick();
    }

    // 浮窗被拉窄、一行放不下时倒计时自动换行，不伸到右上角的按钮下面。
    private Panel Header(ProgressBoardData data, bool narrow)
    {
        Panel header = narrow ? new StackPanel { Spacing = 1 } : new WrapPanel();
        header.Margin = new Thickness(3, narrow ? 2 : 4, HeaderReserve, narrow ? 0 : 2);
        header.HorizontalAlignment = HorizontalAlignment.Left;
        // 两个倒计时都不显示时，第一行仍给右上角的按钮留出高度。
        if (HeaderReserve > 0) header.MinHeight = 18;
        StackPanel Reset(string title, DateTimeOffset at, AvaloniaProperty<IBrush> color, string name)
        {
            var value = new Decorator { Name = name, VerticalAlignment = VerticalAlignment.Center };
            countdowns.Add((value, at, color));
            return new() { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 0, narrow ? 0 : 13, 0), Children = { Faint(Label(title, 11, MutedProperty)), value } };
        }
        if (data.Daily.Count > 0) header.Children.Add(Reset(Pick("日常重置", "日常重置"), data.DailyResetAt, DailyProperty, "DailyReset"));
        if (data.Weekly.Count > 0) header.Children.Add(Reset(Pick("周常重置", "週常重置"), data.WeeklyResetAt, WeeklyProperty, "WeeklyReset"));
        return header;
    }

    private Grid Table(ProgressBoardData data, bool spread)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Stretch };
        grid.ColumnDefinitions.Add(new(TagWidth, GridUnitType.Pixel));
        grid.ColumnDefinitions.Add(new(GridLength.Auto) { MinWidth = 86 });
        foreach (var _ in data.Columns) grid.ColumnDefinitions.Add(new(spread ? GridLength.Star : GridLength.Auto) { MinWidth = spread ? SpreadWidth : ColumnWidth });
        grid.ColumnDefinitions.Add(new(spread ? new GridLength(0) : GridLength.Star));
        int Row(double height) { grid.RowDefinitions.Add(new(height == 0 ? GridLength.Auto : new(height))); return grid.RowDefinitions.Count - 1; }
        void Put(Control control, int column, int row, int rowSpan = 1, int columnSpan = 1)
        {
            Grid.SetColumn(control, column); Grid.SetRow(control, row); Grid.SetRowSpan(control, rowSpan); Grid.SetColumnSpan(control, columnSpan);
            grid.Children.Add(control);
        }

        var names = Row(0);
        for (var i = 0; i < data.Columns.Count; i++)
        {
            var column = data.Columns[i];
            // 当前登录的角色：名字为强调色粗体，整列另垫一条浅底（见末尾），与分身一眼分得开。
            var name = Label(column.Name, 11, column.Current ? DailyProperty : TextProperty, column.Current ? FontWeight.Bold : FontWeight.Normal);
            name.TextAlignment = TextAlignment.Center; name.LineHeight = 13; name.Margin = new Thickness(5, 3, 5, 3);
            name.HorizontalAlignment = HorizontalAlignment.Center; name.VerticalAlignment = VerticalAlignment.Bottom;
            var host = new Border { Background = Brushes.Transparent, Child = name };
            ToolTip.SetTip(host, column.Tip); Put(host, i + 2, names);
        }
        // 昵称与下面内容之间的细线。
        var rule = Rule(); rule.Height = 1; rule.Margin = new Thickness(6, 0);
        Put(rule, 0, Row(5), columnSpan: data.Columns.Count + 3);
        foreach (var resource in data.Resources)
        {
            var row = Row(AmountHeight);
            Put(RowTitle(string.Empty, resource.Label, resource.Icon, null), 1, row);
            for (var i = 0; i < resource.Cells.Count; i++) Put(Amount(resource.Cells[i]), i + 2, row);
        }
        Block(Pick("日常", "日常"), DailyProperty, data.Daily, Pick("未读取", "未讀取"));
        Block(Pick("周常", "週常"), WeeklyProperty, data.Weekly, Pick("登录一次后显示", "登入一次後顯示"));
        for (var i = 0; i < data.Columns.Count; i++)
        {
            if (!data.Columns[i].Current) continue;
            Put(Band(new Thickness(0, 2, 0, 0)), i + 2, names, grid.RowDefinitions.Count);
        }
        return grid;

        void Block(string title, AvaloniaProperty<IBrush> color, IReadOnlyList<ProgressTaskRow> tasks, string unread)
        {
            if (tasks.Count == 0) return;
            Row(BlockGap);
            var first = grid.RowDefinitions.Count;
            foreach (var _ in tasks) Row(TaskHeight);
            Put(Tint(color), 0, first, tasks.Count, data.Columns.Count + 3);
            // 块名只用块的颜色写小字，不另铺底：块已经由底色与图标颜色分开。
            var tag = Faint(Label(Vertical(title), 11, color), 0.9);
            tag.LineHeight = 13; tag.TextAlignment = TextAlignment.Center; tag.HorizontalAlignment = HorizontalAlignment.Center; tag.Margin = new Thickness(4, 0, 0, 0);
            Put(tag, 0, first, tasks.Count);
            for (var t = 0; t < tasks.Count; t++)
            {
                Put(RowTitle(tasks[t].Prefix, tasks[t].Label, tasks[t].Icon, color), 1, first + t);
                for (var i = 0; i < data.Columns.Count; i++)
                    if (!data.Columns[i].Unread) Put(Cell(tasks[t].Cells[i]), i + 2, first + t);
            }
            for (var i = 0; i < data.Columns.Count; i++)
            {
                if (!data.Columns[i].Unread) continue;
                var text = Faint(Label(Vertical(unread), 11, MutedProperty));
                text.LineHeight = 14; text.TextAlignment = TextAlignment.Center; text.HorizontalAlignment = HorizontalAlignment.Center;
                Put(text, i + 2, first, tasks.Count);
            }
        }
    }

    // 横排：上方一行块名，其下每项资源、任务一列（图标在上、名称在下），再往下一行一个角色。
    private Grid TableAcross(ProgressBoardData data, bool spread)
    {
        var grid = new Grid { HorizontalAlignment = spread ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        grid.RowDefinitions.Add(new(AcrossTitle, GridUnitType.Pixel));
        grid.RowDefinitions.Add(new(AcrossHeader, GridUnitType.Pixel));
        foreach (var _ in data.Columns) grid.RowDefinitions.Add(new(PersonHeight, GridUnitType.Pixel));
        int Column(double minimum, GridLength? width = null)
        {
            grid.ColumnDefinitions.Add(new(width ?? (spread ? GridLength.Star : GridLength.Auto)) { MinWidth = minimum });
            return grid.ColumnDefinitions.Count - 1;
        }
        void Put(Control control, int column, int row, int rowSpan = 1, int columnSpan = 1)
        {
            Grid.SetColumn(control, column); Grid.SetRow(control, row); Grid.SetRowSpan(control, rowSpan); Grid.SetColumnSpan(control, columnSpan);
            grid.Children.Add(control);
        }

        Column(46, GridLength.Auto);
        for (var i = 0; i < data.Columns.Count; i++)
        {
            var column = data.Columns[i];
            var name = Label(column.Name.Replace("\n", string.Empty), 11, column.Current ? DailyProperty : TextProperty, column.Current ? FontWeight.Bold : FontWeight.Normal);
            name.Margin = new Thickness(7, 0, 8, 0);
            var host = new Border { Background = Brushes.Transparent, Child = name };
            ToolTip.SetTip(host, column.Tip); Put(host, 0, i + 2);
        }
        // 横排时昵称在左，细线竖在它右侧。
        var rule = Rule(); rule.Width = 1; rule.HorizontalAlignment = HorizontalAlignment.Right; rule.Margin = new Thickness(0, 3);
        Put(rule, 0, 2, data.Columns.Count);
        foreach (var resource in data.Resources)
        {
            var at = Column(38);
            Put(ColumnTitle(string.Empty, resource.Label, resource.Icon, null), at, 1);
            for (var i = 0; i < resource.Cells.Count; i++) Put(Amount(resource.Cells[i]), at, i + 2);
        }
        var start = grid.ColumnDefinitions.Count + 1;
        Block(Pick("日常", "日常"), DailyProperty, data.Daily);
        if (data.Weekly.Count > 0) start = grid.ColumnDefinitions.Count + 1;
        Block(Pick("周常", "週常"), WeeklyProperty, data.Weekly);
        for (var i = 0; i < data.Columns.Count; i++)
        {
            if (data.Columns[i].Unread && grid.ColumnDefinitions.Count > start)
            {
                var text = Faint(Label(Pick("未读取，登录一次后显示", "未讀取，登入一次後顯示"), 11, MutedProperty));
                text.Margin = new Thickness(10, 0, 0, 0); text.HorizontalAlignment = HorizontalAlignment.Left;
                Put(text, start, i + 2, columnSpan: grid.ColumnDefinitions.Count - start);
            }
            if (data.Columns[i].Current) Put(Band(new Thickness(0, 1)), 0, i + 2, columnSpan: grid.ColumnDefinitions.Count);
        }
        return grid;

        void Block(string title, AvaloniaProperty<IBrush> color, IReadOnlyList<ProgressTaskRow> tasks)
        {
            if (tasks.Count == 0) return;
            Column(BlockGap, new GridLength(BlockGap));
            var first = grid.ColumnDefinitions.Count;
            foreach (var task in tasks)
            {
                var at = Column(AcrossWidth);
                Put(ColumnTitle(task.Prefix, task.Label, task.Icon, color), at, 1);
                for (var i = 0; i < data.Columns.Count; i++) if (!data.Columns[i].Unread) Put(Cell(task.Cells[i]), at, i + 2);
            }
            Put(Tint(color), first, 0, data.Columns.Count + 2, tasks.Count);
            var name = Faint(Label(title, 11, color), 0.9);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            Put(name, first, 0, columnSpan: tasks.Count);
        }
    }

    private Border Tint(AvaloniaProperty<IBrush> color)
    {
        var tint = new Border { CornerRadius = new CornerRadius(9), Opacity = 0.13, ZIndex = -2, IsHitTestVisible = false };
        tint.Bind(Border.BackgroundProperty, this.GetObservable((StyledProperty<IBrush>)color));
        return tint;
    }

    private Rectangle Rule()
    {
        var rule = new Rectangle { Name = "NameRule", Opacity = 0.35, IsHitTestVisible = false };
        rule.Bind(Shape.FillProperty, this.GetObservable(MutedProperty));
        return rule;
    }

    /// <summary>当前登录角色的浅底。</summary>
    private Border Band(Thickness margin)
    {
        var band = new Border { Name = "CurrentBand", CornerRadius = new CornerRadius(6), Opacity = 0.14, ZIndex = -1, Margin = margin, IsHitTestVisible = false };
        band.Bind(Border.BackgroundProperty, this.GetObservable(TextProperty));
        return band;
    }

    private GameIcon Icon(string icon, AvaloniaProperty<IBrush>? tint)
    {
        var image = new GameIcon { Icon = icon, Size = IconSize, Width = 20, VerticalAlignment = VerticalAlignment.Center };
        if (tint is not null) image.Bind(GameIcon.TintProperty, this.GetObservable((StyledProperty<IBrush>)tint));
        return image;
    }

    private StackPanel RowTitle(string prefix, string label, string icon, AvaloniaProperty<IBrush>? tint)
    {
        var title = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 4, 0), Spacing = 5, Children = { Icon(icon, tint) } };
        if (prefix.Length > 0) title.Children.Add(Faint(Label(prefix, 11, MutedProperty)));
        title.Children.Add(Faint(Label(label, 12, MutedProperty), 0.95));
        return title;
    }

    // 名称至多两行：团本的前缀占一行，四个字以上的从中间分开。
    private StackPanel ColumnTitle(string prefix, string label, string icon, AvaloniaProperty<IBrush>? tint)
    {
        var image = Icon(icon, tint); image.HorizontalAlignment = HorizontalAlignment.Center;
        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(2, 0), Spacing = 1, Children = { image } };
        var name = Faint(Label(prefix.Length > 0 ? prefix + "\n" + label : ProgressBoardData.Wrap(label), 11, MutedProperty), 0.95);
        name.TextAlignment = TextAlignment.Center; name.LineHeight = 13; name.HorizontalAlignment = HorizontalAlignment.Center;
        title.Children.Add(name);
        return title;
    }

    private Control Amount(ProgressAmount? amount)
    {
        Control value = amount is null ? Faint(Label("—", 11, MutedProperty)) : Figure(amount.Value, 15, amount.Full ? FullProperty : TextProperty);
        value.HorizontalAlignment = HorizontalAlignment.Center; value.VerticalAlignment = VerticalAlignment.Center;
        value.Margin = new Thickness(3, amount is null ? 0 : 2, 3, 0);
        return value;
    }

    // 绿色实心圆＝做完，灰色空心圆＝没做；不止一次的任务写还剩几次，不写上限。
    private Control Cell(ProgressCell cell)
    {
        switch (cell.Kind)
        {
            case ProgressCellKind.Done:
                var dot = new Ellipse { Width = 10, Height = 10 };
                dot.Bind(Shape.FillProperty, this.GetObservable(DoneProperty));
                return Center(dot);
            case ProgressCellKind.Open:
                var ring = new Ellipse { Width = 10, Height = 10, StrokeThickness = 1.5, Opacity = 0.6 };
                ring.Bind(Shape.StrokeProperty, this.GetObservable(MutedProperty));
                return Center(ring);
            case ProgressCellKind.Count: return Center(Number(cell.Text, 13, TextProperty));
            case ProgressCellKind.Absent: return Center(Faint(Label(Pick("无", "無"), 11, MutedProperty), 0.45));
            default: return Center(Faint(Label("?", 11, MutedProperty), 0.5));
        }
        static Control Center(Control control) { control.HorizontalAlignment = HorizontalAlignment.Center; control.VerticalAlignment = VerticalAlignment.Center; return control; }
    }

    private TextBlock Label(string text, double size, AvaloniaProperty<IBrush> color, FontWeight weight = FontWeight.Normal)
    {
        // 表里的行高比字体的自然行高小，文字块按自己的边界裁切会切掉笔画的下沿：不裁切，行与行之间留的空足够放下。
        var label = new TextBlock { Text = text, FontSize = size, FontWeight = weight, VerticalAlignment = VerticalAlignment.Center, FontFeatures = Tabular, ClipToBounds = false };
        label.Bind(TextBlock.ForegroundProperty, this.GetObservable((StyledProperty<IBrush>)color));
        return label;
    }

    /// <summary>数字：窄体、细一档的粗细，比周围的文字大。只有走动的倒计时用等宽数字，其余按字形本来的宽度排紧。</summary>
    private TextBlock Number(string text, double size, AvaloniaProperty<IBrush> color, bool ticking = false)
    {
        var label = Label(text, size, color, FontWeight.SemiLight);
        if (!ticking) label.FontFeatures = null;
        label.FontFamily = NumberFont; label.FontStretch = FontStretch.SemiCondensed;
        // 这款字体的数字在行内偏高，下移一点与旁边的文字居中对齐。
        label.Margin = new Thickness(0, 2, 0, 0);
        return label;
    }

    private static bool Wide(char letter) => letter >= 0x2E80;

    /// <summary>带单位的数（“129.8万”“4天5时”）：数字照常，汉字缩小放在同一条底线上。</summary>
    private Control Figure(string text, double size, AvaloniaProperty<IBrush> color, bool ticking = false)
    {
        if (!text.Any(Wide)) return Number(text, size, color, ticking);
        var figure = new BaselineRow { Margin = new Thickness(0, 2, 0, 0) };
        for (var start = 0; start < text.Length;)
        {
            var end = start + 1;
            while (end < text.Length && Wide(text[end]) == Wide(text[start])) end++;
            var wide = Wide(text[start]);
            var part = wide ? Label(text[start..end], 11, color) : Number(text[start..end], size, color);
            part.Margin = default; part.Tag = wide;
            figure.Children.Add(part);
            start = end;
        }
        return figure;
    }

    /// <summary>
    /// 一行里不同字体、不同字号的几段文字，笔画的下沿对齐在同一条线上：各段按自己的基线摆放，汉字（<see cref="Control.Tag"/> 为真）
    /// 的笔画在基线之下还有约十分之一字高，再抬高这一点。
    /// </summary>
    private sealed class BaselineRow : Panel
    {
        private const double Gap = 1, Below = 0.1;
        private static double Rise(Control child) => child is TextBlock text ? text.TextLayout.Baseline + (text.Tag is true ? text.FontSize * Below : 0) : child.DesiredSize.Height;

        protected override Size MeasureOverride(Size availableSize)
        {
            double width = 0, above = 0, below = 0;
            foreach (var child in Children)
            {
                child.Measure(Size.Infinity);
                width += child.DesiredSize.Width + (width > 0 ? Gap : 0);
                above = Math.Max(above, Rise(child)); below = Math.Max(below, child.DesiredSize.Height - Rise(child));
            }
            return new(width, above + below);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var above = Children.Count == 0 ? 0 : Children.Max(Rise); double x = 0;
            foreach (var child in Children)
            {
                child.Arrange(new(new Point(x, above - Rise(child)), child.DesiredSize));
                x += child.DesiredSize.Width + Gap;
            }
            return finalSize;
        }
    }

    /// <summary>说明性的文字压暗，让位给数字与状态。</summary>
    private static TextBlock Faint(TextBlock label, double opacity = 0.65) { label.Opacity = opacity; return label; }

    private static readonly FontFeatureCollection Tabular = [FontFeature.Parse("tnum")];
    private static string Vertical(string text) => string.Join('\n', text.Select(letter => letter.ToString()));
    private static string Remaining(TimeSpan left) => left.TotalDays >= 1
        ? Pick($"{(int)left.TotalDays}天{left.Hours}时", $"{(int)left.TotalDays}天{left.Hours}時")
        : string.Create(CultureInfo.InvariantCulture, $"{(int)left.TotalHours}:{left.Minutes:00}:{left.Seconds:00}");
}
