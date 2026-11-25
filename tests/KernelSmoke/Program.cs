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

MemoryStream ProbePackage(string id, string migration)
{
    using var original = ZipFile.OpenRead(packagePath);
    using var reader = new StreamReader(original.GetEntry("manifest.json")!.Open());
    var m = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
    m["id"] = id;
    m["permission"] = id + ".use";
    m["capabilities"] = new JsonArray();
    m["backendType"] = "KernelSmoke.Probe";
    m["webTag"] = "ac-" + id;
    var output = new MemoryStream();
    using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
    {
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
    using var probe = ProbePackage("probe", "CREATE TABLE probe (id int)");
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
}

namespace KernelSmoke
{
    public sealed class Probe : IAdminCoreModule
    {
        public IReadOnlyDictionary<string, ModuleHandler> Actions { get; } = new Dictionary<string, ModuleHandler>
        {
            ["count"] = (call, input, ct) => call.Broker.InvokeAsync("notes", "notes.count", input, ct)
        };
        public IReadOnlyDictionary<string, ModuleHandler> Capabilities { get; } = new Dictionary<string, ModuleHandler>();
    }
}
