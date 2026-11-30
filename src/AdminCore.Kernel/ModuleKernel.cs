using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdminCore.Contracts;
using Npgsql;

namespace AdminCore.Kernel;

public sealed partial class ModuleKernel(string coreConnection, string provisionerConnection, string moduleRoot) : IAsyncDisposable
{
    private sealed record Installed(Guid Key, Manifest Manifest, string Password, string Hash, bool Enabled, bool Preparing, Guid? AssetKey = null)
    {
        internal ModuleInfo Info(bool loaded) => new(Manifest.Id, Manifest.Name, Manifest.Version, Manifest.ApiVersion,
            Manifest.Permission, Enabled, Enabled && loaded, Manifest.WebTag, Manifest.DesktopType, Hash, Manifest.Capabilities.ToArray())
            {
                Icon = Manifest.Icon ?? "module",
                Features = Manifest.Features?.ToArray() ?? [],
                PermissionLabels = Manifest.PermissionLabels?.ToDictionary() ?? new(),
                DesktopContract = Manifest.DesktopContract,
                ShowInMenu = Manifest.ShowInMenu,
                ShellExtensions = Manifest.ShellExtensions?.ToArray() ?? [],
                ActionPermissions = Manifest.ActionPermissions?.ToDictionary() ?? new(),
                CapabilityPermissions = Manifest.CapabilityPermissions?.ToDictionary() ?? new()
            };
    }

    private sealed record Runtime(Installed Installation, AssemblyLoadContext? Context = null,
        IReadOnlyDictionary<string, ModuleHandler>? Actions = null, IReadOnlyDictionary<string, ModuleHandler>? Capabilities = null,
        IModuleEventSource? EventSource = null, IModuleEventSink? EventSink = null);

    private readonly string root = Path.GetFullPath(moduleRoot);
    private readonly Provisioner provisioner = new(provisionerConnection);
    private readonly SemaphoreSlim operation = new(1, 1);
    private volatile Dictionary<string, Runtime> catalog = new(StringComparer.Ordinal);
    private NpgsqlConnection? hostLock;

