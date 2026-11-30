using System.IO.Compression;
using System.Text.Json;
using AdminCore.Contracts;
using Npgsql;
using Printers.Backend;
using Tasks.Backend;

// Supply two empty, disposable PostgreSQL DBs and build both .acmod files first.
if (args.Length != 2) throw new ArgumentException("Expected paths to the Tasks and Printers .acmod packages.");
string tasksDb = Connection("RC4_TEST_TASKS_DB"), printersDb = Connection("RC4_TEST_PRINTERS_DB");
if (new NpgsqlConnectionStringBuilder(tasksDb).Database == new NpgsqlConnectionStringBuilder(printersDb).Database)
    throw new InvalidOperationException("Use independent test databases.");
var ct = CancellationToken.None;
var tasks = new TasksModule();
var printers = new PrinterModule();
var candidate = true;
var alice = new ModuleActor("alice", false, ["tasks.view","tasks.create"]);
var ben = new ModuleActor("ben", false, ["tasks.view","tasks.manage","printers.view","printers.manage"]);
var cara = new ModuleActor("cara", false, ["tasks.view","tasks.manage"]);
var outsider = new ModuleActor("other", false, ["tasks.view"]);
Task<IReadOnlyList<ModuleUser>> Staff(string permission, CancellationToken token)
    => Task.FromResult<IReadOnlyList<ModuleUser>>(candidate ? [new("ben","Бен"),new("cara",null)] : [new("cara",null)]);
ModuleCall Context(string db, ModuleActor actor) => new(db, new NoBroker())
    { Actor = actor with { Directory = actor.Allows("tasks.manage") ? Staff : null }, StaffDirectory = Staff };
async Task<JsonElement> TaskAction(ModuleActor actor, string action, object input) =>
    await tasks.Actions[action](Context(tasksDb,actor), JsonSerializer.SerializeToElement(input), ct);
async Task<JsonElement> Printer(string action, object input) =>
    await printers.Actions[action](Context(printersDb,ben), JsonSerializer.SerializeToElement(input), ct);

await Prepare(tasksDb, args[0], "modules/Tasks/database/init.sql", "1.3.2",
    "INSERT INTO tickets(description,priority,author_login,author_profile) VALUES('existing','normal','alice','{}')");
await Prepare(printersDb, args[1], "modules/Printers/database/init.sql", "2.3.1",
    "INSERT INTO printers(id,name,source) VALUES('office','Office','simulator')");
var settings = await TaskAction(ben,"assignment-settings",new {});
Check(settings.GetProperty("mode").GetString()=="manual","migration defaults to manual assignment");
await TaskAction(ben,"set-assignment",new { mode="fixed",assignee="ben",revision=1 });
await Throws<ModuleConflictException>(()=>TaskAction(ben,"set-assignment", new { mode="manual",revision=1 }));
await Throws<ModuleInputException>(()=>TaskAction(ben,"set-assignment", new { mode="fixed",assignee="alice",revision=2 }));
async Task<long> Create() => (await TaskAction(alice,"create",new { description="QA",priority="normal" })).GetProperty("id").GetInt64();
long id=await Create();
var detail=await TaskAction(alice,"get",new {id});
Check(detail.GetProperty("ticket").GetProperty("assignee").GetString()=="ben" &&
    detail.GetProperty("history")[1].GetProperty("kind").GetString()=="auto_assignee","ordinary creator, fixed nonadmin assignee and history");
var prior=await TaskAction(alice,"get",new {id=1});
Check(prior.GetProperty("ticket").GetProperty("assignee").ValueKind==JsonValueKind.Null,"pre-upgrade ticket untouched");
candidate=false;
var fallback=await TaskAction(alice,"get",new {id=await Create()});
Check(fallback.GetProperty("ticket").GetProperty("assignee").ValueKind==JsonValueKind.Null,"ineligible assignee fallback");
candidate=true;
var evt=new ModuleEvent(Guid.NewGuid(),"assigned",id.ToString(),"alice",["ben"],DateTimeOffset.UtcNow);
Check(await tasks.CanReadEventAsync(tasksDb,alice,evt,ct) && await tasks.CanReadEventAsync(tasksDb,ben,evt,ct) &&
    !await tasks.CanReadEventAsync(tasksDb,outsider,evt,ct) &&
    !await tasks.CanReadEventAsync(tasksDb,ben with {Permissions=[]},evt,ct),"source object authorization");
