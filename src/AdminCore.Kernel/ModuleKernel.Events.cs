using AdminCore.Contracts;
using Npgsql;

namespace AdminCore.Kernel;

public sealed partial class ModuleKernel
{
    public Func<string, string, CancellationToken, Task<IReadOnlyList<ModuleUser>>>? StaffLookup { private get; init; }
    public Func<CancellationToken, Task<IReadOnlyList<ModuleActor>>>? EventDirectory { private get; init; }

    private Task<IReadOnlyList<ModuleUser>> Staff(Manifest manifest, string permission, CancellationToken ct)
    {
        if (StaffLookup is null || manifest.ActionPermissions?.ContainsValue(permission) != true)
            throw new ModuleForbiddenException("Staff scope not declared by source.");
        return StaffLookup(permission, manifest.Permission, ct);
    }

    private string Database(Runtime r) => provisioner.ModuleConnection(r.Installation.Key, r.Installation.Password);

    private IReadOnlyList<EventCategory> Categories(Func<string, bool> permits) => catalog.Values
        .Where(r => r.EventSource != null && permits(r.Installation.Manifest.Permission))
        .SelectMany(r => r.Installation.Manifest.EventTypes!.Where(t => permits(t.Permission))
            .Select(t => new EventCategory(r.Installation.Manifest.Id, t.Id, t.DisplayName)
                { SourceName = r.Installation.Manifest.Name, SourceIcon = r.Installation.Manifest.Icon ?? "module" }))
        .OrderBy(t => t.Source).ThenBy(t => t.Kind).ToArray();

    private async Task<bool> CanReadEvent(string source, Guid instance, ModuleEvent item, ModuleActor actor, CancellationToken ct)
    {
        if (!catalog.TryGetValue(source, out var r) || r.EventSource is null || r.Installation.Key != instance ||
            !actor.Allows(r.Installation.Manifest.Permission)) return false;
        var type = r.Installation.Manifest.EventTypes!.FirstOrDefault(t => t.Id == item.Kind);
        return type != null && actor.Allows(type.Permission) &&
            await r.EventSource.CanReadEventAsync(Database(r), actor, item, ct);
    }

    // Only the server's hosted service calls this. Each committed row is attributed to the
    // installation from which it was read, never to an ID or identity supplied by HTTP.
    public async Task DispatchEventsAsync(CancellationToken ct)
    {
        if (EventDirectory is null) return;
        foreach (var id in catalog.Values.Where(r => r.EventSource != null).Select(r => r.Installation.Manifest.Id).ToArray())
        {
            for (int i = 0; i < 8; i++)
            {
                await operation.WaitAsync(ct);
                try
                {
                    await CheckOwnerAsync(ct);
                    if (!catalog.TryGetValue(id, out var source) || source.EventSource is null || !await DeliverNext(source, ct)) break;
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"Event delivery temporarily unavailable for {id}.");
                    break;
                }
                finally { operation.Release(); }
            }
        }
    }

    private async Task<bool> DeliverNext(Runtime source, CancellationToken ct)
    {
        var manifest = source.Installation.Manifest;
        await using var db = new NpgsqlConnection(Database(source));
        await db.OpenAsync(ct);
        const string query = """
            SELECT id,kind,object_id,actor,recipients,occurred_at,attempts FROM ac_event_outbox
            WHERE next_attempt<=now() ORDER BY next_attempt,id LIMIT 1
            """;
        ModuleEvent item;
        int failures;
        await using (var select = new NpgsqlCommand(query, db))
        await using (var row = await select.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return false;
            item = new(row.GetGuid(0), row.GetString(1), row.GetString(2), row.GetString(3),
                row.IsDBNull(4) ? null : row.GetFieldValue<string[]>(4), row.GetFieldValue<DateTimeOffset>(5));
            failures = row.GetInt32(6);
        }
        var type = manifest.EventTypes!.SingleOrDefault(t => t.Id == item.Kind);
        bool namedRecipients = type is { Audience: "personal", RecipientSelection: null };
        bool valid = type != null && ValidText(item.ObjectId, 200) && ValidText(item.Actor, 64) &&
            (namedRecipients ? item.Recipients is { Length: > 0 and <= 128 } : item.Recipients is null);
        bool done = !valid || item.OccurredAt < DateTimeOffset.UtcNow.AddHours(-24);
        var sinks = catalog.Values.Where(r => r.EventSink != null).ToArray();
        if (!done && sinks.Length != 0)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                var token = timeout.Token;
                var actors = await EventDirectory!(token);
                foreach (var sink in sinks)
                {
                    var recipients = new List<string>();
                    foreach (var actor in actors)
                    {
                        if (actor.Username == item.Actor || !actor.Allows(sink.Installation.Manifest.Permission) ||
                            item.Recipients is not null && !item.Recipients.Contains(actor.Username, StringComparer.Ordinal)) continue;
                        if (await CanReadEvent(manifest.Id, source.Installation.Key, item, actor, token))
                            recipients.Add(actor.Username);
                    }
                    if (recipients.Count > 0)
                        await sink.EventSink!.DeliverAsync(Database(sink), manifest.Id, source.Installation.Key, type!, item, recipients, token);
                }
                done = true;
            }
            catch (Exception) when (!ct.IsCancellationRequested) { /* retry from the source DB; sink writes are idempotent */ }
        }
        if (!done && failures >= 15)
        {
            Console.Error.WriteLine($"Event retry limit reached for {manifest.Id}/{item.Kind}.");
            done = true;
        }
        await using var ack = new NpgsqlCommand(done ? "DELETE FROM ac_event_outbox WHERE id=$1" :
            "UPDATE ac_event_outbox SET attempts=attempts+1,next_attempt=now()+($2 * interval '1 second') WHERE id=$1", db);
        ack.Parameters.AddWithValue(item.Id);
        if (!done) ack.Parameters.AddWithValue(Math.Min(300, 2 << Math.Min(failures, 8)));
        await ack.ExecuteNonQueryAsync(ct);
        return true;
    }
}
