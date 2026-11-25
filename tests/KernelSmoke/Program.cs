using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using AdminCore.Contracts;
using AdminCore.Kernel;
using Npgsql;

string Env(string key) => Environment.GetEnvironmentVariable("AC_TEST_" + key)
    ?? throw new InvalidOperationException($"Set AC_TEST_{key} for a dedicated empty test cluster.");
var core = Env("CORE");
var provisioner = Env("PROVISIONER");
if (args.Length < 2) throw new ArgumentException("Expected Notes.acmod path and an empty module directory.");
var packagePath = Path.GetFullPath(args[0]);
var root = Path.GetFullPath(args[1]);
ModuleKernel NewKernel() => new(core, provisioner, root);
var json = JsonSerializer.SerializeToElement(new { });

async Task<T> Scalar<T>(string cs, string sql, params object[] values)
{
    await using var db = new NpgsqlConnection(cs);
    await db.OpenAsync();
    await using var cmd = new NpgsqlCommand(sql, db);
    foreach (var val in values) cmd.Parameters.AddWithValue(val);
    return (T)(await cmd.ExecuteScalarAsync())!;
}

void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine($"PASS {message}");
}

MemoryStream ProbePackage(string id, string migration, string? from = null, string version = "1.0.0", string? upgradeSql = null)
{
    using var original = ZipFile.OpenRead(packagePath);
    using var reader = new StreamReader(original.GetEntry("manifest.json")!.Open());
    var m = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
    m.Remove("upgrades");
    m.Remove("actionPermissions");
    m.Remove("capabilityPermissions");
    m["apiVersion"] = 1;
    m["id"] = id;
    m["permission"] = id + ".use";
    m["capabilities"] = new JsonArray("probe.self");
    if (id != "probe") m["capabilities"] = new JsonArray();
    m["version"] = version;
    if (from is not null)
    {
        m["apiVersion"] = 2;
        m["actionPermissions"] = new JsonObject { ["count"] = "probe.use", ["who"] = "probe.inspect", ["directory"] = "probe.inspect" };
        m["capabilityPermissions"] = new JsonObject { ["probe.self"] = "probe.inspect" };
        m["upgrades"] = new JsonObject { [from] = "database/upgrade.sql" };
    }
    m["backendType"] = id == "probe" ? "KernelSmoke.Probe" : "KernelSmoke.EmptyProbe";
    m["webTag"] = "ac-" + id;
    var output = new MemoryStream();
    using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
    {
        if (from is not null)
        {
            using var sql = new StreamWriter(zip.CreateEntry("database/upgrade.sql").Open());
            sql.Write(upgradeSql);
        }
        foreach (var entry in original.Entries.Where(x => x.Name.Length > 0))
        {
            using var target = zip.CreateEntry(entry.FullName).Open();
            if (entry.FullName == "manifest.json")
                JsonSerializer.Serialize(target, m);
            else if (entry.FullName == (string?)m["backend"])
                target.Write(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location));
            else if (entry.FullName == (string?)m["database"])
            {
                using var writer = new StreamWriter(target);
                writer.Write(migration);
            }
            else
            {
                using var source = entry.Open();
                source.CopyTo(target);
            }
        }
    }
    output.Position = 0;
    return output;
}

if (args.Length == 3 && args[2] == "interrupt")
{
    await using var kernel = NewKernel();
    await kernel.InitializeAsync();
    using var pending = ProbePackage("interrupted", "SELECT pg_sleep(120)");
    await kernel.ImportAsync(pending);
    return;
}

if (args.Length == 3 && args[2] is "before-swap" or "after-swap")
{
    await using var kernel = NewKernel();
    await kernel.InitializeAsync();
    var pause = args[2] == "before-swap" ? 120 : 3;
    using var upgrade = ProbePackage("probe", "SELECT 1", "1.1.0", "1.2.0",
        $"UPDATE probe SET id=id+1; SELECT pg_sleep({pause})");
    await kernel.UpgradeAsync("probe", "1.1.0", upgrade);
    return;
}

var dbCount = "SELECT count(*) FROM pg_database WHERE datname ~ '^acdb_[0-9a-f]{32}$'";
var roleCount = "SELECT count(*) FROM pg_roles WHERE rolname ~ '^acrole_[0-9a-f]{32}$'";
if ((Directory.Exists(root) && Directory.EnumerateFileSystemEntries(root).Any()) ||
    await Scalar<long>(provisioner, dbCount) != 0 || await Scalar<long>(provisioner, roleCount) != 0)
    throw new InvalidOperationException("Use a fresh dedicated test cluster and an empty module directory.");
