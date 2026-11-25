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
        try { if (File.Exists(Preference) && File.ReadAllText(Preference).Trim()=="dark") RequestedThemeVariant=ThemeVariant.Dark; }
        catch (IOException) { }
        Styles.Add(new FluentTheme());
    }
    private static string Preference => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AdminCore","Desktop","appearance.txt");
    internal static void SwitchTheme()
    {
        var app=Application.Current!;
        bool dark=app.ActualThemeVariant!=ThemeVariant.Dark;
        app.RequestedThemeVariant=dark?ThemeVariant.Dark:ThemeVariant.Light;
        try { Directory.CreateDirectory(Path.GetDirectoryName(Preference)!);File.WriteAllText(Preference,dark?"dark":"light"); }
        catch(IOException) { }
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
