using System.Net.Http.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace AdminCore.Desktop;

internal static class AdminPanel
{
    private sealed record Module(string Id, string Name, string Version, bool Enabled, bool Available, string Permission,
        Dictionary<string, string> ActionPermissions, Dictionary<string, string> CapabilityPermissions);
    private sealed record Settings(string PlatformName);

    public static async Task<Control> OpenAsync(ServerSession session, Window owner)
    {
        var panel = new Workspace(session, owner);
        return await panel.LoadAsync();
    }

    private sealed class Workspace(ServerSession session, Window owner)
    {
        private readonly TabControl tabs = new();
        private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
        private readonly StackPanel editor = Stack();
        private readonly StackPanel modulesPanel = Stack();
        private readonly ComboBox userChoice = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
        private Module[] modules = [];
        private UserProfile[] users = [];
        private bool updatingSelection;

        public async Task<Control> LoadAsync()
        {
            var fetchModules = session.GetAsync<Module[]>("api/admin/modules");
            var fetchUsers = session.GetAsync<UserProfile[]>("api/admin/users");
            var fetchSettings = session.GetAsync<Settings>("api/settings");
            await Task.WhenAll(fetchModules, fetchUsers, fetchSettings);
            modules = await fetchModules;
            users = await fetchUsers;
            var settings = await fetchSettings;

            Identify(tabs, "AdminTabs");
            Identify(status, "AdminStatus");
            void AddTab(string title, string id, Control content)
            {
                var tab = new TabItem { Header = title, Content = Scroll(content) };
                Identify(tab, id);
                tabs.Items.Add(tab);
            }
            AddTab("Користувачі", "AdminUsersTab", UsersTab());
            AddTab("Модулі", "AdminModulesTab", modulesPanel);
            AddTab("Налаштування", "AdminSettingsTab", SettingsTab(settings.PlatformName));
            RenderModules();
            var view = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 6 };
            view.Children.Add(status);
            Grid.SetRow(tabs, 1);
            view.Children.Add(tabs);
            return view;
        }

        private StackPanel UsersTab()
        {
            var panel = Stack();
            Identify(userChoice, "AdminUserChoice");
            userChoice.SelectionChanged += (_, _) =>
            {
                if (!updatingSelection && userChoice.SelectedIndex >= 0) RenderAccount(users[userChoice.SelectedIndex]);
            };
            var actions = new WrapPanel();
            actions.Children.Add(Action("Новий користувач", "AdminUserNew", () =>
            {
                SelectUser(null);
                return Task.CompletedTask;
            }));
            actions.Children.Add(Action("Оновити список", "AdminUsersRefresh", async () =>
            {
                var selected = userChoice.SelectedIndex >= 0 ? users[userChoice.SelectedIndex].Username : null;
                users = await session.GetAsync<UserProfile[]>("api/admin/users");
                SelectUser(selected);
            }));
            panel.Children.Add(userChoice);
            panel.Children.Add(actions);
            panel.Children.Add(editor);
            SelectUser(users.FirstOrDefault()?.Username);
            return panel;
        }

        private void SelectUser(string? login)
        {
            updatingSelection = true;
            try
            {
                userChoice.ItemsSource = users.Select(u =>
                    $"{(u.DisplayName.Length > 0 ? u.DisplayName + " · " : "")}{u.Username}{(!u.Active ? " · Деактивовано" : "")}").ToArray();
                userChoice.SelectedIndex = Array.FindIndex(users, u => u.Username == login);
            }
            finally { updatingSelection = false; }
            RenderAccount(userChoice.SelectedIndex >= 0 ? users[userChoice.SelectedIndex] : null);
        }

