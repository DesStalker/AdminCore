using System.Net;
using System.Net.Http.Json;
using AdminCore.Desktop.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

internal sealed partial class AdminPanel : Grid, IRefreshableModuleView
{
    private sealed record Module(string Id, string Name, string Version, bool Enabled, bool Available, string Permission,
        Dictionary<string, string> ActionPermissions, Dictionary<string, string> CapabilityPermissions, string? Icon = null,
        Dictionary<string, PermissionLabel>? PermissionLabels = null, ModuleFeature[]? Features = null);
    private sealed record Settings(string PlatformName);
    private sealed record Access(bool Restricted);
    private readonly ServerSession session;
    private readonly Window owner;
    private readonly TabControl tabs = Id(new TabControl(), "AdminTabs");
    private readonly TextBlock feedback = Feedback("AdminStatus");
    private readonly StackPanel editor = Stack(12), modulesList = Stack(10);
    private readonly TextBox search = Input("AdminUserSearch", max: 160);
    private readonly ListBox people = Id(new ListBox { MaxHeight = 420, MinHeight = 65 }, "AdminUserChoice");
    private readonly TextBlock matches = Text("", 12, "muted");
    private UserProfile[] users = [];
    private Module[] modules = [];
    private AccessGroup[] groups = [];
    private Func<bool> accountDirty = () => false;
    private Func<bool> groupDirty = () => false;
    private Func<Task> refreshSettings = () => Task.CompletedTask;
    private Action updateMembership = () => { };
    private string? editing;
    private bool changingSelection;

    private AdminPanel(ServerSession session, Window owner)
    {
        this.session = session;
        this.owner = owner;
    }
    public static Task<Control> OpenAsync(ServerSession session, Window owner) => new AdminPanel(session, owner).Load();

