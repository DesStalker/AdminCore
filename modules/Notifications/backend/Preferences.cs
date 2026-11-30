using AdminCore.Contracts;
using Npgsql;
using System.Text.Json;

namespace Notifications.Backend;

public sealed partial class Inbox
{
    private static async Task<string> WindowsMode(ModuleCall call, NpgsqlConnection db, CancellationToken ct)
    {
        await using var cmd=new NpgsqlCommand("SELECT windows_mode FROM inbox_settings WHERE username=$1",db);
        cmd.Parameters.AddWithValue(call.Actor.Username);
        return await cmd.ExecuteScalarAsync(ct) as string ?? "personal-critical";
    }
    private static async Task<JsonElement> Settings(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db=new NpgsqlConnection(call.ConnectionString); await db.OpenAsync(ct);
        var mode=await WindowsMode(call,db,ct);
        var disabled=new HashSet<(string,string)>();
        await using var cmd=new NpgsqlCommand("SELECT source,kind FROM inbox_categories WHERE username=$1 AND NOT enabled",db);
        cmd.Parameters.AddWithValue(call.Actor.Username);
        await using var reader=await cmd.ExecuteReaderAsync(ct);
        while(await reader.ReadAsync(ct)) disabled.Add((reader.GetString(0),reader.GetString(1)));
        var categories=call.Broker.EventCategories().Select(c=>new {c.Source,c.Kind,c.Title,enabled=!disabled.Contains((c.Source,c.Kind))});
        return Result(new {windowsMode=mode,categories});
    }
    private static async Task<JsonElement> SaveSettings(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        if(input.ValueKind!=JsonValueKind.Object) throw new ModuleInputException("Вкажіть налаштування.");
        await using var db=new NpgsqlConnection(call.ConnectionString); await db.OpenAsync(ct);
        await using var tx=await db.BeginTransactionAsync(ct);
        if(input.TryGetProperty("windowsMode",out _))
        {
            var mode=Field(input,"windowsMode");
            if(mode is not ("all" or "personal-critical" or "personal" or "critical" or "off")) throw new ModuleInputException("Невідомий режим Windows.");
            await using var cmd=new NpgsqlCommand("INSERT INTO inbox_settings VALUES ($1,$2) ON CONFLICT(username) DO UPDATE SET windows_mode=excluded.windows_mode",db,tx);
            cmd.Parameters.AddWithValue(call.Actor.Username); cmd.Parameters.AddWithValue(mode);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        if(input.TryGetProperty("categories",out var changes))
        {
            var known=call.Broker.EventCategories().Select(c=>(c.Source,c.Kind)).ToHashSet();
            if(changes.ValueKind!=JsonValueKind.Array || changes.GetArrayLength()>256) throw new ModuleInputException("Перевірте категорії.");
            foreach(var entry in changes.EnumerateArray())
            {
                var source=Field(entry,"source");var kind=Field(entry,"kind");
                if(source is null || kind is null || !known.Contains((source,kind)) || !entry.TryGetProperty("enabled",out var enabled) ||
                    enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ModuleInputException("Категорія недоступна.");
                await using var cmd=new NpgsqlCommand("""
                    INSERT INTO inbox_categories VALUES($1,$2,$3,$4) ON CONFLICT(username,source,kind)
                    DO UPDATE SET enabled=excluded.enabled
                    """,db,tx);
                cmd.Parameters.AddWithValue(call.Actor.Username);cmd.Parameters.AddWithValue(source);
                cmd.Parameters.AddWithValue(kind);cmd.Parameters.AddWithValue(enabled.GetBoolean());
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        await tx.CommitAsync(ct);
        return await Settings(call,input,ct);
    }
}
