using System.Globalization;
using System.Text.Json;
using AdminCore.Contracts;
using Npgsql;

namespace Tasks.Backend;

public sealed partial class TasksModule
{
    public async Task<bool> CanReadEventAsync(string connectionString, ModuleActor actor, ModuleEvent item, CancellationToken ct)
    {
        if (!actor.Allows("tasks.view") ||
            !long.TryParse(item.ObjectId, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
            return false;
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var query = new NpgsqlCommand(
            "SELECT EXISTS(SELECT FROM tickets WHERE id=$1 AND (author_login=$2 OR $3))", db);
        query.Parameters.AddWithValue(id);
        query.Parameters.AddWithValue(actor.Username);
        query.Parameters.AddWithValue(actor.Allows("tasks.manage"));
        return (bool)(await query.ExecuteScalarAsync(ct))!;
    }

    private static async Task QueueEvent(NpgsqlConnection db, NpgsqlTransaction tx, long id,
        ModuleActor actor, string kind, string[]? participants, CancellationToken ct)
    {
        var recipients = participants?.Where(login => login.Length > 0 && login != actor.Username).Distinct().ToArray();
        if (recipients is { Length: 0 }) return;
        await using var insert = new NpgsqlCommand("""
            INSERT INTO ac_event_outbox(kind,object_id,actor,recipients) VALUES($1,$2,$3,$4)
            """, db, tx);
        insert.Parameters.AddWithValue(kind);
        insert.Parameters.AddWithValue(id.ToString(CultureInfo.InvariantCulture));
        insert.Parameters.AddWithValue(actor.Username);
        insert.Parameters.AddWithValue(NpgsqlTypes.NpgsqlDbType.Array | NpgsqlTypes.NpgsqlDbType.Text,
            (object?)recipients ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync(ct);
    }

    private static async Task<string?> AutomaticAssignee(ModuleCall call, NpgsqlConnection db,
        NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var query = new NpgsqlCommand(
            "SELECT assignee FROM assignment_policy WHERE mode='fixed' FOR SHARE", db, tx);
        if (await query.ExecuteScalarAsync(ct) is not string configured) return null;
        try
        {
            var eligible = await call.EligibleStaffAsync("tasks.manage", ct);
            return eligible.Any(user => user.Username == configured) ? configured : null;
        }
        catch (ModuleForbiddenException) { return null; }
        catch (NpgsqlException ex) when (ex.IsTransient && !ct.IsCancellationRequested) { return null; }
    }

    private static async Task<JsonElement> AssignmentSettings(ModuleCall call, JsonElement _, CancellationToken ct)
    {
        var staff = await call.FindUsersAsync("tasks.manage", ct);
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var query = new NpgsqlCommand("SELECT mode,assignee,revision FROM assignment_policy WHERE singleton", db);
        return await ReadPolicy(query, staff, ct);
    }

    private static async Task<JsonElement> SetAssignment(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        string mode = Text(input, "mode", 16, true), assignee = Text(input, "assignee", 64);
        if (mode is not ("fixed" or "manual")) throw new ModuleInputException("Оберіть режим призначення.");
        long revision = Number(input, "revision");
        var staff = await call.FindUsersAsync("tasks.manage", ct);
        if (mode == "fixed" && !staff.Any(user => user.Username == assignee))
            throw new ModuleInputException("Оберіть активного працівника з правом обробки заявок.");
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var query = new NpgsqlCommand("""
            UPDATE assignment_policy SET mode=$1,assignee=NULLIF($2,''),revision=revision+1
            WHERE singleton AND revision=$3 RETURNING mode,assignee,revision
            """, db);
        query.Parameters.AddWithValue(mode);
        query.Parameters.AddWithValue(mode == "fixed" ? assignee : "");
        query.Parameters.AddWithValue(revision);
        return await ReadPolicy(query, staff, ct);
    }

    private static async Task<JsonElement> ReadPolicy(NpgsqlCommand query, IReadOnlyList<ModuleUser> staff, CancellationToken ct)
    {
        await using var row = await query.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) throw new ModuleConflictException("Налаштування змінилися. Відкрийте їх повторно.");
        return Json(new { mode = row.GetString(0), assignee = Optional(row, 1), revision = row.GetInt64(2), staff });
    }
}
