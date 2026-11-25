using System.Text.Json;
using AdminCore.Contracts;
using Npgsql;

namespace Notes.Backend;

public sealed class NotesModule : IAdminCoreModule
{
    public IReadOnlyDictionary<string, ModuleHandler> Actions { get; } =
        new Dictionary<string, ModuleHandler> { ["list"] = ListAsync, ["create"] = CreateAsync };

    public IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; } =
        new Dictionary<string, ModuleHandler> { ["notes.count"] = CountAsync };

    private static object ReadNote(NpgsqlDataReader reader) => new
    {
        id = reader.GetInt64(0),
        text = reader.GetString(1),
        createdAt = reader.GetDateTime(2)
    };

    private static async Task<JsonElement> ListAsync(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var query = new NpgsqlCommand("SELECT id, body, created_at FROM notes ORDER BY id DESC LIMIT 100", db);
        await using var rows = await query.ExecuteReaderAsync(ct);
        var notes = new List<object>();
        while (await rows.ReadAsync(ct))
            notes.Add(ReadNote(rows));
        return JsonSerializer.SerializeToElement(notes);
    }

    private static async Task<JsonElement> CreateAsync(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("text", out var value) ||
            value.ValueKind != JsonValueKind.String)
            throw new ModuleInputException("Потрібен текст нотатки.");

        var text = value.GetString()!.Trim();
        if (text.Length is < 1 or > 4000 || text.Contains('\0'))
            throw new ModuleInputException("Нотатка має містити від 1 до 4000 символів тексту.");

        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var query = new NpgsqlCommand(
            "INSERT INTO notes (body) VALUES ($1) RETURNING id, body, created_at", db);
        query.Parameters.Add(new NpgsqlParameter<string> { TypedValue = text });
        await using var rows = await query.ExecuteReaderAsync(ct);
        await rows.ReadAsync(ct);
        return JsonSerializer.SerializeToElement(ReadNote(rows));
    }

    private static async Task<JsonElement> CountAsync(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var query = new NpgsqlCommand("SELECT count(*) FROM notes", db);
        var count = (long)(await query.ExecuteScalarAsync(ct))!;
        return JsonSerializer.SerializeToElement(new { count });
    }
}