    private async Task<Control> Load()
    {
        var moduleLoad = session.GetAsync<Module[]>("api/admin/modules");
        var usersLoad = session.GetAsync<UserProfile[]>("api/admin/users");
        var settingsLoad = session.GetAsync<Settings>("api/settings");
        var groupLoad = session.GetAsync<AccessGroup[]>("api/admin/groups");
        var accessLoad = ReadAccess();
        await Task.WhenAll(moduleLoad, usersLoad, settingsLoad, accessLoad, groupLoad);
        groups = await groupLoad;
        modules = await moduleLoad;
        users = await usersLoad;
        AddTab("Користувачі", "AdminUsersTab", "users", PeopleTab());
        AddTab("Групи", "AdminGroupsTab", "shield", GroupsTab());
        AddTab("Модулі", "AdminModulesTab", "module", modulesList);
        AddTab("Налаштування", "AdminSettingsTab", "settings", SettingsTab((await settingsLoad).PlatformName, await accessLoad));
        RenderModules();
        RowDefinitions = new RowDefinitions("Auto,*");
        Children.Add(feedback);
        Cell(this, tabs, 0, 1);
        return this;
    }
    private async Task<Access?> ReadAccess()
    {
        try
        {
            return await session.GetAsync<Access>("api/admin/access");
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { return null; }
    }
    private void AddTab(string title, string id, string glyph, Control content)
    {
        var label = Text(title, 13, weight: FontWeight.SemiBold);
        var tab = Id(new TabItem
        {
            Header = Row(7, new Glyph(glyph, 16), label),
            Content = content is DirectoryEditor ? content : new ScrollViewer
            {
                Content = new Border { Padding = new Thickness(0, 12, 5, 6), Child = content },
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }
        }, id);
        AutomationProperties.SetName(tab, title);
        ToolTip.SetTip(tab, title);
        SizeChanged += (_, e) => label.IsVisible = e.NewSize.Width >= 490;
        tabs.Items.Add(tab);
    }
    private Button Command(string title, string id, string glyph, Func<Task> run, string? style = null)
    {
        var b = Button(title, id, glyph, style);
        b.Click += async (_, _) =>
        {
            if (!tabs.IsEnabled)
                return;
            tabs.IsEnabled = false;
            Report(feedback, "Виконання…");
            try
            {
                await run();
            }
            catch (Exception ex) { Report(feedback, ShellWindow.Friendly(ex), true); }
            finally { tabs.IsEnabled = true; }
        };
        return b;
    }

    private Control PeopleTab()
    {
        search.Watermark = "Ім’я або логін";
        AutomationProperties.SetName(search, "Пошук користувачів");
        search.TextChanged += (_, _) => Filter();
        people.ItemTemplate = new FuncDataTemplate<UserProfile>((u, _) =>
        {
            if (u is null)
                return new Border(); // The virtualized presenter clears its item while recycling.
            var name = string.IsNullOrWhiteSpace(u.DisplayName) ? u.Username : u.DisplayName;
            var title = Text(name, 13, weight: FontWeight.SemiBold);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            title.TextWrapping = TextWrapping.NoWrap;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 7, Margin = new Thickness(1, 3) };
            AutomationProperties.SetName(row, name + " · " + u.Username);
            ToolTip.SetTip(row, name + " · " + u.Username);
            Cell(row, Avatar(Initials(u.DisplayName, u.Username), 28), 0);
            Cell(row, Stack(1, title, Text(u.Active ? u.Username : "Деактивовано", 11, "muted")), 1);
            return row;
        });
        people.SelectionChanged += (_, _) => { if (!changingSelection && people.SelectedItem is UserProfile account) Edit(account); };
        var add = Command("Додати", "AdminUserNew", "plus", () =>
        {
            changingSelection = true;
            people.SelectedItem = null;
            changingSelection = false;
            Edit(null);
            Report(feedback, "");
            return Task.CompletedTask;
        }, "primary");
        var directory = Card(Stack(10, Section("Каталог"), search, matches, people, Actions(add)), 12);
        directory.VerticalAlignment = VerticalAlignment.Top;
        Filter();
        var first = users.FirstOrDefault();
        Edit(first);
        if (first is not null)
            people.SelectedItem = first;
        return new DirectoryEditor(directory, editor, 720, .29);
    }
    private void Filter()
    {
        string text = search.Text?.Trim() ?? "";
        bool Match(string? value) => value?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true;
        var filtered = users.Where(u => text.Length == 0 || Match(u.Username) || Match(u.DisplayName) || Match(u.Workplace))
            .OrderBy(u => u.Username, StringComparer.CurrentCultureIgnoreCase).ToArray();
        changingSelection = true;
        try
        {
            people.ItemsSource = filtered;
            people.SelectedItem = filtered.FirstOrDefault(u => u.Username == editing);
        }
        finally { changingSelection = false; }
        matches.Text = filtered.Length == 0 ? "Збігів немає" : $"Знайдено облікових записів: {filtered.Length}";
    }

