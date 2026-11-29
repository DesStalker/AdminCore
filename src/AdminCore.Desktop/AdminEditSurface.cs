using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

/// <summary>Each page owns its scroll offset. The footer is measured against the available window, independently of page height.</summary>
internal sealed class AdminEditSurface : Grid
{
    internal sealed record Page(string Id, string Title, Control Content, DraftSection Draft, string? DetailTitle = null);
    private readonly WrapPanel strip = new();
    private readonly ContentControl body = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock status, error;
    private readonly Button save, cancel;
    private readonly Page[] pages;
    private readonly TextBlock[] badges;
    private readonly Button[] links;
    private readonly Border[] markers;
    private readonly ScrollViewer[] scroll;
    private readonly Func<Task> commit, reload;
    public int PageIndex { get; private set; }
    public int Count => AwaitingRead ? 0 : pages.Sum(p => p.Draft.Changes.Count());
    public IEnumerable<Page> ChangedPages => pages.Where(page => page.Draft.Changes.Any());
    public bool Busy { get; private set; }
    public bool AwaitingRead { get; private set; }
    public string Title { get; }

    public AdminEditSurface(string prefix, string title, Control heading, Page[] pages, int selectedPage,
        Func<Task> commit, Func<Task> reload, string? result, bool folderTabs = false)
    {
        this.pages = pages;
        this.commit = commit;
        this.reload = reload;
        Title = title;
        RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto");
        if (folderTabs)
        {
            var backing = new Border { CornerRadius = new CornerRadius(9, 9, 0, 0) };
            backing.Classes.Add("folder-header");
            Grid.SetRowSpan(backing, 2);
            Cell(this, backing, 0);
            heading.Margin = new Thickness(14, 11, 14, 8);
            var rail = new Grid();
            var seam = Rule();
            seam.VerticalAlignment = VerticalAlignment.Bottom;
            Cell(rail, seam, 0);
            Cell(rail, strip, 0);
            Cell(this, rail, 0, 1);
            var sheet = new Border { CornerRadius = new CornerRadius(0, 0, 9, 9) };
            sheet.Classes.Add("folder-sheet");
            Grid.SetRowSpan(sheet, 3);
            Cell(this, sheet, 0, 2);
        }
        else Cell(this, strip, 0, 1);
        Cell(this, heading, 0);
        error = Id(Text("", 13, "danger"), prefix + "Error");
        if (folderTabs) error.Margin = new Thickness(14, 8, 14, 0);
        error.IsVisible = false;
        Cell(this, error, 0, 2);
        Cell(this, body, 0, 3);
        badges = new TextBlock[pages.Length];
        links = new Button[pages.Length];
        markers = new Border[pages.Length];
        scroll = new ScrollViewer[pages.Length];
        for (int i = 0; i < pages.Length; i++)
        {
            int index = i;
            var p = pages[i];
            var badge = Id(Text("", 12, "warning", FontWeight.Bold), prefix + p.Id + "Count");
            badges[i] = badge;
            var marker = new Border { Child = badge, CornerRadius = new CornerRadius(7), Padding = new Thickness(5, 0) };
            marker.Classes.Add("badge");
            marker.Classes.Add("warning");
            markers[i] = marker;
            var link = Button(p.Title, prefix + p.Id + "Tab", style: folderTabs ? "folder-tab" : "nav");
            var label = Text(p.Title, 13, weight: FontWeight.SemiBold);
            if (folderTabs)
            {
                link.Content = Row(5, label, new Border { Child = marker, MinWidth = 17 });
                link.KeyDown += (_, e) =>
                {
                    var next = e.Key switch
                    {
                        Key.Left => (index + pages.Length - 1) % pages.Length, Key.Right => (index + 1) % pages.Length,
                        Key.Home => 0, Key.End => pages.Length - 1, _ => -1
                    };
                    if (next < 0) return;
                    ShowPage(next);
                    links[next].Focus();
                    e.Handled = true;
                };
            }
            else
            {
                link.Content = Row(5, label, marker);
                link.Margin = new Thickness(0, 3, 3, 4);
            }
            link.Click += (_, _) => ShowPage(index);
            strip.Children.Add(link);
            links[i] = link;
            scroll[i] = Id(new ScrollViewer { Content = new Border { Child = p.Content,
                Padding = folderTabs ? new Thickness(14, 12, 10, 14) : new Thickness(0, 2, 5, 7) },
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }, prefix + p.Id + "Scroll");
        }
        save = Button("Зберегти", prefix + "Save", "check", "primary");
        cancel = Button("Скасувати", prefix + "Discard", "close");
        save.Click += async (_, _) => await RunAsync(true);
        cancel.Click += async (_, _) => await RunAsync(false);
        var buttons = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 8 };
        foreach (var b in new[] { cancel, save }) b.Classes.Add("paired-action");
        Cell(buttons, cancel, 0);
        Cell(buttons, save, 1);
        status = Id(Text("", 13, "muted"), prefix + "Pending");
        status.VerticalAlignment = VerticalAlignment.Center;
        var bar = new AdaptivePair(status, buttons, 525, 8, .47);
        if (folderTabs) bar.Margin = new Thickness(12, 2, 12, 9);
        Cell(this, Stack(5, Rule(), bar), 0, 4);
        ShowPage(Math.Clamp(selectedPage, 0, pages.Length - 1));
        RefreshCounts(result);
    }

    private void ShowPage(int next)
    {
        PageIndex = next;
        for (int i = 0; i < links.Length; i++)
        {
            links[i].Classes.Set("selected", i == next);
            AutomationProperties.SetItemStatus(links[i], i == next ? "Активна вкладка" : "");
        }
        body.Content = scroll[next];
    }

    public void RefreshCounts(string? result = null)
    {
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i].Draft.Refresh();
            int n = AwaitingRead ? 0 : pages[i].Draft.Changes.Count();
            badges[i].Text = n.ToString();
            markers[i].IsVisible = n != 0;
            AutomationProperties.SetName(links[i], n == 0 ? pages[i].Title : $"{pages[i].Title} · {n}");
        }
        int count = Count;
        status.Text = AwaitingRead ? "Запис збережено · очікуємо дані" :
            Busy ? "Виконання…" : count > 0 ? $"Незбережені зміни: {count}" : result ?? "Усі зміни збережено";
        status.Classes.Set("warning", !Busy && count > 0);
        status.Classes.Set("muted", Busy || count == 0);
        save.IsEnabled = !Busy && (AwaitingRead || count > 0);
        cancel.IsEnabled = !Busy && count > 0;
        if (count == 0 && !AwaitingRead) error.IsVisible = false;
    }

    public void AwaitSavedRecord(string name)
    {
        AwaitingRead = true;
        body.Content = Text($"Сервер підтвердив збереження «{name}». Перечитайте картку, щоб побачити збережені значення.", 14);
        strip.IsVisible = false;
        save.Content = Row(8, new Glyph("refresh", 17), Text("Перечитати", 13, weight: FontWeight.Medium));
        AutomationProperties.SetName(save, "Перечитати збережений запис");
        RefreshCounts();
    }

    public async Task<bool> RunAsync(bool saveChanges)
    {
        if (Busy) return false;
        if (Count == 0 && !AwaitingRead) return true;
        Busy = true;
        strip.IsEnabled = body.IsEnabled = false;
        error.IsVisible = false;
        RefreshCounts();
        try
        {
            if (saveChanges && !AwaitingRead) await commit(); else await reload();
            return true;
        }
        catch (Exception ex)
        {
            error.Text = AwaitingRead ? "Не вдалося прочитати збережений запис. " + ShellWindow.Friendly(ex) :
                ex is HttpRequestException { StatusCode: HttpStatusCode.Conflict }
                ? "Сервер відхилив збереження. " + ex.Message + " Скасуйте локальні зміни, щоб прочитати поточний запис."
                : ShellWindow.Friendly(ex);
            error.IsVisible = true;
            return false;
        }
        finally
        {
            Busy = false;
            strip.IsEnabled = body.IsEnabled = true;
            RefreshCounts();
        }
    }
}

