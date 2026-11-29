using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

internal sealed partial class AdminPanel
{
    private Control MembershipForm(HashSet<string> selected, Action changed, out Action refresh, out Button addButton)
    {
        var chips = new WrapPanel();
        var add = Button("Додати групу", "MembershipAdd", "plus");
        addButton = add;
        var searchBox = Input("MembershipSearch", max: 80);
        searchBox.Watermark = "Пошук за назвою групи";
        AutomationProperties.SetName(searchBox, "Пошук груп для призначення");
        var options = Stack(2);
        var picker = Stack(7, searchBox, new ScrollViewer { Content = options, MaxHeight = 180 });
        picker.IsVisible = false;
        var empty = Text("Груп не призначено", 13, "muted");
        void ListOptions()
        {
            options.Children.Clear();
            var query = searchBox.Text?.Trim() ?? "";
            foreach (var g in groups.Where(g => !selected.Contains(g.Id) && g.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)).OrderBy(g => g.Name))
            {
                var option = Button(g.Name, "MemberAdd-" + g.Id, style: "directory");
                option.Content = Row(9, GroupDot(g.Color), Text(g.Name, 13));
                option.Click += (_, _) =>
                {
                    selected.Add(g.Id);
                    picker.IsVisible = false;
                    Render();
                    add.Focus();
                };
                options.Children.Add(option);
            }
            if (options.Children.Count == 0) options.Children.Add(Text("Збігів немає", 12, "muted"));
        }
        void Render()
        {
            chips.Children.Clear();
            foreach (var g in groups.Where(g => selected.Contains(g.Id)).OrderBy(g => g.Name))
            {
                var remove = Button("Вилучити з групи «" + g.Name + "»", "MemberRemove-" + g.Id);
                remove.Content = Row(7, GroupDot(g.Color), Text(g.Name, 12), new Glyph("close", 13));
                remove.Classes.Add("chip");
                remove.Margin = new Thickness(0, 0, 5, 4);
                remove.Click += (_, _) => { selected.Remove(g.Id); Render(); add.Focus(); };
                chips.Children.Add(remove);
            }
            empty.IsVisible = selected.Count == 0;
            add.IsEnabled = selected.Count < groups.Length;
            if (!add.IsEnabled) picker.IsVisible = false;
            ListOptions();
            changed();
        }
        searchBox.TextChanged += (_, _) => ListOptions();
        add.Click += (_, _) =>
        {
            picker.IsVisible = !picker.IsVisible;
            if (picker.IsVisible) { searchBox.Text = ""; ListOptions(); searchBox.Focus(); }
        };
        refresh = Render;
        return Stack(6, empty, chips, Actions(add), picker);
    }

    private Control? FeatureForm(Dictionary<string, bool> overrides, Dictionary<string, bool> original,
        DraftSection draft, Dictionary<string, ConfirmedAccess> rows, Action changed)
    {
        if (!modules.Any(m => m.Features is { Length: > 0 })) return null;
        var form = Stack(8, WithHelp(Section("Видимість функцій"), "Видимість функцій",
            "Типовий вибір задає модуль. Налаштування змінює показ дії в обох клієнтах. Для виконання дії потрібен відповідний дозвіл.", "FeatureHelp"));
        foreach (var module in modules.Where(m => m.Features is { Length: > 0 }).OrderBy(m => m.Name))
        {
            form.Children.Add(Rule());
            form.Children.Add(Row(8, IconBox(module.Icon ?? "module", 26), Text(module.Name, 15, weight: FontWeight.SemiBold)));
            foreach (var feature in module.Features!.OrderBy(f => f.DisplayName))
            {
                var current = new ConfirmedAccess("VisibleState-" + feature.Id);
                rows.Add(feature.Id, current);
                var choose = Id(new ComboBox
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    MinWidth = 182,
                    ItemsSource = new[] { "За замовчуванням", "Показувати", "Приховати" },
                    SelectedIndex = overrides.TryGetValue(feature.Id, out var on) ? (on ? 1 : 2) : 0
                }, "FeatureChoice-" + feature.Id);
                AutomationProperties.SetName(choose, feature.DisplayName);
                choose.SelectionChanged += (_, _) =>
                {
                    if (choose.SelectedIndex == 0) overrides.Remove(feature.Id);
                    else if (choose.SelectedIndex > 0) overrides[feature.Id] = choose.SelectedIndex == 1;
                    changed();
                };
                string description = string.IsNullOrWhiteSpace(feature.Description)
                    ? "Виберіть, чи показувати цю функцію в інтерфейсі користувача." : feature.Description;
                var heading = Stack(3, WithHelp(Text(feature.DisplayName, 14, weight: FontWeight.SemiBold),
                    feature.DisplayName, description, "FeatureHelp-" + feature.Id, feature.Id));
                heading.Children.Add(current.Label);
                string Setting(Dictionary<string, bool> values) => values.TryGetValue(feature.Id, out var on)
                    ? on ? "Показувати" : "Приховати"
                    : feature.DefaultVisible ? "За замовчуванням (показувати)" : "За замовчуванням (приховати)";
                form.Children.Add(draft.Track(new AdaptivePair(heading, choose, 450, 8, .51), "FeatureChoice-" + feature.Id,
                    module.Name + " · " + feature.DisplayName, () =>
                        DraftChange.Between(Setting(original), Setting(overrides)) is { } diff ? diff with { Context = current.Details } : null,
                        choose, () => current.Projection));
            }
        }
        return form;
    }
}
