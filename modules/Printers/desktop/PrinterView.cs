using System.Globalization;
using System.Text.Json;
using AdminCore.Desktop.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Printers.Desktop;

public sealed class PrinterView : IDesktopModule
{
    public Control CreateView(IModuleClient client) => new PrinterPanel(client);
}

public sealed record Supply(string? Description, string? Type, string? Unit, int? Level, int? MaxCapacity);
public sealed record Metrics(string? DeviceName, string? Model, string? Location, string? PrinterState,
    string[]? Reasons, int? PagesCompleted, int? ImpressionsCompleted, Supply[]? Supplies);
public sealed record Change(string State, string? Reason, DateTimeOffset ChangedAt, string Actor);
public sealed record Printer(string Id, string Name, string Location, string Source, string AdministrativeState,
    string Reason, DateTimeOffset? ExpectedReturnAt, DateTimeOffset? ObservedAt, DateTimeOffset? LastSuccessAt,
    string Freshness, string Reachability, string? Outcome, Metrics? Measurements, Change[]? History)
{
    public override string ToString() => Name + (Source == "simulator" ? " · Симулятор" : " · IPP");
}
public sealed record Destination(string ModuleId, JsonElement Context);

internal sealed class PrinterPanel : ScrollViewer
{
    private readonly IModuleClient client;
    private readonly StackPanel page = new() { Spacing = 12, Margin = new Thickness(0, 0, 12, 16) };
    private readonly StackPanel details = new() { Spacing = 7 };
    private readonly ComboBox selector = new() { MinWidth = 160, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock error = Label("");
    private readonly StackPanel summary = new() { Spacing = 6 };
    private readonly StackPanel readings = new() { Spacing = 6 };
    private readonly TextBlock pollMessage = Label("Оновлення тимчасово недоступне. Показано останні отримані дані.");
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(15) };
    private CancellationTokenSource? attached;
    private bool polling;
    private Printer? snapshot;
    private bool refreshing;
    private int generation;
    private static readonly Dictionary<string,string> States = new()
    {
        ["in_service"] = "В експлуатації", ["planned_downtime"] = "Плановий простій",
        ["unplanned_downtime"] = "Позаплановий простій", ["in_repair"] = "У ремонті"
    };
    private static readonly Dictionary<string,string> Technical = new()
    { ["idle"] = "Готовий до друку", ["processing"] = "Друкує", ["stopped"] = "Технічна зупинка" };
    private sealed record Choice(string Key, string Title) { public override string ToString() => Title; }

