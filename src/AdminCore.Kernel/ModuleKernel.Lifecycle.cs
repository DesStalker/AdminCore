using System.Runtime.ExceptionServices;
using System.Text;
using Npgsql;

namespace AdminCore.Kernel;

public sealed partial class ModuleKernel
{
    private sealed record Upgrade(Guid Key, Guid Stage, Guid PreviousFolder, string ManifestJson, string Hash);
    private readonly HashSet<Guid> unresolved = [];

    private static void MatchVersion(Runtime runtime, string? version)
    {
        if (!string.Equals(runtime.Installation.Manifest.Version, version, StringComparison.Ordinal))
            throw new KernelException(409, "Module version changed or was not supplied. Refresh the module catalog.");
    }

    private void EnsureSettled(Runtime runtime)
    {
        if (unresolved.Contains(runtime.Installation.Key))
            throw new KernelException(503, "Module lifecycle recovery is pending. Check storage and restart the server.");
    }

    private Runtime ManagementTarget(string id, string expectedVersion)
    {
        if (!catalog.TryGetValue(id, out var runtime)) throw new KernelException(404, "Module is not installed.");
        EnsureSettled(runtime);
        MatchVersion(runtime, expectedVersion);
        return runtime;
    }

    public async Task<ModuleInfo> UpgradeAsync(string id, string expectedVersion, Stream zip, CancellationToken ct = default)
    {
        var package = await Package.ReadAsync(zip, ct);
        await operation.WaitAsync(ct);
        try
        {
            await CheckOwnerAsync(ct);
            var old = ManagementTarget(id, expectedVersion);
            var m = package.Manifest;
            if (m.Id != id || Version.Parse(m.Version) <= Version.Parse(expectedVersion) ||
                m.ApiVersion < old.Installation.Manifest.ApiVersion ||
                m.Upgrades is null || !m.Upgrades.ContainsKey(expectedVersion))
                throw new KernelException(409, "Package must target this module, advance its version and include a migration from the installed version.");
            if (catalog.Any(x => x.Key != id && x.Value.Installation.Manifest.WebTag == m.WebTag))
                throw new KernelException(409, "Web component name is already registered.");

            var prior = old.Installation;
            var u = new Upgrade(prior.Key, Guid.NewGuid(), prior.AssetKey ?? prior.Key, package.ManifestJson, package.DesktopHash);
            var dir = Folder(u.Stage);
            if (Directory.Exists(dir)) throw new KernelException(409, "Upgrade directory exists.");
            var updated = prior with { Manifest = m, Hash = u.Hash, AssetKey = u.Stage };
            await using var db = new NpgsqlConnection(coreConnection);
            await db.OpenAsync(ct);
            await using var start = new NpgsqlCommand("""
                INSERT INTO ac_upgrades(install_key,stage_key,previous_folder,manifest,desktop_sha256)
                VALUES($1,$2,$3,$4,$5)
                """, db);
            start.Parameters.AddWithValue(u.Key);
            start.Parameters.AddWithValue(u.Stage);
            start.Parameters.AddWithValue(u.PreviousFolder);
            start.Parameters.AddWithValue(u.ManifestJson);
            start.Parameters.AddWithValue(u.Hash);
            await start.ExecuteNonQueryAsync(ct);

            Runtime? next = null;
            Exception? failure = null;
            try
            {
                await package.WriteAsync(dir, ct);
                next = LoadBackend(updated);
                var migration = Encoding.UTF8.GetString(package.Files[$"upgrade-{expectedVersion}.sql"]).TrimStart('\uFEFF');
                await provisioner.MigrateCloneAsync(prior.Key, u.Stage, prior.Password, migration, ct);
            }
            catch (Exception ex) { failure = ex; }

            bool committed;
            try { committed = await SettleUpgradeAsync(u, CancellationToken.None); }
            catch (Exception ex)
            {
                next?.Context?.Unload();
                old.Context?.Unload();
                unresolved.Add(u.Key);
                SetRuntime(new Runtime(prior));
                throw new KernelException(503, "Upgrade recovery is pending. Check storage and restart the server.", ex);
            }
            if (!committed)
            {
                next?.Context?.Unload();
                if (failure is KernelException or OperationCanceledException) ExceptionDispatchInfo.Throw(failure);
                throw new KernelException(422, "Upgrade failed. The previous module and database were retained.", failure);
            }
            old.Context?.Unload();
            if (!updated.Enabled) { next?.Context?.Unload(); next = new Runtime(updated); }
            SetRuntime(next!);
            return updated.Info(next!.Context is not null);
        }
        finally { operation.Release(); }
    }

