using System.Text.Json;
using AdminCore.Contracts;
using Npgsql;

namespace ReferenceFixture.Backend;

public sealed class Rooms : IReferenceModule
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public IReadOnlyDictionary<string, ModuleHandler> Actions { get; } = new Dictionary<string, ModuleHandler> { ["list"] = Search };
    public IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; } = new Dictionary<string, ModuleHandler>
    {
        ["reference-fixture.search"] = Search, ["reference-fixture.lookup"] = Lookup
    };

    private static async Task<JsonElement> Search(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var query = input.TryGetProperty("query", out var q) ? q.GetString() : "";
        var limit = input.TryGetProperty("limit", out var n) && n.TryGetInt32(out int count) ? Math.Clamp(count, 1, 20) : 20;
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT id,name,building FROM rooms WHERE strpos(lower(concat_ws(' ',id,name,building)),lower($1))>0 ORDER BY id LIMIT $2", db);
        cmd.Parameters.AddWithValue(query ?? "");
        cmd.Parameters.AddWithValue(limit);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        var items = new List<ReferenceItem>();
        while (await rows.ReadAsync(ct)) items.Add(new(rows.GetString(0), rows.GetString(1), rows.GetString(2)));
        return JsonSerializer.SerializeToElement(items, Json);
    }

    private static async Task<JsonElement> Lookup(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var id = input.GetProperty("entityId").GetString() ?? throw new ModuleInputException("Missing room ID.");
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT name,building FROM rooms WHERE id=$1", db);
        cmd.Parameters.AddWithValue(id);
        await using var row = await cmd.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) throw new ModuleNotFoundException("Приміщення не знайдено.");
        return JsonSerializer.SerializeToElement(new ReferenceItem(id, row.GetString(0), row.GetString(1)), Json);
    }
}