await using (var kernel = NewKernel())
{
    await kernel.InitializeAsync();
    Assert(kernel.List().Count == 0, "startup without modules");
    await using var notes = File.OpenRead(packagePath);
    await kernel.ImportAsync(notes);
    await kernel.InvokeAsync("notes", "create", JsonSerializer.SerializeToElement(new { text = "Kernel smoke" }), _ => true);
    using var bad = ProbePackage("broken", "CREATE TABLE started (id int); SELECT CAST('invalid' AS int)");
    try { await kernel.ImportAsync(bad); throw new Exception("Invalid migration unexpectedly installed."); }
    catch (KernelException ex) when (ex.StatusCode == 422) { }
    Assert(await Scalar<long>(provisioner, dbCount) == 1 && await Scalar<long>(provisioner, roleCount) == 1 &&
        await Scalar<long>(core, "SELECT count(*) FROM ac_installations") == 1 && Directory.GetDirectories(root).Length == 1,
        "failed migration compensated database, login, journal and package folder");
    using var probe = ProbePackage("probe", "CREATE TABLE probe (id int); INSERT INTO probe VALUES (7)");
    await kernel.ImportAsync(probe);
    async Task<int> ViaBroker() => (await kernel.InvokeAsync("probe", "count", json, _ => true)).GetProperty("count").GetInt32();
    Assert(await ViaBroker() == 1, "independently loaded probe called notes.count through IModuleBroker");
    try { await kernel.InvokeAsync("probe", "count", json, p => p == "probe.use"); throw new Exception("Broker permission ignored."); }
    catch (KernelException ex) when (ex.StatusCode == 403) { Console.WriteLine("PASS broker enforced target module permission"); }
    await kernel.SetEnabledAsync("notes", false);
    try { await ViaBroker(); throw new Exception("Disabled capability ran."); }
    catch (KernelException ex) when (ex.StatusCode == 503) { Console.WriteLine("PASS disabled broker target unavailable"); }
    await kernel.SetEnabledAsync("notes", true);
    Assert(await ViaBroker() == 1, "re-enabled module retained data");

    foreach (var (id, other) in new[] { ("notes", "probe"), ("probe", "notes") })
    {
        var key = await Scalar<Guid>(core, "SELECT install_key FROM ac_installations WHERE module_id=$1", id);
        var otherKey = await Scalar<Guid>(core, "SELECT install_key FROM ac_installations WHERE module_id=$1", other);
        var login = new NpgsqlConnectionStringBuilder(provisioner)
        {
            Database = $"acdb_{key:N}", Username = $"acrole_{key:N}",
            Password = await Scalar<string>(core, "SELECT db_password FROM ac_installations WHERE module_id=$1", id)
        };
        if (login.Host?.StartsWith('/') == true) login.Host = "127.0.0.1";
        Assert(await Scalar<bool>(login.ConnectionString, "SELECT NOT (rolsuper OR rolcreatedb OR rolcreaterole OR rolreplication OR rolbypassrls) FROM pg_roles WHERE rolname=current_user"),
            $"{id} can connect to own DB with ordinary privileges");
        foreach (var forbidden in new[] { $"acdb_{otherKey:N}", new NpgsqlConnectionStringBuilder(core).Database!, "postgres", "template1" })
        {
            login.Database = forbidden;
            try { await Scalar<int>(login.ConnectionString, "SELECT 1"); throw new Exception("Unexpected cross-database access."); }
            catch (PostgresException ex) when (ex.SqlState == "42501")
            { Console.WriteLine($"PASS {id} login denied on {(forbidden.StartsWith("acdb_") ? other : forbidden)} (SQLSTATE 42501)"); }
        }
    }
}

var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet") start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
foreach (var arg in new[] { packagePath, root, "interrupt" }) start.ArgumentList.Add(arg);
using (var child = Process.Start(start)!)
{
    try
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        while (!await Scalar<bool>(provisioner, "SELECT EXISTS(SELECT FROM pg_stat_activity WHERE query='SELECT pg_sleep(120)' AND state='active')"))
        {
            if (child.HasExited) throw new Exception("Interrupted-install child exited before migration.");
            await Task.Delay(100, timeout.Token);
        }
        child.Kill(entireProcessTree: true);
        await child.WaitForExitAsync();
    }
    finally { if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); } }
}

