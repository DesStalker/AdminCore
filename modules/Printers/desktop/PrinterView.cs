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
public sealed record Change(string State, string? Reason, DateTimeOffset ChangedAt, string Actor, DateTimeOffset? ExpectedReturnAt);
public sealed record LogPage(Change[] Items, long? Next);
public sealed record Availability(string Tone,string Label,string Symbol);
public sealed record Counts(int ActiveTickets,int UniqueAuthors);
public sealed record Printer(string Id, string Name, string Location, string Source, string AdministrativeState,
    string Reason, DateTimeOffset? ExpectedReturnAt, DateTimeOffset? ObservedAt, DateTimeOffset? LastSuccessAt,
    string Freshness, string Reachability, string? Outcome, Metrics? Measurements, Availability Availability)
{
    public override string ToString() => Name + (Source == "simulator" ? " · Симулятор" : " · IPP");
}
public sealed record Destination(string ModuleId, JsonElement Context);

internal sealed class PrinterPanel : UserControl, IRefreshableModuleView
{
    private readonly IModuleClient client;
    private readonly StackPanel page=new(){Spacing=12,Margin=new Thickness(0,0,10,15),MaxWidth=1220};
    private readonly ScrollViewer viewport=new() {
        VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
        AllowAutoHide=false
    };
    private readonly Grid columns=new(){ColumnSpacing=14,RowSpacing=12};
    private readonly Grid metrics=new(){ColumnDefinitions=new ColumnDefinitions("*,*,*,*"),ColumnSpacing=6};
    private readonly StackPanel devices=new(){Spacing=3}, details=new(){Spacing=10}, summary=new(){Spacing=5},readings=new(){Spacing=5};
    private readonly StackPanel access=new(){Spacing=6};
    private readonly StackPanel identity=new(){Spacing=3},reportSlot=new(){Spacing=3},summaryNotice=new(){Spacing=2};
    private string? countsId,reportKey;
    private Counts? counts;
    private int historyRequest;
    private long? historyCursor;
    private readonly TextBox query=new(){Watermark="Назва або розташування"};
    private readonly TextBlock error=Label(""), pollMessage=Label("Оновлення тимчасово недоступне. Показано останні дані.");
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(15)};
    private CancellationTokenSource? attached;
    private readonly Dictionary<string,(string State,string? Reason,string? Expected)> drafts=[];
    private readonly Dictionary<string,string> states=new(){
        ["in_service"]="В експлуатації",["planned_downtime"]="Плановий простій",["unplanned_downtime"]="Позаплановий простій",["in_repair"]="У ремонті"};
    private static readonly Dictionary<string,string> Technical=new(){["idle"]="Готовий до друку",["processing"]="Друкує",["stopped"]="Технічна зупинка"};
    private static readonly Dictionary<string,string> Warnings=new(){["media-jam-error"]="Заминання паперу",["media-empty-error"]="Немає паперу",
        ["toner-low-warning"]="Мало тонера",["toner-empty-error"]="Закінчився тонер",["cover-open-error"]="Відкрита кришка"};
    private sealed record Choice(string Key,string Title){public override string ToString()=>Title;}
    private int generation;
    private bool polling;
    private string selected="", filter="all",accessKey="";
    private Printer[] latest=[];
    private Printer? snapshot;
    private readonly Border catalog, summaryCard, readingsCard;
    private readonly Expander historyBox = new() { Header="Історія експлуатаційного стану" };
    private readonly StackPanel historyRows = new() { Spacing=6 };
    private readonly StackPanel registrationSlot = new();
    private string? renderedFacts, renderedMenu;

    public PrinterPanel(IModuleClient client) {
        this.client=client;Content=viewport;viewport.Content=page;
        AutomationProperties.SetAutomationId(viewport,"PrinterViewport");
        historyBox.Content=historyRows;
        historyBox.PropertyChanged+=async (_,args)=>{
            if(args.Property==Expander.IsExpandedProperty && historyBox.IsExpanded)await LoadHistory(false);
        };
        var header=new Grid{ColumnSpacing=10,RowSpacing=5};
        header.Children.Add(identity);header.Children.Add(reportSlot);
        void ArrangeHeading(double width){
            bool narrow=width<380;
            header.ColumnDefinitions=new ColumnDefinitions(narrow?"*":"*,Auto");
            header.RowDefinitions=new RowDefinitions(narrow?"Auto,Auto":"Auto");
            Grid.SetColumn(reportSlot,narrow?0:1);Grid.SetRow(reportSlot,narrow?1:0);
            reportSlot.HorizontalAlignment=narrow?HorizontalAlignment.Left:HorizontalAlignment.Right;
        }
        header.SizeChanged+=(_,e)=>ArrangeHeading(e.NewSize.Width);ArrangeHeading(0);
        var hero=new StackPanel{Spacing=8};
        hero.Children.Add(header);hero.Children.Add(summary);hero.Children.Add(summaryNotice);
        summaryCard=Card(hero);
        readingsCard=Card(readings);
        error.IsVisible=pollMessage.IsVisible=false;page.Children.Add(error);page.Children.Add(pollMessage);
        var heading=Label("Printer Monitoring",true);
        heading.FontSize=24;
        page.Children.Add(heading);
        page.Children.Add(metrics);
        page.Children.Add(registrationSlot);
        SyncRegistration();
        var picker=new StackPanel{Spacing=9};
        picker.Children.Add(Label("Пристрої",true));
        AutomationProperties.SetAutomationId(query,"PrinterSearch");query.TextChanged+=(_,_)=>Menu();
        picker.Children.Add(query);picker.Children.Add(devices);catalog=Card(picker,12);
        columns.Children.Add(catalog);columns.Children.Add(details);page.Children.Add(columns);
        void Arrange() {
            bool wide=Bounds.Width>=745;
            columns.ColumnDefinitions=new ColumnDefinitions(wide?"0.8*,1.65*":"*");
            columns.RowDefinitions=new RowDefinitions(wide?"Auto":"Auto,Auto");
            Grid.SetColumn(details,wide?1:0);Grid.SetRow(details,wide?0:1);
            int tracks=Bounds.Width<660?2:5;
            metrics.ColumnDefinitions=new ColumnDefinitions(tracks==2?"*,*":"*,*,*,*,*");
            metrics.RowDefinitions=new RowDefinitions(tracks==2?"Auto,Auto,Auto":"Auto");
            for(int i=0;i<metrics.Children.Count;i++) {Grid.SetColumn(metrics.Children[i],i%tracks);Grid.SetRow(metrics.Children[i],i/tracks);}
        }
        SizeChanged+=(_,_)=>Arrange();Arrange();
        timer.Tick+=async (_,_)=>await Poll();
        AttachedToVisualTree+=async (_,_)=>{
            attached=new CancellationTokenSource();
            ActualThemeVariantChanged+=RefreshTheme;
            timer.Start();
            var preferred = client.Context is { ValueKind: JsonValueKind.Object } context &&
                context.TryGetProperty("objectId",out var target) && target.ValueKind == JsonValueKind.String
                ? target.GetString() : null;
            await Run(()=>Reload(preferred));
        };
        DetachedFromVisualTree+=(_,_)=>{
            ActualThemeVariantChanged-=RefreshTheme;
            timer.Stop();generation++;attached?.Cancel();attached?.Dispose();attached=null;
        };
    }
    private void RefreshTheme(object? sender,EventArgs args)
    {
        if(attached is null || ActualThemeVariant is null)return;
        var lifetime=attached.Token;
        // Inherited theme changes may be raised before Avalonia finishes clearing the logical parent.
        Dispatcher.UIThread.Post(()=>{
            if(lifetime.IsCancellationRequested || TopLevel.GetTopLevel(this) is null)return;
            Menu();renderedFacts=null;
            if(snapshot!=null){RenderFacts(snapshot);RenderCounts();}
        });
    }
    private void SyncRegistration()
    {
        if(client.Can("printers.manage")){
            if(registrationSlot.Children.Count==0)registrationSlot.Children.Add(Registration());
        }else{registrationSlot.Children.Clear();drafts.Clear();}
        registrationSlot.IsVisible=registrationSlot.Children.Count!=0;
    }
    private static Border Card(Control child,int inset=14) {
        var c=new Border{Child=child,Padding=new Thickness(inset),CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1)};
        c.Classes.Add("card");return c;
    }
    private static TextBlock Label(string value,bool heading=false)=>new(){
        Text=value,TextWrapping=TextWrapping.Wrap,FontSize=heading?17:14,FontWeight=heading?FontWeight.SemiBold:FontWeight.Normal};
    private static TextBlock Small(string value){var t=Label(value);t.FontSize=12;t.Classes.Add("muted");return t;}
    private static string Date(DateTimeOffset? value)=>value?.ToLocalTime().ToString("g",CultureInfo.GetCultureInfo("uk-UA"))??"—";
    private static Printer Current(Printer p)=>p.Freshness=="fresh"&&p.ObservedAt<DateTimeOffset.UtcNow.AddMinutes(-5)
        ? p with {Freshness="stale",Reachability="unknown",Availability=p.AdministrativeState=="in_service"
            ? new("muted","Стан невідомий · дані застаріли","?") : p.Availability} : p;
    private IBrush Ink(string tone) {
        bool dark=ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark;
        return Brush.Parse(tone switch{"good"=>dark?"#82D8AD":"#257050","warn"=>dark?"#EAC36E":"#8A5B14",
            "info"=>dark?"#9DCCFF":"#285A86","bad"=>dark?"#FF9FAB":"#A63046","accent"=>dark?"#F4A4BC":"#852441",_=>dark?"#BCB1B7":"#6C6268"});
    }
    private async Task Run(Func<Task> action) {
        error.IsVisible=false;try{await action();}catch(Exception e){error.Foreground=Ink("bad");error.Text=e.Message;error.IsVisible=true;}
    }
    private Button Action(string title,string id,Func<Task> work) {
        var b=new Button{Content=title};AutomationProperties.SetAutomationId(b,id);AutomationProperties.SetName(b,title);
        b.Click+=async (_,_)=>{b.IsEnabled=false;try{await Run(work);}finally{b.IsEnabled=true;}};return b;
    }
    private static TextBox Field(StackPanel area,string name,string? initial=null){
        var box=new TextBox{Text=initial};AutomationProperties.SetName(box,name);
        area.Children.Add(Small(name));area.Children.Add(box);return box;
    }
    private void Menu() {
        if(attached is null)return;
        var list=latest.Select(Current).ToArray();
        string keyForMenu=JsonSerializer.Serialize(new {filter,selected,query=query.Text,dark=ActualThemeVariant==Avalonia.Styling.ThemeVariant.Dark,
            rows=list.Select(p=>new {p.Id,p.Name,p.Location,p.Source,p.Availability})});
        if(renderedMenu==keyForMenu)return;
        renderedMenu=keyForMenu;
        metrics.Children.Clear();devices.Children.Clear();
        var groups=new[]{("all","Усього"),("available","Доступні"),("warn","Попередження"),("bad","Недоступні"),("muted","Без даних")};
        bool In(Printer p,string g)=>g=="all"||(g=="available"?p.Availability.Tone is "info" or "good":p.Availability.Tone==g);
        int col=0;foreach(var (key,title) in groups){
            var group=key;var b=Action(title,"PrintersFilter-"+key,()=>{filter=group;Menu();return Task.CompletedTask;});
            var tile=new StackPanel{Spacing=2};var number=Label(list.Count(p=>In(p,key)).ToString(),true);
            if(key!="all")number.Foreground=Ink(key=="available"?"good":key);
            number.FontSize=21;tile.Children.Add(number);tile.Children.Add(Small(title));b.Content=tile;
            b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Left;b.Padding=new Thickness(10,6);
            if(key==filter)b.BorderBrush=Ink("accent");
            int tracks=metrics.ColumnDefinitions.Count;
            Grid.SetColumn(b,col%tracks);Grid.SetRow(b,col/tracks);col++;metrics.Children.Add(b);
        }
        var needle=query.Text?.Trim()??"";
        foreach(var p in list.Where(p=>In(p,filter)&&string.Join(" ",p.Name,p.Location,p.Id).Contains(needle,StringComparison.CurrentCultureIgnoreCase))){
            var row=new StackPanel{Spacing=2};var title=Label(p.Name,true);title.FontSize=14;
            var line=Small(p.Availability.Symbol+"  "+p.Availability.Label);line.Foreground=Ink(p.Availability.Tone);
            row.Children.Add(title);row.Children.Add(Small(string.Join(" · ",new[]{p.Location,p.Source=="simulator"?"Симулятор":"IPP"}.Where(s=>s.Length>0))));row.Children.Add(line);
            var b=Action(p.Name,"PrinterDevice-"+p.Id,()=>Show(p.Id));b.Content=row;
            b.Padding=new Thickness(9,7);b.HorizontalAlignment=HorizontalAlignment.Stretch;b.HorizontalContentAlignment=HorizontalAlignment.Left;
            if(p.Id==selected){b.BorderBrush=Ink("accent");b.BorderThickness=new Thickness(3,1,1,1);}
            devices.Children.Add(b);
        }
        if(devices.Children.Count==0)devices.Children.Add(Small(list.Length==0?"Пристроїв немає.":"Немає збігів."));
    }
    private async Task Reload(string? preferred=null) {
        var seq=++generation;
        var rows=await client.InvokeAsync<Printer[]>("list");
        if(seq!=generation)return;latest=rows;
        selected=preferred??rows.FirstOrDefault(p=>p.Id==selected)?.Id??rows.FirstOrDefault()?.Id??"";
        Menu();if(selected.Length>0)await Show(selected);else details.Children.Clear();
    }
    private async Task Show(string id) {
        var seq=++generation;
        var p=await client.InvokeAsync<Printer>("detail",new{id});
        if(seq!=generation)return;
        if(selected!=id)historyBox.IsExpanded=false;
        selected=id;snapshot=p;Menu();
        if(details.Children.Count==0){
            details.Children.Add(summaryCard);details.Children.Add(access);
            details.Children.Add(readingsCard);details.Children.Add(historyBox);
        }
        UpdateAccess(p);RenderFacts(p);RenderCounts();
        await ReadCounts(p.Id,seq);
        if(historyBox.IsExpanded)await LoadHistory(false);
    }
    private async Task LoadHistory(bool append)
    {
        if(!client.Can("printers.manage") || attached==null || selected.Length==0)return;
        var id=selected;var seq=++historyRequest;
        try{
            var page=await client.InvokeAsync<LogPage>("history",new {id,before=append?historyCursor:null},attached.Token);
            if(seq!=historyRequest || !client.Can("printers.manage") || id!=selected || attached is null)return;
            if(!append)historyRows.Children.Clear();
            else if(historyRows.Children.LastOrDefault() is Button more)historyRows.Children.Remove(more);
            foreach(var row in page.Items){
                var entry=new StackPanel{Spacing=2,Margin=new Thickness(0,3)};
                entry.Children.Add(Label(states[row.State],true));entry.Children.Add(Small($"{Date(row.ChangedAt)} · {row.Actor}"));
                if(!string.IsNullOrWhiteSpace(row.Reason))entry.Children.Add(Label(row.Reason));
                if(row.ExpectedReturnAt!=null)entry.Children.Add(Small("Очікуване повернення · "+Date(row.ExpectedReturnAt)));
                historyRows.Children.Add(entry);
            }
            historyCursor=page.Next;
            if(historyCursor!=null)historyRows.Children.Add(Action("Показати раніші зміни","PrinterEarlierHistory",()=>LoadHistory(true)));
            if(historyRows.Children.Count==0)historyRows.Children.Add(Small("Змін експлуатаційного стану ще немає."));
        }catch(OperationCanceledException){}catch(Exception e){if(seq==historyRequest && attached!=null){error.Text=e.Message;error.IsVisible=true;}}
    }
    private async Task ReadCounts(string id,int seq)
    {
        if(attached==null)return;
        Counts? value=null;
        if(client.HasCapability("tasks","tasks.active-summary")){
            try{value=await client.InvokeAsync<Counts>("active-summary",new{id},attached.Token);}
            catch(OperationCanceledException){return;}catch(Exception){/* Service unavailable: unknown count. */}
        }
        if(seq!=generation || selected!=id || attached==null)return;
        countsId=id;counts=value;RenderCounts();
        if(snapshot!=null)UpdateAccess(snapshot);
    }
    private void RenderCounts()
    {
        var value=client.HasCapability("tasks","tasks.active-summary") && countsId==selected?counts:null;
        summaryNotice.Children.Clear();summaryNotice.IsVisible=value?.ActiveTickets!=0;
        if(value is {ActiveTickets:>0}){
            var title=Label("Про пристрій уже повідомляли",true);title.FontSize=15;title.Foreground=Ink("info");
            summaryNotice.Children.Add(title);summaryNotice.Children.Add(Small($"Активні заявки: {value.ActiveTickets} · Автори: {value.UniqueAuthors}"));
        }else if(value==null)summaryNotice.Children.Add(Small(countsId==selected?"Зведення активних заявок недоступне.":"Отримання зведення заявок…"));
    }
    private void UpdateAccess(Printer p) {
        bool manage=client.Can("printers.manage");
        bool visible=p.AdministrativeState=="in_service" && client.IsFeatureVisible("printers.report-problem");
        bool report=visible && client.HasCapability("tasks","tasks.prefill");
        bool another=countsId==p.Id && counts?.ActiveTickets>0;
        bool unavailable=visible && !report && client.Can("tasks.view") && client.Can("tasks.create");
        var nextReport=$"{p.Id}:{report}:{another}:{unavailable}";
        if(reportKey!=nextReport){
            reportKey=nextReport;reportSlot.Children.Clear();
            if(report){
                var b=Action(another?"Повідомити про іншу проблему":"Повідомити про проблему","PrinterReport",async()=>{
                    var n=await client.InvokeAsync<Destination>("report-problem",new{id=p.Id});await client.NavigateAsync(n.ModuleId,n.Context);});
                b.Classes.Add("primary");reportSlot.Children.Add(b);
            } else if(unavailable)reportSlot.Children.Add(Small("Створення заявки тимчасово недоступне."));
        }
        var key=$"{p.Id}:{manage}";
        if(key==accessKey)return;
        accessKey=key;access.Children.Clear();historyRows.Children.Clear();historyBox.IsExpanded=false;
        historyRequest++;historyCursor=null;historyBox.IsVisible=manage;
        if(manage)access.Children.Add(StateEditor(p));else drafts.Remove(p.Id);
        access.IsVisible=manage;
    }
    private void RenderFacts(Printer sample) {
        var p=Current(sample);
        var key=JsonSerializer.Serialize(new {p.Id,p.Name,p.Location,p.Source,p.ObservedAt,p.Freshness,p.Reachability,p.Availability,p.AdministrativeState,p.Reason,p.ExpectedReturnAt});
        if(renderedFacts==key)return;
        renderedFacts=key;summary.Children.Clear();readings.Children.Clear();
        identity.Children.Clear();
        var name=Label(p.Name,true);name.FontSize=21;identity.Children.Add(name);
        identity.Children.Add(Small(string.Join(" · ",new[]{p.Location,p.Id}.Where(x=>x.Length>0))));
        identity.Children.Add(Small(p.Source=="simulator"?"Симулятор":"Collector · IPP"));
        var status=Label(p.Availability.Symbol+"  "+p.Availability.Label,true);
        status.Foreground=Ink(p.Availability.Tone);status.Margin=new Thickness(0,3);summary.Children.Add(status);
        void Facts(StackPanel box,params (string Label,string? Value)[] pairs){
            var grid=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),ColumnSpacing=14,RowSpacing=7};
            int n=0;foreach(var (title,value) in pairs){if(string.IsNullOrEmpty(value))continue;
                if(n%2==0)grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var stack=new StackPanel{Spacing=2};stack.Children.Add(Small(title));stack.Children.Add(Label(value));
                AutomationProperties.SetName(stack,title+" · "+value);Grid.SetRow(stack,n/2);Grid.SetColumn(stack,n%2);grid.Children.Add(stack);n++;}
            box.Children.Add(grid);
        }
        Facts(summary,("Експлуатаційний стан",states[p.AdministrativeState]),("Очікуване повернення",p.ExpectedReturnAt!=null?Date(p.ExpectedReturnAt):null),("Причина",p.Reason));
        readings.Children.Add(Label("Технічний стан",true));
        Facts(readings,("Свіжість",p.Freshness switch{"fresh"=>"Актуальні дані","stale"=>"Дані застаріли",_=>"Звітів ще немає"}),
            ("Мережева доступність",p.Reachability switch{"reachable"=>"Відповідає","unreachable"=>"Немає відповіді",_=>"Невідома"}),
            ("Останнє опитування",Date(p.ObservedAt)),("Остання успішна відповідь",Date(p.LastSuccessAt)));
        if(p.Measurements is not {} m)return;
        var heading=Label("Останні показники",true);heading.Margin=new Thickness(0,9,0,2);readings.Children.Add(heading);
        Facts(readings,("Модель",m.Model),("Стан пристрою",Technical.GetValueOrDefault(m.PrinterState??"")),
            ("Надруковані сторінки",m.PagesCompleted?.ToString()),("Відбитки",m.ImpressionsCompleted?.ToString()),("Ім’я пристрою",m.DeviceName),("Місце пристрою",m.Location));
        foreach(var r in m.Reasons??[])if(r!="none"){var w=Small(Warnings.GetValueOrDefault(r,r));
            w.Foreground=Ink(r.EndsWith("-error",StringComparison.Ordinal) || r is "media-empty" or "media-jam" or "toner-empty"?"bad":"warn");readings.Children.Add(w);}
        foreach(var supply in m.Supplies??[]){
            double? pc=supply.Level is >=0 and <=100&&supply.Unit=="percent"?supply.Level:
                supply.Level>=0&&supply.MaxCapacity>0&&supply.Level<=supply.MaxCapacity?100.0*supply.Level/supply.MaxCapacity:null;
            string value=pc!=null?$"{pc:0} %":supply.Level?.ToString()??"Рівень невідомий";
            var label=Label((supply.Description??supply.Type??"Матеріал")+" · "+value);label.Margin=new Thickness(0,8,0,1);readings.Children.Add(label);
            if(pc!=null)readings.Children.Add(new ProgressBar{Value=pc.Value,Height=7,Minimum=0,Maximum=100,Foreground=Ink(pc<15?"warn":"good")});
        }
    }
    private async Task Poll() {
        if(attached==null||!IsEffectivelyVisible||TopLevel.GetTopLevel(this) is Window{WindowState:WindowState.Minimized})return;
        if(snapshot!=null)RenderFacts(snapshot);if(polling)return;
        polling=true;var seq=generation;var token=attached.Token;
        try{
            var list=await client.InvokeAsync<Printer[]>("list",cancellationToken:token);
            if(seq!=generation||token.IsCancellationRequested)return;latest=list;Menu();SyncRegistration();pollMessage.IsVisible=false;
            var current=list.FirstOrDefault(p=>p.Id==selected);
            if(current!=null){snapshot=current;RenderFacts(current);UpdateAccess(current);await ReadCounts(current.Id,seq);}
            else if(list.FirstOrDefault() is {} added)await Show(added.Id);
        }catch(Exception)when(token.IsCancellationRequested){}catch(Exception){if(seq==generation)pollMessage.IsVisible=true;}finally{polling=false;}
    }
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var seq=++generation;
        var list=await client.InvokeAsync<Printer[]>("list",cancellationToken:cancellationToken);
        if(seq!=generation||attached is null)return;
        latest=list;SyncRegistration();Menu();pollMessage.IsVisible=false;
        var selectedRow=list.FirstOrDefault(p=>p.Id==selected)??list.FirstOrDefault();
        if(selectedRow!=null)await Show(selectedRow.Id);
        else {selected="";snapshot=null;details.Children.Clear();}
    }
    private Expander Registration()
    {
        var form = new StackPanel { Spacing=5 };
        var box = new Expander { Header="Зареєструвати принтер", Content=form };
        var id = Field(form,"Сталий ID"); var name = Field(form,"Назва"); var location = Field(form,"Розташування");
        var source = new ComboBox { ItemsSource = new Choice[]{new("ipp","Пристрій IPP"),new("simulator","Симулятор")}, SelectedIndex=0 };
        form.Children.Add(Small("Джерело")); source.HorizontalAlignment=HorizontalAlignment.Stretch; form.Children.Add(source);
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
        var options = states.Select(kv=>new Choice(kv.Key,kv.Value)).ToArray();
        var select = new ComboBox { ItemsSource=options, SelectedItem=options.First(x=>x.Key == p.AdministrativeState) };
        form.Children.Add(Small("Новий стан")); select.HorizontalAlignment=HorizontalAlignment.Stretch;form.Children.Add(select);
        drafts.TryGetValue(p.Id,out var draft);
        if(draft.State!=null)select.SelectedItem=options.First(x=>x.Key==draft.State);
        var reason = Field(form,"Причина / коментар",draft.State!=null?draft.Reason:p.Reason);
        AutomationProperties.SetAutomationId(reason,"PrinterReason");
        var expected = Field(form,"Очікуване повернення (рррр-мм-дд гг:хх, місцевий час)",p.ExpectedReturnAt?.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
        if(draft.State!=null)expected.Text=draft.Expected;
        expected.IsEnabled = (select.SelectedItem as Choice)?.Key!="in_service";
        void Remember()=>drafts[p.Id]=(((Choice)select.SelectedItem!).Key,reason.Text,expected.Text);
        reason.TextChanged+=(_,_)=>Remember();expected.TextChanged+=(_,_)=>Remember();select.SelectionChanged+=(_,_)=>Remember();
        select.SelectionChanged += (_,_)=>expected.IsEnabled = (select.SelectedItem as Choice)?.Key!="in_service";
        form.Children.Add(Action("Зберегти стан","PrinterSetState",async ()=>{
            DateTimeOffset? when = null;
            if(expected.IsEnabled && !string.IsNullOrWhiteSpace(expected.Text)){
                if(!DateTimeOffset.TryParseExact(expected.Text,["yyyy-MM-dd HH:mm","yyyy-MM-dd"],CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal,out var parsed)) throw new ArgumentException("Введіть дату й час у вказаному форматі.");
                when=parsed;
            }
            await client.InvokeAsync<JsonElement>("set-state",new {id=p.Id,state=((Choice)select.SelectedItem!).Key,reason=reason.Text,expectedReturnAt=when});
            drafts.Remove(p.Id);await RefreshAsync(CancellationToken.None);
            error.Text="Експлуатаційний стан збережено.";error.Foreground=Ink("good");error.IsVisible=true;
        }));
        var editor = new Expander { Header="Змінити експлуатаційний стан", Content=form };
        AutomationProperties.SetAutomationId(editor,"PrinterStateEditor");
        return editor;
    }
}
