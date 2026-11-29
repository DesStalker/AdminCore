using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
    internal sealed record Entry(string Id, string Title, Func<DraftChange?> Read, Grid Marker, TextBlock Caption)
    {
        public DraftChange? Current { get; private set; }
        public void Refresh()
        {
            Current = Read();
            Marker.IsVisible = Current is not null;
            Caption.Text = Current?.Transition;
        }
    }

    private readonly List<Entry> fields = [];
    public IEnumerable<Entry> Changes => fields.Where(entry => entry.Current is not null);

    public Control Track(Control control, string id, string title, Func<DraftChange?> read)
    {
        var caption = Id(Text("", 12, "warning"), "Changed-" + id);
        caption.MaxLines = 2;
        caption.TextTrimming = TextTrimming.CharacterEllipsis;
        var marker = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 6,
            Margin = new Thickness(0, 2, 0, 2), IsVisible = false };
        Cell(marker, StatusBadge("Змінено", "warning"), 0);
        Cell(marker, caption, 1);
        fields.Add(new(id, title, read, marker, caption));
        return Stack(0, control, marker);
    }

    public void Refresh()
    {
        foreach (var field in fields) field.Refresh();
    }
}
