using System.Text.Json;
using AdminCore.Desktop.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Notifications.Desktop;

public sealed class NotificationsView : IDesktopModule
{
    public Control CreateView(IModuleClient client)
    {
        var context = client.Context;
        string? Key(string name) => context is { } c && c.TryGetProperty(name, out var v) ? v.GetString() : null;
        if (Key("surface") == "trigger") return new UnreadBadge(client);
        if (Key("extensionId") == "notifications.settings") return new Preferences(client);
        return new InboxView(client, Key("extensionId") == "notifications.bell");
    }
}

internal sealed record Message(string Id, string Source, string Kind, string Title, string ObjectId,
    bool Personal, string Importance, DateTimeOffset OccurredAt, bool Read);
internal sealed record Feed(Message[] Items, int Unread, int Total, string? Cursor);
internal sealed record Destination(string ModuleId, JsonElement Context);
internal sealed record Category(string Source, string Kind, string Title, bool Enabled);
internal sealed record Options(string WindowsMode, Category[] Categories);
internal sealed record Choice(string Value, string Label)
{
    public override string ToString() => Label;
}

internal static class Layout
{
    internal static TextBlock Label(string label, double size = 13, bool bold = false, bool muted = false)
    {
        var result = new TextBlock { Text = label, FontSize = size, TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center };
        if (muted) result.Classes.Add("muted");
        return result;
    }
    internal static T Identify<T>(T control, string id) where T : Control
    {
        AutomationProperties.SetAutomationId(control, id);
        return control;
    }
    internal static Button Action(string title, string id, Func<Task> action, TextBlock error)
    {
        var button = Identify(new Button { Content = title }, id);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { error.Text = ""; await action(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { error.Text = ex.Message; }
            finally { button.IsEnabled = true; }
        };
        return button;
    }
    internal static StackPanel Column(double spacing, params Control[] children)
    {
        var panel = new StackPanel { Spacing = spacing };
        foreach (var child in children) panel.Children.Add(child);
        return panel;
    }
    internal static WrapPanel Actions(params Control[] children)
    {
        var panel = new WrapPanel();
        foreach (var child in children) { child.Margin = new Thickness(0,0,5,3); panel.Children.Add(child); }
        return panel;
    }
    internal static async Task Load(Func<Task> work, TextBlock status)
    {
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception e) { status.Text = e.Message; }
    }
}

internal sealed class UnreadBadge : TextBlock
{
    public UnreadBadge(IModuleClient client)
    {
        FontSize = 12; FontWeight = FontWeight.SemiBold; Classes.Add("accent");
        VerticalAlignment = VerticalAlignment.Center;
        Layout.Identify(this, "NotificationBadge");
        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        _ = Poll(client);
    }
    private async Task Poll(IModuleClient client)
    {
        string? after = null;
        var token = client.Lifetime;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var feed = await client.InvokeAsync<Feed>("poll", new { after }, token);
                    token.ThrowIfCancellationRequested();
                    Text = feed.Unread switch { 0 => "", > 99 => "99+", _ => feed.Unread.ToString() };
                    AutomationProperties.SetName(this, $"Непрочитаних: {feed.Unread}");
                    foreach (var item in feed.Items)
                    {
                        // The OS keeps its own history. The protected object and its contents stay in the authenticated center.
                        client.ShowSystemNotification(item.Id, item.Title, "Відкрийте центр сповіщень AdminCore, щоб переглянути подробиці.");
                    }
                    after = feed.Cursor;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception ex) { ToolTip.SetTip(this, ex.Message); }
                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
}

