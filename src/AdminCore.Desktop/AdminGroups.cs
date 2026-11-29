using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

internal sealed partial class AdminPanel
{
    private sealed record AccessGroup(string Id, string Name, string Color, string[] Permissions, long Revision)
    {
        public GroupTag Tag => new(Id, Name, Color);
    }
    private sealed record GrantEditor(StackPanel Layout, Dictionary<string, CheckBox> Boxes,
        Dictionary<string, ConfirmedAccess> Sources, string[] Original, DraftSection Draft)
    {
        public HashSet<string> Selected() => Original.Where(p => !Boxes.ContainsKey(p))
            .Concat(Boxes.Where(p => p.Value.IsChecked == true).Select(p => p.Key)).ToHashSet(StringComparer.Ordinal);
    }

    private GrantEditor BuildGrants(string[] assigned, string prefix, string title, Func<string, bool>? inherited = null)
    {
        string explanation = inherited is null
            ? "Учасники отримують позначені права групи разом зі своїми індивідуальними дозволами. Для дій потрібен базовий доступ до модуля."
            : "Позначка призначає право індивідуально. Групи також надають доступ. Під кожним правом показано його фактичні джерела.";
        var pane = Stack(9, WithHelp(Section(title), title, explanation, prefix + "help"));
        var choices = new Dictionary<string, CheckBox>();
        var sources = new Dictionary<string, ConfirmedAccess>();
        var draft = new DraftSection();
        foreach (var module in modules.OrderBy(m => m.Name))
        {
            pane.Children.Add(Rule());
            pane.Children.Add(Row(8, IconBox(module.Icon ?? "module", 26), Text(module.Name, 15, weight: FontWeight.SemiBold)));
            CheckBox Choice(string key, bool basic)
            {
                var metadata = module.PermissionLabels?.GetValueOrDefault(key);
                var label = metadata?.DisplayName ?? (basic ? "Доступ до модуля" : GrantTitle(key));
                var box = Check(label, prefix + key, assigned.Contains(key));
                choices.Add(key, box);
                box.Content = Text(label, 14);
                AutomationProperties.SetName(box, label);
                var description = metadata?.Description ?? (basic
                    ? "Базовий доступ потрібен для відкриття модуля та виконання його дій."
                    : "Цей дозвіл діє разом із базовим доступом до модуля.");
                var row = Stack(1, WithHelp(box, label, description, prefix + "help-" + key, key));
                if (inherited is not null)
                {
                    var source = new ConfirmedAccess("Effective-" + key);
                    source.Label.Margin = new Thickness(30, 0, 0, 3);
                    sources.Add(key, source);
                    row.Children.Add(source.Label);
                }
                bool before = assigned.Contains(key);
                string fieldId = prefix + key;
                pane.Children.Add(draft.Track(row, fieldId, module.Name + " · " + label, () =>
                {
                    if (before == (box.IsChecked == true)) return null;
                    string transition = before ? "Надано → буде відкликано" : "Не надано → буде надано";
                    return new((inherited is null ? "Право групи: " : "Прямий дозвіл: ") + transition,
                        sources.GetValueOrDefault(key)?.Details);
                }, box, () => sources.GetValueOrDefault(key)?.Projection));
                return box;
            }
            var basic = Choice(module.Permission, true);
            var children = new List<CheckBox>();
            foreach (var key in module.ActionPermissions.Values.Concat(module.CapabilityPermissions.Values)
                         .Where(g => g != module.Permission).Distinct().Order())
            {
                var box = Choice(key, false);
                box.IsCheckedChanged += (_, _) =>
                {
                    if (box.IsChecked == true && inherited?.Invoke(module.Permission) != true) basic.IsChecked = true;
                };
                children.Add(box);
            }
            basic.IsCheckedChanged += (_, _) =>
            {
                if (basic.IsChecked == false && inherited?.Invoke(module.Permission) != true)
                    foreach (var child in children) child.IsChecked = false;
            };
        }
        if (modules.Length == 0) pane.Children.Add(Text("Немає встановлених модулів.", 13, "muted"));
        return new GrantEditor(pane, choices, sources, assigned, draft);
    }