Assert(await Scalar<long>(provisioner, dbCount) == 3 && await Scalar<long>(provisioner, roleCount) == 3 &&
    await Scalar<long>(core, "SELECT count(*) FROM ac_installations WHERE preparing") == 1, "interrupted process left recoverable resources");
await using (var restarted = NewKernel())
{
    await restarted.InitializeAsync();
    Assert(await Scalar<long>(provisioner, dbCount) == 2 && await Scalar<long>(provisioner, roleCount) == 2 &&
        await Scalar<long>(core, "SELECT count(*) FROM ac_installations") == 2 && Directory.GetDirectories(root).Length == 2,
        "restart recovered interrupted import and preserved both installed modules");
    Assert((await restarted.InvokeAsync("probe", "count", json, _ => true)).GetProperty("count").GetInt32() == 1,
        "registry, backend and Notes data survived process restart");

    using var failed = ProbePackage("probe", "SELECT 1", "1.0.0", "1.1.0",
        "UPDATE probe SET id=999; SELECT CAST('invalid' AS int)");
    try { await restarted.UpgradeAsync("probe", "1.0.0", failed); throw new Exception("Invalid upgrade succeeded."); }
    catch (KernelException ex) when (ex.StatusCode == 422) { }
    Assert(restarted.List().Single(x => x.Id == "probe").Version == "1.0.0" && await ProbeValue() == 7,
        "failed upgrade preserved original version and original module data");
    using var success = ProbePackage("probe", "SELECT 1", "1.0.0", "1.1.0", "UPDATE probe SET id=id+1");
    var upgraded = await restarted.UpgradeAsync("probe", "1.0.0", success);
    Assert(upgraded.Version == "1.1.0" && upgraded.ApiVersion == 2 && await ProbeValue() == 8 &&
        upgraded.ActionPermissions["who"] == "probe.inspect", "v1 upgraded to v2 with migrated data and granular permission metadata");

    var actor = new ModuleActor("alice", false, ["probe.use","probe.inspect","notes.use"], "Alice", "Office", "Contact", "Profile",
        (permission, _) => Task.FromResult<IReadOnlyList<ModuleUser>>([new("specialist", "Staff")]));
    var limited = actor with { Permissions = ["probe.use"] };
    await Reject(409, () => restarted.InvokeAsync("probe", "who", json, actor, "1.0.0"), "stale module invocation");
    await Reject(409, () => restarted.ReadAssetAsync("probe", "web", actor, null), "versionless v2 client asset");
    await Reject(403, () => restarted.InvokeAsync("probe", "who", json, limited, "1.1.0"), "v2 action permission");
    await Reject(403, () => restarted.InvokeCapabilityAsync("probe", "probe.self", json, limited, "1.1.0"), "v2 capability permission");
    await Reject(403, () => restarted.InvokeAsync("probe", "count", json, limited, "1.1.0"), "broker target base permission");
    var identity = await restarted.InvokeCapabilityAsync("probe", "probe.self", json, actor, "1.1.0");
    var directory = await restarted.InvokeAsync("probe", "directory", json, actor, "1.1.0");
    Assert(identity.GetString() == "alice:Office" && directory.GetString() == "specialist", "trusted actor/profile and scoped directory in module handlers");
    Assert((await restarted.ReadAssetAsync("probe", "desktop", actor, "1.1.0")).Bytes.Length > 0, "matching version served desktop asset");
}

async Task<int> ProbeValue()
{
    var key = await Scalar<Guid>(core, "SELECT install_key FROM ac_installations WHERE module_id='probe'");
    var cs = new NpgsqlConnectionStringBuilder(provisioner)
    {
        Username = $"acrole_{key:N}", Database = $"acdb_{key:N}",
        Password = await Scalar<string>(core, "SELECT db_password FROM ac_installations WHERE module_id='probe'"),
        Pooling = false
    };
    if (cs.Host?.StartsWith('/') == true) cs.Host = "127.0.0.1";
    return await Scalar<int>(cs.ConnectionString, "SELECT id FROM probe");
}

