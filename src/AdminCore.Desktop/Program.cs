using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace AdminCore.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) =>
        AppBuilder.Configure<DesktopApp>().UsePlatformDetect().WithInterFont()
            .StartWithClassicDesktopLifetime(args);
}

public sealed class DesktopApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Light;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            string[] args = desktop.Args ?? [];
            int index = Array.IndexOf(args, "--server");
            string? url = index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
            desktop.MainWindow = new ShellWindow(url);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