    private void Edit(UserProfile? user)
    {
        editing = user?.Username;
        editor.Children.Clear();
        var login = Input("AdminUserLogin", user?.Username, 64);
        login.IsReadOnly = user is not null;
        var display = Input("AdminUserDisplayName", user?.DisplayName, 120);
        var workplace = Input("AdminUserWorkplace", user?.Workplace, 160);
        var contacts = Input("AdminUserContact", user?.Contact, 240);
        var notes = Input("AdminUserNotes", user?.Notes, 1600);
        notes.AcceptsReturn = true;
        notes.TextWrapping = TextWrapping.Wrap;
        notes.MinHeight = 55;
        notes.MaxHeight = 120;
        var password = Input("AdminUserPassword");
        password.PasswordChar = '●';
        var isAdmin = Check("Адміністратор платформи", "AdminUserIsAdmin", user?.IsAdmin ?? false);
        var enabled = Check("Обліковий запис активний", "AdminUserActive", user?.Active ?? true);
        enabled.IsEnabled = user is not null;
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Cell(heading, Section(user is null ? "Новий обліковий запис" : "Профіль користувача"), 0);
        var accountState = new ContentControl();
        void ShowState(UserProfile saved) => accountState.Content = StatusBadge(saved.Active ? "Активний" : "Деактивовано", saved.Active ? "good" : "danger");
        if (user is not null)
        {
            ShowState(user);
            Cell(heading, accountState, 1);
        }
        var identity = Stack(12, heading, new AdaptivePair(Field("Логін", login), Field("Ім’я", display), 470, 11),
            new AdaptivePair(Field("Робоче місце", workplace), Field("Контакти", contacts), 470, 11),
            Field("Примітки", notes), Field(user is null ? "Пароль" : "Змінити пароль", password), Actions(enabled, isAdmin));
        editor.Children.Add(Card(identity, 15));

        var selectedGroups = (user?.GroupIds ?? []).ToHashSet(StringComparer.Ordinal);
        var preferences = new Dictionary<string, bool>(user?.FeatureVisibility ?? []);
        var pending = Id(Text("", 12, "warning"), "AccountAccessPending");
        var grantEditor = BuildGrants(user?.Permissions ?? [], "AdminGrant-", "Права доступу",
            grant => groups.Any(g => selectedGroups.Contains(g.Id) && g.Permissions.Contains(grant)));
        var featureRows = new Dictionary<string, TextBlock>();
        var featureForm = FeatureForm(preferences, featureRows, Explain);
        bool PreferencesDirty() => preferences.Count != (user?.FeatureVisibility?.Count ?? 0) ||
            preferences.Any(p => user?.FeatureVisibility?.TryGetValue(p.Key, out var value) != true || value != p.Value);
        void Explain()
        {
            var direct = grantEditor.Selected();
            var memberOf = groups.Where(g => selectedGroups.Contains(g.Id)).ToArray();
            bool Has(string key) => isAdmin.IsChecked == true || direct.Contains(key) || memberOf.Any(g => g.Permissions.Contains(key));
            bool dirty = !direct.SetEquals(user?.Permissions ?? []) || !selectedGroups.SetEquals(user?.GroupIds ?? []) ||
                isAdmin.IsChecked != (user?.IsAdmin ?? false) || PreferencesDirty();
            pending.Text = dirty ? "Є незбережені налаштування доступу" : "";
            pending.IsVisible = dirty;
            foreach (var mod in modules)
            {
                foreach (var key in mod.ActionPermissions.Values.Concat(mod.CapabilityPermissions.Values).Append(mod.Permission).Distinct())
                {
                    if (!grantEditor.Sources.TryGetValue(key, out var line)) continue;
                    var sources = memberOf.Where(g => g.Permissions.Contains(key)).Select(g => g.Name).ToList();
                    if (direct.Contains(key)) sources.Insert(0, "індивідуально");
                    if (isAdmin.IsChecked == true) sources.Add("адміністратор");
                    bool allowed = Has(key) && Has(mod.Permission);
                    line.Text = allowed ? "Надано · " + string.Join(", ", sources) :
                        sources.Count == 0 ? "Не надано" : string.Join(", ", sources) + " · потрібен доступ до модуля";
                    line.Classes.Set("good", allowed);
                    line.Classes.Set("muted", !allowed);
                }
                foreach (var f in mod.Features ?? [])
                {
                    if (!featureRows.TryGetValue(f.Id, out var line)) continue;
                    line.Text = !mod.Enabled || !mod.Available ? "Модуль недоступний" :
                        !Has(mod.Permission) || !Has(f.Permission) ? "Недоступно без дозволу" :
                        preferences.GetValueOrDefault(f.Id, f.DefaultVisible) ? "Видно в інтерфейсі" : "Приховано в інтерфейсі";
                }
            }
        }
        var membership = MembershipForm(selectedGroups, Explain, out updateMembership);
        updateMembership();
        isAdmin.IsCheckedChanged += (_, _) => Explain();
        foreach (var choice in grantEditor.Boxes.Values) choice.IsCheckedChanged += (_, _) => Explain();
        editor.Children.Add(Card(Stack(9, Section("Членство у групах"), membership, pending), 15));
        editor.Children.Add(Card(grantEditor.Layout, 15));
        if (featureForm is not null) editor.Children.Add(Card(featureForm, 15));
        accountDirty = () => (login.Text ?? "") != (user?.Username ?? "") || (display.Text ?? "") != (user?.DisplayName ?? "") ||
            (workplace.Text ?? "") != (user?.Workplace ?? "") || (contacts.Text ?? "") != (user?.Contact ?? "") ||
            (notes.Text ?? "") != (user?.Notes ?? "") || !string.IsNullOrEmpty(password.Text) ||
            enabled.IsChecked != (user?.Active ?? true) || isAdmin.IsChecked != (user?.IsAdmin ?? false) ||
            !selectedGroups.SetEquals(user?.GroupIds ?? []) || !grantEditor.Selected().SetEquals(user?.Permissions ?? []) || PreferencesDirty();
        var save = Command(user is null ? "Створити користувача" : "Зберегти зміни", "AdminUserSave", "check", async () =>
        {
            var username = login.Text?.Trim() ?? "";
            if (username.Length == 0)
                throw new ArgumentException("Введіть логін користувача.");
            if ((user is null || !string.IsNullOrEmpty(password.Text)) && (password.Text?.Length ?? 0) < 12)
                throw new ArgumentException("Пароль має містити щонайменше 12 символів.");
            var data = new
            {
                username,
                displayName = display.Text ?? "",
                workplace = workplace.Text ?? "",
                contact = contacts.Text ?? "",
                notes = notes.Text ?? "",
                isAdmin = isAdmin.IsChecked == true,
                active = enabled.IsChecked == true,
                permissions = grantEditor.Selected(),
                groupIds = selectedGroups.ToArray(),
                featureVisibility = preferences,
                revision = user?.Revision,
                password = string.IsNullOrEmpty(password.Text) ? null : password.Text
            };
            await session.SendAsync(user is null ? HttpMethod.Post : HttpMethod.Put,
                user is null ? "api/admin/users" : "api/admin/users/" + Uri.EscapeDataString(user.Username), JsonContent.Create(data));
            password.Clear();
            users = await session.GetAsync<UserProfile[]>("api/admin/users");
            var saved = users.First(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase));
            if (user is null) Edit(saved);
            else
            {
                user = saved;
                display.Text = saved.DisplayName; workplace.Text = saved.Workplace;
                contacts.Text = saved.Contact; notes.Text = saved.Notes;
                ShowState(saved);
                Explain();
            }
            Filter();
            Success(feedback, "Профіль користувача збережено.");
        }, "primary");
        Control buttons;
        if (user is not null)
            buttons = PairedActions(save, Command("Скасувати зміни", "AdminUserDiscard", "close", async () =>
            {
                if (!accountDirty()) return;
                var dialog = new Window { Title = "Скасування змін", Width = 370, SizeToContent = SizeToContent.Height,
                    CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                var keep = Button("Редагувати далі", "KeepAccountDraft", "edit");
                var discard = Button("Скасувати зміни", "DiscardAccountDraft", "close", "danger");
                keep.IsCancel = true;
                keep.Click += (_, _) => dialog.Close(false);
                discard.Click += (_, _) => dialog.Close(true);
                dialog.Content = new Border { Padding = new Thickness(18), Child = Stack(12, Section("Скасувати незбережені зміни?"), PairedActions(keep, discard)) };
                if (!await dialog.ShowDialog<bool>(owner)) return;
                users = await session.GetAsync<UserProfile[]>("api/admin/users");
                Edit(users.First(x => x.Username == user.Username));
                Filter();
                Report(feedback, "Відновлено збережену картку.");
            }));
        else buttons = Actions(save);
        editor.Children.Add(buttons);
    }
    private static CheckBox Check(string title, string id, bool value) => Id(new CheckBox { Content = title, IsChecked = value }, id);
    private static string GrantTitle(string grant) => grant.Split('.').Last() switch
    {
        "view" => "Переглядати записи",
        "use" => "Користуватися модулем",
        "create" => "Створювати записи",
        "manage" => "Обробляти й редагувати записи",
        "ingest" => "Передавати дані від джерел",
        "edit" => "Редагувати записи",
        "delete" => "Видаляти записи",
        "export" => "Експортувати дані",
        _ => "Додатковий дозвіл · " + grant
    };