async Task Reject(int code, Func<Task> action, string check)
{
    try { await action(); throw new Exception("Unexpected success: " + check); }
    catch (KernelException ex) when (ex.StatusCode == code) { Console.WriteLine($"PASS {check} ({code})"); }
}

foreach (var mode in new[] { "before-swap", "after-swap" })
{
    var childStart = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
    if (Path.GetFileNameWithoutExtension(childStart.FileName) == "dotnet") childStart.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
    foreach (var arg in new[] { packagePath, root, mode }) childStart.ArgumentList.Add(arg);
    using var child = Process.Start(childStart)!;
    await using var blocker = new NpgsqlConnection(core);
    await blocker.OpenAsync();
    await using var tx = await blocker.BeginTransactionAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
    try
    {
        async Task Until(string sql)
        {
            while (!await Scalar<bool>(provisioner, sql))
            {
                if (child.HasExited) throw new Exception("Child stopped before upgrade checkpoint.");
                await Task.Delay(50, timeout.Token);
            }
        }
        await Until("SELECT EXISTS(SELECT FROM pg_stat_activity WHERE datname LIKE 'acstage_%' AND wait_event='PgSleep')");
        if (mode == "after-swap")
        {
            await using var hold = new NpgsqlCommand("LOCK TABLE ac_installations IN SHARE MODE", blocker, tx);
            await hold.ExecuteNonQueryAsync(timeout.Token);
            await Until("SELECT EXISTS(SELECT FROM pg_database WHERE datname LIKE 'acprev_%')");
        }
        child.Kill(entireProcessTree: true);
        await child.WaitForExitAsync();
        await tx.RollbackAsync();
    }
    finally { if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync(); } }
    await using var recovered = NewKernel();
    await recovered.InitializeAsync();
    var before = mode == "before-swap";
    Assert(recovered.List().Single(m => m.Id == "probe").Version == (before ? "1.1.0" : "1.2.0") &&
        await ProbeValue() == (before ? 8 : 9) &&
        await Scalar<long>(core, "SELECT count(*) FROM ac_upgrades") == 0 &&
        await Scalar<long>(provisioner, "SELECT count(*) FROM pg_database WHERE datname ~ '^ac(stage|prev)_'") == 0 &&
        Directory.GetDirectories(root).Length == 2, $"process death {mode}: matching code, data, journal and files recovered");
}

await using (var final = NewKernel())
{
    await final.InitializeAsync();
    await Reject(400, () => final.DeleteAsync("probe", "1.2.0", ""), "unconfirmed deletion");
    await Reject(409, () => final.DeleteAsync("probe", "1.1.0", "probe"), "stale deletion");
    await final.DeleteAsync("probe", "1.2.0", "probe");
    Assert(final.List().Single().Id == "notes" && await Scalar<long>(provisioner, dbCount) == 1 &&
        await Scalar<long>(provisioner, roleCount) == 1 && Directory.GetDirectories(root).Length == 1 &&
        (await final.InvokeCapabilityAsync("notes","notes.count",json,_ => true)).GetProperty("count").GetInt32() == 1,
        "confirmed deletion removed only target DB, role, files and registry entry");
}

namespace KernelSmoke
{
    public sealed class Probe : IAdminCoreModule
    {
        public IReadOnlyDictionary<string, ModuleHandler> Actions { get; } = new Dictionary<string, ModuleHandler>
        {
            ["count"] = (call, input, ct) => call.Broker.InvokeAsync("notes", "notes.count", input, ct),
            ["who"] = Self,
            ["directory"] = async (call, _, ct) => JsonSerializer.SerializeToElement((await call.FindUsersAsync("probe.inspect", ct)).Single().Username)
        };
        public IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; } = new Dictionary<string, ModuleHandler> { ["probe.self"] = Self };
        private static Task<JsonElement> Self(ModuleCall call, JsonElement _, CancellationToken ct)
            => Task.FromResult(JsonSerializer.SerializeToElement(call.Actor.Username + ":" + call.Actor.Workplace));
    }

    public sealed class EmptyProbe : IAdminCoreModule
    {
        public IReadOnlyDictionary<string, ModuleHandler> Actions { get; } = new Dictionary<string, ModuleHandler>
            { ["count"] = (call, input, ct) => call.Broker.InvokeAsync("notes", "notes.count", input, ct) };
        public IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; } = new Dictionary<string, ModuleHandler>();
    }
}