        private void RenderAccount(UserProfile? user)
        {
            editor.Children.Clear();
            editor.Children.Add(Heading(user is null ? "Новий обліковий запис" : $"Обліковий запис · {user.Username}"));
            var login = Field(editor, "Логін", "AdminUserLogin", user?.Username, 64);
            login.IsReadOnly = user is not null;
            var display = Field(editor, "Ім’я", "AdminUserDisplayName", user?.DisplayName, 120);
            var workplace = Field(editor, "Робоче місце / кабінет", "AdminUserWorkplace", user?.Workplace, 160);
            var contact = Field(editor, "Контакти", "AdminUserContact", user?.Contact, 240);
            var notes = Field(editor, "Примітки", "AdminUserNotes", user?.Notes, 1600);
            var password = Field(editor, user is null ? "Пароль" : "Новий пароль (за потреби)", "AdminUserPassword", null, 256);
            password.PasswordChar = '●';
            var admin = Check(editor, "Адміністратор платформи", "AdminUserIsAdmin", user?.IsAdmin == true);
            var active = Check(editor, "Активний обліковий запис", "AdminUserActive", user?.Active ?? true);
            active.IsEnabled = user is not null;
            var choices = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
            foreach (var module in modules.OrderBy(m => m.Name))
            {
                editor.Children.Add(Heading(module.Name));
                var basic = choices[module.Permission] = Check(editor, GrantTitle(module.Permission), "AdminGrant-" + module.Permission,
                    user?.Permissions.Contains(module.Permission, StringComparer.Ordinal) == true);
                var actions = new List<CheckBox>();
                foreach (var grant in module.ActionPermissions.Values.Concat(module.CapabilityPermissions.Values)
                             .Where(g => g != module.Permission).Distinct(StringComparer.Ordinal))
                {
                    var action = choices[grant] = Check(editor, GrantTitle(grant), "AdminGrant-" + grant,
                        user?.Permissions.Contains(grant, StringComparer.Ordinal) == true);
                    action.Margin = new Thickness(18, 0, 0, 0);
                    actions.Add(action);
                    action.IsCheckedChanged += (_, _) => { if (action.IsChecked == true) basic.IsChecked = true; };
                }
                basic.IsCheckedChanged += (_, _) =>
                {
                    if (basic.IsChecked != true)
                        foreach (var action in actions) action.IsChecked = false;
                };
            }
            editor.Children.Add(Action(user is null ? "Створити" : "Зберегти зміни", "AdminUserSave", async () =>
            {
                var username = login.Text?.Trim() ?? "";
                if (username.Length == 0 || (user is null && string.IsNullOrEmpty(password.Text)))
                    throw new ArgumentException("Введіть логін і пароль.");
                // Preserve stored grants belonging to a module currently absent from the catalog.
                var grants = (user?.Permissions ?? []).Where(g => !choices.ContainsKey(g))
                    .Concat(choices.Where(p => p.Value.IsChecked == true).Select(p => p.Key)).ToArray();
                var data = new { username, displayName = display.Text ?? "", workplace = workplace.Text ?? "",
                    contact = contact.Text ?? "", notes = notes.Text ?? "", isAdmin = admin.IsChecked == true,
                    active = active.IsChecked == true, permissions = grants, revision = user?.Revision,
                    password = string.IsNullOrEmpty(password.Text) ? null : password.Text };
                await session.SendAsync(user is null ? HttpMethod.Post : HttpMethod.Put,
                    user is null ? "api/admin/users" : "api/admin/users/" + Uri.EscapeDataString(user.Username), JsonContent.Create(data));
                password.Clear();
                users = await session.GetAsync<UserProfile[]>("api/admin/users");
                SelectUser(username.ToLowerInvariant());
                status.Text = "Обліковий запис збережено.";
            }));
        }

        private static string GrantTitle(string grant)
        {
            var label = grant.Split('.').Last() switch
            {
                "view" => "Перегляд", "use" => "Використання", "create" => "Створення",
                "manage" => "Керування", "ingest" => "Приймання даних", _ => ""
            };
            return label.Length == 0 ? grant : label + " · " + grant;
        }

        private void RenderModules()
        {
            modulesPanel.Children.Clear();
            var toolbar = new WrapPanel();
            toolbar.Children.Add(Action("Імпортувати .acmod", "AdminModuleImport", () => UploadAsync(null)));
            toolbar.Children.Add(Action("Оновити список", "AdminModulesRefresh", ReloadModulesAsync));
            modulesPanel.Children.Add(toolbar);
            if (modules.Length == 0) modulesPanel.Children.Add(new TextBlock { Text = "Установлених модулів немає." });
            foreach (var module in modules.OrderBy(m => m.Name))
            {
                var endpoint = "api/admin/modules/" + Uri.EscapeDataString(module.Id);
                modulesPanel.Children.Add(Heading(module.Name));
                var state = module.Enabled ? module.Available ? "Активний" : "Недоступний" : "Вимкнено";
                modulesPanel.Children.Add(new TextBlock { Text = $"{module.Id} · {module.Version} · {state}" });
                var controls = new WrapPanel();
                controls.Children.Add(Action(module.Enabled ? "Вимкнути" : "Увімкнути", "AdminToggle-" + module.Id, async () =>
                {
                    await session.SendAsync(HttpMethod.Put, endpoint + "/enabled", JsonContent.Create(new { enabled = !module.Enabled }));
                    await ReloadModulesAsync();
                    status.Text = "Стан модуля змінено.";
                }));
                controls.Children.Add(Action("Оновити пакет", "AdminUpgrade-" + module.Id, () => UploadAsync(module)));
                controls.Children.Add(Action("Видалити", "AdminDelete-" + module.Id, async () =>
                {
                    var confirmed = await ConfirmDeleteAsync(module);
                    if (confirmed != module.Id) return;
                    await session.SendAsync(HttpMethod.Delete, endpoint, headers: new()
                    {
                        ["X-AdminCore-Module-Version"] = module.Version, ["X-Confirm-Module"] = confirmed
                    });
                    await ReloadModulesAsync();
                    status.Text = "Модуль і його дані видалено.";
                }));
                modulesPanel.Children.Add(controls);
            }
        }

