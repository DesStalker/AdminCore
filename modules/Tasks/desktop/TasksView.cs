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

internal sealed partial class TicketPanel : UserControl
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
    private string priorityFilter = "";
    private string queryText = "";
    private bool mine;
    private string draftText = "";
    private string draftPriority = "normal";
    private Printer? draftPrinter;
    private sealed class EditDraft { public string? Status; public string? Assignee; public string Comment = ""; }
    private readonly Dictionary<long, EditDraft> edits = [];

    public TicketPanel(IModuleClient client)
    {
        this.client = client;
        ApplyPalette();
        ActualThemeVariantChanged += (_, _) => ApplyPalette();
        DetachedFromVisualTree += (_, _) => ++generation;
        Identify(error, "TasksStatus");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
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
                    draftPrinter=printer;
                    CreateForm();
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
    private Button Back() => Action("До списку", "TasksBack", List);

    private async Task List()
    {
        var create=Action(draftText.Length>0||draftPriority!="normal"||draftPrinter!=null?"Продовжити чернетку":"Нова заявка","TasksNew",
            ()=>{ CreateForm(); return Task.CompletedTask; },true);
        int view=Start("Список заявок",client.Can("tasks.create")?[create]:[]);
        var search=new TextBox { Text=queryText,Watermark="Номер, опис або ім’я",Width=224,MaxLength=160 };
        Identify(search,"TasksQuery");
        var status=Select("TasksStatusFilter",[new("","Усі статуси"),..Statuses],filter);
        var priority=Select("TasksPriorityFilter",[new("","Усі пріоритети"),..Priorities],priorityFilter);
        area.Children.Add(Surface(Row(Field("Пошук",search),Field("Статус",status),Field("Пріоритет",priority)),10));
        var tools=new WrapPanel();
        var count=Muted("");
        AutomationProperties.SetLiveSetting(count,AutomationLiveSetting.Polite);
        var records=Stack();records.Spacing=0;var pages=Stack();
        int serial=0, total=0;
        var toolbar=new DockPanel {Margin=new Thickness(10,6)};
        var refresh=Action("Оновити","TasksRefresh",()=>Load(null));
        DockPanel.SetDock(refresh,Dock.Right);toolbar.Children.Add(refresh);
        count.VerticalAlignment=VerticalAlignment.Center;count.Margin=new Thickness(8,0);DockPanel.SetDock(count,Dock.Right);toolbar.Children.Add(count);
        toolbar.Children.Add(tools);
        if(client.Can("tasks.manage"))
        {
            var scope=Select("TasksScope",[new("all","Усі заявки"),new("mine","Лише мої")],mine?"mine":"all");
            AutomationProperties.SetName(scope,"Показати");
            tools.Children.Add(scope);
            scope.SelectionChanged+=async (_,_)=>{mine=Value(scope)=="mine";await Load(null);};
        }
        else tools.Children.Add(Heading("Мої заявки",14));
        var labels=new Border {Background=wash,Padding=new Thickness(11,6),
            Child=QueueCells(Muted("Заявка"),Muted("Статус"),Muted("Пріоритет"),Muted("Відповідальний"),true)};
        var queue=Stack(toolbar,labels,records,pages);queue.Spacing=0;
        area.Children.Add(Surface(queue,0));
        async Task Load(long? before)
        {
            int stamp=++serial;queryText=(search.Text??"").Trim();
            try
            {
                var data=await client.InvokeAsync<Page>("list",new {status=filter,priority=priorityFilter,query=queryText,mine,beforeId=before});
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
        await Load(null);
    }
    private void CreateForm()
    {
        int page = Start("Нова заявка", Back());
        var form=Stack();area.Children.Add(Surface(form));
        var description = Editor("TasksDescription", 8000);
        description.Text=draftText;
        var priority = Select("TasksPriority", Priorities, draftPriority);
        var hint=Muted("");
        AutomationProperties.SetLiveSetting(hint,AutomationLiveSetting.Polite);
        void Sync(){draftText=description.Text??"";draftPriority=Value(priority);
            hint.Text=draftText.Length>0||draftPriority!="normal"||draftPrinter!=null?"Чернетка у відкритому модулі":"";}
        description.TextChanged+=(_,_)=>Sync();priority.SelectionChanged+=(_,_)=>Sync();Sync();
        var query = new TextBox { MinWidth = 180, MaxLength = 100 };
        Identify(query, "TasksPrinterQuery");
        var current = new WrapPanel();
        var matches = new StackPanel { Spacing = 4 };
        void ShowPrinter()
        {
            current.Children.Clear();
            Sync();
            if (draftPrinter is null) return;
            var label = Label(PrinterLabel(draftPrinter));
            Identify(label, "TasksSelectedPrinter");
            current.Children.Add(Row(label, Action("Від’єднати принтер", "TasksRemovePrinter", () =>
            {
                draftPrinter = null; ShowPrinter(); return Task.CompletedTask;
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
                    draftPrinter = printer; ShowPrinter(); matches.Children.Clear(); return Task.CompletedTask;
                }));
        });
        var submit = Action("Створити заявку", "TasksSubmit", async () =>
        {
            if (string.IsNullOrWhiteSpace(description.Text)) { description.Focus(); Report("Введіть опис заявки."); return; }
            form.IsEnabled=false;
            try {
                var result = await client.InvokeAsync<Created>("create", new { description = description.Text, priority = Value(priority), printerId = draftPrinter?.Id });
                draftText=""; draftPriority="normal"; draftPrinter=null;
                if (page == generation) await Open(result.Id);
            } finally {form.IsEnabled=true;}
        },true);
        form.Children.Add(Field("Опис заявки", description));
        form.Children.Add(Field("Пріоритет", priority));
        form.Children.Add(current);
        if (client.HasCapability("printers","printers.search"))
        {
            form.Children.Add(Row(Field("Принтер (необов’язково)", query), search));
            form.Children.Add(matches);
        }
        else form.Children.Add(Muted("Пошук принтерів недоступний. Заявку можна створити без принтера."));
        form.Children.Add(Row(submit,hint));
        description.Focus();
    }

    private async Task Open(long id)
    {
        int view=Start($"Заявка #{id}",Action("Оновити картку","TasksReload",()=>Open(id)),Back());
        try
        {
            var data=await client.InvokeAsync<Detail>("get",new {id});
            if(view!=generation)return;
            var t=data.Ticket;
            var text=Label(t.Description);Identify(text,"TasksTicketDescription");
            var main=Stack(Section("Опис заявки",Row(Badge(t.Status,true),Badge(t.Priority,false)),text));
            var participants=Stack();
            void Fact(StackPanel parent,string name,string? value)
            {
                if(string.IsNullOrWhiteSpace(value))return;
                var valueText=Label(value);AutomationProperties.SetName(valueText,$"{name} · {value}");
                var pair=Stack(Muted(name),valueText);pair.Spacing=1;parent.Children.Add(pair);
            }
            Fact(participants,"Автор",string.IsNullOrWhiteSpace(t.AuthorName)?t.Author:$"{t.AuthorName} ({t.Author})");
            Fact(participants,"Відповідальний",t.Assignee??"Не призначено");
            Fact(participants,"Місце роботи",t.Profile?.Workplace);Fact(participants,"Контакт",t.Profile?.Contact);
            Fact(participants,"Примітки профілю",t.Profile?.Notes);
            var information=Stack();Fact(information,"Створено",Date(t.CreatedAt));Fact(information,"Оновлено",Date(t.UpdatedAt));
            Fact(information,"Принтер",t.Printer is null?null:PrinterLabel(t.Printer));
            var side=Stack(Section("Учасники",participants),Section("Відомості",information));
            var events=Stack();events.Spacing=0;
            foreach(var change in data.History.Reverse())events.Children.Add(Event(change));
            main.Children.Add(Section("Історія заявки",events));area.Children.Add(Columns(main,side));
            if(!client.Can("tasks.manage"))return;
            var staff=await client.InvokeAsync<Staff[]>("staff");if(view!=generation)return;
            var options=new List<Option> {new("","Не призначено")};
            options.AddRange(staff.Select(s=>new Option(s.Username,string.IsNullOrWhiteSpace(s.DisplayName)?s.Username:$"{s.DisplayName} ({s.Username})")));
            if(t.Assignee is { } assigned && options.All(x=>x.Value!=assigned))options.Add(new(assigned,assigned));
            if(!edits.TryGetValue(id,out var draft))edits[id]=draft=new EditDraft();
            var status=Select("TasksEditStatus",Statuses,draft.Status??t.Status);
            var assignee=Select("TasksAssignee",options.ToArray(),draft.Assignee??t.Assignee??"");
            var comment=Editor("TasksComment",4000);comment.MinHeight=56;comment.Text=draft.Comment;
            var hint=Muted("");AutomationProperties.SetLiveSetting(hint,AutomationLiveSetting.Polite);
            void Sync()
            {
                draft.Status=Value(status)==t.Status?null:Value(status);
                draft.Assignee=Value(assignee)==(t.Assignee??"")?null:Value(assignee);
                draft.Comment=comment.Text??"";
                hint.Text=draft.Status!=null||draft.Assignee!=null||draft.Comment.Length>0?"Є незбережені зміни":"";
            }
            status.SelectionChanged+=(_,_)=>Sync();assignee.SelectionChanged+=(_,_)=>Sync();comment.TextChanged+=(_,_)=>Sync();Sync();
            var form=Stack();
            var save=Action("Зберегти зміни","TasksUpdate",async()=>{
                form.IsEnabled=false;
                try{await client.InvokeAsync<Created>("update",new {id,revision=t.Revision,status=Value(status),assignee=Value(assignee)});
                    draft.Status=null;draft.Assignee=null;if(view==generation)await Open(id);}
                finally{form.IsEnabled=true;}
            },true);
            var send=Action("Додати коментар","TasksAddComment",async()=>{
                if(string.IsNullOrWhiteSpace(comment.Text)){comment.Focus();Report("Введіть коментар.");return;}
                form.IsEnabled=false;
                try{await client.InvokeAsync<Created>("comment",new {id,revision=t.Revision,text=comment.Text});
                    draft.Comment="";if(view==generation)await Open(id);}
                finally{form.IsEnabled=true;}
            });
            form.Children.Add(Row(Field("Новий статус",status),Field("Призначити",assignee),save));
            form.Children.Add(Field("Коментар",comment));form.Children.Add(Row(send,hint));
            main.Children.Insert(1,Section("Обробка заявки",form));
        }catch(Exception ex){if(view==generation)Report(ex.Message);}
    }
    private static string Display(string? name, string username) => string.IsNullOrWhiteSpace(name) ? username : name;
}