internal sealed class InboxView : Grid, IRefreshableModuleView
{
    private readonly IModuleClient client;
    private readonly bool compact;
    private readonly TextBlock error = Layout.Label(""), summary = Layout.Label("", 12, muted:true);
    private readonly StackPanel list = Layout.Column(5);
    private readonly Choice[] filters = [new("all","Усі"),new("unread","Непрочитані"),new("personal","Персональні"),new("critical","Критичні")];
    private readonly ComboBox filter;
    private readonly Button prev, next;
    private int offset, generation;
    private Feed? displayed;
    private int Limit => compact ? 5 : 15;
    public InboxView(IModuleClient client, bool compact)
    {
        this.client = client; this.compact = compact;
        RowDefinitions = new("Auto,*,Auto"); RowSpacing = 9;
        if (compact) { Width = 350; MaxHeight = 485; }
        error.Classes.Add("danger");
        filter = Layout.Identify(new ComboBox { ItemsSource = filters, SelectedIndex = 0 }, "NotificationsFilter");
        var readAll = Layout.Action("Прочитати всі","NotificationsReadAll",async () =>
        {
            await client.InvokeAsync<JsonElement>("read-all"); await RefreshAsync(client.Lifetime);
        },error);
        var header = Layout.Column(6);
        if (compact) header.Children.Add(Layout.Label("Сповіщення",18,true));
        header.Children.Add(Layout.Actions(filter,readAll));
        header.Children.Add(summary);
        Children.Add(header);
        var scroll = new ScrollViewer { Content = list, MinHeight = 45 };
        SetRow(scroll,1); Children.Add(scroll);
        var footer = Layout.Column(3,error);
        if (compact)
            footer.Children.Add(Layout.Actions(
                Layout.Action("Уся історія","NotificationsHistory",() => client.OpenExtensionAsync("notifications.history"),error),
                Layout.Action("Налаштування","NotificationsPreferences",() => client.OpenExtensionAsync("notifications.settings"),error)));
        prev = Layout.Action("Назад","NotificationsPrevious",async () => { offset = Math.Max(0,offset-Limit); await RefreshAsync(client.Lifetime); },error);
        next = Layout.Action("Далі","NotificationsNext",async () => { offset += Limit; await RefreshAsync(client.Lifetime); },error);
        if (!compact) footer.Children.Add(Layout.Actions(prev,next));
        SetRow(footer,2); Children.Add(footer);
        filter.SelectionChanged += async (_,_) => { offset = 0; await Layout.Load(() => RefreshAsync(client.Lifetime),error); };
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
                catch (HttpRequestException e)
                {
                    // Empty all cached rows when the feed can no longer confirm the viewer's access.
                    displayed = null; list.Children.Clear(); summary.Text = ""; error.Text = e.Message;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                catch (Exception e) { error.Text = e.Message; }
                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    public async Task RefreshAsync(CancellationToken ct)
    {
        var request = ++generation;
        var feed = await client.InvokeAsync<Feed>("list", new { filter = (filter.SelectedItem as Choice)?.Value, offset, limit=Limit }, ct);
        if (request != generation || ct.IsCancellationRequested) return;
        if (offset > 0 && feed.Items.Length == 0) { offset = 0; await RefreshAsync(ct); return; }
        if (displayed is { } old && old.Total == feed.Total && old.Unread == feed.Unread && old.Items.SequenceEqual(feed.Items)) return;
        displayed = feed;
        error.Text = "";
        summary.Text = $"Непрочитаних: {feed.Unread}   ·   У вибірці: {feed.Total}";
        prev.IsVisible = offset > 0; next.IsVisible = offset + feed.Items.Length < feed.Total;
        list.Children.Clear();
        if (feed.Items.Length == 0) list.Children.Add(Layout.Label("Сповіщень у цьому переліку ще немає.",14,muted:true));
        foreach (var item in feed.Items) list.Children.Add(MessageRow(item));
    }
    private Control MessageRow(Message item)
    {
        var title = Layout.Label(item.Title,14,!item.Read);
        var state = item.Read ? "Прочитано" : "Нове";
        var metadata = new List<string> { state, item.OccurredAt.ToLocalTime().ToString("dd.MM HH:mm") };
        if (item.Personal) metadata.Add("Персональне");
        if (item.Importance == "critical") metadata.Add("Критичне");
        var open = Layout.Action("Відкрити","NotificationOpen-" + item.Id,async () =>
        {
            var destination = await client.InvokeAsync<Destination>("open",new { item.Id });
            await client.NavigateAsync(destination.ModuleId,destination.Context);
        },error);
        var actions = Layout.Actions(open);
        if (!item.Read) actions.Children.Add(Layout.Action("Прочитано","NotificationRead-" + item.Id,async () =>
        {
            await client.InvokeAsync<JsonElement>("read",new { item.Id }); await RefreshAsync(client.Lifetime);
        },error));
        var row = new Border { Child = Layout.Column(3,title,Layout.Label(string.Join("  ·  ",metadata),11,muted:true),actions), Padding = new Thickness(10,7) };
        row.Classes.Add("card"); return row;
    }
}

internal sealed class Preferences : ScrollViewer
{
    private readonly IModuleClient client;
    private readonly TextBlock status = Layout.Label("",13);
    private readonly StackPanel pane = Layout.Column(9);
    private readonly Choice[] modes = [new("all","Усі"),new("personal-critical","Персональні та критичні"),
        new("personal","Лише персональні"),new("critical","Лише критичні"),new("off","Вимкнено")];
    public Preferences(IModuleClient client)
    {
        this.client = client;
        Content = pane; pane.Children.Add(status);
        _ = Layout.Load(Initialize,status);
    }
    private async Task Initialize()
    {
        var prefs = await client.InvokeAsync<Options>("settings");
        pane.Children.Clear();
        pane.Children.Add(Layout.Label("Системні сповіщення Windows",17,true));
        var select = Layout.Identify(new ComboBox { ItemsSource = modes, SelectedItem = modes.FirstOrDefault(m => m.Value == prefs.WindowsMode) }, "NotificationsWindowsMode");
        pane.Children.Add(select);
        pane.Children.Add(Layout.Label("Категорії за модулями",17,true));
        var switches = new List<(Category Category,CheckBox Box)>();
        foreach (var group in prefs.Categories.GroupBy(c => c.Source))
        {
            pane.Children.Add(Layout.Label(group.Key,12,true,true));
            foreach (var category in group)
            {
                var box = new CheckBox { Content = category.Title, IsChecked = category.Enabled };
                switches.Add((category,box)); pane.Children.Add(box);
            }
        }
        var save = Layout.Action("Зберегти зміни","NotificationsSave",async () =>
        {
            await client.InvokeAsync<Options>("save-settings",new { windowsMode = (select.SelectedItem as Choice)?.Value,
                categories = switches.Select(x => new { x.Category.Source,x.Category.Kind,enabled=x.Box.IsChecked == true }) });
            status.Text = "Налаштування збережено.";
        },status);
        save.Classes.Add("primary"); pane.Children.Add(Layout.Actions(save)); pane.Children.Add(status);
    }
}
