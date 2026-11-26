using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AdminCore.Desktop.Contracts;
using Avalonia.Controls;

namespace ReferenceFixture.Desktop;

public sealed class RoomView : IDesktopModule
{
    public Control CreateView(IModuleClient client) => new DirectoryPanel(client);
}

internal sealed class DirectoryPanel : StackPanel, IRefreshableModuleView
{
    private readonly IModuleClient client;
    private readonly Button show = new() { Content = "Показати приміщення" };
    private readonly TextBlock entries = new();

    public DirectoryPanel(IModuleClient client)
    {
        this.client = client;
        Spacing = 10;
        Children.Add(new TextBlock { Text = "Довідник приміщень" });
        Children.Add(show);
        Children.Add(entries);
        show.Click += async (_, _) =>
        {
            try
            {
                var items = await client.InvokeAsync<JsonElement[]>("list");
                entries.Text = string.Join(Environment.NewLine, Array.ConvertAll(items, i => i.GetProperty("displayName").GetString()));
            }
            catch (Exception) { entries.Text = "Не вдалося завантажити приміщення."; }
        };
        ApplyVisibility();
    }

    private void ApplyVisibility()
    {
        show.IsVisible = client.IsFeatureVisible("reference-fixture.room-list");
        entries.IsVisible = show.IsVisible;
    }

    public Task RefreshAsync(CancellationToken cancellationToken)
    {
        ApplyVisibility();
        return Task.CompletedTask;
    }
}