internal sealed partial class AdminPanel
{
    private AdminEditSurface? accountForm, groupForm;
    private int currentSection;
    private bool guardOpen, selectingSection;
    private AdminEditSurface? CurrentForm => currentSection switch { 0 => accountForm, 1 => groupForm, _ => null };
    internal bool HasUnsavedChanges => guardOpen || CurrentForm is { Busy: true } or { AwaitingRead: true } or { Count: > 0 };

    internal async Task<bool> ConfirmNavigationAsync()
    {
        if (guardOpen || CurrentForm is { Busy: true }) return false;
        var form = CurrentForm;
        if (form is { AwaitingRead: true }) return await form.RunAsync(false);
        if (form is null || form.Count == 0) return true;
        guardOpen = true;
        try
        {
            var previous = owner.FocusManager?.GetFocusedElement();
            int answer = await PromptForChanges(form);
            if (answer is not 1 and not 2) previous?.Focus();
            if (answer == 2) return await form.RunAsync(true);
            if (answer != 1) return false;
            // Leaving works offline. Rebuild from the latest confirmed catalog before revealing another section.
            if (form == accountForm)
            {
                Edit(users.FirstOrDefault(u => u.Username == editing), form.PageIndex);
                Filter();
            }
            else EditGroup(groups.FirstOrDefault(g => g.Id == selectedGroup), form.PageIndex);
            return true;
        }
        finally { guardOpen = false; }
    }

