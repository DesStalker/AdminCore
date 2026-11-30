using System.Globalization;
using System.Text.Json;
using AdminCore.Desktop.Contracts;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Media;
using Tasks.Contracts;

namespace Tasks.Desktop;

public sealed class TasksView : IDesktopModule
{
    public Control CreateView(IModuleClient client) => new TicketPanel(client);
}

internal sealed partial class TicketPanel : UserControl, IRefreshableModuleView, IModuleDraftState
{
    private sealed record Option(string Value, string Label) { public override string ToString() => Label; }
    private sealed record Created(long Id);
    private sealed record AssignmentPolicy(string Mode, string? Assignee, long Revision, Staff[] Staff);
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
    private string priorityFilter = "";
    private string queryText = "";
    private string scope = "all";
    private MentionDocument draft = MentionDocument.Empty;
    private int draftCaret;
    private string draftPriority = "normal";
    private bool HasCreateDraft => draft.Text.Length > 0 || draftPriority != "normal";
    public bool HasUnsavedDraft => HasCreateDraft || edits.Values.Any(edit =>
        edit.Status != null || edit.Priority != null || edit.Assignee != null || edit.Comment.Length > 0);
    private Func<CancellationToken,Task> refresh = _ => Task.CompletedTask;
    private Func<Task> onAccessChanged = () => Task.CompletedTask;
    private (bool Create,bool Manage,bool ShowCreate,bool ShowAuthored) visibleRights;
    private (bool Create,bool Manage,bool ShowCreate,bool ShowAuthored) Rights() => (client.Can("tasks.create"),client.Can("tasks.manage"),client.IsFeatureVisible("tasks.create-entry"),client.IsFeatureVisible("tasks.authored-filter"));
    public Task RefreshAsync(CancellationToken cancellationToken) =>
        Rights()!=visibleRights ? onAccessChanged() : refresh(cancellationToken);
    private sealed class EditDraft { public string? Status; public string? Priority; public string? Assignee; public string Comment = ""; }
    private readonly Dictionary<long, EditDraft> edits = [];

