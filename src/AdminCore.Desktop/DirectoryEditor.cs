using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

/// <summary>The editor always receives the finite space left by the shell. In compact mode the catalog can be opened above it.</summary>
internal sealed class DirectoryEditor : Grid
{
    private readonly ScrollViewer catalog;
    private readonly Control editor;
    private readonly Button toggle;
    private readonly double breakpoint, fraction;
    private bool? beside;
    private bool expanded;

    public DirectoryEditor(Control directory, Control editor, double breakpoint, double fraction, string prefix)
    {
        this.editor = editor;
        this.breakpoint = breakpoint;
        this.fraction = fraction;
        Margin = new Thickness(0, 8, 0, 0);
        catalog = new ScrollViewer { Content = directory, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        toggle = Button("Каталог", prefix + "CatalogToggle", "list");
        toggle.Click += (_, _) => { expanded = !expanded; SetCompactCatalog(); };
        SizeChanged += (_, e) => ArrangeRegions(e.NewSize);
        ArrangeRegions(default);
    }

    public void CloseCatalog()
    {
        expanded = false;
        if (beside == false) SetCompactCatalog();
    }

    private void SetCompactCatalog()
    {
        catalog.IsVisible = expanded;
        toggle.Classes.Set("selected", expanded);
        Avalonia.Automation.AutomationProperties.SetName(toggle, expanded ? "Згорнути каталог" : "Відкрити каталог");
    }

    private void ArrangeRegions(Size size)
    {
        bool wide = size.Width >= breakpoint;
        if (!wide) catalog.MaxHeight = Math.Max(70, size.Height * .32);
        if (beside == wide) return;
        beside = wide;
        Children.Clear();
        ColumnDefinitions.Clear();
        RowDefinitions.Clear();
        if (wide)
        {
            ColumnDefinitions.Add(new ColumnDefinition(fraction, GridUnitType.Star));
            ColumnDefinitions.Add(new ColumnDefinition(1 - fraction, GridUnitType.Star));
            ColumnSpacing = 12;
            catalog.MaxHeight = double.PositiveInfinity;
            catalog.IsVisible = true;
            Cell(this, catalog, 0);
            Cell(this, editor, 1);
        }
        else
        {
            RowDefinitions = new RowDefinitions("Auto,Auto,*");
            ColumnSpacing = 0;
            Cell(this, toggle, 0);
            Cell(this, catalog, 0, 1);
            Cell(this, editor, 0, 2);
            SetCompactCatalog();
        }
    }
}
