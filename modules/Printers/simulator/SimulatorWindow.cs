using System.Globalization;
using AdminCore.PrinterCollector;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace AdminCore.PrinterSimulator;

internal sealed class SimulatorWindow : Window
{
    private readonly CollectorConfig config;
    private readonly SimulatedDevice[] fleet;
    private readonly Dictionary<string,string> deliveries=[];
    private readonly StackPanel body=new(){Spacing=14,Margin=new Thickness(28,22)};
    private readonly TextBlock status=Text("",14);
    private readonly StackPanel content=new(){Spacing=12};
    private readonly DispatcherTimer timer=new();
    private readonly CancellationTokenSource stopping=new();
    private readonly SemaphoreSlim sender=new(1);
    private PlatformClient? service;
    private SimulatedDevice selected;
    private TextBox pages=null!, toner=null!;
    private TextBlock last=null!;
    private Button run=null!;
    private bool closing;
    private sealed record Option(string Key,string Title){public override string ToString()=>Title;}

    public SimulatorWindow(CollectorConfig config)
    {
        this.config=config;
        fleet=config.Devices.Select(d=>new SimulatedDevice(d)).ToArray();
        selected=fleet[0];
        Title="AdminCore · Симулятор принтерів";
        Width=890; Height=720; MinWidth=660; MinHeight=510;
        Background=Brush.Parse("#F6F5F2"); WindowStartupLocation=WindowStartupLocation.CenterScreen;
        body.Children.Add(Text("Симулятор принтерів",26,true));
        body.Children.Add(Text(config.Server.GetLeftPart(UriPartial.Authority)+"   ·   "+fleet.Length+" пристрої",14));
        AutomationProperties.SetAutomationId(status,"SimStatus");
        body.Children.Add(status);
        body.Children.Add(content);
        Content=new ScrollViewer {Content=body};
        timer.Interval=TimeSpan.FromSeconds(config.IntervalSeconds);
        timer.Tick+=async (_,_)=>await Cycle(fleet);
        Opened+=async (_,_)=>await LoginScreen();
        Closing+=async (_,e)=>{
            if(closing)return;
            closing=true; e.Cancel=true; timer.Stop(); stopping.Cancel();
            await sender.WaitAsync();
            try {
                if(service!=null) {
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    try { await service.Logout(timeout.Token); } catch(HttpRequestException){} catch(OperationCanceledException){}
                    service.Dispose();
                }
            } finally {sender.Release();Close();}
        };
    }
    private static TextBlock Text(string s,int size=14,bool bold=false)=>new(){
        Text=s,FontSize=size,FontWeight=bold?FontWeight.SemiBold:FontWeight.Normal,
        TextWrapping=TextWrapping.Wrap,Foreground=Brush.Parse(bold?"#25232A":"#625D61")};
    private static StackPanel Row()=>new(){Orientation=Orientation.Horizontal,Spacing=8};
    private static Border Card(Control child)=>new(){Child=child,Background=Brushes.White,BorderBrush=Brush.Parse("#D9D2D5"),
        BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(16)};
    private static void Label(StackPanel box,string title,Control c){
        box.Children.Add(Text(title,13,true));box.Children.Add(c);AutomationProperties.SetName(c,title);
    }
    private static T Ident<T>(T control,string id) where T:Control {AutomationProperties.SetAutomationId(control,id);return control;}
    private Button Button(string title,string id,Func<Task> action,bool primary=false)
    {
        var b=Ident(new Button{Content=title,Padding=new Thickness(12,7)},id);
        if(primary){b.Background=Brush.Parse("#852441");b.Foreground=Brushes.White;}
        b.Click+=async (_,_)=>{b.IsEnabled=false;try{await action();}
            catch(Exception e) when(!closing){status.Text=e.Message;}finally{b.IsEnabled=true;}};
        return b;
    }
    private async Task LoginScreen()
    {
        var user=Environment.GetEnvironmentVariable("ADMINCORE_COLLECTOR_USER");
        var pwd=Environment.GetEnvironmentVariable("ADMINCORE_COLLECTOR_PASSWORD");
        Environment.SetEnvironmentVariable("ADMINCORE_COLLECTOR_PASSWORD",null);
        content.Children.Clear(); var form=new StackPanel{Spacing=8};
        form.Children.Add(Text("Службовий вхід",19,true));
        var login=Ident(new TextBox{Text=user??"printer-collector"},"SimLogin");
        var password=Ident(new TextBox{PasswordChar='●'},"SimPassword");
        Label(form,"Користувач Collector",login);Label(form,"Пароль",password);
        async Task Connect(string secret) {
            var candidate=new PlatformClient(config.Server,login.Text??"",secret);
            try {await candidate.Login(stopping.Token);}
            catch {candidate.Dispose();throw;}
            service=candidate;password.Clear();Workspace();timer.Start();await Cycle(fleet);
        }
        form.Children.Add(Button("Підключити пристрої","SimConnect",()=>Connect(password.Text??""),true));
        content.Children.Add(Card(form));status.Text="Очікується службовий вхід";
        if(!string.IsNullOrEmpty(user)&&!string.IsNullOrEmpty(pwd)){
            try {await Connect(pwd);}catch(Exception e){status.Text=e.Message;}
        }
    }
    private void Workspace()
    {
        content.Children.Clear();
        var toolbar=Row();
        run=Button("Призупинити всі звіти","SimToggle",async()=>{
            if(timer.IsEnabled){timer.Stop();run.Content="Відновити всі звіти";status.Text="Цикл зупинено";}
            else {timer.Start();run.Content="Призупинити всі звіти";await Cycle(fleet);}
        });
        toolbar.Children.Add(run);toolbar.Children.Add(Button("Надіслати всі зараз","SimSendAll",()=>Cycle(fleet)));
        content.Children.Add(toolbar);
        var split=new Grid{ColumnDefinitions=new ColumnDefinitions("230,*"),ColumnSpacing=12};
        var nav=new StackPanel{Spacing=8};nav.Children.Add(Text("Пристрої",18,true));
        var list=Ident(new ListBox{ItemsSource=fleet,SelectedItem=selected,MinHeight=160},"SimDevices");
        nav.Children.Add(list);split.Children.Add(Card(nav));
        var pane=new StackPanel{Spacing=10};Grid.SetColumn(pane,1);split.Children.Add(pane);
        void Pick(){
            selected=(SimulatedDevice?)list.SelectedItem??fleet[0];
            pane.Children.Clear();var editing=new StackPanel{Spacing=8};
            editing.Children.Add(Text(selected.Name,20,true));
            editing.Children.Add(Text(selected.Device.Id+" · "+selected.Device.Location,13));
            editing.Children.Add(Text("Технічний сценарій",13,true));
            var options=new WrapPanel();
            var chosen=selected.Scenario;
            foreach(var option in SimulatedDevice.Scenarios) {
                var button=Ident(new RadioButton {
                    Content=option.Value,GroupName="printer-scenario",IsChecked=chosen==option.Key,
                    Margin=new Thickness(0,0,12,3),MinWidth=165
                },"SimScenario-"+option.Key);
                button.IsCheckedChanged+=(_,_)=>{
                    if(button.IsChecked!=true)return;
                    chosen=option.Key;
                    if(chosen=="low_toner"&&int.TryParse(toner.Text,out var value)&&value>14)toner.Text="9";
                };
                options.Children.Add(button);
            }
            editing.Children.Add(options);
            var numbers=Row();var a=new StackPanel{Spacing=3};var b=new StackPanel{Spacing=3};
            pages=Ident(new TextBox{Text=selected.Pages.ToString(CultureInfo.InvariantCulture),MaxLength=10,Width=150},"SimPages");
            toner=Ident(new TextBox{Text=selected.Toner.ToString(CultureInfo.InvariantCulture),MaxLength=3,Width=115},"SimToner");
            Label(a,"Сторінки",pages);Label(b,"Тонер, %",toner);numbers.Children.Add(a);numbers.Children.Add(b);editing.Children.Add(numbers);
            editing.Children.Add(Button("Застосувати сценарій","SimApply",async()=>{
                if(!int.TryParse(pages.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var total) ||
                    !int.TryParse(toner.Text,NumberStyles.None,CultureInfo.InvariantCulture,out var level) || level>100)
                    throw new ArgumentException("Введіть цілу кількість сторінок та рівень тонера від 0 до 100.");
                selected.Configure(chosen,total,level);
                await Cycle([selected],true);
            },true));
            last=Text(deliveries.GetValueOrDefault(selected.Device.Id)??"Звіт ще не надсилався.");
            AutomationProperties.SetAutomationId(last,"SimLast");
            editing.Children.Add(last);pane.Children.Add(Card(editing));pane.Children.Add(Operations(selected));
        }
        list.SelectionChanged+=(_,_)=>Pick();Pick();content.Children.Add(split);
    }
    private Expander Operations(SimulatedDevice device)
    {
        var form=new StackPanel{Spacing=6};
        var options=new[]{new Option("in_service","В експлуатації"),new Option("planned_downtime","Плановий простій"),
            new Option("unplanned_downtime","Позаплановий простій"),new Option("in_repair","У ремонті")};
        var state=new ComboBox{ItemsSource=options,SelectedIndex=0};
        var reason=new TextBox{MaxLength=500};var until=new TextBox{Watermark="рррр-мм-дд гг:хх"};
        var user=new TextBox{Watermark="оператор"};var pass=new TextBox{PasswordChar='●'};
        Label(form,"Експлуатаційний стан",state);Label(form,"Причина",reason);Label(form,"Очікуване повернення",until);
        Label(form,"Користувач з дозволом керування",user);Label(form,"Пароль адміністратора",pass);
        form.Children.Add(Button("Зберегти стан на сервері","SimManage",async()=>{
            var key=((Option)state.SelectedItem!).Key;
            DateTimeOffset? time=null;
            if(key!="in_service"&&!string.IsNullOrWhiteSpace(until.Text)){
                if(!DateTimeOffset.TryParseExact(until.Text,["yyyy-MM-dd HH:mm","yyyy-MM-dd"],CultureInfo.InvariantCulture,DateTimeStyles.AssumeLocal,out var value))
                    throw new ArgumentException("Введіть дату у форматі рррр-мм-дд або рррр-мм-дд гг:хх.");
                time=value;
            }
            using var admin=new PlatformClient(config.Server,user.Text??"",pass.Text??"",management:true);
            pass.Clear();
            try {await admin.SetState(device.Device.Id,key,reason.Text??"",time,stopping.Token);status.Text="Експлуатаційний стан збережено";}
            finally {using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(3));await admin.Logout(limit.Token);}
        }));
        return new Expander{Header="Експлуатаційний стан · окремий вхід",Content=form};
    }
    private async Task Cycle(IEnumerable<SimulatedDevice> devices,bool wait=false)
    {
        if(service==null||closing)return;
        if(!await sender.WaitAsync(wait?-1:0))return;
        int sent=0, quiet=0, failed=0;
        try {
            foreach(var d in devices){
                var report=d.Sample();
                if(report==null){quiet++;deliveries[d.Device.Id]="Збір призупинено · звіт не надіслано";}
                else {
                    try {await service.Upload(report,stopping.Token);sent++;deliveries[d.Device.Id]=$"Надіслано о {DateTime.Now:HH:mm:ss} · {SimulatedDevice.Scenarios[d.Scenario]}";}
                    catch(Exception e) when(!closing){failed++;deliveries[d.Device.Id]=e.Message;}
                }
                if(selected==d && !closing)last.Text=deliveries[d.Device.Id];
            }
            status.Text=$"Надіслано {sent}   ·   Призупинено {quiet}   ·   Помилки {failed}   ·   {DateTime.Now:HH:mm:ss}";
        } catch(OperationCanceledException) when(closing) { }
        finally {sender.Release();}
    }
}