    private void RenderModules()
    {
        var sorted = modules.OrderBy(x => x.Name).ToArray();
        if (sorted.Length > 0 && sorted.Length == renderedModules.Length && sorted.Select(m => m.Id).SequenceEqual(renderedModules.Select(m => m.Id)))
        {
            for (int i = 0; i < sorted.Length; i++)
            {
                var before = renderedModules[i];
                var after = sorted[i];
                if ((before.Enabled, before.Available, before.Name, before.Version, before.Icon) !=
                    (after.Enabled, after.Available, after.Name, after.Version, after.Icon))
                    modulesList.Children[i + 1] = ModuleCard(after);
            }
            renderedModules = sorted;
            return;
        }
        renderedModules = sorted;
        modulesList.Children.Clear();
        var bar = Actions(Command("Імпортувати пакет", "AdminModuleImport", "upload", () => Upload(null), "primary"));
        modulesList.Children.Add(bar);
        if (modules.Length == 0)
        {
            modulesList.Children.Add(Card(Text("Установлених модулів немає.", 14, "muted")));
            return;
        }
        foreach (var item in sorted) modulesList.Children.Add(ModuleCard(item));
    }
    private Module[] renderedModules = [];
    private Control ModuleCard(Module m)
    {
        var endpoint = "api/admin/modules/" + Uri.EscapeDataString(m.Id);
        var title = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        Cell(title, IconBox(m.Icon ?? "module", 36), 0);
        Cell(title, Stack(1, Text(m.Name, 16, weight: FontWeight.SemiBold), Text($"{m.Id} · v{m.Version}", 12, "muted")), 1);
        Cell(title, StatusBadge(m.Enabled ? (m.Available ? "Активний" : "Недоступний") : "Вимкнено",
            m.Enabled ? (m.Available ? "good" : "warning") : "danger"), 2);
        var commands = Actions(Command(m.Enabled ? "Вимкнути" : "Увімкнути", "AdminToggle-" + m.Id, "power", async () =>
        {
            await session.SendAsync(HttpMethod.Put, endpoint + "/enabled", JsonContent.Create(new
            {
                enabled = !m.Enabled
            }));
            await ReloadModules();
            Success(feedback, m.Enabled ? "Модуль вимкнено. Дані збережено." : "Модуль увімкнено.");
        }, m.Enabled ? null : "good"), Command("Оновити пакет", "AdminUpgrade-" + m.Id, "upload", () => Upload(m)),
        Command("Видалити", "AdminDelete-" + m.Id, "trash", async () =>
        {
            if (!await ConfirmDelete(m))
            {
                Report(feedback, "");
                return;
            }
            await session.SendAsync(HttpMethod.Delete, endpoint, headers: new()
            {
                ["X-AdminCore-Module-Version"] = m.Version,
                ["X-Confirm-Module"] = m.Id
            });
            await ReloadModules();
            Report(feedback, "Модуль і його дані видалено.");
        }, "destructive"));
        return Card(Stack(10, title, Rule(), commands), 14);
    }
    private async Task ReloadModules()
    {
        var refreshed = await session.GetAsync<Module[]>("api/admin/modules");
        bool changed = !modules.Select(m => (m.Id, m.Version, m.Enabled, m.Available))
            .SequenceEqual(refreshed.Select(m => (m.Id, m.Version, m.Enabled, m.Available)));
        modules = refreshed;
        RenderModules();
        if (changed)
        {
            if (!accountDirty()) Edit(users.FirstOrDefault(u => u.Username == editing));
            if (!groupDirty()) EditGroup(groups.FirstOrDefault(g => g.Id == selectedGroup));
        }
    }
    private async Task Upload(Module? current)
    {
        var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = current is null ? "Імпорт модуля" : "Оновлення пакета модуля",
            FileTypeFilter = [new FilePickerFileType("Пакети AdminCore") { Patterns = ["*.acmod"] }]
        });
        if (files.Count == 0)
        {
            Report(feedback, "");
            return;
        }
        Report(feedback, "Завантаження пакета " + files[0].Name + "…");
        await using var stream = await files[0].OpenReadAsync();
        using var content = new StreamContent(stream);
        content.Headers.ContentType = new("application/octet-stream");
        if (current is null)
            await session.SendAsync(HttpMethod.Post, "api/admin/modules/import", content);
        else
            await session.SendAsync(HttpMethod.Put, "api/admin/modules/" + Uri.EscapeDataString(current.Id) + "/package", content,
            new()
            {
                ["X-AdminCore-Module-Version"] = current.Version
            });
        await ReloadModules();
        Success(feedback, current is null ? "Пакет установлено." : "Пакет оновлено.");
    }
    private async Task<bool> ConfirmDelete(Module m)
    {
        var dialog = new Window
        {
            Title = "Видалення модуля",
            Width = 410,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var check = Input("AdminDeleteConfirmation", max: 64);
        var cancel = Button("Скасувати", "AdminDeleteCancel", "close");
        cancel.IsCancel = true;
        var remove = Button("Видалити дані", "AdminDeleteConfirm", "trash", "destructive");
        remove.IsEnabled = false;
        check.TextChanged += (_, _) => remove.IsEnabled = check.Text == m.Id;
        cancel.Click += (_, _) => dialog.Close(false);
        remove.Click += (_, _) => dialog.Close(true);
        var form = Stack(14, Section("Видалити " + m.Name + "?"), Text("Базу даних модуля та всі його записи буде видалено."),
            Field("Для підтвердження введіть " + m.Id, check), PairedActions(cancel, remove));
        form.Margin = new Thickness(22);
        dialog.Content = form;
        return await dialog.ShowDialog<bool>(owner);
    }
    private Control SettingsTab(string name, Access? access)
    {
        var field = Input("AdminPlatformName", name, 100);
        var save = Command("Зберегти назву", "AdminSettingsSave", "check", async () =>
        {
            string value = field.Text?.Trim() ?? "";
            if (value.Length == 0)
                throw new ArgumentException("Введіть назву платформи.");
            await session.SendAsync(HttpMethod.Put, "api/admin/settings/platform-name", JsonContent.Create(new
            {
                value
            }));
            name = value;
            field.Text = value;
            Success(feedback, "Назву платформи збережено.");
        }, "primary");
        var settings = Stack(12, Card(Stack(12, Section("Платформа"), Field("Назва платформи", field), Actions(save))));
        var restriction = Stack(12, WithHelp(Section("Доступ до платформи"), "Режим доступу",
            "Оберіть режим і натисніть «Застосувати режим». Перевірка відкритих сеансів застосує новий режим до підключених клієнтів.",
            "AccessModeHelp"), Text("Обмеження залишає доступ лише адміністраторам і завершує сеанси звичайних користувачів.", 13, "warning"));
        if (access is null)
            restriction.Children.Add(Text("Ця версія сервера не підтримує керування режимом доступу.", 13, "muted"));
        else
        {
            var toggle = Id(new ToggleSwitch
            {
                Content = "Обмежити доступ користувачів",
                IsChecked = access.Restricted,
                OnContent = "Увімкнено",
                OffContent = "Вимкнено"
            }, "AdminAccessRestricted");
            var state = Text(access.Restricted ? "Поточний режим · лише адміністратори" : "Поточний режим · звичайний доступ", 13);
            refreshSettings = async () =>
            {
                bool cleanName = field.Text == name;
                bool cleanAccess = toggle.IsChecked == access.Restricted;
                var live = await session.GetAsync<Settings>("api/settings");
                var mode = await ReadAccess();
                name = live.PlatformName;
                if (cleanName) field.Text = name;
                if (mode is null) return;
                access = mode;
                if (cleanAccess) toggle.IsChecked = mode.Restricted;
                state.Text = mode.Restricted ? "Поточний режим · лише адміністратори" : "Поточний режим · звичайний доступ";
            };
            restriction.Children.Add(state);
            restriction.Children.Add(toggle);
            restriction.Children.Add(Actions(Command("Застосувати режим", "AdminAccessSave", "shield", async () =>
            {
                await session.SendAsync(HttpMethod.Put, "api/admin/access", JsonContent.Create(new
                {
                    restricted = toggle.IsChecked == true
                }));
                var actual = await session.GetAsync<Access>("api/admin/access");
                access = actual;
                toggle.IsChecked = actual.Restricted;
                state.Text = actual.Restricted ? "Поточний режим · лише адміністратори" : "Поточний режим · звичайний доступ";
                Success(feedback, "Режим доступу оновлено.");
            })));
        }
        settings.Children.Add(Card(restriction));
        return settings;
    }
}
