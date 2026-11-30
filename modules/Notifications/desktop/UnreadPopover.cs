using System.Net;
using System.Text.Json;
using AdminCore.Desktop.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Shape = Avalonia.Controls.Shapes.Path;

namespace Notifications.Desktop;

internal sealed class UnreadPopover : Grid, IRefreshableModuleView
{
    private const int PageSize = 24;
    private readonly IModuleClient client;
    private readonly TextBlock total = Layout.Identify(Layout.Label("", 12, true), "NotificationsUnreadCount");
    private readonly TextBlock error = Layout.Label("");
    private readonly StackPanel rows = new();
    private readonly ScrollViewer scroll = Layout.Identify(new ScrollViewer
    {
        MaxHeight = 330, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    }, "NotificationsUnreadList");
    private readonly Button readAll, history;
    private Message[] items = [];
    private int requested = PageSize, generation, available;
    private bool initialized;
    private bool fetching;

    public UnreadPopover(IModuleClient client)
    {
        this.client = client;
        Width = 352;
        RowDefinitions = new("Auto,Auto,Auto,Auto");
        AutomationProperties.SetName(this, "Центр непрочитаних сповіщень");
        var header = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto,Auto"), ColumnSpacing = 7,
            Margin = new Thickness(5, 0, 1, 5) };
        header.Children.Add(Layout.Label("Сповіщення", 16, true));
        total.Classes.Add("accent");
        total.IsVisible = false;
        AutomationProperties.SetLiveSetting(total, AutomationLiveSetting.Polite);
        Put(header, total, 1);
        readAll = IconButton("checks", "Позначити всі прочитаними", "NotificationsReadAll", () => Mark(null));
        readAll.IsEnabled = false;
        Put(header, readAll, 3);
        var close = IconButton("close", "Закрити", "NotificationsClose",
            () => client.OpenExtensionAsync("notifications.bell"));
        Put(header, close, 4);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        // The host initially shows a loading placeholder. Enter the panel once its controls are mounted.
        AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (this.IsAttachedToVisualTree() && !client.Lifetime.IsCancellationRequested) close.Focus();
        }, DispatcherPriority.Loaded);
        Children.Add(Rule(header));
        scroll.Content = rows;
        scroll.ScrollChanged += async (_, e) =>
        {
            if (e.OffsetDelta.Y <= 0 || fetching || items.Length >= available ||
                scroll.Offset.Y + scroll.Viewport.Height + 48 < scroll.Extent.Height) return;
            requested += PageSize;
            await Layout.Load(() => RefreshAsync(client.Lifetime), error);
        };
        SetRow(scroll, 1); Children.Add(scroll);
        error.Classes.Add("danger");
        error.Margin = new Thickness(5,2);
        error.IsVisible = false;
        error.PropertyChanged += (_, e) => { if (e.Property == TextBlock.TextProperty) error.IsVisible = !string.IsNullOrEmpty(error.Text); };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        SetRow(error, 2); Children.Add(error);
        history = Flat("Уся історія сповіщень", "NotificationsHistory", () => client.OpenExtensionAsync("notifications.history"));
        history.HorizontalAlignment = HorizontalAlignment.Stretch;
        history.HorizontalContentAlignment = HorizontalAlignment.Center;
        history.Content = Layout.Label("Уся історія сповіщень  ›", 13, true);
        ((TextBlock)history.Content).Classes.Add("accent");
        SetRow(history, 3); Children.Add(history);
        rows.Children.Add(Centered("Завантаження…"));
        _ = Watch();
    }

    private async Task Watch()
    {
        var token = client.Lifetime;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try { await RefreshAsync(token); }
                catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    items = []; initialized = false; rows.Children.Clear(); total.IsVisible = false;
                    readAll.IsEnabled = false; error.Text = e.Message;
                }
                catch (Exception e) when (!token.IsCancellationRequested) { error.Text = e.Message; }
                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        int revision = ++generation;
        fetching = true;
        try
        {
            var result = new List<Message>();
            Feed feed;
            int offset = 0;
            do
            {
                feed = await client.InvokeAsync<Feed>("list", new { filter = "unread", offset, limit = PageSize }, ct);
                if (generation != revision || ct.IsCancellationRequested) return;
                result.AddRange(feed.Items);
                offset += feed.Items.Length;
            } while (feed.Items.Length == PageSize && offset < requested && offset < feed.Total);
            available = feed.Total;
            total.Text = feed.Unread.ToString();
            AutomationProperties.SetName(total, $"Непрочитаних: {feed.Unread}");
            total.IsVisible = true;
            readAll.IsEnabled = feed.Unread > 0;
            var latest = result.Where(item => !item.Read).DistinctBy(item => item.Id).ToArray();
            if (initialized && latest.SequenceEqual(items)) return;
            initialized = true;
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Button;
            string? focusId = focused is null ? null : AutomationProperties.GetAutomationId(focused);
            int previous = Array.FindIndex(items, item => focusId == "NotificationRead-" + item.Id || focusId == "NotificationOpen-" + item.Id);
            var position = scroll.Offset;
            items = latest;
            rows.Children.Clear();
            if (items.Length == 0) rows.Children.Add(Centered("Немає нових сповіщень"));
            foreach (var item in items) rows.Children.Add(MessageRow(item));
            scroll.Offset = position;
            if (previous >= 0)
            {
                string? nextFocus = null;
                if (items.Length != 0)
                {
                    string prefix = focusId!.StartsWith("NotificationRead-", StringComparison.Ordinal) ? "NotificationRead-" : "NotificationOpen-";
                    nextFocus = items.Any(item => prefix + item.Id == focusId) ? focusId : prefix + items[Math.Min(previous, items.Length - 1)].Id;
                }
                (rows.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => AutomationProperties.GetAutomationId(b) == nextFocus) ?? history).Focus();
            }
        }
        finally { if (generation == revision) fetching = false; }
    }

    private async Task Mark(string? id)
    {
        if (id is null) await client.InvokeAsync<JsonElement>("read-all", cancellationToken:client.Lifetime);
        else await client.InvokeAsync<JsonElement>("read", new { id }, client.Lifetime);
        UnreadBadge.Invalidate();
        await RefreshAsync(client.Lifetime);
    }

    private Control MessageRow(Message item)
    {
        bool critical = item.Importance == "critical";
        var grid = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 3, Margin = new Thickness(0,3) };
        var body = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 9 };
        var symbol = new Border { Width = 30, Height = 30, CornerRadius = new(7),
            VerticalAlignment = VerticalAlignment.Center, Child = Glyph(critical ? "critical" : item.SourceIcon, critical ? "AcDanger" : "AcAccent") };
        symbol.Bind(Border.BackgroundProperty, new DynamicResourceExtension(critical ? "AcDangerFill" : "AcSoft"));
        if (critical) ToolTip.SetTip(symbol, "Критичне сповіщення");
        body.Children.Add(symbol);
        string reference = long.TryParse(item.ObjectId, out _) ? "№" + item.ObjectId : item.ObjectId;
        string source = item.SourceName ?? item.Source;
        var detail = Layout.Label($"{source} · {reference} · {item.OccurredAt.ToLocalTime():dd.MM HH:mm}", 11, muted:true);
        detail.MaxLines = 2; detail.TextTrimming = TextTrimming.CharacterEllipsis;
        Put(body, Layout.Column(2, Layout.Label(item.Title, 13, true), detail), 1);
        var open = Flat((critical ? "Критичне. " : "") + item.Title + ". " + detail.Text, "NotificationOpen-" + item.Id, async () =>
        {
            var target = await client.InvokeAsync<Destination>("open", new { item.Id }, client.Lifetime);
            UnreadBadge.Invalidate();
            await client.NavigateAsync(target.ModuleId, target.Context);
        });
        open.Content = body; open.HorizontalAlignment = HorizontalAlignment.Stretch;
        open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        open.Padding = new Thickness(4,5);
        grid.Children.Add(open);
        Put(grid, IconButton("check", "Позначити прочитаним · " + item.Title, "NotificationRead-" + item.Id, () => Mark(item.Id)), 1);
        return Rule(grid);
    }

    private Button Flat(string title, string id, Func<Task> action)
    {
        var button = Layout.Identify(new Button { Content = title }, id);
        button.Classes.Add("flat");
        AutomationProperties.SetName(button, title);
        bool busy = false;
        button.Click += async (_, _) =>
        {
            if (busy || client.Lifetime.IsCancellationRequested) return;
            busy = true;
            error.Text = "";
            try { await action(); }
            catch (OperationCanceledException) when (client.Lifetime.IsCancellationRequested) { }
            catch (Exception e) { error.Text = e.Message; }
            finally { busy = false; }
        };
        return button;
    }
    private Button IconButton(string icon, string title, string id, Func<Task> action)
    {
        var button = Flat(title, id, action);
        button.Width = button.Height = button.MinHeight = 30;
        button.Padding = new Thickness(0); button.Content = Glyph(icon, "AcMuted");
        button.VerticalAlignment = VerticalAlignment.Center;
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        ToolTip.SetTip(button, title);
        return button;
    }
    private static Control Glyph(string? icon, string brush)
    {
        string path = icon switch
        {
            "checks" => "M2,12 L6,16 L15,6 M11,15 L14,18 L23,8",
            "check" => "M4,12 L9,17 L20,6",
            "close" => "M5,5 L17,17 M17,5 L5,17",
            "tickets" => "M3,5 L21,5 L21,10 C18,10 18,14 21,14 L21,19 L3,19 L3,14 C6,14 6,10 3,10 Z M14,7 L14,10 M14,13 L14,16",
            "printer" => "M6,9 L6,3 L18,3 L18,9 M6,16 L3,16 L3,9 L21,9 L21,16 L18,16 M6,14 L18,14 L18,21 L6,21 Z",
            "critical" => "M12,3 L22,20 L2,20 Z M12,8 L12,14 M12,16 L12,17",
            _ => "M4,4 L20,4 L20,20 L4,20 Z M8,9 L16,9 M8,13 L14,13"
        };
        var glyph = new Shape { Width = 16, Height = 16, Data = Geometry.Parse(path), Stretch = Stretch.Uniform,
            StrokeThickness = 1.65, StrokeJoin = PenLineJoin.Round, StrokeLineCap = PenLineCap.Round,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        glyph.Bind(Shape.StrokeProperty, new DynamicResourceExtension(brush));
        return glyph;
    }
    private static Border Rule(Control child)
    {
        var rule = new Border { BorderThickness = new Thickness(0,0,0,1), Child = child };
        rule.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("AcLine"));
        return rule;
    }
    private static TextBlock Centered(string text)
    {
        var label = Layout.Label(text, 13, muted:true);
        label.Margin = new Thickness(8,22); label.HorizontalAlignment = HorizontalAlignment.Center;
        return label;
    }
    private static void Put(Grid grid, Control child, int column)
    {
        SetColumn(child, column); grid.Children.Add(child);
    }
}