    private async Task RecoverUpgradesAsync(NpgsqlConnection db, CancellationToken ct)
    {
        var pending = new List<Upgrade>();
        await using (var cmd = new NpgsqlCommand("SELECT install_key,stage_key,previous_folder,manifest,desktop_sha256 FROM ac_upgrades", db))
        await using (var rows = await cmd.ExecuteReaderAsync(ct))
            while (await rows.ReadAsync(ct))
                pending.Add(new(rows.GetGuid(0), rows.GetGuid(1), rows.GetGuid(2), rows.GetString(3), rows.GetString(4)));
        foreach (var u in pending)
        {
            try { await SettleUpgradeAsync(u, ct); }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                unresolved.Add(u.Key);
                Console.Error.WriteLine($"Upgrade recovery deferred for installation {u.Key}.");
            }
        }
    }

    private async Task<bool> SettleUpgradeAsync(Upgrade u, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(coreConnection);
        await db.OpenAsync(ct);
        await using var status = new NpgsqlCommand("SELECT asset_key IS NOT DISTINCT FROM $2 FROM ac_installations WHERE install_key=$1", db);
        status.Parameters.AddWithValue(u.Key);
        status.Parameters.AddWithValue(u.Stage);
        var published = Equals(true, await status.ExecuteScalarAsync(ct));
        var committed = published || await provisioner.HasPreviousAsync(u.Key, u.Stage, ct);
        if (committed && !published)
        {
            var manifest = Manifest.Parse(u.ManifestJson);
            await using var publish = new NpgsqlCommand("UPDATE ac_installations SET manifest=$1,desktop_sha256=$2,asset_key=$3,initial_permissions=$5 WHERE install_key=$4 AND NOT preparing", db);
            publish.Parameters.AddWithValue(u.ManifestJson);
            publish.Parameters.AddWithValue(u.Hash);
            publish.Parameters.AddWithValue(u.Stage);
            publish.Parameters.AddWithValue(u.Key);
            publish.Parameters.AddWithValue(manifest.InitialPermissions ?? []);
            await PublishRegistrationAsync(publish, manifest, upgrading:true, ct);
        }
        await provisioner.FinishCloneAsync(u.Key, u.Stage, committed, ct);
        var discard = Folder(committed ? u.PreviousFolder : u.Stage);
        if (Directory.Exists(discard)) Directory.Delete(discard, true);
        await using var finish = new NpgsqlCommand("DELETE FROM ac_upgrades WHERE install_key=$1 AND stage_key=$2", db);
        finish.Parameters.AddWithValue(u.Key);
        finish.Parameters.AddWithValue(u.Stage);
        await finish.ExecuteNonQueryAsync(ct);
        return committed;
    }

    public async Task DeleteAsync(string id, string expectedVersion, string confirmation, CancellationToken ct = default)
    {
        if (id != confirmation) throw new KernelException(400, "Type the exact module id to confirm deletion of its data.");
        await operation.WaitAsync(ct);
        try
        {
            await CheckOwnerAsync(ct);
            var target = ManagementTarget(id, expectedVersion);
            await using var db = new NpgsqlConnection(coreConnection);
            await db.OpenAsync(ct);
            await using var intent = new NpgsqlCommand("UPDATE ac_installations SET preparing=true,enabled=false WHERE install_key=$1", db);
            intent.Parameters.AddWithValue(target.Installation.Key);
            try
            {
                if (await intent.ExecuteNonQueryAsync(ct) != 1) throw new InvalidOperationException("Installation disappeared.");
            }
            catch
            {
                unresolved.Add(target.Installation.Key);
                SetRuntime(new Runtime(target.Installation));
                target.Context?.Unload();
                throw;
            }
            var remaining = new Dictionary<string, Runtime>(catalog, StringComparer.Ordinal);
            remaining.Remove(id);
            catalog = remaining;
            target.Context?.Unload();
            try { await CompensateAsync(target.Installation, CancellationToken.None); }
            catch (Exception ex) { throw new KernelException(503, "Removal recorded. Resource cleanup will retry on restart.", ex); }
        }
        finally { operation.Release(); }
    }
}
