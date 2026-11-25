using System.Text.Json;

namespace AdminCore.Contracts;

public delegate Task<JsonElement> ModuleHandler(ModuleCall call, JsonElement input, CancellationToken ct);

public interface IAdminCoreModule
{
    IReadOnlyDictionary<string, ModuleHandler> Actions { get; }
    IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; }
}

public sealed record ModuleCall(string ConnectionString, IModuleBroker Broker);

public interface IModuleBroker
{
    Task<JsonElement> InvokeAsync(string moduleId, string capability, JsonElement input,
        CancellationToken ct = default);
}

public sealed class ModuleInputException(string message) : Exception(message);
