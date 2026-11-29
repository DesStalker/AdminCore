using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

/// <summary>A display-safe difference. Passwords only supply a description of the operation.</summary>
internal sealed record DraftChange(string Transition, string? Context = null)
{
    public static DraftChange? Between(string? before, string? after, StringComparison comparison = StringComparison.Ordinal)
    {
        before ??= "";
        after ??= "";
        return string.Equals(before, after, comparison) ? null : new($"{Display(before)} → {Display(after)}");
    }

    private static string Display(string value) => value.Length == 0 ? "Не вказано" : value;
}

internal sealed class DraftSection
{
    internal sealed class Entry(string id, string title, Func<DraftChange?> read, Control target, Button marker, Func<string?>? projected)
    {
        public string Id => id;
        public string Title => title;
        public DraftChange? Current { get; private set; }
        private readonly string? originalHelp = AutomationProperties.GetHelpText(target);
        private readonly object? originalTip = ToolTip.GetTip(target);
        private string? previousHint;

        public void Refresh()
        {
            Current = read();
            target.Classes.Set("draft-edited", Current is not null);
            marker.IsVisible = Current is not null;
            var hint = Current is { } change ? "Змінено · " + title + "\n" + change.Transition +
                (change.Context is { Length: > 0 } context ? "\n" + context : "") : projected?.Invoke();
            if (previousHint == hint) return;
            previousHint = hint;
            foreach (var element in new[] { target, marker })
            {
                if (hint is null || (element == marker && Current is null))
                {
                    ToolTip.SetIsOpen(element, false);
                    ToolTip.SetTip(element, element == target ? originalTip : null);
                    AutomationProperties.SetHelpText(element, element == target ? originalHelp : null);
                    continue;
                }
                var text = Atelier.Id(Atelier.Text(hint, 13), "ChangeTip-" + id);
                text.MaxWidth = 320;
                text.MaxLines = 10;
                text.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(element, text);
                ToolTip.SetPlacement(element, PlacementMode.Top);
                AutomationProperties.SetHelpText(element, hint);
            }
        }
    }

    private readonly List<Entry> fields = [];
    public IEnumerable<Entry> Changes => fields.Where(entry => entry.Current is not null);

    public Control Track(Control layout, string id, string title, Func<DraftChange?> read, Control? input = null,
        Func<string?>? projected = null)
    {
        var target = input ?? layout;
        var marker = Button("Змінено · " + title, "Changed-" + id, style: "draft-hint");
        marker.Content = new Glyph("edit", 14);
        marker.IsVisible = false;
        marker.Click += (_, _) => ToolTip.SetIsOpen(marker, true);
        marker.GotFocus += (_, e) =>
        {
            if (e.NavigationMethod != NavigationMethod.Pointer) ToolTip.SetIsOpen(marker, true);
        };
        foreach (var element in new[] { target, marker })
        {
            element.LostFocus += (_, _) => ToolTip.SetIsOpen(element, false);
            element.KeyDown += (_, e) =>
            {
                if (e.Key == Key.F1 && ToolTip.GetTip(element) is not null)
                {
                    ToolTip.SetIsOpen(element, true);
                    e.Handled = true;
                }
                else if (e.Key == Key.Escape && ToolTip.GetIsOpen(element))
                {
                    ToolTip.SetIsOpen(element, false);
                    e.Handled = true;
                }
            };
        }
        // A permanent narrow gutter keeps wrapping identical when the marker appears.
        var row = new Grid { ColumnDefinitions = new("*,24") };
        Cell(row, layout, 0);
        Cell(row, marker, 1);
        fields.Add(new(id, title, read, target, marker, projected));
        return row;
    }

    public void Refresh()
    {
        foreach (var field in fields) field.Refresh();
    }
}

internal sealed class ConfirmedAccess(string id)
{
    public TextBlock Label { get; } = Atelier.Id(Atelier.Text("", 12, "muted"), id);
    public string Details { get; private set; } = "";
    public string? Projection { get; private set; }

    public void Set(string before, string after)
    {
        Label.Text = before;
        Details = $"Підтверджено: {before}\nПісля збереження: {after}";
        Projection = before == after ? null : Details;
    }
}
