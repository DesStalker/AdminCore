using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using AdminCore.PrinterCollector;

namespace AdminCore.PrinterSimulator;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => AppBuilder.Configure<SimulatorApp>().UsePlatformDetect()
        .WithInterFont().StartWithClassicDesktopLifetime(args);
}
public sealed class SimulatorApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant=ThemeVariant.Light;
        Styles.Add(new FluentTheme());
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime life) {
            var args=life.Args ?? [];
            string file=args is ["--config",var path] ? path : Path.Combine(AppContext.BaseDirectory,"fleet.oci.json");
            try { life.MainWindow=new SimulatorWindow(CollectorConfig.LoadAsync(file,true,default).GetAwaiter().GetResult()); }
            catch (Exception e) {
                life.MainWindow=new Window {Title="Симулятор принтерів",Width=560,Height=180,
                    Content=new TextBlock {Margin=new Thickness(24), TextWrapping=Avalonia.Media.TextWrapping.Wrap,
                        Text="Не вдалося відкрити конфігурацію. "+e.Message}};
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
