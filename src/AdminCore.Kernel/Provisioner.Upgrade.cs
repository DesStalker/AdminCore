using Npgsql;

namespace AdminCore.Kernel;

internal sealed partial class Provisioner
{
    internal static string Stage(Guid stage) => $"acstage_{stage:N}";
    internal static string Previous(Guid stage) => $"acprev_{stage:N}";

    private static async Task<bool> OwnsDatabaseAsync(NpgsqlConnection pg, Guid key, string database, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            SELECT r.rolname::text, shobj_description(r.oid,'pg_authid')
            FROM pg_database d JOIN pg_roles r ON d.datdba=r.oid WHERE datname=$1
            """, pg);
        cmd.Parameters.AddWithValue(database);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        if (!await rows.ReadAsync(ct)) return false;
        if (rows.GetString(0) != Role(key) || rows.IsDBNull(1) || rows.GetString(1) != Marker(key))
            throw new InvalidOperationException("Upgrade database ownership does not match the installation.");
        return true;
    }

    private static async Task FreezeAsync(NpgsqlConnection pg, string database, Guid key, CancellationToken ct)
    {
        await Execute(pg, $"ALTER DATABASE {database} ALLOW_CONNECTIONS false", ct);
        // The kernel lock has drained requests. Close any idle module-side pools
        // before using this database as a template or renaming it.
        await using var drain = new NpgsqlCommand("SELECT pg_terminate_backend(pid,5000) FROM pg_stat_activity WHERE datname=$1 AND usename=$2", pg);
        drain.Parameters.AddWithValue(database);
        drain.Parameters.AddWithValue(Role(key));
        await drain.ExecuteNonQueryAsync(ct);
    }

    internal async Task MigrateCloneAsync(Guid key, Guid stageKey, string password, string sql, CancellationToken ct)
    {
        var db = Db(key);
        var stage = Stage(stageKey);
        var previous = Previous(stageKey);
        await using var pg = new NpgsqlConnection(connection);
        await pg.OpenAsync(ct);
        if (!await OwnsDatabaseAsync(pg, key, db, ct) || await OwnsDatabaseAsync(pg, key, stage, ct) ||
            await OwnsDatabaseAsync(pg, key, previous, ct))
            throw new InvalidOperationException("Unexpected upgrade database names.");
        using var oldPool = new NpgsqlConnection(ModuleConnection(key, password));
        NpgsqlConnection.ClearPool(oldPool);
        await FreezeAsync(pg, db, key, ct);
        await Execute(pg, $"CREATE DATABASE {stage} OWNER {Role(key)} TEMPLATE {db} ALLOW_CONNECTIONS false", ct);
        await using (var tx = await pg.BeginTransactionAsync(ct))
        {
            await Execute(pg, $"REVOKE ALL ON DATABASE {stage} FROM PUBLIC", ct);
            await Execute(pg, $"ALTER DATABASE {stage} ALLOW_CONNECTIONS true", ct);
            await tx.CommitAsync(ct);
        }
        var clone = new NpgsqlConnectionStringBuilder(ModuleConnection(key, password)) { Database = stage, Pooling = false };
        await using (var module = new NpgsqlConnection(clone.ConnectionString))
        {
            await module.OpenAsync(ct);
            await using var schema = await module.BeginTransactionAsync(ct);
            await Execute(module, sql, ct);
            await schema.CommitAsync(ct);
        }
        await FreezeAsync(pg, stage, key, ct);
        // Both renames are a single PostgreSQL catalog transaction. The existence
        // of "previous" is a durable decision bit for recovery on a new connection.
        await using var swap = await pg.BeginTransactionAsync(ct);
        await Execute(pg, $"ALTER DATABASE {db} RENAME TO {previous}", ct);
        await Execute(pg, $"ALTER DATABASE {stage} RENAME TO {db}", ct);
        await Execute(pg, $"ALTER DATABASE {db} ALLOW_CONNECTIONS true", ct);
        await swap.CommitAsync(ct);
    }

    internal async Task<bool> HasPreviousAsync(Guid key, Guid stage, CancellationToken ct)
    {
        await using var pg = new NpgsqlConnection(connection);
        await pg.OpenAsync(ct);
        return await OwnsDatabaseAsync(pg, key, Previous(stage), ct);
    }

    internal async Task FinishCloneAsync(Guid key, Guid stageKey, bool committed, CancellationToken ct)
    {
        var discard = committed ? Previous(stageKey) : Stage(stageKey);
        await using var pg = new NpgsqlConnection(connection);
        await pg.OpenAsync(ct);
        if (!await OwnsDatabaseAsync(pg, key, Db(key), ct))
            throw new InvalidOperationException("Original database missing during recovery.");
        if (await OwnsDatabaseAsync(pg, key, discard, ct))
            await Execute(pg, $"DROP DATABASE {discard} WITH (FORCE)", ct);
        await Execute(pg, $"ALTER DATABASE {Db(key)} ALLOW_CONNECTIONS true", ct);
    }
}
