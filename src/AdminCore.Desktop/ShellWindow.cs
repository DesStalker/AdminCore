using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using System.Text.Json;

namespace AdminCore.Desktop;

internal sealed class ShellWindow : Window
{
    private static readonly SolidColorBrush Ink = new(), Muted = new(), Line = new(), Canvas = new(), PanelBrush = new(), Soft = new();
    private static readonly IBrush Accent = Brush.Parse("#800020");
    private readonly DispatcherTimer timer = new() { Interval=TimeSpan.FromSeconds(15) };
    private EventHandler? heartbeat;
    private void ApplyPalette()
    {
        var dark=Application.Current?.ActualThemeVariant==ThemeVariant.Dark;
        Ink.Color=Color.Parse(dark?"#F5EDF1":"#282125");
        Muted.Color=Color.Parse(dark?"#C3B4BB":"#655960");
        Line.Color=Color.Parse(dark?"#483B42":"#E0D7DA");
        PanelBrush.Color=Color.Parse(dark?"#252125":"#FFFFFF");
        Canvas.Color=Color.Parse(dark?"#19171A":"#F6F4F3");
        Soft.Color=Color.Parse(dark?"#482936":"#F5E6EB");
    }
    private Button ThemeButton()
    {
        var button=ActionButton("Змінити тему","Theme");
        button.Click+=(_,_)=>{DesktopApp.SwitchTheme();ApplyPalette();};
        return button;
    }
    private readonly TextBox server = new() { Watermark = "https://", MinWidth = 300 };
    private readonly TextBox username = new() { Watermark = "Ім’я користувача" };
    private readonly TextBox password = new() { PasswordChar = '●' };
    private ServerSession? session;
    private int viewRevision;

