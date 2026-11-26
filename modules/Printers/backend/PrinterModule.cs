using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AdminCore.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace Printers.Backend;

public sealed class PrinterModule : IReferenceModule
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static readonly string[] States = ["in_service", "planned_downtime", "unplanned_downtime", "in_repair"];
    private static readonly string[] Sources = ["ipp", "simulator"];
    private static readonly JsonElement Done = JsonSerializer.SerializeToElement(new { ok = true });

    public IReadOnlyDictionary<string, ModuleHandler> Actions { get; } = new Dictionary<string, ModuleHandler>
    {
        ["list"] = List, ["detail"] = Detail, ["register"] = Register, ["set-state"] = SetState,
        ["ingest"] = Ingest, ["report-problem"] = ReportProblem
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

        || jsonb_build_object('reason',reason,'expectedReturnAt',expected_return_at,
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
        return await ReadJson(cmd, ct);
    }
    private static async Task<JsonElement> Detail(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = await Open(call, ct);
        await using var cmd = new NpgsqlCommand($"""
            SELECT (({MonitorFields}) || jsonb_build_object('history',(
                SELECT coalesce(jsonb_agg(entry ORDER BY event_id DESC),'[]') FROM
                (SELECT event_id,jsonb_build_object('state',state,'reason',reason,'expectedReturnAt',expected_return_at,
                    'actor',actor,'changedAt',changed_at) AS entry FROM state_history
                 WHERE printer_id=$1 ORDER BY event_id DESC LIMIT 30) AS recent
            )))::text FROM printers WHERE id=$1
            """, db);
        cmd.Parameters.AddWithValue(Id(Input<ById>(input).Id));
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
    private static async Task<JsonElement> SetState(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        var change = Input<StateChange>(input);
        if (!States.Contains(change.State)) throw Invalid("Невідомий експлуатаційний стан.");
        var reason = Text(change.Reason, 500, change.State != "in_service");
        if (change.State == "in_service" && change.ExpectedReturnAt != null) throw Invalid("Для активного принтера час повернення має бути порожнім.");
        await using var db = await Open(call, ct);
        await using var cmd = new NpgsqlCommand("""
            WITH changed AS (
                UPDATE printers SET administrative_state=$2,reason=$3,expected_return_at=$4 WHERE id=$1 RETURNING id
            ) INSERT INTO state_history(printer_id,state,reason,expected_return_at,actor)
              SELECT id,$2,$3,$4,$5 FROM changed
            """, db);
        cmd.Parameters.AddWithValue(Id(change.Id));
        cmd.Parameters.AddWithValue(change.State!);
        cmd.Parameters.AddWithValue(reason);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = (object?)change.ExpectedReturnAt?.UtcDateTime ?? DBNull.Value });
        cmd.Parameters.AddWithValue(call.Actor.Username);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw Invalid("Принтер не знайдено.");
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
        var references = new[] { new ReferenceKey("printers", "printer", id) };
        return await call.Broker.InvokeAsync("tasks", "tasks.prefill", JsonSerializer.SerializeToElement(new { references }, Json), ct);
    }
}