        private async Task ReloadModulesAsync()
        {
            modules = await session.GetAsync<Module[]>("api/admin/modules");
            RenderModules();
            SelectUser(userChoice.SelectedIndex >= 0 ? users[userChoice.SelectedIndex].Username : null);
        }

        private async Task UploadAsync(Module? current)
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                Title = current is null ? "Імпорт модуля" : "Нова версія модуля",
                FileTypeFilter = [new FilePickerFileType("Пакети AdminCore") { Patterns = ["*.acmod"] }]
            });
            if (files.Count == 0) return;
            await using var stream = await files[0].OpenReadAsync();
            using var content = new StreamContent(stream);
            content.Headers.ContentType = new("application/octet-stream");
            if (current is null) await session.SendAsync(HttpMethod.Post, "api/admin/modules/import", content);
            else await session.SendAsync(HttpMethod.Put, "api/admin/modules/" + Uri.EscapeDataString(current.Id) + "/package",
                content, new() { ["X-AdminCore-Module-Version"] = current.Version });
            await ReloadModulesAsync();
            status.Text = current is null ? "Пакет установлено." : "Версію модуля оновлено.";
        }

        private async Task<string?> ConfirmDeleteAsync(Module module)
        {
            var dialog = new Window { Title = "Видалення модуля", Width = 430, SizeToContent = SizeToContent.Height,
                CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var form = Stack();
            form.Margin = new Thickness(20);
            form.Children.Add(new TextBlock { Text = $"Буде видалено модуль «{module.Name}», його базу та всі записи.",
                TextWrapping = TextWrapping.Wrap });
            var match = Field(form, $"Для підтвердження введіть {module.Id}", "AdminDeleteConfirmation", null, 40);
            var actions = new WrapPanel();
            var cancel = new Button { Content = "Скасувати", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
            var remove = new Button { Content = "Видалити дані", IsEnabled = false };
            Identify(remove, "AdminDeleteConfirm");
            cancel.Click += (_, _) => dialog.Close(null);
            match.TextChanged += (_, _) => remove.IsEnabled = match.Text == module.Id;
            remove.Click += (_, _) => dialog.Close(match.Text);
            actions.Children.Add(cancel);
            actions.Children.Add(remove);
            form.Children.Add(actions);
            dialog.Content = form;
            return await dialog.ShowDialog<string?>(owner);
        }

        private StackPanel SettingsTab(string platformName)
        {
            var panel = Stack();
            var field = Field(panel, "Назва платформи", "AdminPlatformName", platformName, 100);
            panel.Children.Add(Action("Зберегти назву", "AdminSettingsSave", async () =>
            {
                await session.SendAsync(HttpMethod.Put, "api/admin/settings/platform-name", JsonContent.Create(new { value = field.Text }));
                status.Text = "Назву платформи збережено.";
            }));
            return panel;
        }

        private Button Action(string title, string id, Func<Task> action)
        {
            var button = new Button { Content = title, Margin = new Thickness(0, 0, 8, 4) };
            Identify(button, id);
            button.Click += async (_, _) =>
            {
                if (!tabs.IsEnabled) return;
                tabs.IsEnabled = false;
                status.Text = "";
                try { await action(); }
                catch (Exception ex) { status.Text = ex.Message; }
                finally { tabs.IsEnabled = true; }
            };
            return button;
        }
    }

    private static StackPanel Stack() => new() { Spacing = 8 };
    private static ScrollViewer Scroll(Control inner) => new() { Content = inner, Padding = new Thickness(4, 12, 8, 8) };
    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 17, FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    private static void Identify(Control control, string id) => AutomationProperties.SetAutomationId(control, id);
    private static TextBox Field(Panel panel, string label, string id, string? value, int maxLength)
    {
        var box = new TextBox { Text = value ?? "", MaxLength = maxLength };
        Identify(box, id);
        AutomationProperties.SetName(box, label);
        panel.Children.Add(new TextBlock { Text = label });
        panel.Children.Add(box);
        return box;
    }
    private static CheckBox Check(Panel panel, string label, string id, bool isChecked)
    {
        var checkbox = new CheckBox { Content = label, IsChecked = isChecked };
        Identify(checkbox, id);
        panel.Children.Add(checkbox);
        return checkbox;
    }
}
