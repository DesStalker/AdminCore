using Avalonia.Controls;
using System.Text.Json;

namespace AdminCore.Desktop.Contracts;

/// <summary>Version 1 entry point for a single-assembly, trusted Avalonia module.</summary>
public interface IDesktopModule
{
    Control CreateView(IModuleClient client);
}

/// <summary>Optional on the visual returned by CreateView. Reload the current screen in place.</summary>
public interface IRefreshableModuleView
{
    Task RefreshAsync(CancellationToken cancellationToken);
}

/// <summary>Implemented by a module view whose local edits would be lost if the host closed it.</summary>
public interface IModuleDraftState
{
    bool HasUnsavedDraft { get; }
}

public interface IModuleClient
{
    JsonElement? Context => null;
    /// <summary>Cancelled when the host removes the surface, revokes its grants or ends the session.</summary>
    CancellationToken Lifetime => CancellationToken.None;
    /// <summary>Opens a declared extension of the calling module.</summary>
    Task OpenExtensionAsync(string extensionId) => throw new NotSupportedException();
    /// <summary>Posts an OS notification from a mounted global trigger.</summary>
    void ShowSystemNotification(string id, string title, string message) => throw new NotSupportedException();
    bool Can(string permission) => false;
    /// <summary>True when the declared feature is available to the actor and enabled by their UI preferences.</summary>
    bool IsFeatureVisible(string featureId) => false;
    bool HasCapability(string moduleId, string capability) => false;
    Task NavigateAsync(string moduleId, JsonElement context) => throw new NotSupportedException("Потрібен клієнт API v2.");
    Task<T> InvokeAsync<T>(string operation, object? arguments = null,
        CancellationToken cancellationToken = default);
}
