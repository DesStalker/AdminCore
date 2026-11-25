using System.Net;
using System.Net.Http.Json;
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

internal sealed class AdminPanel
{
    private sealed record Module(string Id, string Name, string Version, bool Enabled, bool Available, string Permission,
        Dictionary<string, string> ActionPermissions, Dictionary<string, string> CapabilityPermissions, string? Icon = null);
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
        var accessLoad = ReadAccess();
        await Task.WhenAll(moduleLoad, usersLoad, settingsLoad, accessLoad);
        modules = await moduleLoad;
        users = await usersLoad;
        AddTab("Користувачі", "AdminUsersTab", "users", PeopleTab());
        AddTab("Модулі", "AdminModulesTab", "module", modulesList);
        AddTab("Налаштування", "AdminSettingsTab", "settings", SettingsTab((await settingsLoad).PlatformName, await accessLoad));
        RenderModules();
        var result = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        result.Children.Add(feedback);
        Cell(result, tabs, 0, 1);
        return result;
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
        var tab = Id(new TabItem
        {
            Header = Row(7, new Glyph(glyph, 16), Text(title, 13, weight: FontWeight.SemiBold)),
            Content = new ScrollViewer
            {
                Content = content,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 12, 5, 4)
            }
        }, id);
        AutomationProperties.SetName(tab, title);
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
        var reload = Command("Оновити список", "AdminUsersRefresh", "refresh", async () =>
        {
            users = await session.GetAsync<UserProfile[]>("api/admin/users");
            Filter();
            Report(feedback, "Список користувачів оновлено.");
        });
        var directory = Card(Stack(10, Section("Каталог"), search, matches, people, Actions(add, reload)), 12);
        directory.VerticalAlignment = VerticalAlignment.Top;
        Filter();
        var first = users.FirstOrDefault();
        Edit(first);
        if (first is not null)
            people.SelectedItem = first;
        return new AdaptivePair(directory, editor, 720, 14, .29);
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
        if (user is not null)
            Cell(heading, Badge(user.Active ? "Активний" : "Деактивовано", user.Active), 1);
        var identity = Stack(12, heading, new AdaptivePair(Field("Логін", login), Field("Ім’я", display), 470, 11),
            new AdaptivePair(Field("Робоче місце", workplace), Field("Контакти", contacts), 470, 11),
            Field("Примітки", notes), Field(user is null ? "Пароль" : "Змінити пароль", password), Actions(enabled, isAdmin));
        editor.Children.Add(Card(identity, 15));

        var choices = new Dictionary<string, CheckBox>();
        var permissions = Stack(11, Section("Дозволи модулів"));
        foreach (var module in modules.OrderBy(m => m.Name))
        {
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
            Cell(head, IconBox(module.Icon ?? "module", 27), 0);
            Cell(head, Text(module.Name, 14, weight: FontWeight.SemiBold), 1);
            var basic = Check("Доступ до модуля", "AdminGrant-" + module.Permission, user?.Permissions.Contains(module.Permission) == true);
            ToolTip.SetTip(basic, module.Permission);
            choices[module.Permission] = basic;
            var extra = Stack(0);
            var details = new List<CheckBox>();
            foreach (string grant in module.ActionPermissions.Values.Concat(module.CapabilityPermissions.Values)
                .Where(g => g != module.Permission).Distinct(StringComparer.Ordinal).Order())
            {
                var field = Check(GrantTitle(grant), "AdminGrant-" + grant, user?.Permissions.Contains(grant) == true);
                ToolTip.SetTip(field, grant);
                choices[grant] = field;
                details.Add(field);
                field.IsCheckedChanged += (_, _) => { if (field.IsChecked == true) basic.IsChecked = true; };
                extra.Children.Add(field);
            }
            basic.IsCheckedChanged += (_, _) => { if (basic.IsChecked != true) foreach (var c in details) c.IsChecked = false; };
            extra.Margin = new Thickness(15, 0, 0, 0);
            permissions.Children.Add(Rule());
            permissions.Children.Add(Stack(3, head, basic, extra));
        }
        if (modules.Length == 0)
            permissions.Children.Add(Text("Після встановлення модуля тут з’являться його дозволи.", 13, "muted"));
        editor.Children.Add(Card(permissions, 15));
        var save = Command(user is null ? "Створити користувача" : "Зберегти зміни", "AdminUserSave", "check", async () =>
        {
            var username = login.Text?.Trim() ?? "";
            if (username.Length == 0)
                throw new ArgumentException("Введіть логін користувача.");
            if ((user is null || !string.IsNullOrEmpty(password.Text)) && (password.Text?.Length ?? 0) < 12)
                throw new ArgumentException("Пароль має містити щонайменше 12 символів.");
            var grants = (user?.Permissions ?? []).Where(g => !choices.ContainsKey(g))
                .Concat(choices.Where(x => x.Value.IsChecked == true).Select(x => x.Key)).Distinct().ToArray();
            var data = new
            {
                username,
                displayName = display.Text ?? "",
                workplace = workplace.Text ?? "",
                contact = contacts.Text ?? "",
                notes = notes.Text ?? "",
                isAdmin = isAdmin.IsChecked == true,
                active = enabled.IsChecked == true,
                permissions = grants,
                revision = user?.Revision,
                password = string.IsNullOrEmpty(password.Text) ? null : password.Text
            };
            await session.SendAsync(user is null ? HttpMethod.Post : HttpMethod.Put,
                user is null ? "api/admin/users" : "api/admin/users/" + Uri.EscapeDataString(user.Username), JsonContent.Create(data));
            password.Clear();
            users = await session.GetAsync<UserProfile[]>("api/admin/users");
            Edit(users.First(u => u.Username.Equals(username, StringComparison.OrdinalIgnoreCase)));
            Filter();
            Report(feedback, "Профіль користувача збережено.");
        }, "primary");
        var buttons = Actions(save);
        if (user is not null)
            buttons.Children.Add(Command("Перечитати картку", "AdminUserReload", "refresh", async () =>
            {
                users = await session.GetAsync<UserProfile[]>("api/admin/users");
                Edit(users.First(x => x.Username == user.Username));
                Filter();
                Report(feedback, "Завантажено збережені дані.");
            }));
        editor.Children.Add(buttons);
    }
    private static CheckBox Check(string title, string id, bool value) => Id(new CheckBox { Content = title, IsChecked = value }, id);
    private static string GrantTitle(string grant) => grant.Split('.').Last() switch
    {
        "view" => "Переглядати записи",
        "use" => "Користуватися модулем",
        "create" => "Створювати записи",
        "manage" => "Обробляти й редагувати записи",
        "ingest" => "Приймати звіти від джерел",
        "edit" => "Редагувати записи",
        "delete" => "Видаляти записи",
        "export" => "Експортувати дані",
        _ => "Додатковий дозвіл · " + grant
    };

    private void RenderModules()
    {
        modulesList.Children.Clear();
        var bar = Actions(Command("Імпортувати пакет", "AdminModuleImport", "upload", () => Upload(null), "primary"),
            Command("Оновити список", "AdminModulesRefresh", "refresh", async () => { await ReloadModules(); Report(feedback, "Каталог модулів оновлено."); }));
        modulesList.Children.Add(bar);
        if (modules.Length == 0)
        {
            modulesList.Children.Add(Card(Text("Установлених модулів немає.", 14, "muted")));
            return;
        }
        foreach (var m in modules.OrderBy(x => x.Name))
        {
            var endpoint = "api/admin/modules/" + Uri.EscapeDataString(m.Id);
            var title = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
            Cell(title, IconBox(m.Icon ?? "module", 36), 0);
            Cell(title, Stack(1, Text(m.Name, 16, weight: FontWeight.SemiBold), Text($"{m.Id} · v{m.Version}", 12, "muted")), 1);
            Cell(title, Badge(m.Enabled ? (m.Available ? "Активний" : "Недоступний") : "Вимкнено", m.Enabled && m.Available), 2);
            var commands = Actions(Command(m.Enabled ? "Вимкнути" : "Увімкнути", "AdminToggle-" + m.Id, "power", async () =>
            {
                await session.SendAsync(HttpMethod.Put, endpoint + "/enabled", JsonContent.Create(new
                {
                    enabled = !m.Enabled
                }));
                await ReloadModules();
                Report(feedback, m.Enabled ? "Модуль вимкнено. Дані збережено." : "Модуль увімкнено.");
            }), Command("Оновити пакет", "AdminUpgrade-" + m.Id, "upload", () => Upload(m)),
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
            }, "danger"));
            modulesList.Children.Add(Card(Stack(10, title, Rule(), commands), 14));
        }
    }
    private async Task ReloadModules()
    {
        modules = await session.GetAsync<Module[]>("api/admin/modules");
        RenderModules();
        // The account editor owns its controls until the operator opens or reloads that account.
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
        Report(feedback, current is null ? "Пакет установлено." : "Пакет оновлено.");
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
        var cancel = Button("Скасувати", "AdminDeleteCancel");
        cancel.IsCancel = true;
        var remove = Button("Видалити дані", "AdminDeleteConfirm", "trash", "danger");
        remove.IsEnabled = false;
        check.TextChanged += (_, _) => remove.IsEnabled = check.Text == m.Id;
        cancel.Click += (_, _) => dialog.Close(false);
        remove.Click += (_, _) => dialog.Close(true);
        var form = Stack(14, Section("Видалити " + m.Name + "?"), Text("Базу даних модуля та всі його записи буде видалено."),
            Field("Для підтвердження введіть " + m.Id, check), Actions(cancel, remove));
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
            field.Text = value;
            Report(feedback, "Назву платформи збережено.");
        }, "primary");
        var settings = Stack(12, Card(Stack(12, Section("Платформа"), Field("Назва платформи", field), Actions(save))));
        var restriction = Stack(12, Section("Доступ до платформи"),
            Text("У режимі обмеження працюють лише адміністратори. Звичайні користувачі повернуться до входу під час перевірки сеансу.", 13, "muted"));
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
            restriction.Children.Add(state);
            restriction.Children.Add(toggle);
            restriction.Children.Add(Actions(Command("Застосувати режим", "AdminAccessSave", "shield", async () =>
            {
                await session.SendAsync(HttpMethod.Put, "api/admin/access", JsonContent.Create(new
                {
                    restricted = toggle.IsChecked == true
                }));
                var actual = await session.GetAsync<Access>("api/admin/access");
                toggle.IsChecked = actual.Restricted;
                state.Text = actual.Restricted ? "Поточний режим · лише адміністратори" : "Поточний режим · звичайний доступ";
                Report(feedback, "Режим доступу оновлено.");
            })));
        }
        settings.Children.Add(Card(restriction));
        return settings;
    }
}