    public ShellWindow(string? initialServer)
    {
        Title = "AdminCore";
        Width = 1180;
        Height = 790;
        MinWidth = 620;
        MinHeight = 540;
        ApplyPalette();
        Background = Canvas;
        Foreground = Ink;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        server.Text = initialServer;
        Identify(server, "Server");
        Identify(username, "Username");
        Identify(password, "Password");
        password.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && loginButton is { IsEnabled: true })
            {
                e.Handled = true;
                loginButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            }
        };
        Closed += (_, _) => { timer.Stop(); session?.Dispose(); };
        ShowLogin();
    }

    private Button? loginButton;

    private void ShowLogin(string? statusMessage = null)
    {
        timer.Stop();
        if(heartbeat is not null) { timer.Tick-=heartbeat;heartbeat=null; }
        // Detach the reusable fields from their previous panel on sign-out.
        foreach (var field in new[] { server, username, password })
            if (field.Parent is Panel parent) parent.Children.Remove(field);
        var error = StatusText("LoginStatus");
        error.Text = statusMessage;
        loginButton = ActionButton("Увійти", "Login", primary: true);
        loginButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        loginButton.HorizontalContentAlignment = HorizontalAlignment.Center;
        var form = new StackPanel { Spacing = 12 };
        form.Children.Add(Heading("AdminCore", 30));
        form.Children.Add(Label("Підключення до сервера", 18));
        form.Children.Add(Field("Адреса сервера", server));
        form.Children.Add(Field("Користувач", username));
        form.Children.Add(Field("Пароль", password));
        form.Children.Add(loginButton);
        form.Children.Add(ThemeButton());
        form.Children.Add(error);
        loginButton.Click += async (_, _) =>
        {
            if (!loginButton.IsEnabled) return;
            loginButton.IsEnabled = false;
            error.Text = "Підключення…";
            ServerSession? pending = null;
            try
            {
                if (string.IsNullOrWhiteSpace(username.Text) || string.IsNullOrEmpty(password.Text))
                    throw new ArgumentException("Введіть ім’я користувача та пароль.");
                pending = new ServerSession(server.Text ?? "");
                var user = await pending.LoginAsync(username.Text.Trim(), password.Text);
                var beat = await pending.HeartbeatAsync();
                session = pending;
                pending = null;
                password.Clear();
                ShowWorkspace(user, beat);
            }
            catch (Exception ex) { error.Text = ex.Message; }
            finally
            {
                pending?.Dispose();
                if (loginButton is not null) loginButton.IsEnabled = true;
            }
        };
        Content = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Width = 398, Padding = new Thickness(30), CornerRadius = new CornerRadius(12),
            BorderBrush = Line, BorderThickness = new Thickness(1), Background = PanelBrush, Child = form
        };
    }

    private void ShowWorkspace(SignedInUser user, Heartbeat initial)
    {
        loginButton = null;
        var connected = session!;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*") };
        var sidebar = new DockPanel { LastChildFill = true, Margin = new Thickness(16, 22) };
        var banner = new StackPanel { Spacing = 5, Margin = new Thickness(4, 0, 0, 20) };
        var brand=new StackPanel{Orientation=Orientation.Horizontal,Spacing=9};
        var tiles=new Grid{ColumnDefinitions=new ColumnDefinitions("*,*"),RowDefinitions=new RowDefinitions("*,*"),RowSpacing=2,ColumnSpacing=2};
        for(int i=0;i<4;i++){
            var tile=new Border{Background=i==3?Brushes.Transparent:Brushes.White,BorderBrush=Brushes.White,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(1)};
            Grid.SetRow(tile,i/2);Grid.SetColumn(tile,i%2);tiles.Children.Add(tile);
        }
        brand.Children.Add(new Border{Background=Accent,Width=29,Height=29,Padding=new Thickness(7),CornerRadius=new CornerRadius(7),Child=tiles});
        brand.Children.Add(Heading("AdminCore", 23));banner.Children.Add(brand);
        banner.Children.Add(Label(connected.Origin.Authority, 13));
        DockPanel.SetDock(banner, Dock.Top);
        sidebar.Children.Add(banner);

        var menu = new StackPanel { Spacing = 6 };
        var status = StatusText("CatalogStatus");
        var body = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch };
        Identify(body, "ModuleView");
        var title = Heading("Модулі", 26);
        var version = Label("", 13);
        var heading = new StackPanel { Spacing = 3 };
        heading.Children.Add(title);
        heading.Children.Add(version);
        var work = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"),
            RowSpacing = 14, Margin = new Thickness(26, 22) };
        work.Children.Add(heading);
        PutRow(work, status, 1);
        PutRow(work, body, 2);

        ModuleInfo[] entries=initial.Modules;
        UserProfile currentProfile=initial.Profile;
        string selected="";
        var navigation=new Dictionary<string,Button>();
        void Highlight(string id) {
            selected=id;
            foreach(var (key,link) in navigation) {
                link.Background=key==id?Accent:Brushes.Transparent;
                link.Foreground=key==id?Brushes.White:Ink;
                link.HorizontalContentAlignment=HorizontalAlignment.Left;
            }
        }
        async Task OpenModule(string id,JsonElement? data)
        {
            var entry=entries.FirstOrDefault(x=>x.Id==id && x.Enabled && x.Available);
            if(entry is null)throw new InvalidOperationException("Цільовий модуль недоступний.");
            var revision=++viewRevision;
            Highlight(id);title.Text=entry.Name;version.Text=$"Версія {entry.Version}";status.Text="Відкриття…";body.Content=null;
            try{
                var view=await DesktopComponent.OpenAsync(connected,entry,data);
                if(revision!=viewRevision)return;
                body.Content=view;status.Text="";
            }catch(Exception ex){if(revision==viewRevision)status.Text=ex.GetBaseException().Message;}
        }
        connected.Navigate=(id,data)=>OpenModule(id,data);
        void ShowCatalog()
        {
            viewRevision++;
            menu.Children.Clear();
            foreach(var key in navigation.Keys.Where(k=>!k.StartsWith('@')).ToArray()) navigation.Remove(key);
            title.Text = "Модулі";
            version.Text = "";
            status.Text = "";
            var available = entries.Where(x => x.Enabled && x.Available).ToArray();
            body.Content = Label(available.Length == 0
                ? "Для цього облікового запису ще немає доступних модулів."
                : "Оберіть модуль у меню.", 16);
            foreach (var entry in available)
            {
                var link = ActionButton(entry.Name, "Module-" + entry.Id);
                navigation[entry.Id]=link;
                link.HorizontalAlignment = HorizontalAlignment.Stretch;
                link.Click += async (_, _) => await OpenModule(entry.Id,null);
                menu.Children.Add(link);
            }
            Highlight("");
        }
        void OpenProfile() {
            ++viewRevision;Highlight("@profile");title.Text="Профіль і налаштування";version.Text="";status.Text="";
            var p=currentProfile;
            var panel=new StackPanel {Spacing=13,Margin=new Thickness(20)};
            foreach(var pair in new[]{("Логін",p.Username),("Ім’я",p.DisplayName),("Робоче місце",p.Workplace),("Контакти",p.Contact),
                ("Примітки",p.Notes),("Тип облікового запису",p.IsAdmin?"Адміністратор":"Користувач")})
                panel.Children.Add(Field(pair.Item1,Label(string.IsNullOrWhiteSpace(pair.Item2)?"—":pair.Item2,16)));
            panel.Children.Add(ThemeButton());
            body.Content=new ScrollViewer{Content=panel,Background=PanelBrush};
        }
        var admin=ActionButton("Адміністрування","Admin");
        navigation["@admin"]=admin;
        admin.IsVisible=currentProfile.IsAdmin;
        admin.Click+=async (_,_)=>{
            int revision=++viewRevision;Highlight("@admin");title.Text="Адміністрування";version.Text="";status.Text="";body.Content=null;
            try{var control=await AdminPanel.OpenAsync(connected,this);if(revision==viewRevision)body.Content=control;}
            catch(Exception ex){if(revision==viewRevision)status.Text=ex.GetBaseException().Message;}
        };
        bool polling=false;
        async Task Sync(bool manual) {
            if(polling || !ReferenceEquals(connected,session))return;
            polling=true;
            try {
                var beat=await connected.HeartbeatAsync();
                if(!ReferenceEquals(connected,session))return;
                bool changed=!entries.Select(x=>(x.Id,x.Version,x.DesktopSha256)).SequenceEqual(beat.Modules.Select(x=>(x.Id,x.Version,x.DesktopSha256)))
                    || currentProfile.Revision!=beat.Profile.Revision;
                currentProfile=beat.Profile; entries=beat.Modules; admin.IsVisible=currentProfile.IsAdmin;
                if(!changed && !manual)return;
                var previous=selected;selected="";ShowCatalog();
                if(previous=="@profile") OpenProfile();
                else if(entries.Any(x=>x.Id==previous)) await OpenModule(previous,null);
            }catch(HttpRequestException ex) when(ex.StatusCode==System.Net.HttpStatusCode.Unauthorized) {
                connected.Dispose();session=null;ShowLogin("Сеанс завершився. Увійдіть знову.");
            }catch(Exception ex){status.Text=ex.Message;}
            finally{polling=false;}
        }

        var refresh = ActionButton("Оновити меню", "RefreshModules");
        refresh.Click += async (_, _) =>
        {
            refresh.IsEnabled = false;
            try
            {
                await Sync(true);
            }
            catch (Exception ex)
            {
                viewRevision++;
                menu.Children.Clear();
                body.Content = null;
                status.Text = ex.Message;
            }
            finally { refresh.IsEnabled = true; }
        };
        var logout = ActionButton("Вийти", "Logout");
        logout.Click += async (_, _) =>
        {
            viewRevision++;
            grid.IsEnabled = false;
            string? warning = null;
            try { await connected.LogoutAsync(); }
            catch (Exception) { warning = "Вихід виконано на цьому пристрої. Сервер не підтвердив завершення сеансу."; }
            finally
            {
                connected.Dispose();
                session = null;
                ShowLogin(warning);
            }
        };
        var account = new StackPanel { Spacing = 6, Margin = new Thickness(0, 16, 0, 0) };
        var profile=ActionButton("Профіль і налаштування","Profile");
        navigation["@profile"]=profile;
        profile.Click+=(_,_)=>OpenProfile();
        account.Children.Add(admin);
        account.Children.Add(profile);
        account.Children.Add(refresh);
        account.Children.Add(Label(user.Username, 14));
        account.Children.Add(logout);
        DockPanel.SetDock(account, Dock.Bottom);
        sidebar.Children.Add(account);
        sidebar.Children.Add(new ScrollViewer { Content = menu });
        var sideBorder = new Border { Child = sidebar, Background = PanelBrush,
            BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Line };
        grid.Children.Add(sideBorder);
        Grid.SetColumn(work, 1);
        grid.Children.Add(work);
        ShowCatalog();
        heartbeat=async (_,_)=>await Sync(false);timer.Tick+=heartbeat;timer.Start();
        Content = grid;
    }

    private static void PutRow(Grid grid, Control control, int row)
    {
        Grid.SetRow(control, row);
        grid.Children.Add(control);
    }

    private static StackPanel Field(string name, Control field)
    {
        var panel = new StackPanel { Spacing = 5 };
        panel.Children.Add(Label(name, 13));
        panel.Children.Add(field);
        AutomationProperties.SetName(field, name);
        return panel;
    }

    private static TextBlock Heading(string text, int size) =>
        new() { Text = text, FontSize = size, FontWeight = FontWeight.SemiBold, Foreground = Ink };

    private static TextBlock Label(string text, int size) =>
        new() { Text = text, FontSize = size, Foreground = Muted, TextWrapping = TextWrapping.Wrap };

    private static TextBlock StatusText(string id)
    {
        var text = Label("", 14);
        text.Foreground = Muted;
        Identify(text, id);
        return text;
    }

    private static Button ActionButton(string title, string id, bool primary = false)
    {
        var button = new Button { Content = title, Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(7), Background = primary ? Accent : Soft,
            Foreground = primary ? Brushes.White : Ink };
        Identify(button, id);
        return button;
    }

    private static void Identify(Control control, string id) => AutomationProperties.SetAutomationId(control, id);
}
