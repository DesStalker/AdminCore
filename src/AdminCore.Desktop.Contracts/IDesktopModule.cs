using Avalonia.Controls;

namespace AdminCore.Desktop.Contracts;

/// <summary>Version 1 entry point for a single-assembly, trusted Avalonia module.</summary>
public interface IDesktopModule
{
    Control CreateView(IModuleClient client);
}

public interface IModuleClient
{
    Task<T> InvokeAsync<T>(string operation, object? arguments = null,
        CancellationToken cancellationToken = default);
}
