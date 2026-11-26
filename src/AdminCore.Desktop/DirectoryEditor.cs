using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;

namespace AdminCore.Desktop;

/// <summary>Keep the catalog in reach beside a long editor. Narrow windows use a single scrollable page.</summary>
internal sealed class DirectoryEditor : Grid
{
    private readonly Control catalog, editor;
    private readonly ScrollViewer catalogScroll = Scroller(), editorScroll = Scroller();
    private readonly StackPanel stacked = new() { Spacing = 14 };
    private readonly double breakpoint, fraction;
    private bool? wide;

    public DirectoryEditor(Control catalog, Control editor, double breakpoint, double fraction)
    {
        this.catalog = catalog;
        this.editor = editor;
        this.breakpoint = breakpoint;
        this.fraction = fraction;
        SizeChanged += (_, e) => ArrangeColumns(e.NewSize.Width >= this.breakpoint);
        ArrangeColumns(false);
    }

    private static ScrollViewer Scroller() => new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private static Border Pad(Control control) => new() { Padding = new Thickness(0, 12, 5, 6), Child = control };

    private void ArrangeColumns(bool beside)
    {
        if (wide == beside) return;
        wide = beside;
        // Detach the same controls before moving them. Field values and open forms belong to those controls.
        if (catalogScroll.Content is Border left) left.Child = null;
        if (editorScroll.Content is Border right) right.Child = null;
        catalogScroll.Content = null;
        editorScroll.Content = null;
        stacked.Children.Clear();
        Children.Clear();
        ColumnDefinitions.Clear();
        if (beside)
        {
            ColumnDefinitions.Add(new ColumnDefinition(fraction, GridUnitType.Star));
            ColumnDefinitions.Add(new ColumnDefinition(1 - fraction, GridUnitType.Star));
            ColumnSpacing = 14;
            catalogScroll.Content = Pad(catalog);
            editorScroll.Content = Pad(editor);
            Atelier.Cell(this, catalogScroll, 0);
            Atelier.Cell(this, editorScroll, 1);
        }
        else
        {
            ColumnSpacing = 0;
            stacked.Children.Add(catalog);
            stacked.Children.Add(editor);
            editorScroll.Content = Pad(stacked);
            Atelier.Cell(this, editorScroll, 0);
        }
    }
}
