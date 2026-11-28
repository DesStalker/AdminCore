using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

/// <summary>Each page owns its scroll offset. The footer is measured against the available window, independently of page height.</summary>
internal sealed class AdminEditSurface : Grid
{
    internal sealed record Page(string Id, string Title, Control Content, Func<int> Count);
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
    public int Count => pages.Sum(p => p.Count());
    public bool Busy { get; private set; }
    public string Title { get; }

    public AdminEditSurface(string prefix, string title, Control heading, Page[] pages, int selectedPage,
        Func<Task> commit, Func<Task> reload, string? result)
    {
        this.pages = pages;
        this.commit = commit;
        this.reload = reload;
        Title = title;
        RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto");
        Cell(this, heading, 0);
        Cell(this, strip, 0, 1);
        error = Id(Text("", 13, "danger"), prefix + "Error");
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
            var link = Button(p.Title, prefix + p.Id + "Tab", style: "nav");
            link.Content = Row(5, Text(p.Title, 13, weight: FontWeight.SemiBold), marker);
            link.Margin = new Thickness(0, 3, 3, 4);
            link.Click += (_, _) => ShowPage(index);
            strip.Children.Add(link);
            links[i] = link;
            scroll[i] = Id(new ScrollViewer { Content = new Border { Child = p.Content, Padding = new Thickness(0, 2, 5, 7) },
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
        Cell(this, Stack(5, Rule(), bar), 0, 4);
        ShowPage(Math.Clamp(selectedPage, 0, pages.Length - 1));
        RefreshCounts(result);
    }

    private void ShowPage(int next)
    {
        PageIndex = next;
        for (int i = 0; i < links.Length; i++) links[i].Classes.Set("selected", i == next);
        body.Content = scroll[next];
    }

    public void RefreshCounts(string? result = null)
    {
        for (int i = 0; i < pages.Length; i++)
        {
            int n = pages[i].Count();
            badges[i].Text = n.ToString();
            markers[i].IsVisible = n != 0;
            AutomationProperties.SetName(links[i], n == 0 ? pages[i].Title : $"{pages[i].Title} · {n}");
        }
        int count = Count;
        status.Text = Busy ? "Виконання…" : count > 0 ? $"Незбережені зміни: {count}" : result ?? "Усі зміни збережено";
        status.Classes.Set("warning", !Busy && count > 0);
        status.Classes.Set("muted", Busy || count == 0);
        save.IsEnabled = cancel.IsEnabled = !Busy && count > 0;
        if (count == 0) error.IsVisible = false;
    }

    public async Task<bool> RunAsync(bool saveChanges)
    {
        if (Busy) return false;
        if (Count == 0) return true;
        Busy = true;
        strip.IsEnabled = body.IsEnabled = false;
        error.IsVisible = false;
        RefreshCounts();
        try
        {
            if (saveChanges) await commit(); else await reload();
            return true;
        }
        catch (Exception ex)
        {
            error.Text = ex is HttpRequestException { StatusCode: HttpStatusCode.Conflict }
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
    internal bool HasUnsavedChanges => guardOpen || CurrentForm is { Busy: true } or { Count: > 0 };

    internal async Task<bool> ConfirmNavigationAsync()
    {
        if (guardOpen || CurrentForm is { Busy: true }) return false;
        var form = CurrentForm;
        if (form is null || form.Count == 0) return true;
        guardOpen = true;
        try
        {
            var dialog = new Window { Title = "Незбережені зміни", Width = 450, MaxWidth = owner.ClientSize.Width,
                SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var stay = Button("Залишитися", "AdminGuardStay");
            var discard = Button("Без збереження", "AdminGuardDiscard", "close");
            var save = Button("Зберегти", "AdminGuardSave", "check", "primary");
            stay.IsCancel = true;
            stay.Click += (_, _) => dialog.Close(0);
            discard.Click += (_, _) => dialog.Close(1);
            save.Click += (_, _) => dialog.Close(2);
            dialog.Content = new Border { Padding = new Thickness(20), Child = Stack(12, Section("Зберегти перед переходом?"),
                Id(Text($"«{form.Title}» · незбережені параметри: {form.Count}"), "AdminGuardCount"), Actions(stay, discard, save)) };
            dialog.Opened += (_, _) => stay.Focus();
            int answer = await dialog.ShowDialog<int>(owner);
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

    private static int GrantsChanged(HashSet<string> current, string[]? confirmed)
    {
        current.SymmetricExceptWith(confirmed ?? []);
        return current.Count;
    }
}
