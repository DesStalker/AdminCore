using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace AdminCore.Desktop;

internal sealed class ShellWindow : Window
{
    private static readonly IBrush Ink = Brush.Parse("#182D37");
    private static readonly IBrush Muted = Brush.Parse("#536B75");
    private static readonly IBrush Accent = Brush.Parse("#096B67");
    private static readonly IBrush Line = Brush.Parse("#D4E1DF");
    private readonly TextBox server = new() { Watermark = "https://", MinWidth = 300 };
    private readonly TextBox username = new() { Watermark = "Ім’я користувача" };
    private readonly TextBox password = new() { PasswordChar = '●' };
    private ServerSession? session;
    private int viewRevision;

    public ShellWindow(string? initialServer)
    {
        Title = "AdminCore";
        Width = 1000;
        Height = 690;
        MinWidth = 620;
        MinHeight = 540;
        Background = Brush.Parse("#F1F6F5");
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
        Closed += (_, _) => session?.Dispose();
        ShowLogin();
    }

    private Button? loginButton;

    private void ShowLogin(string? statusMessage = null)
    {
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
                var modules = await pending.GetModulesAsync();
                session = pending;
                pending = null;
                password.Clear();
                ShowWorkspace(user, modules);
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
            BorderBrush = Line, BorderThickness = new Thickness(1), Background = Brushes.White, Child = form
        };
    }

    private void ShowWorkspace(SignedInUser user, ModuleInfo[] modules)
    {
        loginButton = null;
        var connected = session!;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*") };
        var sidebar = new DockPanel { LastChildFill = true, Margin = new Thickness(16, 22) };
        var banner = new StackPanel { Spacing = 5, Margin = new Thickness(4, 0, 0, 20) };
        banner.Children.Add(Heading("AdminCore", 25));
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

        void ShowCatalog(ModuleInfo[] entries)
        {
            viewRevision++;
            menu.Children.Clear();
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
                link.HorizontalAlignment = HorizontalAlignment.Stretch;
                link.Click += async (_, _) =>
                {
                    int revision = ++viewRevision;
                    title.Text = entry.Name;
                    version.Text = $"Версія {entry.Version}";
                    status.Text = "Відкриття…";
                    body.Content = null;
                    try
                    {
                        var view = await DesktopComponent.OpenAsync(connected, entry);
                        if (revision != viewRevision) return;
                        body.Content = view;
                        status.Text = "";
                    }
                    catch (Exception ex)
                    {
                        if (revision == viewRevision) status.Text = ex.GetBaseException().Message;
                    }
                };
                menu.Children.Add(link);
            }
        }

        var refresh = ActionButton("Оновити меню", "RefreshModules");
        refresh.Click += async (_, _) =>
        {
            refresh.IsEnabled = false;
            try
            {
                var entries = await connected.GetModulesAsync();
                if (ReferenceEquals(connected, session)) ShowCatalog(entries);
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
        account.Children.Add(refresh);
        account.Children.Add(Label(user.Username, 14));
        account.Children.Add(logout);
        DockPanel.SetDock(account, Dock.Bottom);
        sidebar.Children.Add(account);
        sidebar.Children.Add(new ScrollViewer { Content = menu });
        var sideBorder = new Border { Child = sidebar, Background = Brushes.White,
            BorderThickness = new Thickness(0, 0, 1, 0), BorderBrush = Line };
        grid.Children.Add(sideBorder);
        Grid.SetColumn(work, 1);
        grid.Children.Add(work);
        ShowCatalog(modules);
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
        text.Foreground = Brush.Parse("#873918");
        Identify(text, id);
        return text;
    }

    private static Button ActionButton(string title, string id, bool primary = false)
    {
        var button = new Button { Content = title, Padding = new Thickness(12, 8),
            CornerRadius = new CornerRadius(5), Background = primary ? Accent : Brush.Parse("#EAF3F1"),
            Foreground = primary ? Brushes.White : Ink };
        Identify(button, id);
        return button;
    }

    private static void Identify(Control control, string id) => AutomationProperties.SetAutomationId(control, id);
}
