using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using static AdminCore.Desktop.Atelier;

namespace AdminCore.Desktop;

internal sealed class ShellWindow : Window
{
    private readonly TextBox server = Input("Server", max: 2048);
    private readonly TextBox username = Input("Username", max: 64);
    private readonly TextBox password = Input("Password", max: 256);
    private readonly DesktopApp app;

    private bool closed;

    public ShellWindow(DesktopApp app, string? initialServer, string? message)
    {
        this.app = app;
        Title = "AdminCore";
        using var icon = AssetLoader.Open(new Uri("avares://AdminCore.Desktop/Assets/AdminCore.ico"));
        Icon = new WindowIcon(icon);
        CanResize = false;
        CanMaximize = false;
        SystemDecorations = SystemDecorations.None;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var screen = Screens.Primary;
        Width = Math.Min(820, (screen?.WorkingArea.Width ?? 1000) / (screen?.Scaling ?? 1));
        Height = Math.Min(500, (screen?.WorkingArea.Height ?? 720) / (screen?.Scaling ?? 1));
        var last = ClientPreferences.Read<LoginIdentity>("login");
        server.Text = initialServer ?? last?.Server;
        username.Text = last?.Username;
        server.Watermark = "https://";
        password.PasswordChar = '●';
        Closed += (_, _) => closed = true;
        ShowLogin(message);
    }
    internal static Button ThemeButton()
    {
        var b = Button("Змінити тему", "Theme", "theme", "flat", iconOnly: true);
        b.Click += (_, _) => DesktopApp.SwitchTheme();
        return b;
    }

    private void ShowLogin(string? message = null)
    {
        var layout = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        var art = new Grid { ClipToBounds = true, Background = Brush.Parse("#572139") };
        art.Children.Add(new LoginArtwork());
        var brand = Row(12, Mark(42), Text("AdminCore", 26, weight: FontWeight.SemiBold));
        brand.Children.OfType<TextBlock>().Single().Foreground = Brushes.White;
        brand.HorizontalAlignment = HorizontalAlignment.Left;
        brand.VerticalAlignment = VerticalAlignment.Top;
        brand.Margin = new Thickness(42, 37);
        art.Children.Add(brand);
        void Drag(object? sender, PointerPressedEventArgs e)
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
        }
        art.PointerPressed += Drag;
        Cell(layout, art, 0);
        var formArea = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var caption = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Height = 44, Background = Brushes.Transparent };
        var dragHandle = Id(new Border { Background = Brushes.Transparent }, "LoginDrag");
        dragHandle.PointerPressed += Drag;
        caption.Children.Add(dragHandle);
        var minimize = Button("Згорнути", "LoginMinimize", "minimize", "flat", true);
        minimize.Click += (_, _) => WindowState = WindowState.Minimized;
        var close = Button("Закрити", "LoginClose", "close", "flat", true);
        close.Click += (_, _) => Close();
        Cell(caption, Row(2, ThemeButton(), minimize, close), 1);
        formArea.Children.Add(caption);
        var feedback = Feedback("LoginStatus");
        Report(feedback, message ?? "", message is not null);
        var compactBrand = Row(10, Mark(30), Text("AdminCore", 20, weight: FontWeight.SemiBold));
        var submit = Button("Увійти", "Login", "arrow", "primary");
        submit.HorizontalAlignment = HorizontalAlignment.Stretch;
        submit.HorizontalContentAlignment = HorizontalAlignment.Center;
        submit.Height = 42;
        submit.IsDefault = true;
        var form = Stack(12, compactBrand, Text("Вхід до системи", 30, weight: FontWeight.SemiBold),
            Field("Адреса сервера", server), Field("Логін", username), Field("Пароль", password), feedback, submit);
        form.MaxWidth = 366;
        form.Margin = new Thickness(26, 6, 26, 24);
        form.VerticalAlignment = VerticalAlignment.Center;
        var scroll = new ScrollViewer { Content = form, VerticalContentAlignment = VerticalAlignment.Center };
        Cell(formArea, scroll, 0, 1);
        Cell(layout, formArea, 1);
        void Fit(double w)
        {
            bool large = w >= 670;
            art.IsVisible = large;
            compactBrand.IsVisible = !large;
            layout.ColumnDefinitions[0].Width = large ? new GridLength(.72, GridUnitType.Star) : new GridLength(0);
        }
        layout.SizeChanged += (_, e) => Fit(e.NewSize.Width);
        Fit(Bounds.Width > 0 ? Bounds.Width : Width);
        submit.Click += async (_, _) =>
        {
            if (!submit.IsEnabled)
                return;
            if (string.IsNullOrWhiteSpace(username.Text) || string.IsNullOrEmpty(password.Text))
            {
                Report(feedback, "Введіть логін і пароль.", true);
                return;
            }
            submit.IsEnabled = false;
            Report(feedback, "Підключення до сервера…");
            ServerSession? pending = null;
            try
            {
                pending = new ServerSession(server.Text ?? "");
                await pending.LoginAsync(username.Text.Trim(), password.Text);
                var beat = await pending.HeartbeatAsync();
                if (closed)
                    return;
                password.Clear();
                ClientPreferences.Write("login", new LoginIdentity(pending.Origin.GetLeftPart(UriPartial.Authority), username.Text.Trim()));
                app.OpenWorkspace(pending, beat);
                pending = null;
            }
            catch (Exception ex) { Report(feedback, Friendly(ex), true); }
            finally { pending?.Dispose(); submit.IsEnabled = true; }
        };
        Content = layout;
    }

    internal static string Friendly(Exception error) => error switch
    {
        HttpRequestException { StatusCode: null } => "Не вдалося з’єднатися із сервером. Перевірте адресу та підключення.",
        OperationCanceledException => "Сервер не відповів вчасно. Повторіть спробу.",
        _ => error.Message
    };
}

internal sealed class LoginArtwork : Control
{
    public override void Render(DrawingContext dc)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 1 || h < 1)
            return;
        // Three offset plates reflect the platform mark. The drawing scales with the brand panel.
        using var clip = dc.PushClip(new Rect(Bounds.Size));
        var scale = Math.Min(w / 510, h / 640);
        using var transform = dc.PushTransform(Matrix.CreateScale(scale, scale) *
            Matrix.CreateTranslation(w * .51, h * .47));
        for (int i = -7; i <= 7; i++)
        {
            var pen = new Pen(Brush.Parse("#296B4B60"), 1);
            dc.DrawLine(pen, new Point(i * 42 - 310, -200), new Point(i * 42 + 310, 110));
            dc.DrawLine(pen, new Point(i * 42 - 310, 110), new Point(i * 42 + 310, -200));
        }
        string[] colors = ["#72334C", "#8B405E", "#A75B74"];
        for (int layer = 0; layer < 3; layer++)
        {
            using var offset = dc.PushTransform(Matrix.CreateTranslation(0, 36 - layer * 39));
            var geometry = Geometry.Parse("M-144,0 L0,-72 L144,0 L0,72 Z");
            dc.DrawGeometry(Brush.Parse(colors[layer]), new Pen(Brush.Parse("#E3A7BA"), 1.4), geometry);
            dc.DrawLine(new Pen(Brush.Parse("#A7E7B6CB"), 1), new Point(-72, -36), new Point(72, 36));
            dc.DrawLine(new Pen(Brush.Parse("#A7E7B6CB"), 1), new Point(72, -36), new Point(-72, 36));
        }
        dc.DrawEllipse(Brushes.White, null, new Point(0, -114), 3.5, 3.5);
    }
}