    private async void SectionChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (args.Source != tabs || selectingSection || tabs.SelectedIndex == currentSection) return;
        int next = tabs.SelectedIndex;
        if (next < 0) return;
        selectingSection = true;
        tabs.SelectedIndex = currentSection;
        selectingSection = false;
        if (!await ConfirmNavigationAsync()) return;
        currentSection = next;
        tabs.SelectedIndex = next;
        Report(feedback, "");
    }

    private async Task<int> PromptForChanges(AdminEditSurface form)
    {
        var dialog = new Window
        {
            Title = "Незбережені зміни", Width = Math.Min(530, owner.ClientSize.Width - 20),
            MaxHeight = owner.ClientSize.Height - 16, SizeToContent = SizeToContent.Height, CanResize = false,
            SystemDecorations = SystemDecorations.None, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, RequestedThemeVariant = owner.ActualThemeVariant
        };
        var stay = Button("Залишитися", "AdminGuardStay");
        var discard = Button("Не зберігати", "AdminGuardDiscard", style: "flat");
        var save = Button("Зберегти та перейти", "AdminGuardSave", "check", "primary");
        stay.IsCancel = true;
        stay.Click += (_, _) => dialog.Close(0);
        discard.Click += (_, _) => dialog.Close(1);
        save.Click += (_, _) => dialog.Close(2);

        var heading = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = 12 };
        var icon = new Border { Width = 38, Height = 38, CornerRadius = new(10), Child = new Glyph("warning", 20),
            VerticalAlignment = VerticalAlignment.Top };
        icon.Classes.Add("draft-warning");
        Cell(heading, icon, 0);
        var objectName = Text(form.Title, 14, "muted");
        objectName.MaxLines = 2;
        objectName.TextTrimming = TextTrimming.CharacterEllipsis;
        Cell(heading, Stack(4, Section(dialog.Title), objectName), 1);

        var expand = Button("Переглянути зміни", "AdminGuardDetails", "right", "flat");
        AutomationProperties.SetHelpText(expand, "Перелік згорнуто");
        var count = Id(StatusBadge($"Змінено: {form.Count}", "warning"), "AdminGuardCountBadge");
        Id((TextBlock)count.Child!, "AdminGuardCount");
        var summary = new Grid { ColumnDefinitions = new("*,Auto") };
        expand.HorizontalAlignment = HorizontalAlignment.Left;
        Cell(summary, expand, 0);
        Cell(summary, count, 1);
        var differences = Stack(12);
        foreach (var page in form.ChangedPages)
        {
            var section = Stack(7, Caption(page.DetailTitle ?? page.Title));
            foreach (var field in page.Draft.Changes)
            {
                var change = field.Current!;
                var item = Stack(2, Text(field.Title, 13, weight: FontWeight.SemiBold),
                    Id(Text(change.Transition, 13, "warning"), "AdminGuardDiff-" + field.Id));
                if (!string.IsNullOrWhiteSpace(change.Context))
                    item.Children.Add(Id(Text(change.Context, 12, "muted"), "AdminGuardContext-" + field.Id));
                section.Children.Add(item);
            }
            differences.Children.Add(section);
        }
        var list = Id(new ScrollViewer { Content = differences, MaxHeight = Math.Clamp(owner.ClientSize.Height * .35, 80, 275),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsVisible = false, Focusable = true }, "AdminGuardList");
        list.Padding = new Thickness(8, 0, 8, 6);
        AutomationProperties.SetName(list, "Змінені параметри");
        expand.Click += (_, _) =>
        {
            list.IsVisible = !list.IsVisible;
            string label = list.IsVisible ? "Згорнути перелік" : "Переглянути зміни";
            expand.Content = Row(8, new Glyph(list.IsVisible ? "down" : "right", 15), Text(label, 13, weight: FontWeight.Medium));
            AutomationProperties.SetName(expand, label);
            AutomationProperties.SetHelpText(expand, list.IsVisible ? "Перелік розгорнуто" : "Перелік згорнуто");
        };
        var actions = Actions(stay, discard, save);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        var content = Card(Stack(12, heading, summary, list, Rule(), actions), 18);
        dialog.Content = content;
        dialog.SizeChanged += (_, e) =>
        {
            if (!dialog.IsVisible || dialog.Screens.ScreenFromWindow(owner) is not { } screen) return;
            var area = screen.WorkingArea;
            var center = owner.PointToScreen(new Point(owner.ClientSize.Width / 2, owner.ClientSize.Height / 2));
            var size = PixelSize.FromSize(e.NewSize, dialog.RenderScaling);
            dialog.Position = new PixelPoint(
                Math.Clamp(center.X - size.Width / 2, area.X, Math.Max(area.X, area.Right - size.Width)),
                Math.Clamp(center.Y - size.Height / 2, area.Y, Math.Max(area.Y, area.Bottom - size.Height)));
        };
        dialog.Opened += (_, _) => stay.Focus();
        return await dialog.ShowDialog<int>(owner);
    }
}