    public PrinterPanel(IModuleClient client)
    {
        this.client = client;
        Content = page;
        AutomationProperties.SetAutomationId(selector, "PrintersDevice");
        error.IsVisible = false;
        page.Children.Add(error);
        pollMessage.IsVisible = false;
        page.Children.Add(pollMessage);
        if (client.Can("printers.manage")) page.Children.Add(Registration());
        var bar = new DockPanel { LastChildFill = true };
        var refresh = Action("Оновити", "PrintersRefresh", () => Reload());
        refresh.Margin = new Thickness(8,0,0,0);
        DockPanel.SetDock(refresh, Dock.Right); bar.Children.Add(refresh); bar.Children.Add(selector);
        page.Children.Add(bar);
        page.Children.Add(details);
        selector.SelectionChanged += async (_, _) =>
        {
            if (!refreshing && selector.SelectedItem is Printer p) await Run(() => Show(p.Id));
        };
        timer.Tick += async (_,_) => await Poll();
        AttachedToVisualTree += async (_,_) =>
        {
            attached = new CancellationTokenSource();
            timer.Start();
            await Run(() => Reload());
        };
        DetachedFromVisualTree += (_,_) =>
        {
            timer.Stop();
            generation++;
            attached?.Cancel();
            attached?.Dispose();
            attached = null;
        };
    }
    private static TextBlock Label(string value, bool heading = false) => new()
    {
        Text = value, TextWrapping = TextWrapping.Wrap,
        FontSize = heading ? 17 : 14, FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal
    };
    private static string Date(DateTimeOffset? value) => value?.ToLocalTime().ToString("g", CultureInfo.GetCultureInfo("uk-UA")) ?? "—";
    private static string Status(Printer p)
    {
        if (p.AdministrativeState != "in_service") return States[p.AdministrativeState];
        if (p.Freshness != "fresh") return p.Freshness == "never" ? "Очікується перший звіт" : "Стан невідомий · дані застаріли";
        return p.Outcome switch {
            "unreachable" => "Немає відповіді Collector", "poll_error" => "Помилка опитування",
            _ => Technical.GetValueOrDefault(p.Measurements?.PrinterState ?? "") ?? "Пристрій відповідає"
        };
    }
    private async Task Run(Func<Task> action)
    {
        error.IsVisible = false;
        try { await action(); }
        catch (Exception e) { error.Text = e.Message; error.IsVisible = true; Offset = default; }
    }
    private Button Action(string title, string automationId, Func<Task> work)
    {
        var button = new Button { Content = title };
        AutomationProperties.SetAutomationId(button, automationId);
        button.Click += async (_,_) =>
        {
            button.IsEnabled = false;
            try { await Run(work); } finally { button.IsEnabled = true; }
        };
        return button;
    }
    private static TextBox Field(StackPanel area, string name, string? initial = null)
    {
        var input = new TextBox { Text = initial };
        AutomationProperties.SetName(input, name);
        area.Children.Add(Label(name)); area.Children.Add(input);
        return input;
    }
    private async Task Reload(string? preferred = null)
    {
        var seq = ++generation;
        var printers = await client.InvokeAsync<Printer[]>("list");
        if (seq != generation) return;
        preferred ??= (selector.SelectedItem as Printer)?.Id;
        refreshing = true;
        try {
            selector.ItemsSource = printers;
            selector.SelectedItem = printers.FirstOrDefault(p=>p.Id == preferred) ?? printers.FirstOrDefault();
        } finally { refreshing = false; }
        if (selector.SelectedItem is Printer item) await Show(item.Id);
        else { details.Children.Clear(); details.Children.Add(Label("Пристроїв немає.")); }
    }
    private async Task Show(string id)
    {
        int seq = ++generation;
        var p = await client.InvokeAsync<Printer>("detail", new { id });
        if (seq != generation) return;
        details.Children.Clear();
        snapshot = p;
        details.Children.Add(summary);
        if (client.HasCapability("tasks", "tasks.prefill"))
            details.Children.Add(Action("Повідомити про проблему","PrinterReport", async () =>
            {
                var destination = await client.InvokeAsync<Destination>("report-problem",new {id=p.Id});
                await client.NavigateAsync(destination.ModuleId,destination.Context);
            }));
        else if (client.Can("tasks.view") && client.Can("tasks.create"))
            details.Children.Add(Label("Створення заявки тимчасово недоступне."));
        if (client.Can("printers.manage")) details.Children.Add(StateEditor(p));
        details.Children.Add(readings);
        RenderFacts(p);
        if(p.History is {Length: >0}) {
            var log = new StackPanel { Spacing=5 };
            foreach(var h in p.History) log.Children.Add(Label($"{Date(h.ChangedAt)} · {States[h.State]} · {h.Actor} · {h.Reason}"));
            details.Children.Add(new Expander { Header="Історія експлуатаційного стану", Content=log });
        }
    }
    private void RenderFacts(Printer p)
    {
        if (p.Freshness == "fresh" && p.ObservedAt < DateTimeOffset.UtcNow.AddMinutes(-5))
            p = p with { Freshness = "stale", Reachability = "unknown" };
        summary.Children.Clear();
        readings.Children.Clear();
        var target = summary;
        void Section(string title) => target.Children.Add(Label(title, true));
        void ShowField(string name, object? value)
        {
            if (value != null && value.ToString() != "") target.Children.Add(Label(name + " · " + value));
        }
        Section(p.Name);
        ShowField("Джерело", p.Source == "simulator" ? "Симулятор" : "Collector · IPP");
        ShowField("Доступність для роботи", Status(p)); ShowField("Ідентифікатор", p.Id);
        ShowField("Розташування", p.Location); ShowField("Експлуатаційний стан", States[p.AdministrativeState]);
        ShowField("Причина",p.Reason);
        if (p.ExpectedReturnAt != null) ShowField("Очікуване повернення",Date(p.ExpectedReturnAt));
        target = readings;
        Section("Телеметрія");
        ShowField("Останнє опитування",Date(p.ObservedAt));
        ShowField("Свіжість",p.Freshness switch { "fresh"=>"Актуальні дані","stale"=>"Дані застаріли",_=>"Звітів ще немає" });
        ShowField("Доступність",p.Reachability switch { "reachable"=>"Відповідає","unreachable"=>"Немає відповіді",_=>"Невідома" });
        ShowField("Останнє успішне опитування",Date(p.LastSuccessAt));
        if (p.Measurements is { } m) {
            Section("Останні отримані показники");
            ShowField("Ім’я пристрою",m.DeviceName); ShowField("Модель",m.Model); ShowField("Місце за даними пристрою",m.Location);
            ShowField("Стан пристрою",Technical.GetValueOrDefault(m.PrinterState ?? ""));
            ShowField("Надруковані сторінки",m.PagesCompleted); ShowField("Відбитки",m.ImpressionsCompleted);
            if (m.Reasons != null) ShowField("Попередження",string.Join(", ",m.Reasons.Where(x=>x != "none")));
            foreach (var s in m.Supplies ?? []) {
                var value = s.Level?.ToString() ?? "Рівень невідомий";
                if (s.MaxCapacity != null) value += " / " + s.MaxCapacity;
                if (s.Unit != null) value += " " + s.Unit;
                ShowField(s.Description ?? s.Type ?? "Матеріал",value);
            }
        }
    }
    private async Task Poll()
    {
        if (attached == null || !IsEffectivelyVisible || TopLevel.GetTopLevel(this) is Window {WindowState: WindowState.Minimized})
            return;
        if (snapshot != null) RenderFacts(snapshot);
        if (polling) return;
        polling = true;
        var sequence = generation;
        var token = attached.Token;
        try {
            var list = await client.InvokeAsync<Printer[]>("list", cancellationToken: token);
            if (sequence != generation || token.IsCancellationRequested) return;
            var selected = (selector.SelectedItem as Printer)?.Id;
            var currentItems = selector.ItemsSource as Printer[] ?? [];
            if (!currentItems.Select(p=>(p.Id,p.Name)).SequenceEqual(list.Select(p=>(p.Id,p.Name)))) {
                refreshing = true;
                try {
                    selector.ItemsSource = list;
                    selector.SelectedItem = list.FirstOrDefault(p=>p.Id == selected) ?? list.FirstOrDefault();
                } finally { refreshing = false; }
            }
            pollMessage.IsVisible = false;
            var current = list.FirstOrDefault(p=>p.Id == selected);
            if (current != null && snapshot?.Id == current.Id) {
                snapshot = current;
                RenderFacts(current);
            }
            else if (selector.SelectedItem is Printer newlySelected) await Show(newlySelected.Id);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        catch (Exception) { if (sequence == generation) pollMessage.IsVisible = true; }
        finally { polling = false; }
    }
    private Expander Registration()
    {
        var form = new StackPanel { Spacing=5 };
        var box = new Expander { Header="Зареєструвати принтер", Content=form };
        var id = Field(form,"Сталий ID"); var name = Field(form,"Назва"); var location = Field(form,"Розташування");
        var source = new ComboBox { ItemsSource = new Choice[]{new("ipp","Пристрій IPP"),new("simulator","Симулятор")}, SelectedIndex=0 };
        form.Children.Add(Label("Джерело")); form.Children.Add(source);
        form.Children.Add(Action("Додати принтер","PrinterRegister",async ()=>{
            var key = id.Text;
            await client.InvokeAsync<JsonElement>("register",new {id=key,name=name.Text,location=location.Text,source=((Choice)source.SelectedItem!).Key});
            id.Clear(); name.Clear(); location.Clear(); box.IsExpanded=false; await Reload(key);
        }));
        return box;
    }
    private Expander StateEditor(Printer p)
    {
        var form = new StackPanel { Spacing=5 };
        var options = States.Select(kv=>new Choice(kv.Key,kv.Value)).ToArray();
        var select = new ComboBox { ItemsSource=options, SelectedItem=options.First(x=>x.Key == p.AdministrativeState) };
        form.Children.Add(Label("Новий стан")); form.Children.Add(select);
        var reason = Field(form,"Причина / коментар",p.Reason);
        AutomationProperties.SetAutomationId(reason,"PrinterReason");
        var expected = Field(form,"Очікуване повернення (рррр-мм-дд гг:хх, місцевий час)",p.ExpectedReturnAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        expected.IsEnabled = p.AdministrativeState!="in_service";
        select.SelectionChanged += (_,_)=>expected.IsEnabled = (select.SelectedItem as Choice)?.Key!="in_service";
        form.Children.Add(Action("Зберегти стан","PrinterSetState",async ()=>{
            DateTimeOffset? when = null;
            if(expected.IsEnabled && !string.IsNullOrWhiteSpace(expected.Text)){
                if(!DateTimeOffset.TryParseExact(expected.Text,["yyyy-MM-dd HH:mm","yyyy-MM-dd"],CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal,out var parsed)) throw new ArgumentException("Введіть дату й час у вказаному форматі.");
                when=parsed;
            }
            await client.InvokeAsync<JsonElement>("set-state",new {id=p.Id,state=((Choice)select.SelectedItem!).Key,reason=reason.Text,expectedReturnAt=when});
            await Reload(p.Id);
        }));
        var editor = new Expander { Header="Змінити експлуатаційний стан", Content=form };
        AutomationProperties.SetAutomationId(editor,"PrinterStateEditor");
        return editor;
    }
}
