using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    private readonly StackPanel modulesList = Stack(10);
    private readonly Grid editor = new();
    private DirectoryEditor? userDirectory, groupDirectory;
    private readonly TextBox search = Input("AdminUserSearch", max: 160);
    private readonly ListBox people = Id(new ListBox { MaxHeight = 420, MinHeight = 65 }, "AdminUserChoice");
    private readonly TextBlock matches = Text("", 12, "muted");
    private UserProfile[] users = [];
    private Module[] modules = [];
    private AccessGroup[] groups = [];
    private bool ordinaryAccessRestricted;
    private Func<Task> refreshSettings = () => Task.CompletedTask;
    private Action updateMembership = () => { };
    private string? editing;
    private UserProfile? boundAccount;
    private AccessGroup? boundGroup;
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
        ordinaryAccessRestricted = (await accessLoad)?.Restricted == true;
        AddTab("Користувачі", "AdminUsersTab", "users", PeopleTab());
        AddTab("Групи", "AdminGroupsTab", "shield", GroupsTab());
        AddTab("Модулі", "AdminModulesTab", "module", modulesList);
        AddTab("Налаштування", "AdminSettingsTab", "settings", SettingsTab((await settingsLoad).PlatformName, await accessLoad));
        RenderModules();
        tabs.SelectionChanged += SectionChanged;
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
            var avatar = Avatar(Initials(u.DisplayName, u.Username), 28);
            avatar.Opacity = u.Active ? 1 : .55;
            Cell(row, avatar, 0);
            var info = Stack(1, title, Text(u.Username, 12, "muted"), Text(u.IsAdmin ? "Адміністратор" : "Працівник", 11, "muted"));
            if (!u.Active) info.Children.Add(Text("Неактивний", 11, "muted", FontWeight.SemiBold));
            Cell(row, info, 1);
            return row;
        });
        people.SelectionChanged += async (_, _) =>
        {
            if (changingSelection || people.SelectedItem is not UserProfile next || next.Username == editing) return;
            changingSelection = true;
            people.SelectedItem = users.FirstOrDefault(x => x.Username == editing);
            changingSelection = false;
            if (!await ConfirmNavigationAsync()) return;
            Edit(users.FirstOrDefault(x => x.Username == next.Username));
            Filter();
            userDirectory?.CloseCatalog();
        };
        var add = Button("Додати", "AdminUserNew", "plus", "primary");
        add.Click += async (_, _) =>
        {
            if (!await ConfirmNavigationAsync()) return;
            Edit(null);
            Filter();
            userDirectory?.CloseCatalog();
        };
        var directory = Card(Stack(10, Section("Каталог"), search, matches, people, Actions(add)), 12);
        directory.VerticalAlignment = VerticalAlignment.Top;
        Filter();
        var first = users.FirstOrDefault();
        Edit(first);
        if (first is not null)
            people.SelectedItem = first;
        return userDirectory = new DirectoryEditor(directory, editor, 675, .28, "AdminUser");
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

    private void Edit(UserProfile? user, int page = 0, string? result = null)
    {
        accountForm = null;
        editing = user?.Username;
        boundAccount = user;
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
        var title = user is null ? "Новий обліковий запис" : string.IsNullOrWhiteSpace(user.DisplayName) ? user.Username : user.DisplayName;
        Cell(heading, Stack(1, Section(title), Text(user is null ? "Створення користувача" : user.Username + " · " + (user.IsAdmin ? "Адміністратор" : "Працівник"), 12, "muted")), 0);
        var accountState = new ContentControl();
        void ShowState(UserProfile saved) => accountState.Content = StatusBadge(saved.Active ? "Активний" : "Неактивний", saved.Active ? "good" : "danger");
        if (user is not null)
        {
            ShowState(user);
            Cell(heading, accountState, 1);
        }
        var profileFields = new DraftSection();
        Control TextField(string label, TextBox box, string? saved) =>
            profileFields.Track(Field(label, box), AutomationProperties.GetAutomationId(box)!, label,
                () => DraftChange.Between(saved, box.Text?.Trim()));
        var identity = Stack(12, new AdaptivePair(TextField("Логін", login, user?.Username), TextField("Ім’я", display, user?.DisplayName), 470, 11),
            new AdaptivePair(TextField("Робоче місце", workplace, user?.Workplace), TextField("Контакти", contacts, user?.Contact), 470, 11),
            TextField("Примітки", notes, user?.Notes),
            profileFields.Track(Field(user is null ? "Пароль" : "Змінити пароль", password), "AdminUserPassword", "Пароль",
                () => string.IsNullOrEmpty(password.Text) ? null : new(user is null ? "Буде встановлено пароль" : "Буде встановлено новий пароль")),
            new AdaptivePair(profileFields.Track(enabled, "AdminUserActive", "Стан облікового запису",
                    () => DraftChange.Between(user?.Active == false ? "Неактивний" : "Активний", enabled.IsChecked == true ? "Активний" : "Неактивний")),
                profileFields.Track(isAdmin, "AdminUserIsAdmin", "Роль",
                    () => DraftChange.Between(user?.IsAdmin == true ? "Адміністратор" : "Працівник", isAdmin.IsChecked == true ? "Адміністратор" : "Працівник")), 450, 8));

        var originalGroups = groups.Where(g => user?.GroupIds?.Contains(g.Id) == true).ToArray();
        var selectedGroups = (user?.GroupIds ?? []).ToHashSet(StringComparer.Ordinal);
        var originalPreferences = user?.FeatureVisibility ?? [];
        var preferences = new Dictionary<string, bool>(originalPreferences);
        var visibilityFields = new DraftSection();
        AdminEditSurface? surface = null;
        var grantEditor = BuildGrants(user?.Permissions ?? [], "AdminGrant-", "Права доступу",
            grant => isAdmin.IsChecked == true || groups.Any(g => selectedGroups.Contains(g.Id) && g.Permissions.Contains(grant)));
        var featureRows = new Dictionary<string, TextBlock>();
        var featureForm = FeatureForm(preferences, originalPreferences, visibilityFields, featureRows, Explain);
        void Explain()
        {
            var direct = grantEditor.Selected();
            var memberOf = groups.Where(g => selectedGroups.Contains(g.Id)).ToArray();
            bool Has(string key) => isAdmin.IsChecked == true || direct.Contains(key) || memberOf.Any(g => g.Permissions.Contains(key));
            bool Had(string key) => user is not null && (user.IsAdmin || (user.EffectivePermissions?.Contains(key) ??
                (user.Permissions.Contains(key) || originalGroups.Any(g => g.Permissions.Contains(key)))));
            foreach (var mod in modules)
            {
                string AccessText(string key, bool draft)
                {
                    var sources = (draft ? memberOf : originalGroups).Where(g => g.Permissions.Contains(key)).Select(g => g.Name).ToList();
                    if (draft ? direct.Contains(key) : user?.Permissions.Contains(key) == true) sources.Insert(0, "індивідуально");
                    if (draft ? isAdmin.IsChecked == true : user?.IsAdmin == true) sources.Add("адміністратор");
                    bool has = draft ? Has(key) : Had(key), hasModule = draft ? Has(mod.Permission) : Had(mod.Permission);
                    bool admin = draft ? isAdmin.IsChecked == true : user?.IsAdmin == true;
                    string access = !(draft ? enabled.IsChecked == true : user?.Active == true) ? "Недоступно · обліковий запис неактивний" :
                        ordinaryAccessRestricted && !admin ? "Тимчасово обмежено доступ користувачів" :
                        !mod.Enabled || !mod.Available ? "Модуль недоступний" :
                        has && hasModule ? "Надано" : has ? "Потрібен доступ до модуля" : "Не надано";
                    if (!draft && user is null) return "Не надано";
                    return sources.Count == 0 ? access : access + " · " + string.Join(", ", sources);
                }
                foreach (var key in mod.ActionPermissions.Values.Concat(mod.CapabilityPermissions.Values).Append(mod.Permission).Distinct())
                {
                    if (!grantEditor.Sources.TryGetValue(key, out var line)) continue;
                    string before = AccessText(key, false), after = AccessText(key, true);
                    bool preview = before != after || direct.Contains(key) != (user?.Permissions.Contains(key) == true);
                    line.Text = preview ? $"Підтверджено: {before}\nПісля збереження: {after}" : before;
                    bool allowed = !preview && before.StartsWith("Надано", StringComparison.Ordinal);
                    line.Classes.Set("good", allowed);
                    line.Classes.Set("muted", !allowed);
                }
                foreach (var f in mod.Features ?? [])
                {
                    if (!featureRows.TryGetValue(f.Id, out var line)) continue;
                    string Visibility(bool draft) => !mod.Enabled || !mod.Available ? "Модуль недоступний" :
                        !(draft ? enabled.IsChecked == true : user?.Active != false) ? "Обліковий запис неактивний" :
                        ordinaryAccessRestricted && !(draft ? isAdmin.IsChecked == true : user?.IsAdmin == true) ? "Тимчасово обмежено доступ користувачів" :
                        !(draft ? Has(mod.Permission) && Has(f.Permission) : Had(mod.Permission) && Had(f.Permission)) ? "Недоступно без дозволу" :
                        (draft ? preferences : originalPreferences).GetValueOrDefault(f.Id, f.DefaultVisible) ? "Видно в інтерфейсі" : "Приховано в інтерфейсі";
                    var before = Visibility(false);
                    var after = Visibility(true);
                    line.Text = before == after ? before : $"Підтверджено: {before}\nПісля збереження: {after}";
                }
            }
            surface?.RefreshCounts();
        }
        string GroupNames(IEnumerable<string> ids)
        {
            var names = ids.Select(id => groups.FirstOrDefault(g => g.Id == id)?.Name ??
                user?.Groups?.FirstOrDefault(g => g.Id == id)?.Name ?? "Видалена група").Order(StringComparer.CurrentCulture);
            var joined = string.Join(", ", names);
            return joined.Length == 0 ? "Без груп" : joined;
        }
        var membership = profileFields.Track(MembershipForm(selectedGroups, Explain, out updateMembership), "Membership", "Членство у групах", () =>
            selectedGroups.SetEquals(user?.GroupIds ?? []) ? null : new(GroupNames(user?.GroupIds ?? []) + " → " + GroupNames(selectedGroups)));
        updateMembership();
        isAdmin.IsCheckedChanged += (_, _) => Explain();
        foreach (var choice in grantEditor.Boxes.Values) choice.IsCheckedChanged += (_, _) => Explain();
        string? created = null;
        async Task Reload()
        {
            var fresh = await session.GetAsync<UserProfile[]>("api/admin/users");
            users = fresh;
            var id = created ?? user?.Username;
            Edit(id is null ? null : fresh.Single(x => x.Username == id), surface!.PageIndex, "Відновлено збережений стан");
            Filter();
        }
        async Task Save()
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
            var reply = await session.SendAsync(user is null ? HttpMethod.Post : HttpMethod.Put,
                user is null ? "api/admin/users" : "api/admin/users/" + Uri.EscapeDataString(user.Username), JsonContent.Create(data));
            if (user is null) created = username.ToLowerInvariant();
            var confirmed = reply?.Deserialize<UserProfile>(Wire);
            if (confirmed is null)
            {
                // A legacy successful write with no representation commits the mutation. All retries now only read.
                surface!.AwaitSavedRecord(username);
                password.Text = "";
                await Reload();
                return;
            }
            users = users.Where(x => x.Username != confirmed.Username).Append(confirmed).ToArray();
            Edit(confirmed, surface!.PageIndex, "Зміни збережено");
            Filter();
            RenderGroupRows();
        }
        var profile = Stack(9, Card(identity, 14), Card(Stack(8, Section("Членство у групах"), membership), 14));
        surface = new AdminEditSurface("AdminUser", title, heading,
            [new("Profile", "Профіль", profile, profileFields),
             new("Permissions", "Дозволи", Card(grantEditor.Layout, 14), grantEditor.Draft),
             new("Visibility", "Видимість", Card(featureForm ?? Text("Немає керованих функцій."), 14), visibilityFields)],
            page, Save, Reload, result);
        foreach (var field in new[] { login, display, workplace, contacts, notes, password })
            field.TextChanged += (_, _) => surface.RefreshCounts();
        enabled.IsCheckedChanged += (_, _) => Explain();
        accountForm = surface;
        editor.Children.Add(surface);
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
            if (accountForm is { Count: 0, AwaitingRead: false }) Edit(users.FirstOrDefault(u => u.Username == editing), accountForm.PageIndex);
            if (groupForm?.Count == 0) EditGroup(groups.FirstOrDefault(g => g.Id == selectedGroup), groupForm.PageIndex);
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
                SetOrdinaryAccess(mode);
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
                SetOrdinaryAccess(actual);
                toggle.IsChecked = actual.Restricted;
                state.Text = actual.Restricted ? "Поточний режим · лише адміністратори" : "Поточний режим · звичайний доступ";
                Success(feedback, "Режим доступу оновлено.");
            })));
        }
        settings.Children.Add(Card(restriction));
        return settings;
    }

    private void SetOrdinaryAccess(Access? policy)
    {
        bool restricted = policy?.Restricted == true;
        if (ordinaryAccessRestricted == restricted) return;
        ordinaryAccessRestricted = restricted;
        updateMembership();
    }
}
