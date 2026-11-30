using System.Net;
using System.Text.Json;
using AdminCore.Desktop.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

internal sealed partial class WorkspaceView : Grid, IDisposable
{
    private readonly Window owner;
    private readonly ServerSession session;
    private readonly Action<string?> signedOut;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly Dictionary<string, Button> links = [];
    private readonly StackPanel moduleLinks = Stack(3);
    private readonly List<Control> expandedOnly = [];
    private readonly TextBlock title = Text("", 28, weight: FontWeight.SemiBold);
    private readonly TextBlock breadcrumb = Text("", 13, "muted");
    private readonly TextBlock feedback = Feedback("CatalogStatus");
    private readonly TextBlock accountName = Text("", 13, weight: FontWeight.SemiBold);
    private readonly TextBlock accountRole = Text("", 11, "muted");
    private readonly TextBlock connection = Text("Підключено", 12, "good", FontWeight.Medium);
    private readonly Border connectionBadge = new() { Padding = new Thickness(8, 3), CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl avatar = new();
    private readonly ContentControl detailTag = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ContentControl body = Id(new ContentControl
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    }, "ModuleView");
    private readonly StackPanel rail = Stack(16);
    private readonly Grid work = new() { RowDefinitions = new RowDefinitions("Auto,Auto,*"), MaxWidth = 1320 };
    private readonly Grid heading = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 16) };
    private readonly StackPanel adminGroup = Stack(6);
    private readonly Button logout = Button("Вийти", "Logout", "logout", "flat", true);
    private UserProfile profile;
    private ModuleInfo[] entries;
    private string serverVersion;
    private string selected = "";
    private long revision;
    private bool confirmingLeave;
    internal bool HasUnsavedChanges => body.Content is AdminPanel { HasUnsavedChanges:true } or IModuleDraftState { HasUnsavedDraft:true };

    internal async Task<bool> ConfirmNavigationAsync()
    {
        if (confirmingLeave) return false;
        if (!HasUnsavedChanges) return true;
        confirmingLeave = true;
        try
        {
            if (body.Content is AdminPanel admin) return await admin.ConfirmNavigationAsync();
            var prompt = new Window { Title = "Чернетка", Width = 410, CanResize = false,
                SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var stay = Button("Продовжити редагування", "DraftStay", style:"primary");
            var leave = Button("Вийти без збереження", "DraftDiscard");
            stay.IsCancel = true;
            stay.Click += (_, _) => prompt.Close(false);
            leave.Click += (_, _) => prompt.Close(true);
            var content = Stack(14, Section("Залишити чернетку?"),
                Text("Після виходу з модуля незбережені дані буде втрачено."), Actions(leave, stay));
            content.Margin = new Thickness(20);
            prompt.Content = content;
            prompt.Opened += (_, _) => stay.Focus();
            return await prompt.ShowDialog<bool>(owner);
        }
        finally { confirmingLeave = false; }
    }
    private bool compact, polling, disposed, refreshPending;
    private CancellationTokenSource pageScope = new();
    private string? connectionError;

    public WorkspaceView(Window owner, ServerSession session, Heartbeat beat, Action<string?> signedOut)
    {
        this.owner = owner;
        this.session = session;
        this.signedOut = signedOut;
        entries = beat.Modules;
        profile = beat.Profile;
        serverVersion = beat.ServerVersion;
        ColumnDefinitions = new ColumnDefinitions("216,*");
        var sidebar = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        var brandText = Text("AdminCore", 21, weight: FontWeight.SemiBold);
        expandedOnly.Add(brandText);
        var brand = Row(10, Mark(34), brandText);
        brand.Margin = new Thickness(14, 19, 10, 22);
        sidebar.Children.Add(brand);
        var navigation = new ScrollViewer { Content = rail, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        rail.Margin = new Thickness(9, 0);
        var homeGroup = Stack(5, NavCaption("Простір"), Nav("@home", "Мій простір", "home", "Home", () => { ShowHome(); return Task.CompletedTask; }));
        var modules = Stack(6, NavCaption("Модулі"), moduleLinks);
        adminGroup.Children.Add(NavCaption("Керування"));
        adminGroup.Children.Add(Nav("@admin", "Адміністрування", "shield", "Admin", OpenAdmin));
        rail.Children.Add(homeGroup);
        rail.Children.Add(modules);
        rail.Children.Add(adminGroup);
        rail.Children.Add(Stack(6, NavCaption("Обліковий запис"), Nav("@profile", "Профіль і вигляд", "user", "Profile", () => { ShowProfile(); return Task.CompletedTask; })));
        Cell(sidebar, navigation, 0, 1);
        var account = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 7, Margin = new Thickness(10, 14) };
        Cell(account, avatar, 0);
        var names = Stack(1, accountName, accountRole);
        names.VerticalAlignment = VerticalAlignment.Center;
        accountName.TextTrimming = TextTrimming.CharacterEllipsis;
        accountName.TextWrapping = TextWrapping.NoWrap;
        Cell(account, names, 1);
        expandedOnly.Add(names);
        Cell(account, logout, 2);
        logout.Click += async (_, _) =>
        {
            if (!await ConfirmNavigationAsync() || disposed) return;
            IsEnabled = false;
            try
            {
                await session.LogoutAsync();
                if (!disposed)
                    signedOut(null);
            }
            catch { if (!disposed) signedOut("Локальний сеанс завершено. Сервер не підтвердив вихід."); }
        };
        Cell(sidebar, Stack(0, Rule(), account), 0, 2);
        var railBorder = new Border { Child = sidebar, BorderThickness = new Thickness(0, 0, 1, 0) };
        railBorder.Classes.Add("rail");
        Children.Add(railBorder);

        var right = Id(new Grid { RowDefinitions = new RowDefinitions("Auto,*") }, "ProfileWorkArea");
        var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(20, 8) };
        breadcrumb.TextTrimming = TextTrimming.CharacterEllipsis;
        breadcrumb.TextWrapping = TextWrapping.NoWrap;
        var crumb = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        Cell(crumb, new Glyph("home", 15), 0);
        Cell(crumb, breadcrumb, 1);
        Cell(top, crumb, 0);
        var refresh = Button("Оновити активний екран", "RefreshModules", "refresh", "flat", true);
        refresh.Click += async (_, _) =>
        {
            refresh.IsEnabled = false;
            try { await Sync(true); }
            finally { refresh.IsEnabled = true; }
        };
        connectionBadge.Child = connection;
        connectionBadge.Classes.Add("badge");
        AutomationProperties.SetLiveSetting(connection, AutomationLiveSetting.Polite);
        connectionBadge.Classes.Add("good");
        Cell(top, Row(7, connectionBadge, toolbarExtensions, refresh), 1);
        var bar = new Border { Child = top, BorderThickness = new Thickness(0, 0, 0, 1) };
        bar.Classes.Add("strip");
        right.Children.Add(bar);
        Cell(heading, title, 0);
        Id(heading, "ProfileHeading");
        Cell(heading, detailTag, 1);
        work.Children.Add(heading);
        feedback.Margin = new Thickness(0, 0, 0, 9);
        Cell(work, feedback, 0, 1);
        Cell(work, body, 0, 2);
        Cell(right, work, 0, 1);
        Cell(this, right, 1);
        session.Navigate = async (id, context) =>
        {
            var before = revision;
            if (await ConfirmNavigationAsync() && !disposed && before == revision) await OpenModule(id, context);
        };
        session.OpenExtension = OpenExtension;
        ReconcileExtensions();
        RenderMenu();
        UpdateAccount();
        ShowHome();
        SizeChanged += (_, e) => ApplyWidth(e.NewSize.Width);
        ApplyWidth(owner.Bounds.Width);
        timer.Tick += Tick;
        timer.Start();
    }

    private static string Display(UserProfile user) => string.IsNullOrWhiteSpace(user.DisplayName) ? user.Username : user.DisplayName;
    private Control NavCaption(string text)
    {
        var caption = Caption(text);
        caption.Margin = new Thickness(10, 0, 0, 1);
        expandedOnly.Add(caption);
        return caption;
    }
    private Button Nav(string key, string text, string icon, string id, Func<Task> action)
    {
        var b = Button(text, id, style: "nav");
        var label = Text(text, 13, weight: FontWeight.Medium);
        label.TextTrimming = TextTrimming.CharacterEllipsis;
        label.TextWrapping = TextWrapping.NoWrap;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), VerticalAlignment = VerticalAlignment.Center };
        label.Margin = new Thickness(10, 0, 0, 0);
        Cell(row, new Glyph(icon, 18), 0);
        Cell(row, label, 1);
        b.Content = row;
        label.IsVisible = !compact;
        b.Tag = label;
        ToolTip.SetTip(b, text);
        b.Click += async (_, _) =>
        {
            try
            {
                if (key == selected) return;
                var before = revision;
                if (await ConfirmNavigationAsync() && !disposed && before == revision) await action();
            }
            catch (Exception ex) { Report(feedback, ShellWindow.Friendly(ex), true); }
        };
        links[key] = b;
        return b;
    }

    private void ApplyWidth(double width)
    {
        compact = width < 855;
        ColumnDefinitions[0].Width = new GridLength(compact ? 72 : 216);
        foreach (var c in expandedOnly)
            c.IsVisible = !compact;
        foreach (var b in links.Values)
        {
            if (b.Tag is Control label)
                label.IsVisible = !compact;
            b.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        }
        avatar.IsVisible = !compact;
        work.Margin = width < 740 ? new Thickness(12, 14, 12, 12) : new Thickness(26, 20, 26, 20);
    }
    private void RenderMenu()
    {
        foreach (var key in links.Keys.Where(k => !k.StartsWith('@')).ToArray())
            links.Remove(key);
        moduleLinks.Children.Clear();
        foreach (var entry in entries.Where(m => m.ShowInMenu).OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase))
            moduleLinks.Children.Add(Nav(entry.Id, entry.Name, entry.Icon ?? "module", "Module-" + entry.Id, () => OpenModule(entry.Id, null)));
        foreach (var b in links)
            b.Value.Classes.Set("selected", b.Key == selected);
        ApplyWidth(Bounds.Width > 0 ? Bounds.Width : owner.Bounds.Width);
    }
    private void UpdateAccount()
    {
        accountName.Text = Display(profile);
        accountRole.Text = profile.IsAdmin ? "Адміністратор" : "Користувач";
        avatar.Content = Avatar(Initials(profile.DisplayName, profile.Username));
        ToolTip.SetTip(avatar, Display(profile));
        adminGroup.IsVisible = profile.IsAdmin;
    }
    private long Page(string key, string group, string name, Control? tag = null)
    {
        ClosePopover();
        pageScope.Cancel();
        pageScope.Dispose();
        pageScope = new CancellationTokenSource();
        selected = key;
        heading.IsVisible = key.StartsWith('@');
        title.Text = name;
        breadcrumb.Text = group;
        detailTag.Content = tag;
        foreach (var item in links)
            item.Value.Classes.Set("selected", item.Key == key);
        Report(feedback, "");
        return ++revision;
    }
    private void ShowHome()
    {
        Page("@home", "Простір / Огляд", "Мій простір");
        var list = Stack(0);
        foreach (var entry in entries.Where(m => m.ShowInMenu).OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto"), ColumnSpacing = 12 };
            Cell(line, IconBox(entry.Icon ?? "module"), 0);
            Cell(line, Text(entry.Name, 14, weight: FontWeight.SemiBold), 1);
            Cell(line, Text("v" + entry.Version, 12, "muted"), 2);
            Cell(line, new Glyph("right", 14), 3);
            var b = Button(entry.Name, "Open-" + entry.Id, style: "directory");
            b.Content = line;
            b.Click += async (_, _) => await OpenModule(entry.Id, null);
            if (list.Children.Count > 0)
                list.Children.Add(Rule());
            list.Children.Add(b);
        }
        if (list.Children.Count == 0)
            list.Children.Add(Text("Для цього облікового запису ще немає доступних модулів.", 14, "muted"));
        var moduleTitle = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Cell(moduleTitle, Section("Доступні модулі"), 0);
        Cell(moduleTitle, Badge(entries.Count(m => m.ShowInMenu).ToString()), 1);
        var identity = Card(Stack(10, Caption("Обліковий запис"), Row(10, Avatar(Initials(profile.DisplayName, profile.Username), 40),
            Stack(3, Text(Display(profile), 17, weight: FontWeight.SemiBold), Text(profile.IsAdmin ? "Адміністратор платформи" : "Користувач платформи", 12, "muted")))));
        var server = Card(Stack(10, Caption("Сервер"), Row(10, IconBox("server", 40),
            Stack(3, Text(session.Origin.Authority, 16, weight: FontWeight.SemiBold), Text($"AdminCore {serverVersion} · API {ServerSession.ApiVersion}", 12, "muted")))));
        var home = Stack(14, new AdaptivePair(identity, server, 540), Card(Stack(13, moduleTitle, Rule(), list)));
        AddExtensionLinks(home, "workspace");
        body.Content = new ScrollViewer { Content = home };
    }
    private void ShowProfile()
    {
        Page("@profile", "Обліковий запис / Профіль", "Профіль і вигляд");
        Control Detail(string label, string value) => Stack(4, Text(label, 12, "muted"), Text(string.IsNullOrWhiteSpace(value) ? "Не вказано" : value, 14));
        var about = Stack(15, Row(11, Avatar(Initials(profile.DisplayName, profile.Username), 47),
            Stack(2, Section(Display(profile)), Text(profile.Username, 13, "muted"))), Rule(),
            new AdaptivePair(Detail("Роль", profile.IsAdmin ? "Адміністратор платформи" : "Користувач"), Detail("Робоче місце", profile.Workplace)),
            new AdaptivePair(Detail("Контакти", profile.Contact), Detail("Примітки", profile.Notes)));
        about.Children.Add(Stack(6, Text("Групи доступу", 12, "muted"), GroupBadges(profile.Groups ?? [])));
        var content = Stack(14, Id(Card(about), "ProfileAccountCard"), Id(AppearancePicker.Build(), "ProfileAppearanceCard"));
        AddExtensionLinks(content, "profile");
        body.Content = new ScrollViewer { Content = content };
    }

    private async Task OpenModule(string id, JsonElement? context)
    {
        var entry = entries.FirstOrDefault(m => m.Id == id && m.Enabled && m.Available)
            ?? throw new InvalidOperationException("Цільовий модуль недоступний.");
        var view = Page(id, $"Модулі / {entry.Name}  ·  v{entry.Version}", entry.Name);
        body.Content = null;
        Report(feedback, "Завантаження інтерфейсу…");
        try
        {
            var plugin = await DesktopComponent.OpenAsync(session, entry, context, pageScope.Token);
            if (disposed || view != revision)
                return;
            body.Content = plugin;
            Report(feedback, "");
        }
        catch (Exception ex) { if (!disposed && view == revision) Report(feedback, ShellWindow.Friendly(ex), true); }
    }
    private async Task OpenAdmin()
    {
        if (!profile.IsAdmin)
            return;
        var view = Page("@admin", "Система / Керування", "Адміністрування");
        body.Content = null;
        Report(feedback, "Завантаження…");
        try
        {
            var panel = await AdminPanel.OpenAsync(session, owner);
            if (disposed || view != revision)
                return;
            body.Content = panel;
            Report(feedback, "");
        }
        catch (Exception ex) { if (!disposed && view == revision) Report(feedback, ShellWindow.Friendly(ex), true); }
    }

    private async void Tick(object? sender, EventArgs e) => await Sync(false);
    private async Task Sync(bool manual)
    {
        if (disposed) return;
        if (polling) { refreshPending |= manual; return; }
        polling = true;
        try
        {
            var beat = await session.HeartbeatAsync();
            if (disposed)
                return;
            var old = entries.FirstOrDefault(m => m.Id == selected);
            bool catalogChanged = !entries.Select(m => (m.Id, m.Name, m.Version, m.DesktopSha256, m.Icon))
                .SequenceEqual(beat.Modules.Select(m => (m.Id, m.Name, m.Version, m.DesktopSha256, m.Icon)));
            bool rightsChanged = !profile.Grants.SequenceEqual(beat.Profile.Grants);
            bool profileChanged = profile.Revision != beat.Profile.Revision || rightsChanged ||
                !(profile.Groups ?? []).SequenceEqual(beat.Profile.Groups ?? []);
            var visibility = profile.FeatureVisibility ?? [];
            var nextVisibility = beat.Profile.FeatureVisibility ?? [];
            bool visibilityChanged = visibility.Count != nextVisibility.Count ||
                visibility.Any(pref => !nextVisibility.TryGetValue(pref.Key, out var value) || pref.Value != value);
            bool actorChanged = rightsChanged || profile.IsAdmin != beat.Profile.IsAdmin;
            profile = beat.Profile;
            entries = beat.Modules;
            bool extensionsChanged = ReconcileExtensions();
            serverVersion = beat.ServerVersion;
            connection.Text = "Підключено";
            connection.Classes.Set("danger", false);
            connection.Classes.Set("good", true);
            connectionBadge.Classes.Set("good", true);
            if (connectionError is not null && feedback.Text == connectionError)
                Report(feedback, "");
            connectionError = null;
            if (catalogChanged)
                RenderMenu();
            if (profileChanged)
                UpdateAccount();
            var active = entries.FirstOrDefault(m => m.Id == selected);
            if (selected == "@admin" && !profile.IsAdmin || old is not null && active is null)
            {
                ShowHome();
                Report(feedback, "Доступ до цього розділу змінився.");
            }
            else if (selected == "@profile" && (profileChanged || extensionsChanged))
                ShowProfile();
            else if (selected == "@home" && (catalogChanged || profileChanged || manual || extensionsChanged))
                ShowHome();
            else if (active is not null && old is not null &&
                (active.Version != old.Version || active.DesktopSha256 != old.DesktopSha256 ||
                 actorChanged && body.Content is not IRefreshableModuleView))
            {
                if (HasUnsavedChanges) Report(feedback, "Інтерфейс модуля оновлено. Скопіюйте потрібний текст і відкрийте модуль знову.");
                else await OpenModule(active.Id, null);
            }
            else if ((manual || active is not null && (actorChanged || catalogChanged || visibilityChanged)) && body.Content is IRefreshableModuleView view)
            {
                var token = pageScope.Token;
                try
                {
                    await view.RefreshAsync(token);
                    if (manual && !token.IsCancellationRequested) Report(feedback, "");
                }
                catch (Exception e) when (e is not RestrictedAccessException)
                {
                    if (!token.IsCancellationRequested) Report(feedback, ShellWindow.Friendly(e), true);
                }
            }
            else if (manual)
                Report(feedback, "Дані платформи оновлено.");
            // Unrelated catalog and profile revisions leave the same Control and its form fields mounted.
        }
        catch (RestrictedAccessException e)
        {
            if (disposed) return;
            IsEnabled = false;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try { await session.LogoutAsync(deadline.Token); }
            catch (HttpRequestException) { }
            catch (OperationCanceledException) { }
            finally { if (!disposed) signedOut(e.Message); }
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { if (!disposed) signedOut("Сеанс завершився. Увійдіть знову."); }
        catch (Exception e)
        {
            if (!disposed)
            {
                connection.Text = "Немає зв’язку";
                connection.Classes.Set("good", false);
                connection.Classes.Set("danger", true);
                connectionBadge.Classes.Set("good", false);
                connectionError = ShellWindow.Friendly(e);
                Report(feedback, connectionError, true);
            }
        }
        finally
        {
            polling = false;
            if (refreshPending && !disposed) { refreshPending = false; await Sync(true); }
        }
    }
    public void Dispose()
    {
        disposed = true;
        ClosePopover();
        foreach (var mount in mounts.Values) mount.Dispose();
        mounts.Clear();
        session.OpenExtension = null;
        SystemNotifications.Clear();
        pageScope.Cancel();
        pageScope.Dispose();
        revision++;
        timer.Stop();
        timer.Tick -= Tick;
        session.Navigate = null;
    }
}