    private readonly StackPanel groupRows = Stack(4);
    private readonly Grid groupEditor = new();
    private readonly TextBox groupSearch = Input("GroupCatalogSearch", max: 80);
    private string? selectedGroup;
    private Control GroupsTab()
    {
        var add = Button("Створити групу", "AdminGroupNew", "plus", "primary");
        add.Click += async (_, _) =>
        {
            if (!await ConfirmNavigationAsync()) return;
            EditGroup(null);
            groupDirectory?.CloseCatalog();
        };
        groupSearch.Watermark = "Пошук груп";
        AutomationProperties.SetName(groupSearch, "Пошук груп у каталозі");
        groupSearch.TextChanged += (_, _) => RenderGroupRows();
        var directory = Card(Stack(10, Section("Групи доступу"), groupSearch, groupRows, Actions(add)), 14);
        directory.VerticalAlignment = VerticalAlignment.Top;
        EditGroup(groups.FirstOrDefault());
        return groupDirectory = new DirectoryEditor(directory, groupEditor, 675, .28, "AdminGroup");
    }
    private void RenderGroupRows()
    {
        groupRows.Children.Clear();
        foreach (var g in groups.Where(g => g.Name.Contains(groupSearch.Text?.Trim() ?? "", StringComparison.CurrentCultureIgnoreCase)).OrderBy(g => g.Name))
        {
            var link = Button(g.Name, "AdminGroup-" + g.Id, style: "nav");
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
            Cell(row, GroupDot(g.Color, 13), 0);
            int members = users.Count(u => u.GroupIds?.Contains(g.Id) == true);
            Cell(row, Stack(1, Text(g.Name, 13, weight: FontWeight.SemiBold), Text($"Учасники · {members}", 11, "muted")), 1);
            link.Content = row;
            link.Classes.Set("selected", selectedGroup == g.Id);
            link.Click += async (_, _) =>
            {
                if (g.Id != selectedGroup)
                {
                    if (!await ConfirmNavigationAsync()) return;
                    EditGroup(groups.FirstOrDefault(x => x.Id == g.Id));
                }
                groupDirectory?.CloseCatalog();
            };
            groupRows.Children.Add(link);
        }
        if (groupRows.Children.Count == 0) groupRows.Children.Add(Text(groups.Length == 0 ? "Груп ще немає." : "Збігів немає", 13, "muted"));
    }
    private void EditGroup(AccessGroup? group, int page = 0, string? result = null)
    {
        selectedGroup = group?.Id;
        boundGroup = group;
        groupForm = null;
        RenderGroupRows();
        groupEditor.Children.Clear();
        var name = Input("AdminGroupName", group?.Name, 80);
        var color = Input("AdminGroupColor", group?.Color ?? "#852441", 7);
        var preview = new ContentControl();
        var swatches = new Dictionary<string, Button>(StringComparer.OrdinalIgnoreCase);
        void Preview()
        {
            preview.Content = GroupBadges([new GroupTag("", string.IsNullOrWhiteSpace(name.Text) ? "Група" : name.Text.Trim(), color.Text ?? "")]);
            foreach (var (hex, button) in swatches) button.Classes.Set("selected", string.Equals(hex, color.Text, StringComparison.OrdinalIgnoreCase));
        }
        name.TextChanged += (_, _) => Preview();
        color.TextChanged += (_, _) => Preview();
        Preview();
        var palette = new WrapPanel();
        (string color, string title)[] colors = [("#852441", "Бордовий"), ("#19734F", "Зелений"), ("#316B96", "Синій"), ("#AB6A1C", "Бурштиновий"), ("#7350A2", "Фіолетовий"), ("#687181", "Сірий")];
        foreach (var (hex, title) in colors)
        {
            var swatch = Button(title, "GroupColor-" + hex[1..], style: "swatch");
            swatches.Add(hex, swatch);
            swatch.Margin = new Thickness(0, 0, 5, 4);
            swatch.Content = GroupDot(hex, 19);
            ToolTip.SetTip(swatch, title);
            swatch.Click += (_, _) => color.Text = hex;
            palette.Children.Add(swatch);
        }
        Preview();
        var fields = new DraftSection();
        var general = Stack(9, Card(Stack(10, Section("Оформлення групи"), preview, Rule(),
            fields.Track(Field("Назва групи", name), "AdminGroupName", "Назва групи",
                () => DraftChange.Between(group?.Name, name.Text?.Trim()), name),
            new AdaptivePair(Field("Відтінок", palette),
                fields.Track(Field("Власний колір HEX", color), "AdminGroupColor", "Колір групи",
                    () => DraftChange.Between(group?.Color ?? "#852441", color.Text?.Trim(), StringComparison.OrdinalIgnoreCase), color),
                460, 12, .63)), 14));
        var grants = BuildGrants(group?.Permissions ?? [], "GroupGrant-", "Дозволи групи");
        AdminEditSurface? surface = null;
        async Task Reload()
        {
            groups = await session.GetAsync<AccessGroup[]>("api/admin/groups");
            EditGroup(group is null ? null : groups.FirstOrDefault(x => x.Id == group.Id),
                surface!.PageIndex, "Відновлено збережений стан");
            updateMembership();
        }
        async Task Save()
        {
            string title = name.Text?.Trim() ?? "", hex = color.Text?.Trim().ToUpperInvariant() ?? "";
            if (title.Length == 0) throw new ArgumentException("Введіть назву групи.");
            if (!Regex.IsMatch(hex, "^#[0-9A-F]{6}$", RegexOptions.CultureInvariant)) throw new ArgumentException("Колір має містити # та шість шістнадцяткових цифр.");
            var reply = await session.SendAsync(group is null ? HttpMethod.Post : HttpMethod.Put, "api/admin/groups" + (group is null ? "" : "/" + group.Id),
                JsonContent.Create(new { name = title, color = hex, permissions = grants.Selected(), revision = group?.Revision }));
            var saved = reply?.Deserialize<AccessGroup>(Wire) ?? throw new InvalidDataException("Сервер не підтвердив групу.");
            groups = groups.Where(g => g.Id != saved.Id).Append(saved).ToArray();
            EditGroup(saved, surface!.PageIndex, "Зміни збережено");
            updateMembership();
        }
        if (group is not null)
        {
            var remove = Command("Видалити групу", "AdminGroupDelete", "trash", async () =>
            {
                if (!await ConfirmNavigationAsync()) return;
                var target = groups.FirstOrDefault(g => g.Id == group.Id);
                if (target is null || !await ConfirmGroupDelete(target)) return;
                await session.SendAsync(HttpMethod.Delete, "api/admin/groups/" + group.Id, headers: new()
                {
                    ["X-Confirm-Group"] = group.Id,
                    ["X-Group-Revision"] = target.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture)
                });
                groups = await session.GetAsync<AccessGroup[]>("api/admin/groups");
                EditGroup(groups.FirstOrDefault());
                updateMembership();
                Success(feedback, "Групу видалено.");
            }, "danger");
            general.Children.Add(Actions(remove));
        }
        var heading = group?.Name ?? "Нова група";
        surface = new AdminEditSurface("AdminGroup", heading, Stack(1, Section(heading), Text("Група доступу", 12, "muted")),
            [new("Profile", "Налаштування", general, fields, "Налаштування групи"),
             new("Permissions", "Дозволи", Card(grants.Layout, 14), grants.Draft)],
            page, Save, Reload, result);
        name.TextChanged += (_, _) => surface.RefreshCounts();
        color.TextChanged += (_, _) => surface.RefreshCounts();
        foreach (var box in grants.Boxes.Values) box.IsCheckedChanged += (_, _) => surface.RefreshCounts();
        groupForm = surface;
        groupEditor.Children.Add(surface);
    }
    private async Task<bool> ConfirmGroupDelete(AccessGroup group)
    {
        var dialog = new Window
        {
            Title = "Видалення групи",
            Width = 400,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var cancel = Button("Скасувати", "GroupDeleteCancel", "close");
        var confirm = Button("Видалити групу", "GroupDeleteConfirm", "trash", "danger");
        cancel.IsCancel = true;
        cancel.Click += (_, _) => dialog.Close(false);
        confirm.Click += (_, _) => dialog.Close(true);
        var form = Stack(12, Section("Видалити групу «" + group.Name + "»?"),
            Text("Учасники втратять дозволи, які надавала лише ця група."), PairedActions(cancel, confirm));
        form.Margin = new Thickness(20);
        dialog.Content = form;
        return await dialog.ShowDialog<bool>(owner);
    }

    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (!tabs.IsEnabled || guardOpen || CurrentForm is { Busy: true } or { AwaitingRead: true }) return;
        if (tabs.SelectedIndex == 2) { await ReloadModules(); return; }
        if (tabs.SelectedIndex == 3) { await refreshSettings(); return; }
        var lastAccount = accountForm;
        var lastGroup = groupForm;
        var groupLoad = session.GetAsync<AccessGroup[]>("api/admin/groups");
        var userLoad = session.GetAsync<UserProfile[]>("api/admin/users");
        var registry = session.GetAsync<Module[]>("api/admin/modules");
        var accessLoad = ReadAccess();
        await Task.WhenAll(groupLoad, userLoad, registry, accessLoad);
        if (accountForm != lastAccount || groupForm != lastGroup || CurrentForm is { Busy: true } or { AwaitingRead: true } || guardOpen) return;
        bool changed = !Same(groups, await groupLoad) || !Same(modules, await registry);
        groups = await groupLoad;
        modules = await registry;
        users = await userLoad;
        SetOrdinaryAccess(await accessLoad);
        var other = users.FirstOrDefault(u => u.Username == editing);
        Filter();
        if (accountForm?.Count == 0 && (changed || !Same(boundAccount, other))) Edit(other, accountForm.PageIndex);
        else if (changed) updateMembership();
        var activeGroup = groups.FirstOrDefault(x => x.Id == selectedGroup);
        if ((changed || !Same(boundGroup, activeGroup)) && groupForm?.Count == 0) EditGroup(activeGroup, groupForm.PageIndex);
        else if (changed) RenderGroupRows();
        static bool Same<T>(T left, T right) => JsonSerializer.Serialize(left) == JsonSerializer.Serialize(right);
    }
}
