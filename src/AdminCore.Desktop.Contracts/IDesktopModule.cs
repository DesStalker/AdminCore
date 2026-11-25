using Avalonia.Controls;
using System.Text.Json;

namespace AdminCore.Desktop.Contracts;

/// <summary>Version 1 entry point for a single-assembly, trusted Avalonia module.</summary>
public interface IDesktopModule
{
    Control CreateView(IModuleClient client);
}

public interface IModuleClient
{
    JsonElement? Context => null;
    bool Can(string permission) => false;
    bool HasCapability(string moduleId, string capability) => false;
    Task NavigateAsync(string moduleId, JsonElement context) => throw new NotSupportedException("Потрібен клієнт API v2.");
    Task<T> InvokeAsync<T>(string operation, object? arguments = null,
        CancellationToken cancellationToken = default);
}