await TaskAction(ben,"update",new {id,revision=1,status="in_progress",assignee="ben"});
await TaskAction(ben,"comment",new {id,revision=2,text="Contact author"});
await TaskAction(ben,"update",new {id,revision=3,status="completed",assignee="cara"});
await TaskAction(cara,"update",new {id,revision=4,status="in_progress",assignee=(string?)null});
await TaskAction(cara,"update",new {id,revision=5,status="in_progress",assignee=(string?)null});
Check((string?)await Sql(tasksDb,"SELECT string_agg(kind,',' ORDER BY kind) FROM ac_event_outbox")==
    "assigned,commented,completed,reassigned,reopened,started,unassigned","one committed event per requested transition");
Check((bool)(await Sql(tasksDb,"SELECT bool_and(NOT actor=ANY(recipients)) AND bool_or(kind='assigned' AND recipients=ARRAY['ben']) FROM ac_event_outbox"))!,
    "personal routing excludes actor");
await Sql(tasksDb,"ALTER TABLE ac_event_outbox ADD CHECK(kind<>'commented') NOT VALID");
await Throws<PostgresException>(()=>TaskAction(ben,"comment",new {id,revision=5,text="Should roll back"}));
detail=await TaskAction(alice,"get",new {id});
Check(detail.GetProperty("ticket").GetProperty("revision").GetInt64()==5 &&
    !detail.GetProperty("history").GetRawText().Contains("Should roll back"),"outbox error rolled back comment and ticket revision");
foreach(var state in new[]{"planned_downtime","planned_downtime","unplanned_downtime","in_repair","in_service"})
    await Printer("set-state",new {id="office",state,reason=state=="in_service"?"":"QA"});
await Printer("ingest",new {deviceId="office",source="simulator",observedAt=DateTimeOffset.UtcNow,outcome="observed",printerState="idle"});
Check((string?)await Sql(printersDb,"SELECT string_agg(kind,',' ORDER BY kind) FROM ac_event_outbox WHERE recipients IS NULL")==
    "planned,repair,restored,unavailable","broadcast only on administrative state changes");
Check(await printers.CanReadEventAsync(printersDb,ben,evt with {ObjectId="office"},ct) &&
    !await printers.CanReadEventAsync(printersDb,alice,evt with {ObjectId="office"},ct) &&
    !await printers.CanReadEventAsync(printersDb,ben,evt with {ObjectId="missing"},ct),"printer navigation access");

static string Connection(string variable)
{
    var value = Environment.GetEnvironmentVariable(variable) ?? throw new InvalidOperationException(variable);
    if (new NpgsqlConnectionStringBuilder(value).Database?.StartsWith("rc4_source_test_",StringComparison.Ordinal)!=true)
        throw new InvalidOperationException("Refusing non-test database.");
    return value;
}
static async Task Prepare(string db,string package,string previousInit,string previousVersion,string seed)
{
    using var zip=ZipFile.OpenRead(package);
    async Task<string> Read(string path)
    {
        using var file=new StreamReader(zip.GetEntry(path)!.Open());
        return await file.ReadToEndAsync();
    }
    using var manifest=JsonDocument.Parse(await Read("manifest.json"));
    var root=manifest.RootElement;
    await Sql(db,"BEGIN;"+await Read(root.GetProperty("database").GetString()!)+";ROLLBACK;");
    string migration=root.GetProperty("upgrades").GetProperty(previousVersion).GetString()!;
    await Sql(db,"BEGIN;"+await File.ReadAllTextAsync(previousInit)+";"+seed+";"+await Read(migration)+";COMMIT;");
    Check(true,"fresh package schema and upgrade from "+previousVersion);
}
static async Task<object?> Sql(string connection,string sql)
{
    await using var db=new NpgsqlConnection(connection);
    await db.OpenAsync();
    await using var command=new NpgsqlCommand(sql,db);
    return await command.ExecuteScalarAsync();
}
static void Check(bool value,string description)
{
    if(!value)throw new InvalidOperationException(description);
    Console.WriteLine($"PASS {description}");
}
static async Task Throws<T>(Func<Task<JsonElement>> action) where T:Exception
{
    try { await action(); } catch(T) { Console.WriteLine($"PASS rejected with {typeof(T).Name}"); return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}
sealed class NoBroker : IModuleBroker
{
    public Task<JsonElement> InvokeAsync(string moduleId,string capability,JsonElement input,CancellationToken ct=default)
        => throw new InvalidOperationException("No broker capability required by these business operations.");
}
