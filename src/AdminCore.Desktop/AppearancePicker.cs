using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

internal static class AppearancePicker
{
    public static Control Build()
    {
        var choices = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 10,
            MaxWidth = 400, HorizontalAlignment = HorizontalAlignment.Left };
        bool selectedDark = Application.Current!.ActualThemeVariant == ThemeVariant.Dark;
        foreach (bool dark in new[] { false, true })
        {
            string label = dark ? "Темна" : "Світла";
            var content = Stack(6, Preview(dark), Row(6, new Glyph(dark ? "theme" : "sun", 16), Text(label, 13)));
            var option = Id(new RadioButton { GroupName = "appearance", IsChecked = dark == selectedDark,
                Content = content, MinWidth = 126, Padding = new Thickness(5), HorizontalContentAlignment = HorizontalAlignment.Stretch
            }, dark ? "ThemeDark" : "ThemeLight");
            AutomationProperties.SetName(option, label);
            option.IsCheckedChanged += (_, _) => { if (option.IsChecked == true) DesktopApp.SetTheme(dark); };
            Cell(choices, option, dark ? 1 : 0);
        }
        return Card(Stack(12, Section("Оформлення"), choices));
    }

    private static Control Preview(bool dark)
    {
        var paper = Brush.Parse(dark ? "#302d33" : "#fff");
        var railColor = Brush.Parse(dark ? "#211f24" : "#efebea");
        var line = Brush.Parse(dark ? "#565058" : "#d9d3d1");
        var accent = Brush.Parse(dark ? "#eda1b6" : "#9b3653");
        static Border Bar(IBrush brush, double h) => new() { Background = brush, Height = h, CornerRadius = new(2) };
        var layout = new Grid { ColumnDefinitions = new("28*,72*") };
        var strips = Stack(4, Bar(accent, 4), Bar(line, 3), Bar(line, 3));
        Cell(layout, new Border { Background = railColor, Padding = new(5, 9), Child = strips }, 0);
        Cell(layout, new Border { Background = paper, Padding = new(7, 8),
            Child = Stack(4, Bar(accent, 3), Bar(line, 9), Bar(line, 3)) }, 1);
        return new Border { Child = layout, CornerRadius = new(4), ClipToBounds = true, Height = 44,
            BorderBrush = line, BorderThickness = new(1) };
    }
}
