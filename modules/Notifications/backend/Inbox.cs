using System.Globalization;
using System.Text.Json;
using AdminCore.Contracts;
using Npgsql;

namespace Notifications.Backend;

public sealed partial class Inbox : IInitialAccessModule, IModuleEventSink
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static JsonElement Result(object value) => JsonSerializer.SerializeToElement(value, Json);
    private static string? Field(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int Number(JsonElement input, string name, int fallback, int maximum)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty(name, out var value)) return fallback;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var n) || n < 0 || n > maximum)
            throw new ModuleInputException("Перевірте параметри сторінки.");
        return n;
    }

    public IReadOnlyDictionary<string, ModuleHandler> Actions { get; } = new Dictionary<string, ModuleHandler>
    {
        ["list"]=List, ["read"]=Read, ["read-all"]=ReadAll, ["open"]=Open, ["poll"]=Poll,
        ["settings"]=Settings, ["save-settings"]=SaveSettings
    };
    public IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; } = new Dictionary<string, ModuleHandler>();

    public async Task DeliverAsync(string connectionString, string source, Guid installation, EventType type,
        ModuleEvent item, IReadOnlyList<string> recipients, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connectionString);
        await db.OpenAsync(ct);
        // The kernel serializes dispatch for this installation. Every insert of the fan-out
        // commits together; repeating after a lost source acknowledgement is harmless.
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO inbox_messages(recipient,seq,source,installation,event_id,kind,object_id,actor,title,personal,importance,occurred_at)
            SELECT u, COALESCE((SELECT max(seq) FROM inbox_messages WHERE recipient=u),0)+1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11
            FROM unnest($1::text[]) AS users(u)
            WHERE NOT EXISTS (SELECT 1 FROM inbox_categories WHERE username=u AND source=$2 AND kind=$5 AND NOT enabled)
            ON CONFLICT(recipient,installation,event_id) DO NOTHING
            """, db);
        object[] parameters = [recipients.ToArray(),source,installation,item.Id,type.Id,item.ObjectId,item.Actor,
            type.DisplayName,type.Audience == "personal",type.Importance,item.OccurredAt];
        foreach (var value in parameters) cmd.Parameters.AddWithValue(value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private sealed record Message(Guid Id, long Seq, string Source, Guid Installation, ModuleEvent Event,
        string Title, bool Personal, string Importance, bool Read)
    {
        public object Client(ILookup<string, EventCategory> sources)
        {
            var metadata = sources[Source].FirstOrDefault();
            return new {Id, Source, SourceName=metadata?.SourceName, SourceIcon=metadata?.SourceIcon, Event.Kind, Title, Event.ObjectId,
                Personal, Importance, Event.OccurredAt, Read};
        }
    }

    private static async Task<List<Message>> Visible(ModuleCall call, NpgsqlConnection db, CancellationToken ct, Guid? only = null)
    {
        var sql = """
            SELECT id,seq,source,installation,event_id,kind,object_id,actor,occurred_at,title,personal,importance,read_at IS NOT NULL
            FROM inbox_messages WHERE recipient=$1
            """ + (only.HasValue ? " AND id=$2" : "") + " ORDER BY seq DESC";
        await using var cmd = new NpgsqlCommand(sql, db);
        cmd.Parameters.AddWithValue(call.Actor.Username);
        if (only.HasValue) cmd.Parameters.AddWithValue(only.Value);
        var visible = new List<Message>();
        // Recheck the current source installation, actor grants and object ownership
        // before returning even a count. A replaced installation cannot authorize old IDs.
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var source = reader.GetString(2);
            var installation = reader.GetGuid(3);
            var item = new ModuleEvent(reader.GetGuid(4),reader.GetString(5),reader.GetString(6),reader.GetString(7),null,reader.GetFieldValue<DateTimeOffset>(8));
            if (await call.Broker.CanReadEventAsync(source, installation, item, ct))
                visible.Add(new(reader.GetGuid(0),reader.GetInt64(1),source,installation,item,reader.GetString(9),
                    reader.GetBoolean(10),reader.GetString(11),reader.GetBoolean(12)));
        }
        return visible;
    }

    private static async Task<JsonElement> List(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(call.ConnectionString);
        await db.OpenAsync(ct);
        var visible = await Visible(call, db, ct);
        var filter = Field(input,"filter") ?? "all";
        if (filter is not ("all" or "unread" or "personal" or "critical"))
            throw new ModuleInputException("Невідомий фільтр.");
        var matching = visible.Where(m => filter switch {
            "all" => true, "unread" => !m.Read, "personal" => m.Personal, "critical" => m.Importance == "critical",
            _ => false
        }).ToArray();
        var sources = call.Broker.EventCategories().ToLookup(c => c.Source);
        return Result(new { unread=visible.Count(m=>!m.Read), total=matching.Length,
            items=matching.Skip(Number(input,"offset",0,int.MaxValue)).Take(Number(input,"limit",20,100)).Select(m=>m.Client(sources)) });
    }
    private static async Task<Message> Find(ModuleCall call, NpgsqlConnection db, JsonElement input, CancellationToken ct)
    {
        if (Guid.TryParse(Field(input,"id"), out var id) && (await Visible(call,db,ct,id)).FirstOrDefault() is { } m) return m;
        throw new ModuleNotFoundException("Сповіщення недоступне.");
    }
    private static async Task Mark(ModuleCall call, NpgsqlConnection db, Guid[] ids, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("UPDATE inbox_messages SET read_at=now() WHERE recipient=$1 AND id=ANY($2) AND read_at IS NULL", db);
        cmd.Parameters.AddWithValue(call.Actor.Username);
        cmd.Parameters.AddWithValue(ids);
        await cmd.ExecuteNonQueryAsync(ct);
    }
    private static async Task<JsonElement> Read(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(call.ConnectionString); await db.OpenAsync(ct);
        var item=await Find(call,db,input,ct);
        await Mark(call,db,[item.Id],ct);
        return Result(new {read=true});
    }
    private static async Task<JsonElement> ReadAll(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(call.ConnectionString); await db.OpenAsync(ct);
        var items=await Visible(call,db,ct);
        await Mark(call,db,items.Where(m=>!m.Read).Select(m=>m.Id).ToArray(),ct);
        return Result(new {read=true});
    }
    private static async Task<JsonElement> Open(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(call.ConnectionString); await db.OpenAsync(ct);
        var item=await Find(call,db,input,ct);
        await Mark(call,db,[item.Id],ct);
        return Result(new {moduleId=item.Source,context=new {item.Event.ObjectId}});
    }
    private static async Task<JsonElement> Poll(ModuleCall call, JsonElement input, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(call.ConnectionString); await db.OpenAsync(ct);
        var visible=await Visible(call,db,ct);
        var watermark=visible.FirstOrDefault()?.Seq ?? 0;
        var mode=await WindowsMode(call,db,ct);
        var after=Field(input,"after");
        long cursor=watermark;
        IEnumerable<Message> batch=[];
        if (after is not null)
        {
            if (!long.TryParse(after,NumberStyles.None,CultureInfo.InvariantCulture,out cursor))
                throw new ModuleInputException("Некоректна позиція стрічки.");
            var newer=visible.Where(m=>m.Seq>cursor).Reverse().Take(50).ToArray();
            if (newer.Length>0) cursor=newer[^1].Seq;
            batch=newer.Where(m=>!m.Read && (mode switch {
                "all"=>true, "personal-critical"=>m.Personal || m.Importance=="critical",
                "personal"=>m.Personal, "critical"=>m.Importance=="critical", _=>false
            }));
        }
        var sources = call.Broker.EventCategories().ToLookup(c => c.Source);
        return Result(new {cursor=cursor.ToString(CultureInfo.InvariantCulture), unread=visible.Count(m=>!m.Read), items=batch.Select(m=>m.Client(sources))});
    }
}