    public TicketPanel(IModuleClient client)
    {
        this.client = client;
        ApplyPalette();
        ActualThemeVariantChanged += (_, _) => ApplyPalette();
        DetachedFromVisualTree += (_, _) => ++generation;
        Identify(error, "TasksStatus");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        area.MaxWidth = 1160;
        area.HorizontalAlignment = HorizontalAlignment.Stretch;
        Content = new ScrollViewer { Content = area, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, AllowAutoHide = false };
        AttachedToVisualTree += async (_, _) =>
        {
            try
            {
                var context = client.Context;
                if (client.Can("tasks.create") && context is { ValueKind: JsonValueKind.Object } c &&
                    c.TryGetProperty("view", out var v) && v.GetString() == "create")
                {
                    if(c.TryGetProperty("references", out var refs) && refs.ValueKind == JsonValueKind.Array)
                    {
                        draft = MentionDocument.Prefill(refs.Deserialize<TicketReference[]>(JsonSerializerOptions.Web) ?? []);
                        draftCaret = draft.Text.Length;
                    }
                    CreateForm();
                }
                else if (context is { ValueKind: JsonValueKind.Object } linked && linked.TryGetProperty("objectId", out var target))
                {
                    if (target.ValueKind == JsonValueKind.String &&
                        long.TryParse(target.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0)
                        await Open(id);
                    else { await List(); Report("Некоректне посилання на заявку."); }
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
    private static string ReferenceLabel(TicketReference r) =>
        string.Join(" · ", new[]{ r.TypeName ?? r.EntityType, r.Subtitle }.Where(v => !string.IsNullOrWhiteSpace(v)));
    private static ComboBox Select(string id, Option[] options, string chosen)
    {
        var control = new ComboBox { ItemsSource = options, SelectedItem = options.FirstOrDefault(x => x.Value == chosen), MinWidth = 132 };
        Identify(control, id);
        return control;
    }
    private static string Value(ComboBox select) => (select.SelectedItem as Option)?.Value ?? "";
    private StackPanel Field(string title, Control control)
    {
        AutomationProperties.SetName(control, title);
        return new StackPanel { Spacing = 4, Children = { Muted(title), control } };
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
    private int Start(string title, params Control[] tools)
    {
        visibleRights=Rights();refresh = _ => Task.CompletedTask;onAccessChanged=List;
        area.Children.Clear();
        area.Children.Add(Header(title, tools));
        area.Children.Add(error);
        Report("");
        return ++generation;
    }
    private Button Action(string title, string id, Func<Task> run, bool primary=false)
    {
        var b = new Button { Content = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap } };
        if(primary) { b.Background=Brush.Parse("#852441"); b.Foreground=Brushes.White; }
        Identify(b, id);
        AutomationProperties.SetName(b, title);
        b.Click += async (_, _) =>
        {
            if (!b.IsEnabled) return;
            var before = generation;
            b.IsEnabled = false;
            Report("");
            try { await run(); }
            catch (Exception ex) { if(before==generation)Report(ex.Message); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }
    private Button Back()
    {
        var back = Action("←", "TasksBack", List);
        AutomationProperties.SetName(back, "До списку"); ToolTip.SetTip(back,"До списку");
        return back;
    }

    private async Task AssignmentSettings()
    {
        int view = Start("Правила призначення", Back());
        try
        {
            var policy = await client.InvokeAsync<AssignmentPolicy>("assignment-settings");
            if (view != generation) return;
            var mode = Select("TasksAssignmentMode", [new("manual","Вручну"), new("fixed","Постійному відповідальному")], policy.Mode);
            var options = new List<Option> { new("", "Оберіть працівника") };
            options.AddRange(policy.Staff.Select(s => new Option(s.Username,
                string.IsNullOrEmpty(s.DisplayName) ? s.Username : $"{s.DisplayName} ({s.Username})")));
            if (policy.Assignee != null && options.All(o => o.Value != policy.Assignee))
                options.Add(new(policy.Assignee, policy.Assignee + " · недоступний"));
            var who = Select("TasksAssignmentStaff", options.ToArray(), policy.Assignee ?? "");
            var person = Field("Відповідальний", who);
            var status = Muted("");
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            void Sync() { person.IsVisible = Value(mode) == "fixed"; status.Text = ""; }
            mode.SelectionChanged += (_,_) => Sync();
            who.SelectionChanged += (_,_) => Sync();
            Sync();
            var save = Action("Зберегти", "TasksAssignmentSave", async () =>
            {
                policy = await client.InvokeAsync<AssignmentPolicy>("set-assignment", new {
                    mode = Value(mode), assignee = Value(mode) == "fixed" ? Value(who) : null, policy.Revision
                });
                if (view == generation) status.Text = "Правило збережено.";
            }, true);
            area.Children.Add(Section("Нові заявки", Field("Режим призначення",mode), person,
                Muted("Якщо працівник втратить доступ, нова заявка залишиться без відповідального."), Row(save,status)));
        }
        catch (Exception ex) { if (view == generation) Report(ex.Message); }
    }

    private async Task List()
    {
        var create=Action(HasCreateDraft?"Продовжити чернетку":"Нова заявка","TasksNew",
            ()=>{ CreateForm(); return Task.CompletedTask; },true);
        int view=client.Can("tasks.manage")
            ? Start("Список заявок", Action("Правила призначення","TasksAssignmentSettings",AssignmentSettings))
            : Start("Список заявок");
        var search=new TextBox { Text=queryText,Watermark="Номер, опис або ім’я",Width=224,MaxLength=160 };
        Identify(search,"TasksQuery");
        var status=Select("TasksStatusFilter",[new("","Усі статуси"),..Statuses],filter);
        var priority=Select("TasksPriorityFilter",[new("","Усі пріоритети"),..Priorities],priorityFilter);
        var filters=Row(Field("Пошук",search),Field("Статус",status),Field("Пріоритет",priority));
        if(client.Can("tasks.create")&&client.IsFeatureVisible("tasks.create-entry"))filters.Children.Add(create);
        create.VerticalAlignment=VerticalAlignment.Bottom;create.Margin=new Thickness(0,0,0,4);
        area.Children.Add(Surface(filters,10));
        var tools=new WrapPanel();
        var count=Muted("");
        AutomationProperties.SetLiveSetting(count,AutomationLiveSetting.Polite);
        var records=Stack();records.Spacing=0;var pages=Stack();
        int serial=0, total=0;
        var toolbar=new DockPanel {Margin=new Thickness(10,6)};
        count.VerticalAlignment=VerticalAlignment.Center;count.Margin=new Thickness(8,0);DockPanel.SetDock(count,Dock.Right);toolbar.Children.Add(count);
        toolbar.Children.Add(tools);
        if(client.Can("tasks.manage"))
        {
            var scopes=new List<Option>{new("all","Усі доступні"),new("assigned","Призначені мені"),new("unassigned","Непризначені")};
            if(client.IsFeatureVisible("tasks.authored-filter"))scopes.Add(new("authored","Створені мною"));
            if(!scopes.Any(x=>x.Value==scope))scope="all";
            var picker=Select("TasksScope",scopes.ToArray(),scope);
            AutomationProperties.SetName(picker,"Показати");
            tools.Children.Add(picker);
            picker.SelectionChanged+=async (_,_)=>{scope=Value(picker);await Load(null);};
        }
        else {scope="all";tools.Children.Add(Heading("Мої заявки",14));}
        var labels=new Border {Background=wash,Padding=new Thickness(11,6),
            Child=QueueCells(Muted("Заявка"),Muted("Статус"),Muted("Пріоритет"),Muted("Відповідальний"),true)};
        var queue=Stack(toolbar,labels,records,pages);queue.Spacing=0;
        area.Children.Add(Surface(queue,0));
        async Task Load(long? before)
        {
            int stamp=++serial;queryText=(search.Text??"").Trim();
            try
            {
                var data=await client.InvokeAsync<Page>("list",new {status=filter,priority=priorityFilter,query=queryText,scope,beforeId=before});
                if(view!=generation||stamp!=serial)return;
                if(before is null){records.Children.Clear();total=0;}
                foreach(var t in data.Items) records.Children.Add(TicketRow(t));
                total+=data.Items.Length; count.Text="Показано: "+total;
                if(total==0)records.Children.Add(new Border {Padding=new Thickness(12),
                    Child=Muted(queryText.Length+filter.Length+priorityFilter.Length>0?"За цими умовами заявок немає.":"Заявок немає.")});
                pages.Children.Clear();
                if(data.NextBeforeId is { } next)pages.Children.Add(Action("Ще заявки","TasksMore",()=>Load(next)));
            }
            catch(Exception ex){if(view==generation&&stamp==serial)Report(ex.Message);}
        }
        status.SelectionChanged+=async (_,_)=>{filter=Value(status);await Load(null);};
        priority.SelectionChanged+=async (_,_)=>{priorityFilter=Value(priority);await Load(null);};
        search.TextChanged+=async (_,_)=>{int stamp=++serial;await Task.Delay(220);if(view==generation&&stamp==serial)await Load(null);};
        refresh=_=>Load(null);
        await Load(null);
    }
    private static string Display(string? name, string username) => string.IsNullOrWhiteSpace(name) ? username : name;
}
