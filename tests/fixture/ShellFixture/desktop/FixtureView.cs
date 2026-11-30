using AdminCore.Desktop.Contracts;
using Avalonia.Automation;
using Avalonia.Controls;

namespace ShellFixture.Desktop;

public sealed class FixtureView : IDesktopModule
{
    private sealed record Status(string Label);
    public Control CreateView(IModuleClient client)
    {
        if (client.Context is { } c && c.GetProperty("surface").GetString() == "trigger")
            return new TextBlock { Text = "QA" };
        var text = new TextBlock { Text = "Перевірка…" };
        AutomationProperties.SetAutomationId(text, "ShellFixtureStatus");
        _ = Load();
        return text;
        async Task Load()
        {
            try { text.Text = (await client.InvokeAsync<Status>("status")).Label; }
            catch (OperationCanceledException) { }
            catch (Exception error) { text.Text = error.Message; }
        }
    }
}