    private string Folder(Guid key) => Path.Combine(root, key.ToString("N"));

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        if (hostLock is not null) throw new InvalidOperationException("Kernel is already initialized.");
        Directory.CreateDirectory(root);
        var lockCs = new NpgsqlConnectionStringBuilder(coreConnection) { Pooling = false, KeepAlive = 30 };
        var owner = new NpgsqlConnection(lockCs.ConnectionString);
        try
        {
            await owner.OpenAsync(ct);
            await using var leadership = new NpgsqlCommand("SELECT pg_try_advisory_lock(17185285, 1)", owner);
            if (!Equals(await leadership.ExecuteScalarAsync(ct), true))
                throw new InvalidOperationException("Another AdminCore kernel is using this database.");
            await Provisioner.Execute(owner, """
                CREATE TABLE IF NOT EXISTS ac_installations (
                    module_id text PRIMARY KEY, install_key uuid UNIQUE NOT NULL, manifest text NOT NULL,
                    db_password text NOT NULL, desktop_sha256 text NOT NULL, enabled boolean NOT NULL,
                    preparing boolean NOT NULL, imported_at timestamptz NOT NULL DEFAULT now()
                );
                ALTER TABLE ac_installations ADD COLUMN IF NOT EXISTS asset_key uuid;
                ALTER TABLE ac_installations ADD COLUMN IF NOT EXISTS initial_permissions text[] NOT NULL DEFAULT '{}';
                CREATE TABLE IF NOT EXISTS ac_upgrades (
                    install_key uuid PRIMARY KEY REFERENCES ac_installations(install_key), stage_key uuid UNIQUE NOT NULL,
                    previous_folder uuid NOT NULL, manifest text NOT NULL, desktop_sha256 text NOT NULL
                )
                """, ct);
            await RecoverUpgradesAsync(owner, ct);
            var stored = new List<Installed>();
            await using (var cmd = new NpgsqlCommand("SELECT install_key, manifest, db_password, desktop_sha256, enabled, preparing, asset_key FROM ac_installations ORDER BY module_id", owner))
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                    stored.Add(new(reader.GetGuid(0), Manifest.Parse(reader.GetString(1)), reader.GetString(2),
                        reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5), reader.IsDBNull(6) ? null : reader.GetGuid(6)));
            }
            foreach (var item in stored)
            {
                if (item.Preparing)
                {
                    try { await CompensateAsync(item, ct); }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    { Console.Error.WriteLine($"Pending import cleanup for {item.Manifest.Id}. Retry after resolving database or filesystem access."); }
                    continue;
                }
                var runtime = new Runtime(item);
                if (item.Enabled && !unresolved.Contains(item.Key))
                {
                    try { runtime = await LoadReadyAsync(item, ct); }
                    catch (Exception) when (!ct.IsCancellationRequested)
                    { Console.Error.WriteLine($"Installed module {item.Manifest.Id} is unavailable. Check its files and database."); }
                }
                SetRuntime(runtime);
            }
            hostLock = owner;
        }
        catch { await owner.DisposeAsync(); throw; }
    }

    public IReadOnlyList<ModuleInfo> List() => catalog.Values.Select(r => r.Installation.Info(r.Context is not null))
        .OrderBy(m => m.Id, StringComparer.Ordinal).ToArray();

    public async Task<ModuleInfo> ImportAsync(Stream zip, CancellationToken ct = default)
    {
        var package = await Package.ReadAsync(zip, ct);
        await operation.WaitAsync(ct);
        try
        {
            await CheckOwnerAsync(ct);
            var m = package.Manifest;
            if (catalog.ContainsKey(m.Id)) throw new KernelException(409, "Module is already installed.");
            if (catalog.Values.Any(x => x.Installation.Manifest.WebTag == m.WebTag))
                throw new KernelException(409, "Web component name is already registered.");
            var key = Guid.NewGuid();
            var item = new Installed(key, m, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), package.DesktopHash, true, true);
            var dir = Folder(key);
            if (Directory.Exists(dir)) throw new KernelException(409, "Installation resource already exists.");
            await using var db = new NpgsqlConnection(coreConnection);
            await db.OpenAsync(ct);
            await using var journal = new NpgsqlCommand("""
                INSERT INTO ac_installations(module_id,install_key,manifest,db_password,desktop_sha256,enabled,preparing)
                VALUES ($1,$2,$3,$4,$5,true,true) ON CONFLICT DO NOTHING
                """, db);
            journal.Parameters.AddWithValue(m.Id);
            journal.Parameters.AddWithValue(key);
            journal.Parameters.AddWithValue(package.ManifestJson);
            journal.Parameters.AddWithValue(item.Password);
            journal.Parameters.AddWithValue(item.Hash);
            if (await journal.ExecuteNonQueryAsync(ct) != 1)
                throw new KernelException(409, "Module is installed or has a pending installation.");

            Runtime? runtime = null;
            try
            {
                await package.WriteAsync(dir, ct);
                runtime = LoadBackend(item with { Preparing = false });
                var migration = Encoding.UTF8.GetString(package.Files["database.sql"]).TrimStart('\uFEFF');
                await provisioner.CreateAsync(item.Key, item.Password, migration, ct);
                // The journal flip is the commit point. The catalog is a projection rebuilt on restart.
                await using var publish = new NpgsqlCommand("UPDATE ac_installations SET preparing=false,initial_permissions=$2 WHERE install_key=$1 AND preparing", db);
                publish.Parameters.AddWithValue(key);
                publish.Parameters.AddWithValue(m.InitialPermissions ?? []);
                await PublishRegistrationAsync(publish, m, upgrading:false, ct);
                SetRuntime(runtime);
                return runtime.Installation.Info(true);
            }
            catch (Exception ex)
            {
                runtime?.Context?.Unload();
                try { await CompensateAsync(item, CancellationToken.None); }
                catch (Exception) { Console.Error.WriteLine($"Deferred installation cleanup for {m.Id}. Inspect the journal and restart."); }
                if (ex is KernelException or OperationCanceledException) throw;
                throw new KernelException(422, "Module initialization failed. Check migration, package and provisioning access.", ex);
            }
        }
        finally { operation.Release(); }
    }

    // Host account policy and catalog publication commit together in the core database.
    public Func<NpgsqlConnection, string[], bool, CancellationToken, Task>? ApplyInitialPermissions { private get; init; }

    private async Task PublishRegistrationAsync(NpgsqlCommand command, Manifest manifest, bool upgrading, CancellationToken ct)
    {
        var db = command.Connection!;
        await using var transaction = await db.BeginTransactionAsync(ct);
        command.Transaction = transaction;
        if (manifest.InitialPermissions is { Length: > 0 } defaults && ApplyInitialPermissions is not null)
            await ApplyInitialPermissions(db, defaults, upgrading, ct);
        if (await command.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Installation journal changed.");
        await transaction.CommitAsync(ct);
    }

    private async Task CompensateAsync(Installed item, CancellationToken ct)
    {
        // Re-read on a fresh connection after an ambiguous commit response.
        await using var db = new NpgsqlConnection(coreConnection);
        await db.OpenAsync(ct);
        await using var check = new NpgsqlCommand("SELECT preparing FROM ac_installations WHERE install_key=$1", db);
        check.Parameters.AddWithValue(item.Key);
        if (!Equals(await check.ExecuteScalarAsync(ct), true)) return;
        await provisioner.RemoveOwnedAsync(item.Key, item.Password, ct);
        var dir = Folder(item.AssetKey ?? item.Key);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        await using var done = new NpgsqlCommand("DELETE FROM ac_installations WHERE install_key=$1 AND preparing", db);
        done.Parameters.AddWithValue(item.Key);
        await done.ExecuteNonQueryAsync(ct);
    }

    private async Task CheckOwnerAsync(CancellationToken ct)
    {
        if (hostLock is null) throw new InvalidOperationException("Kernel is not initialized.");
        try
        {
            await using var check = new NpgsqlCommand("SELECT 1", hostLock);
            await check.ExecuteScalarAsync(ct);
        }
        catch (NpgsqlException ex) { throw new KernelException(503, "Kernel database session was interrupted. Restart the server.", ex); }
    }

    private Runtime LoadBackend(Installed item)
    {
        var context = new AssemblyLoadContext($"AdminCore:{item.Manifest.Id}:{item.Key}", isCollectible: true);
        try
        {
            using var backend = File.OpenRead(Path.Combine(Folder(item.AssetKey ?? item.Key), "backend.dll"));
            var assembly = context.LoadFromStream(backend);
            var type = assembly.GetType(item.Manifest.BackendType, throwOnError: true)!;
            if (Activator.CreateInstance(type) is not IAdminCoreModule plugin)
                throw new KernelException(400, "Backend does not implement the module contract.");
            if (item.Manifest.ReferenceProviders is { Length: > 0 } && plugin is not IReferenceModule)
                throw new KernelException(400, "A reference provider must implement the reference-aware module contract.");
            var actions = plugin.Actions.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
            var capabilities = plugin.Capabilities.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
            if (actions.Count == 0 || actions.Any(x => !Manifest.OperationName(x.Key) || x.Value is null) ||
                capabilities.Any(x => x.Value is null) ||
                (item.Manifest.ApiVersion == 2 && !actions.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(item.Manifest.ActionPermissions!.Keys)) ||
                !capabilities.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(item.Manifest.Capabilities))
                throw new KernelException(400, "Backend registration differs from the manifest or contains invalid actions.");
            if ((item.Manifest.EventTypes is { Length: > 0 }) != (plugin is IModuleEventSource) ||
                item.Manifest.ReceivesEvents != (plugin is IModuleEventSink))
                throw new KernelException(400, "Event registration differs from the module contract.");
            return new(item, context, actions, capabilities, plugin as IModuleEventSource, plugin as IModuleEventSink);
        }
        catch (Exception ex)
        {
            context.Unload();
            if (ex is KernelException) throw;
            throw new KernelException(400, "Backend assembly or entry type could not be loaded.", ex);
        }
    }

    private async Task<Runtime> LoadReadyAsync(Installed item, CancellationToken ct)
    {
        var dir = Folder(item.AssetKey ?? item.Key);
        if (!File.Exists(Path.Combine(dir, "web.js"))) throw new KernelException(503, "Module web component is missing.");
        await using var desktop = File.OpenRead(Path.Combine(dir, "desktop.dll"));
        if (Convert.ToHexStringLower(await SHA256.HashDataAsync(desktop, ct)) != item.Hash)
            throw new KernelException(503, "Module desktop component integrity check failed.");
        await using var connection = new NpgsqlConnection(provisioner.ModuleConnection(item.Key, item.Password));
        await connection.OpenAsync(ct);
        return LoadBackend(item);
    }

    private void SetRuntime(Runtime runtime) =>
        catalog = new Dictionary<string, Runtime>(catalog, StringComparer.Ordinal) { [runtime.Installation.Manifest.Id] = runtime };

    public async Task<ModuleInfo> SetEnabledAsync(string id, bool enabled, CancellationToken ct = default)
    {
        await operation.WaitAsync(ct);
        try
        {
            await CheckOwnerAsync(ct);
            if (!catalog.TryGetValue(id, out var old)) throw new KernelException(404, "Module is not installed.");
            EnsureSettled(old);
            if (old.Installation.Enabled == enabled && (!enabled || old.Context is not null))
                return old.Installation.Info(old.Context is not null);
            var item = old.Installation with { Enabled = enabled };
            Runtime next;
            try { next = enabled ? await LoadReadyAsync(item, ct) : new Runtime(item); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            { throw new KernelException(503, "Module cannot be enabled. Check its components and database.", ex); }
            try
            {
                await using var db = new NpgsqlConnection(coreConnection);
                await db.OpenAsync(ct);
                await using var update = new NpgsqlCommand("UPDATE ac_installations SET enabled=$1 WHERE install_key=$2 AND NOT preparing", db);
                update.Parameters.AddWithValue(enabled);
                update.Parameters.AddWithValue(item.Key);
                if (await update.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Installation missing.");
                SetRuntime(next);
            }
            catch { next.Context?.Unload(); throw; }
            old.Context?.Unload();
            return item.Info(next.Context is not null);
        }
        finally { operation.Release(); }
    }

    private Runtime Require(string id, Func<string, bool> hasPermission, string? expectedVersion, bool broker = false)
    {
        if (!catalog.TryGetValue(id, out var r)) throw new KernelException(404, "Module is not installed.");
        if (!hasPermission(r.Installation.Manifest.Permission)) throw new KernelException(403, "Module permission required.");
        if (!r.Installation.Enabled || r.Context is null) throw new KernelException(503, "Module is disabled or unavailable.");
        if (expectedVersion is not null || (!broker && r.Installation.Manifest.ApiVersion >= 2))
            MatchVersion(r, expectedVersion);
        return r;
    }

    public ModuleAsset GetAsset(string id, string kind, Func<string, bool> hasPermission)
    {
        operation.Wait();
        try { return ResolveAsset(Require(id, hasPermission, null), kind); }
        finally { operation.Release(); }
    }

    public ModuleAsset GetAsset(string id, string kind, ModuleActor actor, string? expectedVersion)
    {
        operation.Wait();
        try { return ResolveAsset(Require(id, actor.Allows, expectedVersion), kind); }
        finally { operation.Release(); }
    }

    public async Task<ModuleContent> ReadAssetAsync(string id, string kind, ModuleActor actor, string? expectedVersion,
        CancellationToken ct = default, int desktopContract = 1)
    {
        await operation.WaitAsync(ct);
        try
        {
            var runtime = Require(id, actor.Allows, expectedVersion);
            if (kind == "desktop" && desktopContract < runtime.Installation.Manifest.DesktopContract)
                throw new KernelException(426, "Потрібно оновити AdminCore Desktop.");
            var asset = ResolveAsset(runtime, kind);
            return new(await File.ReadAllBytesAsync(asset.Path, ct), asset.ContentType);
        }
        finally { operation.Release(); }
    }

    private ModuleAsset ResolveAsset(Runtime r, string kind)
    {
        var dir = Folder(r.Installation.AssetKey ?? r.Installation.Key);
        var asset = kind switch
        {
            "web" => new ModuleAsset(Path.Combine(dir, "web.js"), "text/javascript; charset=utf-8"),
            "desktop" => new ModuleAsset(Path.Combine(dir, "desktop.dll"), "application/octet-stream"),
            _ => throw new KernelException(404, "Unknown client component.")
        };
        return File.Exists(asset.Path) ? asset : throw new KernelException(503, "Module component missing.");
    }

    public Task<JsonElement> InvokeAsync(string id, string action, JsonElement input, Func<string, bool> hasPermission,
        CancellationToken ct = default) => DispatchAsync(id, action, input, hasPermission, false, null, null, ct);

    public Task<JsonElement> InvokeCapabilityAsync(string id, string capability, JsonElement input, Func<string, bool> hasPermission,
        CancellationToken ct = default) => DispatchAsync(id, capability, input, hasPermission, true, null, null, ct);

    public Task<JsonElement> InvokeAsync(string id, string action, JsonElement input, ModuleActor actor,
        string? expectedVersion, CancellationToken ct = default)
        => DispatchAsync(id, action, input, actor.Allows, false, actor, expectedVersion, ct);

    public Task<JsonElement> InvokeCapabilityAsync(string id, string capability, JsonElement input, ModuleActor actor,
        string? expectedVersion, CancellationToken ct = default)
        => DispatchAsync(id, capability, input, actor.Allows, true, actor, expectedVersion, ct);

    private async Task<JsonElement> DispatchAsync(string id, string name, JsonElement input, Func<string, bool> hasPermission,
        bool capability, ModuleActor? actor, string? expectedVersion, CancellationToken ct)
    {
        await operation.WaitAsync(ct);
        try { return await CallAsync(id, name, input, hasPermission, capability, 0, actor, expectedVersion, ct); }
        finally { operation.Release(); }
    }

    private sealed class Broker(ModuleKernel kernel, Func<string, bool> permits, int depth, ModuleActor? actor) : IModuleBroker
    {
        public IReadOnlyList<EventCategory> EventCategories() => kernel.Categories(permits);
        public Task<bool> CanReadEventAsync(string source, Guid installation, ModuleEvent item, CancellationToken ct)
            => actor is null ? Task.FromResult(false) : kernel.CanReadEvent(source, installation, item, actor, ct);
        public IReadOnlyList<ReferenceProviderInfo> ListReferenceProviders()
            => kernel.Providers(permits).Select(p => new ReferenceProviderInfo(p.Module.Id, p.Provider.EntityType, p.Provider.DisplayName)
                { CategoryName = p.Provider.CategoryName ?? p.Provider.DisplayName, Icon = p.Provider.Icon ?? "module" }).ToArray();
        public Task<IReadOnlyList<ModuleReference>> SearchReferencesAsync(string query, CancellationToken ct = default)
            => kernel.SearchReferences(query, permits, depth, actor, ct);
        public Task<IReadOnlyList<ModuleReference>> SearchReferencesAsync(string query, string moduleId, string entityType, CancellationToken ct = default)
            => kernel.SearchReferences(query, permits, depth, actor, ct, new(moduleId, entityType));
        public Task<ModuleReference> ResolveReferenceAsync(ReferenceKey key, CancellationToken ct = default)
            => kernel.ResolveReference(key, permits, depth, actor, ct);
        public Task<JsonElement> InvokeAsync(string moduleId, string capability, JsonElement input, CancellationToken ct = default)
            => kernel.CallAsync(moduleId, capability, input, permits, true, depth, actor, null, ct);
        public Task<JsonElement> InvokeAsync(string moduleId, string capability, JsonElement input, string expectedVersion, CancellationToken ct = default)
            => kernel.CallAsync(moduleId, capability, input, permits, true, depth, actor, expectedVersion, ct);
    }

    private async Task<JsonElement> CallAsync(string id, string name, JsonElement input, Func<string, bool> hasPermission,
        bool capability, int depth, ModuleActor? actor, string? expectedVersion, CancellationToken ct)
    {
        if (depth > 12) throw new KernelException(409, "Capability invocation depth exceeded.");
        var r = Require(id, hasPermission, expectedVersion, broker: depth > 0 && actor is not null);
        var table = capability ? r.Capabilities! : r.Actions!;
        if (!table.TryGetValue(name, out var handler)) throw new KernelException(404, "Module operation is not registered.");
        var m = r.Installation.Manifest;
        if (m.ApiVersion == 2 && !hasPermission((capability ? m.CapabilityPermissions! : m.ActionPermissions!)[name]))
            throw new KernelException(403, "Operation permission required.");
        var call = new ModuleCall(provisioner.ModuleConnection(r.Installation.Key, r.Installation.Password),
            new Broker(this, hasPermission, depth + 1, actor)) {
                Actor = actor ?? new("", false, []),
                StaffDirectory = (permission, token) => Staff(m, permission, token)
            };
        try { return await handler(call, input, ct); }
        catch (ModuleInputException ex) { throw new KernelException(400, ex.Message, ex); }
        catch (ModuleForbiddenException ex) { throw new KernelException(403, ex.Message, ex); }
        catch (ModuleNotFoundException ex) { throw new KernelException(404, ex.Message, ex); }
        catch (ModuleConflictException ex) { throw new KernelException(409, ex.Message, ex); }
        catch (Exception ex) when (ex is not OperationCanceledException and not KernelException)
        { throw new KernelException(503, "Module operation failed.", ex); }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var runtime in catalog.Values) runtime.Context?.Unload();
        if (hostLock is not null) await hostLock.DisposeAsync();
        operation.Dispose();
    }
}
