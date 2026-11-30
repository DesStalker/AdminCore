using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AdminCore.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace Printers.Backend;

public sealed class PrinterModule : IReferenceModule, IModuleEventSource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static readonly string[] States = ["in_service", "planned_downtime", "unplanned_downtime", "in_repair"];
    private static readonly string[] Sources = ["ipp", "simulator"];
    private static readonly JsonElement Done = JsonSerializer.SerializeToElement(new { ok = true });

    public IReadOnlyDictionary<string, ModuleHandler> Actions { get; } = new Dictionary<string, ModuleHandler>
    {
        ["list"] = List, ["detail"] = Detail, ["register"] = Register, ["set-state"] = SetState,
        ["ingest"] = Ingest, ["report-problem"] = ReportProblem, ["history"] = History,
        ["active-summary"] = ActiveSummary
    };
    public IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; } = new Dictionary<string, ModuleHandler>
    {
        ["printers.search"] = Search, ["printers.lookup"] = Lookup,
        ["printers.reference-search"] = SearchReferences, ["printers.reference-lookup"] = LookupReference
    };

    private static T Input<T>(JsonElement input)
    {
        try { return input.Deserialize<T>(Json) ?? throw Invalid("Очікується об’єкт JSON."); }
        catch (JsonException) { throw Invalid("Некоректний формат даних."); }
    }
    private static ModuleInputException Invalid(string reason) => new(reason);
    private static string Id(string? value) => value != null && Regex.IsMatch(value, @"\A[a-z][a-z0-9-]{0,63}\z")
        ? value : throw Invalid("Ідентифікатор має починатися з малої латинської літери та містити до 64 літер, цифр або дефісів.");
    private static string Text(string? input, int max, bool required = false)
    {
        var value = input?.Trim() ?? "";
        if (value.Length > max || value.Any(char.IsControl) || (required && value.Length == 0))
            throw Invalid("Текстове поле порожнє або містить недопустимі символи.");
        return value;
    }
    private sealed record ById(string? Id);
    private sealed record HistoryPage(string? Id, long? Before);
    private sealed record NewPrinter(string? Id, string? Name, string? Location, string? Source);
    private sealed record StateChange(string? Id, string? State, string? Reason, DateTimeOffset? ExpectedReturnAt);
    private sealed record Supply(string? Description, string? Type, string? Unit, int? Level, int? MaxCapacity);
    private sealed record Report(string? DeviceId, string? Source, DateTimeOffset? ObservedAt, string? Outcome,
        string? PrinterState, string[]? Reasons, string? DeviceName, string? Model, string? Location,
        int? PagesCompleted, int? ImpressionsCompleted, Supply[]? Supplies);

    private static async Task<NpgsqlConnection> Open(ModuleCall call, CancellationToken ct)
    {
        var db = new NpgsqlConnection(call.ConnectionString);
        try { await db.OpenAsync(ct); return db; }
        catch { await db.DisposeAsync(); throw; }
    }
    private static async Task<JsonElement> ReadJson(NpgsqlCommand cmd, CancellationToken ct)
    {
        var raw = (string?)await cmd.ExecuteScalarAsync(ct) ?? throw Invalid("Принтер не знайдено.");
        using var document = JsonDocument.Parse(raw);
        return document.RootElement.Clone();
    }
    private const string PublicFields = """
        jsonb_build_object('id',id,'name',name,'location',location,'administrativeState',administrative_state,'source',source)
        """;
    private const string MonitorFields = PublicFields + """

        || jsonb_build_object('reason',CASE WHEN administrative_state='in_service' THEN '' ELSE reason END,'expectedReturnAt',expected_return_at,
          'observedAt',observed_at,'receivedAt',received_at,'outcome',outcome,'lastSuccessAt',last_success_at,
          'measurements',last_success,'freshness',CASE WHEN observed_at IS NULL THEN 'never'
             WHEN observed_at < now()-interval '5 minutes' THEN 'stale' ELSE 'fresh' END,
          'reachability',CASE WHEN observed_at >= now()-interval '5 minutes' AND outcome='observed' THEN 'reachable'
             WHEN observed_at >= now()-interval '5 minutes' AND outcome='unreachable' THEN 'unreachable' ELSE 'unknown' END)
        """;

    private static async Task<JsonElement> Search(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        if (input.ValueKind != JsonValueKind.Object) throw Invalid("Очікується об’єкт JSON.");
        string query = input.TryGetProperty("query", out var term) && term.ValueKind == JsonValueKind.String
            ? Text(term.GetString(), 120) : "";
        await using var db = await Open(call, ct);
        await using var cmd = new NpgsqlCommand($"""
            SELECT coalesce(jsonb_agg(item ORDER BY name,id),'[]')::text FROM
                (SELECT {PublicFields} AS item,name,id FROM printers
                 WHERE strpos(lower(concat_ws(' ',name,id,location)),lower($1))>0 ORDER BY name,id LIMIT 100) AS matches
            """, db);
        cmd.Parameters.AddWithValue(query);
        return await ReadJson(cmd, ct);
    }
    private static async Task<JsonElement> Lookup(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = await Open(call, ct);
        await using var cmd = new NpgsqlCommand($"SELECT ({PublicFields})::text FROM printers WHERE id=$1", db);
        cmd.Parameters.AddWithValue(Id(Input<ById>(input).Id));
        return await ReadJson(cmd, ct);
    }

    private static ReferenceItem AsReference(JsonElement printer) =>
        new(printer.GetProperty("id").GetString()!, printer.GetProperty("name").GetString()!, printer.GetProperty("location").GetString());

    private static async Task<JsonElement> SearchReferences(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        int limit = input.TryGetProperty("limit", out var value) && value.TryGetInt32(out int n) ? Math.Clamp(n, 1, 20) : 20;
        var printers = await Search(call, input, ct);
        return JsonSerializer.SerializeToElement(printers.EnumerateArray().Take(limit).Select(AsReference), Json);
    }

    private static async Task<JsonElement> LookupReference(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        if (!input.TryGetProperty("entityId", out var key) || key.ValueKind != JsonValueKind.String)
            throw Invalid("Потрібен ідентифікатор принтера.");
        var printer = await Lookup(call, JsonSerializer.SerializeToElement(new { id = key.GetString() }), ct);
        return JsonSerializer.SerializeToElement(AsReference(printer), Json);
    }
    private static async Task<JsonElement> List(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = await Open(call, ct);
        await using var cmd = new NpgsqlCommand($"SELECT coalesce(jsonb_agg(({MonitorFields}) ORDER BY name,id),'[]')::text FROM printers", db);
        var rows = (await ReadJson(cmd, ct)).EnumerateArray().Select(WithAvailability);
        return JsonSerializer.SerializeToElement(rows, Json);
    }
    private static async Task<JsonElement> Detail(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = await Open(call, ct);
        await using var cmd = new NpgsqlCommand($"SELECT ({MonitorFields})::text FROM printers WHERE id=$1", db);
        cmd.Parameters.AddWithValue(Id(Input<ById>(input).Id));
        return JsonSerializer.SerializeToElement(WithAvailability(await ReadJson(cmd, ct)), Json);
    }
    private static JsonObject WithAvailability(JsonElement item)
    {
        var printer = item.Deserialize<JsonObject>()!;
        var state = Availability.Classify(printer);
        printer["availability"] = JsonSerializer.SerializeToNode(state, Json);
        return printer;
    }
    private static async Task<JsonElement> History(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var page = Input<HistoryPage>(input);
        if (page.Before is <= 0) throw Invalid("Некоректна позиція історії.");
        await using var db = await Open(call, ct);
        await using var cmd = new NpgsqlCommand("""
            WITH entries AS (
                SELECT event_id,state,reason,expected_return_at,actor,changed_at FROM state_history
                WHERE printer_id=$1 AND ($2::bigint IS NULL OR event_id<$2) ORDER BY event_id DESC LIMIT 31
            ), page AS (SELECT * FROM entries ORDER BY event_id DESC LIMIT 30)
            SELECT jsonb_build_object('items',
                coalesce(jsonb_agg(jsonb_build_object('state',state,'reason',reason,'expectedReturnAt',expected_return_at,
                    'actor',actor,'changedAt',changed_at) ORDER BY event_id DESC),'[]'),
                'next',CASE WHEN (SELECT count(*) FROM entries)>30 THEN min(event_id) END)::text FROM page
            """, db);
        cmd.Parameters.AddWithValue(Id(page.Id));
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Bigint, Value = (object?)page.Before ?? DBNull.Value });
        return await ReadJson(cmd, ct);
    }
    private static async Task<JsonElement> Register(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var item = Input<NewPrinter>(input);
        if (!Sources.Contains(item.Source)) throw Invalid("Оберіть джерело ipp або simulator.");
        await using var db = await Open(call, ct);
        await using var cmd = new NpgsqlCommand("INSERT INTO printers(id,name,location,source) VALUES ($1,$2,$3,$4) ON CONFLICT DO NOTHING", db);
        cmd.Parameters.AddWithValue(Id(item.Id));
        cmd.Parameters.AddWithValue(Text(item.Name, 120, true));
        cmd.Parameters.AddWithValue(Text(item.Location, 200));
        cmd.Parameters.AddWithValue(item.Source!);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw Invalid("Цей ідентифікатор уже зареєстровано.");
        return Done;
    }
    public async Task<bool> CanReadEventAsync(string connectionString, ModuleActor actor, ModuleEvent item, CancellationToken ct)
    {
        if (!actor.Allows("printers.view")) return false;
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        await using var query = new NpgsqlCommand("SELECT EXISTS (SELECT FROM printers WHERE id=$1)", db);
        query.Parameters.AddWithValue(item.ObjectId);
        return (bool)(await query.ExecuteScalarAsync(ct))!;
    }

    private static async Task<JsonElement> SetState(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var change = Input<StateChange>(input);
        if (!States.Contains(change.State)) throw Invalid("Невідомий експлуатаційний стан.");
        var reason = Text(change.Reason, 500, change.State != "in_service");
        if (change.State == "in_service" && change.ExpectedReturnAt != null) throw Invalid("Для активного принтера час повернення має бути порожнім.");
        await using var db = await Open(call, ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        string id = Id(change.Id);
        await using var previous = new NpgsqlCommand("SELECT administrative_state FROM printers WHERE id=$1 FOR UPDATE", db, tx);
        previous.Parameters.AddWithValue(id);
        if (await previous.ExecuteScalarAsync(ct) is not string oldState) throw Invalid("Принтер не знайдено.");
        await using var cmd = new NpgsqlCommand("""
            WITH changed AS (
                UPDATE printers SET administrative_state=$2,reason=$3,expected_return_at=$4 WHERE id=$1 RETURNING id
            ) INSERT INTO state_history(printer_id,state,reason,expected_return_at,actor)
              SELECT id,$2,$3,$4,$5 FROM changed
            """, db, tx);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(change.State!);
        cmd.Parameters.AddWithValue(reason);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)change.ExpectedReturnAt?.UtcDateTime ?? DBNull.Value });
        cmd.Parameters.AddWithValue(call.Actor.Username);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw Invalid("Принтер не знайдено.");
        if (oldState != change.State)
        {
            var kind = change.State switch
            {
                "planned_downtime" => "planned", "unplanned_downtime" => "unavailable",
                "in_repair" => "repair", "in_service" => "restored", _ => throw Invalid("Невідомий стан.")
            };
            await using var publish = new NpgsqlCommand(
                "INSERT INTO ac_event_outbox(kind,object_id,actor) VALUES($1,$2,$3)", db, tx);
            publish.Parameters.AddWithValue(kind);
            publish.Parameters.AddWithValue(id);
            publish.Parameters.AddWithValue(call.Actor.Username);
            await publish.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return Done;
    }
    private static async Task<JsonElement> Ingest(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var report = Input<Report>(input);
        if (!Sources.Contains(report.Source) || report.ObservedAt == null || report.ObservedAt > DateTimeOffset.UtcNow.AddMinutes(1)
            || report.Outcome is not ("observed" or "unreachable" or "poll_error"))
            throw Invalid("Невірне джерело, час або результат спостереження.");
        if (report.PrinterState is not (null or "idle" or "processing" or "stopped") || report.PagesCompleted < 0 ||
            report.ImpressionsCompleted < 0 || report.Reasons?.Length > 64 || report.Supplies?.Length > 64)
            throw Invalid("Недійсні показники пристрою.");
        if (report.Reasons != null) foreach (var reason in report.Reasons) Text(reason, 180, true);
        if (report.Supplies != null) foreach (var supply in report.Supplies) {
            if (supply == null || supply.Level < 0 || supply.MaxCapacity < 0) throw Invalid("Недійсні дані витратного матеріалу.");
            Text(supply.Description, 240); Text(supply.Type, 100); Text(supply.Unit, 60);
        }
        Text(report.DeviceName, 240); Text(report.Model, 240); Text(report.Location, 240);
        var observed = JsonSerializer.Serialize(new {
            report.PrinterState, report.Reasons, report.DeviceName, report.Model, report.Location,
            report.PagesCompleted, report.ImpressionsCompleted, report.Supplies
        }, Json);
        await using var db = await Open(call, ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await using var check = new NpgsqlCommand("SELECT source FROM printers WHERE id=$1 FOR UPDATE", db);
        check.Parameters.AddWithValue(Id(report.DeviceId));
        if (!Equals(await check.ExecuteScalarAsync(ct), report.Source))
            throw Invalid("Зареєструйте принтер із цим ID та відповідним джерелом.");
        await using var cmd = new NpgsqlCommand("""
            UPDATE printers SET observed_at=$2, received_at=now(), outcome=$3,
              last_success_at=CASE WHEN $3='observed' THEN $2 ELSE last_success_at END,
              last_success=CASE WHEN $3='observed' THEN $4::jsonb ELSE last_success END
            WHERE id=$1 AND (observed_at IS NULL OR $2 > observed_at)
            """, db);
        cmd.Parameters.AddWithValue(report.DeviceId!);
        cmd.Parameters.AddWithValue(report.ObservedAt.Value.UtcDateTime);
        cmd.Parameters.AddWithValue(report.Outcome!);
        cmd.Parameters.AddWithValue(observed);
        var accepted = await cmd.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return JsonSerializer.SerializeToElement(new { accepted });
    }
    private static async Task<JsonElement> ReportProblem(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var id = Id(Input<ById>(input).Id);
        var printer = await Lookup(call, input, ct);
        if (printer.GetProperty("administrativeState").GetString() != "in_service")
            throw new ModuleConflictException("Простій уже зареєстровано. Іншу проблему можна описати в Task Manager.");
        var references = new[] { new ReferenceKey("printers", "printer", id) };
        return await call.Broker.InvokeAsync("tasks", "tasks.prefill", JsonSerializer.SerializeToElement(new { references }, Json), ct);
    }
    private static async Task<JsonElement> ActiveSummary(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var key = new ReferenceKey("printers", "printer", Id(Input<ById>(input).Id));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var result = await call.Broker.InvokeAsync("tasks", "tasks.active-summary", JsonSerializer.SerializeToElement(key, Json), timeout.Token);
            long activeTickets = result.GetProperty("activeTickets").GetInt64(), uniqueAuthors = result.GetProperty("uniqueAuthors").GetInt64();
            if (uniqueAuthors < 0 || activeTickets < uniqueAuthors) throw new InvalidDataException("Некоректне зведення заявок.");
            return JsonSerializer.SerializeToElement(new { activeTickets, uniqueAuthors }, Json);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("Зведення заявок тимчасово недоступне."); }
    }
}
