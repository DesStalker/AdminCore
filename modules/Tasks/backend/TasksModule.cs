using System.Data;
using System.Text.Json;
using AdminCore.Contracts;
using Npgsql;
using Tasks.Contracts;

namespace Tasks.Backend;

public sealed class TasksModule : IReferenceModule
{
    public IReadOnlyDictionary<string, ModuleHandler> Actions { get; } = new Dictionary<string, ModuleHandler>
    {
        ["list"] = List, ["get"] = Get, ["create"] = Create, ["update"] = Update,
        ["comment"] = Comment, ["references"] = References, ["staff"] = StaffDirectory
    };
    public IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; } =
        new Dictionary<string, ModuleHandler> { ["tasks.prefill"] = Prefill };

    private static readonly string[] Statuses = ["new", "in_progress", "completed"];
    private static readonly string[] Priorities = ["low", "normal", "high"];
    private const string Columns = """
        id,description,priority,status,author_login,author_name,
        CASE WHEN @profile THEN author_profile::text END,object_refs::text,assignee,revision,created_at,updated_at
        """;

    private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
    private static string Text(JsonElement input, string field, int max, bool required = false)
    {
        if (input.ValueKind != JsonValueKind.Object) throw new ModuleInputException("Очікується JSON-об’єкт.");
        string value = "";
        if (input.TryGetProperty(field, out var part) && part.ValueKind != JsonValueKind.Null)
        {
            if (part.ValueKind != JsonValueKind.String) throw new ModuleInputException($"Поле {field} має бути текстом.");
            value = part.GetString()!.Trim();
        }
        if (value.Length > max || value.Contains('\0') || required && value.Length == 0)
            throw new ModuleInputException($"Перевірте поле {field} (до {max} символів).");
        return value;
    }
    private static long Number(JsonElement input, string field, long? fallback = null)
    {
        if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty(field, out var value))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) && number > 0) return number;
            if (value.ValueKind != JsonValueKind.Null) throw new ModuleInputException($"Некоректне поле {field}.");
        }
        return fallback ?? throw new ModuleInputException($"Потрібне поле {field}.");
    }
    private static string Choice(string value, string[] choices) => choices.Contains(value, StringComparer.Ordinal)
        ? value : throw new ModuleInputException("Невідоме значення пріоритету або статусу.");
    private static string? Optional(NpgsqlDataReader rows, int i) => rows.IsDBNull(i) ? null : rows.GetString(i);
    private static T? ObjectAt<T>(NpgsqlDataReader r, int i) where T : class =>
        r.IsDBNull(i) ? null : JsonSerializer.Deserialize<T>(r.GetString(i), JsonSerializerOptions.Web);
    private static Ticket Read(NpgsqlDataReader r) => new(r.GetInt64(0), r.GetString(1), r.GetString(2),
        r.GetString(3), r.GetString(4), Optional(r, 5), ObjectAt<Profile>(r, 6), ObjectAt<TicketReference[]>(r, 7) ?? [], Optional(r, 8),
        r.GetInt64(9), r.GetFieldValue<DateTimeOffset>(10), r.GetFieldValue<DateTimeOffset>(11));

    private static async Task<JsonElement> List(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        string status = Text(input, "status", 24);
        if (status != "") Choice(status, Statuses);
        string priority = Text(input, "priority", 24);
        if (priority != "") Choice(priority, Priorities);
        string search = Text(input, "query", 160);
        bool mine = input.TryGetProperty("mine", out var own) && own.ValueKind == JsonValueKind.True;
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var query = new NpgsqlCommand($"""
            SELECT {Columns} FROM tickets
            WHERE (@all OR author_login=@actor) AND id < @before
                AND (@status='' OR status=@status) AND (@priority='' OR priority=@priority)
                AND (@search='' OR id::text=ltrim(@search,'#') OR
                    strpos(lower(concat_ws(' ',description,author_login,author_name,assignee)),
                           lower(@search)) > 0 OR EXISTS (
                        SELECT FROM jsonb_array_elements(object_refs) r
                        WHERE strpos(lower(concat_ws(' ',r->>'displayName',r->>'subtitle')),lower(@search))>0))
            ORDER BY id DESC LIMIT 51
            """, db);
        query.Parameters.AddWithValue("profile", false);
        query.Parameters.AddWithValue("all", call.Actor.Allows("tasks.manage") && !mine);
        query.Parameters.AddWithValue("actor", call.Actor.Username);
        query.Parameters.AddWithValue("status", status);
        query.Parameters.AddWithValue("priority", priority);
        query.Parameters.AddWithValue("search", search);
        query.Parameters.AddWithValue("before", Number(input, "beforeId", long.MaxValue));
        await using var rows = await query.ExecuteReaderAsync(ct);
        var items = new List<Ticket>();
        while (await rows.ReadAsync(ct)) items.Add(Read(rows));
        long? next = items.Count > 50 ? items[49].Id : null;
        return Json(new Page(items.Take(50).ToArray(), next));
    }

    private static async Task<JsonElement> Get(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        long id = Number(input, "id");
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await using var query = new NpgsqlCommand($"SELECT {Columns} FROM tickets WHERE id=@id AND (@profile OR author_login=@actor)", db, tx);
        query.Parameters.AddWithValue("id", id);
        query.Parameters.AddWithValue("profile", call.Actor.Allows("tasks.manage"));
        query.Parameters.AddWithValue("actor", call.Actor.Username);
        Ticket ticket;
        await using (var row = await query.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) throw new ModuleNotFoundException("Заявку не знайдено.");
            ticket = Read(row);
        }
        await using var history = new NpgsqlCommand("""
            SELECT id,kind,actor_login,actor_name,before_value,after_value,at
            FROM ticket_history WHERE ticket_id=@id ORDER BY id
            """, db, tx);
        history.Parameters.AddWithValue("id", id);
        var events = new List<Change>();
        await using (var rows = await history.ExecuteReaderAsync(ct))
        {
            while (await rows.ReadAsync(ct))
                events.Add(new(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), Optional(rows, 3),
                    Optional(rows, 4), Optional(rows, 5), rows.GetFieldValue<DateTimeOffset>(6)));
        }
        await tx.CommitAsync(ct);
        return Json(new Detail(ticket, events.ToArray()));
    }

    private static async Task<JsonElement> References(ModuleCall call, JsonElement input, CancellationToken ct) =>
        Json(await call.Broker.SearchReferencesAsync(Text(input, "query", 100), ct));

    private static async Task<IReadOnlyList<ModuleReference>> ResolveReferences(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        if (input.ValueKind != JsonValueKind.Object) throw new ModuleInputException("Очікується JSON-об’єкт.");
        if (input.TryGetProperty("printerId", out var oldId) && oldId.ValueKind != JsonValueKind.Null)
            throw new ModuleConflictException("Оновіть клієнт, щоб передавати вибрані об’єкти у полі references.");
        if (!input.TryGetProperty("references", out var refs)) return [];
        if (refs.ValueKind != JsonValueKind.Array || refs.GetArrayLength() > 12)
            throw new ModuleInputException("До заявки можна додати до 12 посилань.");

        var seen = new HashSet<ReferenceKey>();
        var resolved = new List<ModuleReference>();
        foreach (var entry in refs.EnumerateArray())
        {
            var key = new ReferenceKey(Text(entry, "moduleId", 64, true), Text(entry, "entityType", 64, true),
                Text(entry, "entityId", 256, true));
            if (seen.Add(key)) resolved.Add(await call.Broker.ResolveReferenceAsync(key, ct));
        }
        return resolved;
    }

    private static async Task<JsonElement> Prefill(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var references = await ResolveReferences(call, input, ct);
        return Json(new { moduleId = "tasks", context = new { view = "create", references } });
    }

    private static async Task<JsonElement> Create(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var description = Text(input, "description", 8000, true);
        var priority = Choice(Text(input, "priority", 12, true), Priorities);
        var references = await ResolveReferences(call, input, ct);
        var actor = call.Actor;
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var create = new NpgsqlCommand("""
            INSERT INTO tickets(description,priority,author_login,author_name,author_profile,object_refs)
            VALUES(@description,@priority,@actor,NULLIF(@name,''),CAST(@profile AS jsonb),CAST(@refs AS jsonb))
            RETURNING id
            """, db, tx);
        create.Parameters.AddWithValue("description", description);
        create.Parameters.AddWithValue("priority", priority);
        create.Parameters.AddWithValue("actor", actor.Username);
        create.Parameters.AddWithValue("name", actor.DisplayName ?? "");
        create.Parameters.AddWithValue("profile", Json(new Profile(actor.DisplayName, actor.Workplace, actor.Contact, actor.Notes)).GetRawText());
        create.Parameters.AddWithValue("refs", Json(references).GetRawText());
        long id = (long)(await create.ExecuteScalarAsync(ct))!;
        await Log(db, tx, id, actor, "created", null, null, ct);
        await tx.CommitAsync(ct);
        return Json(new { id });
    }

    private static async Task<JsonElement> StaffDirectory(ModuleCall call, JsonElement input, CancellationToken ct) =>
        Json(await call.FindUsersAsync("tasks.manage", ct));

    private static async Task<JsonElement> Update(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        long id = Number(input, "id"), expected = Number(input, "revision");
        string status = Choice(Text(input, "status", 24, true), Statuses);
        if (!input.TryGetProperty("assignee", out _)) throw new ModuleInputException("Вкажіть відповідального або null.");
        string assignee = Text(input, "assignee", 64);
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var prior = await Lock(db, tx, id, expected, ct);
        if (assignee != prior.Assignee && assignee.Length > 0 &&
            !(await call.FindUsersAsync("tasks.manage", ct)).Any(x => x.Username == assignee))
            throw new ModuleInputException("Оберіть активного відповідального працівника зі списку.");
        if (prior.Status != status || prior.Assignee != assignee)
        {
            await using var update = new NpgsqlCommand("""
                UPDATE tickets SET status=@status,assignee=NULLIF(@assignee,''),revision=revision+1,updated_at=now() WHERE id=@id
                """, db, tx);
            update.Parameters.AddWithValue("status", status);
            update.Parameters.AddWithValue("assignee", assignee);
            update.Parameters.AddWithValue("id", id);
            await update.ExecuteNonQueryAsync(ct);
            if (prior.Status != status) await Log(db, tx, id, call.Actor, "status", prior.Status, status, ct);
            if (prior.Assignee != assignee) await Log(db, tx, id, call.Actor, "assignee", prior.Assignee, assignee, ct);
        }
        await tx.CommitAsync(ct);
        return Json(new { id });
    }

    private static async Task<JsonElement> Comment(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        long id = Number(input, "id"), expected = Number(input, "revision");
        string text = Text(input, "text", 4000, true);
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await Lock(db, tx, id, expected, ct);
        await using var update = new NpgsqlCommand("UPDATE tickets SET revision=revision+1,updated_at=now() WHERE id=@id", db, tx);
        update.Parameters.AddWithValue("id", id);
        await update.ExecuteNonQueryAsync(ct);
        await Log(db, tx, id, call.Actor, "comment", null, text, ct);
        await tx.CommitAsync(ct);
        return Json(new { id });
    }

    private static async Task<(string Status, string Assignee)> Lock(NpgsqlConnection db, NpgsqlTransaction tx,
        long id, long expected, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("SELECT status,assignee,revision FROM tickets WHERE id=@id FOR UPDATE", db, tx);
        command.Parameters.AddWithValue("id", id);
        await using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) throw new ModuleNotFoundException("Заявку не знайдено.");
        if (row.GetInt64(2) != expected) throw new ModuleConflictException("Заявку вже змінено. Оновіть картку.");
        return (row.GetString(0), Optional(row, 1) ?? "");
    }

    private static async Task Log(NpgsqlConnection db, NpgsqlTransaction tx, long id, ModuleActor actor,
        string kind, string? before, string? after, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO ticket_history(ticket_id,kind,actor_login,actor_name,before_value,after_value)
            VALUES(@id,@kind,@actor,NULLIF(@name,''),NULLIF(@before,''),NULLIF(@after,''))
            """, db, tx);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("kind", kind);
        cmd.Parameters.AddWithValue("actor", actor.Username);
        cmd.Parameters.AddWithValue("name", actor.DisplayName ?? "");
        cmd.Parameters.AddWithValue("before", before ?? "");
        cmd.Parameters.AddWithValue("after", after ?? "");
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
