using System.Text.Json;
using System.Text.Json.Serialization;

namespace AdminCore.Contracts;

public delegate Task<JsonElement> ModuleHandler(ModuleCall call, JsonElement input, CancellationToken ct);

public interface IAdminCoreModule
{
    IReadOnlyDictionary<string, ModuleHandler> Actions { get; }
    IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; }
}

// A package requiring the reference broker must fail to load on hosts predating this contract.
public interface IReferenceModule : IAdminCoreModule { }

// A package that requires install-time account policy must refuse to load on an older host.
public interface IInitialAccessModule : IAdminCoreModule { }

// Loading the package on an older broker must fail before its first ticket is submitted.
public interface IInlineReferenceModule : IReferenceModule { }

public sealed record ModuleUser(string Username, string? DisplayName);
public sealed record ReferenceKey(string ModuleId, string EntityType, string EntityId);
public sealed record ReferenceItem(string EntityId, string DisplayName, string? Subtitle = null);
public sealed record ModuleReference(string ModuleId, string EntityType, string EntityId, string DisplayName,
    string? Subtitle = null, string? TypeName = null)
{
    public string Icon { get; init; } = "module";
}
public sealed record ReferenceProviderInfo(string ModuleId, string EntityType, string DisplayName)
{
    public string CategoryName { get; init; } = DisplayName;
    public string Icon { get; init; } = "module";
}

public sealed record ModuleActor(string Username, bool IsAdmin, IReadOnlyCollection<string> Permissions,
    string? DisplayName = null, string? Workplace = null, string? Contact = null, string? Notes = null,
    [property: JsonIgnore] Func<string, CancellationToken, Task<IReadOnlyList<ModuleUser>>>? Directory = null)
{
    public bool Allows(string permission) => IsAdmin || Permissions.Contains(permission, StringComparer.Ordinal);
}

public sealed record ModuleCall(string ConnectionString, IModuleBroker Broker)
{
    public ModuleActor Actor { get; init; } = new("", false, []);
    public Func<string, CancellationToken, Task<IReadOnlyList<ModuleUser>>>? StaffDirectory { private get; init; }
    public Task<IReadOnlyList<ModuleUser>> EligibleStaffAsync(string permission, CancellationToken ct = default)
        => StaffDirectory?.Invoke(permission, ct) ?? throw new ModuleForbiddenException("Module staff directory unavailable.");
    public Task<IReadOnlyList<ModuleUser>> FindUsersAsync(string permission, CancellationToken ct = default)
        => Actor.Directory?.Invoke(permission, ct) ?? throw new ModuleForbiddenException("User directory unavailable.");
}

public interface IModuleBroker
{
    IReadOnlyList<EventCategory> EventCategories() => [];
    Task<bool> CanReadEventAsync(string source, Guid installation, ModuleEvent item, CancellationToken ct)
        => Task.FromResult(false);
    IReadOnlyList<ReferenceProviderInfo> ListReferenceProviders()
        => throw new NotSupportedException("This Kernel does not support reference providers.");
    Task<IReadOnlyList<ModuleReference>> SearchReferencesAsync(string query, CancellationToken ct = default)
        => throw new NotSupportedException("This Kernel does not support reference providers.");
    Task<IReadOnlyList<ModuleReference>> SearchReferencesAsync(string query, string moduleId, string entityType, CancellationToken ct = default)
        => throw new NotSupportedException("This Kernel does not support category search.");
    Task<ModuleReference> ResolveReferenceAsync(ReferenceKey key, CancellationToken ct = default)
        => throw new NotSupportedException("This Kernel does not support reference providers.");
    Task<JsonElement> InvokeAsync(string moduleId, string capability, JsonElement input,
        CancellationToken ct = default);
    Task<JsonElement> InvokeAsync(string moduleId, string capability, JsonElement input, string expectedVersion,
        CancellationToken ct = default) => throw new NotSupportedException("Versioned broker requires Kernel v2.");
}

public sealed class ModuleInputException(string message) : Exception(message);
public sealed class ModuleForbiddenException(string message) : Exception(message);
public sealed class ModuleConflictException(string message) : Exception(message);
public sealed class ModuleNotFoundException(string message) : Exception(message);
