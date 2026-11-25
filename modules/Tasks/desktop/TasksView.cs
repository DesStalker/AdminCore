using System.Globalization;
using System.Text.Json;
using AdminCore.Desktop.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Tasks.Contracts;

namespace Tasks.Desktop;

public sealed class TasksView : IDesktopModule
{
    public Control CreateView(IModuleClient client) => new TicketPanel(client);
}

internal sealed class TicketPanel : UserControl
{
    private sealed record Option(string Value, string Label) { public override string ToString() => Label; }
    private sealed record Created(long Id);
    private static readonly Option[] Statuses =
        [new("new", "Нова"), new("in_progress", "У роботі"), new("completed", "Завершена")];
    private static readonly Option[] Priorities =
        [new("low", "Низький"), new("normal", "Звичайний"), new("high", "Високий")];
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("uk-UA");
    private readonly IModuleClient client;
    private readonly StackPanel area = new() { Spacing = 10 };
    private readonly TextBlock error = Label("");
    private int generation;
    private string filter = "";
    private bool mine;

    public TicketPanel(IModuleClient client)
    {
        this.client = client;
        Identify(error, "TasksStatus");
        Content = new ScrollViewer { Content = area, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        AttachedToVisualTree += async (_, _) =>
        {
            try
            {
                var context = client.Context;
                if (client.Can("tasks.create") && context is { ValueKind: JsonValueKind.Object } c &&
                    c.TryGetProperty("view", out var v) && v.GetString() == "create")
                {
                    var printer = c.TryGetProperty("printer", out var p) ? p.Deserialize<Printer>(JsonSerializerOptions.Web) : null;
                    CreateForm(printer);
                }
                else await List();
            }
            catch (Exception ex) { Report(ex.Message); }
        };
    }

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Heading(string text, int size = 18) =>
        new() { Text = text, FontSize = size, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
    private static void Identify(Control control, string name) => AutomationProperties.SetAutomationId(control, name);
    private static string Date(DateTimeOffset value) => value.ToLocalTime().ToString("g", Culture);
    private static string Choice(Option[] values, string? key) => values.FirstOrDefault(x => x.Value == key)?.Label ?? key ?? "";
    private static string PrinterLabel(Printer p) => p.Location.Length == 0 ? p.Name : p.Name + " · " + p.Location;
    private static ComboBox Select(string id, Option[] options, string chosen)
    {
        var control = new ComboBox { ItemsSource = options, SelectedItem = options.FirstOrDefault(x => x.Value == chosen), MinWidth = 155 };
        Identify(control, id);
        return control;
    }
    private static string Value(ComboBox select) => (select.SelectedItem as Option)?.Value ?? "";
    private static StackPanel Field(string title, Control control)
    {
        AutomationProperties.SetName(control, title);
        return new StackPanel { Spacing = 4, Children = { Label(title), control } };
    }
    private static WrapPanel Row(params Control[] children)
    {
        var row = new WrapPanel();
        foreach (var child in children)
        {
            child.Margin = new Thickness(0, 0, 8, 4);
            child.VerticalAlignment = VerticalAlignment.Bottom;
            row.Children.Add(child);
        }
        return row;
    }
    private static TextBox Editor(string id, int max)
    {
        var box = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 75, MaxHeight = 170, MaxLength = max };
        Identify(box, id);
        return box;
    }
    private void Report(string text) { error.Text = text; error.IsVisible = text.Length > 0; }
    private int Start(string title)
    {
        area.Children.Clear();
        area.Children.Add(Heading(title, 21));
        area.Children.Add(error);
        Report("");
        return ++generation;
    }
    private Button Action(string title, string id, Func<Task> run)
    {
        var b = new Button { Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap } };
        Identify(b, id);
        AutomationProperties.SetName(b, title);
        b.Click += async (_, _) =>
        {
            if (!b.IsEnabled) return;
            b.IsEnabled = false;
            Report("");
            try { await run(); }
            catch (Exception ex) { Report(ex.Message); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }
    private Button Back() => Action("До списку", "TasksBack", List);

    private async Task List()
    {
        int page = Start("Список заявок");
        var status = Select("TasksStatusFilter", [new("", "Усі статуси"), .. Statuses], filter);
        var filters = Row(Field("Статус", status));
        if (client.Can("tasks.manage"))
        {
            var scope = Select("TasksScope", [new("all", "Усі заявки"), new("mine", "Лише мої")], mine ? "mine" : "all");
            filters.Children.Add(Field("Показати", scope));
            scope.SelectionChanged += async (_, _) => { mine = Value(scope) == "mine"; await Reload(); };
        }
        filters.Children.Add(Action("Оновити", "TasksRefresh", List));
        if (client.Can("tasks.create"))
            filters.Children.Add(Action("Нова заявка", "TasksNew", () => { CreateForm(); return Task.CompletedTask; }));
        area.Children.Add(filters);
        var list = new StackPanel { Spacing = 8 };
        var more = new StackPanel();
        area.Children.Add(list); area.Children.Add(more);
        status.SelectionChanged += async (_, _) => { filter = Value(status); await Reload(); };
        await Load(null);

        async Task Reload() { try { await List(); } catch (Exception ex) { Report(ex.Message); } }
        async Task Load(long? beforeId)
        {
            var batch = await client.InvokeAsync<Page>("list", new { status = filter, mine, beforeId });
            if (page != generation) return;
            foreach (var ticket in batch.Items)
            {
                string preview = ticket.Description.Length > 95 ? ticket.Description[..95] + "…" : ticket.Description;
                var open = Action($"#{ticket.Id} · {preview}", $"TasksOpen-{ticket.Id}", () => Open(ticket.Id));
                open.HorizontalAlignment = HorizontalAlignment.Stretch;
                var facts = Label($"{Choice(Statuses, ticket.Status)} · {Choice(Priorities, ticket.Priority)} · {Display(ticket.AuthorName, ticket.Author)} · {Date(ticket.CreatedAt)}");
                list.Children.Add(new StackPanel { Spacing = 3, Children = { open, facts } });
            }
            if (list.Children.Count == 0) list.Children.Add(Label("Заявок немає."));
            more.Children.Clear();
            if (batch.NextBeforeId is { } next) more.Children.Add(Action("Ще заявки", "TasksMore", () => Load(next)));
        }
    }

    private void CreateForm(Printer? selected = null)
    {
        int page = Start("Нова заявка");
        var description = Editor("TasksDescription", 8000);
        var priority = Select("TasksPriority", Priorities, "normal");
        var query = new TextBox { MinWidth = 180, MaxLength = 100 };
        Identify(query, "TasksPrinterQuery");
        var current = new WrapPanel();
        var matches = new StackPanel { Spacing = 4 };
        void ShowPrinter()
        {
            current.Children.Clear();
            if (selected is null) return;
            var label = Label(PrinterLabel(selected));
            Identify(label, "TasksSelectedPrinter");
            current.Children.Add(Row(label, Action("Від’єднати принтер", "TasksRemovePrinter", () =>
            {
                selected = null; ShowPrinter(); return Task.CompletedTask;
            })));
        }
        ShowPrinter();
        var search = Action("Пошук принтера", "TasksSearchPrinter", async () =>
        {
            matches.Children.Clear();
            Printer[] printers;
            try { printers = await client.InvokeAsync<Printer[]>("printers", new { query = query.Text ?? "" }); }
            catch (HttpRequestException) { Report("Пошук принтерів недоступний. Заявку можна створити без принтера."); return; }
            if (generation != page) return;
            if (printers.Length == 0) matches.Children.Add(Label("Принтерів не знайдено."));
            foreach (var printer in printers)
                matches.Children.Add(Action(PrinterLabel(printer), "TasksPrinter-" + printer.Id, () =>
                {
                    selected = printer; ShowPrinter(); matches.Children.Clear(); return Task.CompletedTask;
                }));
        });
        var submit = Action("Створити заявку", "TasksSubmit", async () =>
        {
            if (string.IsNullOrWhiteSpace(description.Text)) { description.Focus(); Report("Введіть опис заявки."); return; }
            var result = await client.InvokeAsync<Created>("create", new { description = description.Text, priority = Value(priority), printerId = selected?.Id });
            if (page == generation) await Open(result.Id);
        });
        area.Children.Add(Field("Опис заявки", description));
        area.Children.Add(Field("Пріоритет", priority));
        area.Children.Add(current);
        if (client.HasCapability("printers","printers.search"))
        {
            area.Children.Add(Row(Field("Принтер (необов’язково)", query), search));
            area.Children.Add(matches);
        }
        else area.Children.Add(Label("Пошук принтерів недоступний. Заявку можна створити без принтера."));
        area.Children.Add(Row(submit, Back()));
    }

    private async Task Open(long id)
    {
        int page = Start($"Заявка #{id}");
        area.Children.Add(Back());
        var data = await client.InvokeAsync<Detail>("get", new { id });
        if (generation != page) return;
        var ticket = data.Ticket;
        var description = Label(ticket.Description);
        Identify(description, "TasksTicketDescription");
        area.Children.Add(description);
        void Fact(string label, string? value)
        {
            if (!string.IsNullOrEmpty(value)) area.Children.Add(Label($"{label} · {value}"));
        }
        Fact("Статус", Choice(Statuses, ticket.Status)); Fact("Пріоритет", Choice(Priorities, ticket.Priority));
        Fact("Автор", string.IsNullOrWhiteSpace(ticket.AuthorName) ? ticket.Author : $"{ticket.AuthorName} ({ticket.Author})");
        Fact("Створено", Date(ticket.CreatedAt)); Fact("Відповідальний", ticket.Assignee ?? "Не призначено");
        if (ticket.Printer is not null) Fact("Принтер", PrinterLabel(ticket.Printer));
        Fact("Місце роботи", ticket.Profile?.Workplace); Fact("Контакт", ticket.Profile?.Contact); Fact("Примітки профілю", ticket.Profile?.Notes);
        area.Children.Add(Action("Оновити картку", "TasksReload", () => Open(id)));
        if (client.Can("tasks.manage"))
        {
            var staff = await client.InvokeAsync<Staff[]>("staff");
            if (generation != page) return;
            var options = new List<Option> { new("", "Не призначено") };
            options.AddRange(staff.Select(s => new Option(s.Username, string.IsNullOrWhiteSpace(s.DisplayName) ? s.Username : $"{s.DisplayName} ({s.Username})")));
            if (ticket.Assignee is { } assigned && options.All(x => x.Value != assigned)) options.Add(new(assigned, assigned));
            var status = Select("TasksEditStatus", Statuses, ticket.Status);
            var assignee = Select("TasksAssignee", options.ToArray(), ticket.Assignee ?? "");
            var save = Action("Зберегти зміни", "TasksUpdate", async () =>
            {
                await client.InvokeAsync<Created>("update", new { id, revision = ticket.Revision, status = Value(status), assignee = Value(assignee) });
                if (page == generation) await Open(id);
            });
            area.Children.Add(Heading("Обробка заявки"));
            area.Children.Add(Row(Field("Новий статус", status), Field("Призначити", assignee), save));
            var comment = Editor("TasksComment", 4000);
            area.Children.Add(Field("Коментар", comment));
            area.Children.Add(Action("Додати коментар", "TasksAddComment", async () =>
            {
                await client.InvokeAsync<Created>("comment", new { id, revision = ticket.Revision, text = comment.Text });
                if (page == generation) await Open(id);
            }));
        }
        area.Children.Add(Heading("Історія заявки"));
        foreach (var item in data.History)
        {
            string message = item.Kind switch
            {
                "created" => "Створено заявку",
                "status" => $"Статус · {Choice(Statuses, item.Before)} → {Choice(Statuses, item.After)}",
                "assignee" => $"Відповідальний · {item.Before ?? "Не призначено"} → {item.After ?? "Не призначено"}",
                _ => item.After ?? ""
            };
            area.Children.Add(Label($"{Date(item.At)} · {Display(item.ActorName, item.Actor)}\n{message}"));
        }
    }
    private static string Display(string? name, string username) => string.IsNullOrWhiteSpace(name) ? username : name;
}
