using System.Text.Json;
using AdminCore.Contracts;
using Npgsql;

namespace ShellFixture.Backend;

public sealed class Status : IAdminCoreModule
{
    public IReadOnlyDictionary<string, ModuleHandler> Actions { get; } =
        new Dictionary<string, ModuleHandler> { ["status"] = Read };
    public IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; } = new Dictionary<string, ModuleHandler>();
    private static async Task<JsonElement> Read(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var query = new NpgsqlCommand("SELECT label FROM fixture_status LIMIT 1", db);
        return JsonSerializer.SerializeToElement(new { label = (string?)await query.ExecuteScalarAsync(ct) });
    }
}
