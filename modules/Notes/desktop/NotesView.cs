using System.Globalization;
using System.Text.Json.Serialization;
using AdminCore.Desktop.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Layout;
using Avalonia.Media;

namespace Notes.Desktop;

public sealed class NotesView : IDesktopModule
{
    public Control CreateView(IModuleClient client) => new NotesPanel(client);
}

public sealed record Note(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt);

internal sealed class NotesPanel : Grid
{
    private readonly IModuleClient client;
    private readonly TextBox input = new()
    {
        AcceptsReturn = true, MaxLength = 4000, MinHeight = 76, MaxHeight = 155,
        TextWrapping = TextWrapping.Wrap, Watermark = "Введіть текст нотатки"
    };
    private readonly Button save = new() { Content = "Зберегти" };
    private readonly Button refresh = new() { Content = "Оновити список" };
    private readonly TextBlock error = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly StackPanel rows = new() { Spacing = 8 };
    private int revision;

    public NotesPanel(IModuleClient client)
    {
        this.client = client;
        RowDefinitions = new RowDefinitions("Auto,*");
        RowSpacing = 14;
        save.Classes.Add("primary");
        error.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("AcDanger"));
        AutomationProperties.SetAutomationId(input, "NotesText");
        AutomationProperties.SetName(input, "Текст нотатки");
        AutomationProperties.SetAutomationId(save, "NotesSave");
        AutomationProperties.SetAutomationId(refresh, "NotesRefresh");

        var editor = new StackPanel { Spacing = 8 };
        editor.Children.Add(Heading("Нова нотатка"));
        editor.Children.Add(input);
        editor.Children.Add(save);
        editor.Children.Add(error);
        var compose = new Border { Child = editor, Padding = new Thickness(17), VerticalAlignment = VerticalAlignment.Top };
        compose.Classes.Add("card");

        var header = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        header.Children.Add(Heading("Останні нотатки"));
        var scroll = new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        AutomationProperties.SetAutomationId(scroll, "NotesList");
        var journal = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 10 };
        journal.Children.Add(header);
        Grid.SetRow(scroll, 1);
        journal.Children.Add(scroll);
        var entries = new Border { Child = journal, Padding = new Thickness(17) };
        entries.Classes.Add("card");
        Children.Add(compose);
        Children.Add(entries);
        void ArrangeSections(double width)
        {
            bool wide = width >= 760;
            ColumnSpacing = wide ? 15 : 0;
            ColumnDefinitions = new ColumnDefinitions(wide ? "5*,3*" : "*");
            RowDefinitions = new RowDefinitions(wide ? "*" : "Auto,*");
            SetColumn(compose, wide ? 1 : 0);
            SetRow(entries, wide ? 0 : 1);
        }
        ArrangeSections(0);
        SizeChanged += (_, e) =>
        {
            if ((e.NewSize.Width >= 760) != (e.PreviousSize.Width >= 760)) ArrangeSections(e.NewSize.Width);
        };
        AttachedToVisualTree += async (_, _) => await LoadAsync();
        refresh.Click += async (_, _) => await LoadAsync();
        save.Click += async (_, _) => await SaveAsync();
    }

    private static TextBlock Heading(string title) => new()
    {
        Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center
    };

    private void Report(string text)
    {
        error.Text = text;
        error.IsVisible = text.Length > 0;
    }

    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(input.Text))
        {
            Report("Введіть текст нотатки.");
            return;
        }
        save.IsEnabled = false;
        input.IsReadOnly = true;
        try
        {
            await client.InvokeAsync<Note>("create", new { text = input.Text });
            input.Text = "";
            await LoadAsync();
        }
        catch (Exception ex) { Report(ex.Message); }
        finally
        {
            save.IsEnabled = true;
            input.IsReadOnly = false;
        }
    }

    private async Task LoadAsync()
    {
        var request = ++revision;
        Report("");
        try
        {
            var notes = await client.InvokeAsync<Note[]>("list");
            if (revision != request) return;
            rows.Children.Clear();
            foreach (var item in notes)
            {
                var text = new TextBlock { Text = item.Text, TextWrapping = TextWrapping.Wrap };
                AutomationProperties.SetAutomationId(text, "NoteBody");
                AutomationProperties.SetName(text, item.Text);
                var stack = new StackPanel { Spacing = 4 };
                stack.Children.Add(text);
                stack.Children.Add(new TextBlock
                {
                    Text = item.CreatedAt.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("uk-UA")),
                    FontSize = 12, Opacity = .72
                });
                var row = new Border
                {
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(0, 5, 0, 10), Child = stack
                };
                row.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("AcLine"));
                rows.Children.Add(row);
            }
            if (notes.Length == 0) rows.Children.Add(new TextBlock { Text = "Поки немає нотаток." });
        }
        catch (Exception ex) { if (revision == request) Report(ex.Message); }
    }
}
