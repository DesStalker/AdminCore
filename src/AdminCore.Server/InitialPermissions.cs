using AdminCore.Kernel;
using Npgsql;

namespace AdminCore.Server;

internal sealed record InitialDecision(string Username, string Permission, bool? Grant);

internal sealed partial class Accounts
{
    private static async Task LockAccountsAsync(NpgsqlConnection db, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("LOCK TABLE core_accounts IN SHARE ROW EXCLUSIVE MODE", db);
        await command.ExecuteNonQueryAsync(ct);
    }

    internal static async Task OnModuleDefaultsAsync(NpgsqlConnection db, string[] permissions, bool upgrading, CancellationToken ct)
    {
        // The kernel invokes this inside the same transaction that publishes the catalog.
        // Account creation and edits take the same lock, so a concurrent signup sees either side.
        await LockAccountsAsync(db, ct);
        await ApplyDefaultsAsync(db, permissions, null, upgrading, ct);
    }

    private static async Task ApplyInstalledDefaultsAsync(NpgsqlConnection db, string username, CancellationToken ct)
    {
        await using var query = new NpgsqlCommand(
            "SELECT ARRAY(SELECT DISTINCT unnest(initial_permissions) FROM ac_installations WHERE NOT preparing)", db);
        var permissions = (string[])(await query.ExecuteScalarAsync(ct))!;
        if (permissions.Length > 0) await ApplyDefaultsAsync(db, permissions, username, false, ct);
    }

    private static async Task ApplyDefaultsAsync(NpgsqlConnection db, string[] permissions, string? username, bool upgrading, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            WITH decided AS (
                INSERT INTO core_initial_decisions(username,permission,decision)
                SELECT a.username, p, CASE
                    WHEN EXISTS(SELECT FROM core_grants g WHERE g.username=a.username AND g.permission=p) THEN 'preserved'
                    WHEN $3 THEN 'review'
                    ELSE 'granted' END
                FROM core_accounts a CROSS JOIN unnest($1::text[]) AS defaults(p)
                WHERE ($3 OR (a.active AND NOT a.is_admin)) AND ($2::text IS NULL OR a.username=$2)
                ON CONFLICT DO NOTHING RETURNING username, permission, decision
            ), additions AS (
                SELECT username, array_agg(permission ORDER BY permission) AS grants
                FROM decided WHERE decision='granted' GROUP BY username
            )
            UPDATE core_accounts a SET permissions=a.permissions || additions.grants,
                revision=a.revision + CASE WHEN $2::text IS NULL THEN 1 ELSE 0 END
            FROM additions WHERE a.username=additions.username
            """, db);
        cmd.Parameters.AddWithValue(permissions);
        cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType=NpgsqlTypes.NpgsqlDbType.Text, Value=(object?)username ?? DBNull.Value });
        cmd.Parameters.AddWithValue(upgrading);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task RememberDirectEditsAsync(NpgsqlConnection db, string username, string[] before, string[] after, CancellationToken ct)
    {
        var removed = before.Except(after).ToArray();
        var added = after.Except(before).ToArray();
        if (removed.Length == 0 && added.Length == 0) return;
        // Keep a deliberate removal across uninstall/reinstall, including rights edited
        // before the package first declares that right as a default.
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO core_initial_decisions(username,permission,decision)
            SELECT $1,p,'preserved' FROM unnest($2::text[]) AS removed(p)
            ON CONFLICT (username,permission) DO UPDATE SET decision='preserved'
            """, db);
        cmd.Parameters.AddWithValue(username);
        cmd.Parameters.AddWithValue(removed);
        await cmd.ExecuteNonQueryAsync(ct);
        await using var resolve = new NpgsqlCommand("""
            UPDATE core_initial_decisions SET decision='preserved'
            WHERE username=$1 AND permission=ANY($2) AND decision='review'
            """, db);
        resolve.Parameters.AddWithValue(username);
        resolve.Parameters.AddWithValue(added);
        await resolve.ExecuteNonQueryAsync(ct);
    }

    public async Task<object> DecideInitialAsync(string module, InitialDecision input, CancellationToken ct)
    {
        if (input.Grant is null || string.IsNullOrEmpty(input.Username) || string.IsNullOrEmpty(input.Permission))
            throw new KernelException(400, "Вкажіть користувача, дозвіл та явне рішення.");
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await LockAccountsAsync(db, ct);
        await using var read = new NpgsqlCommand("""
            SELECT d.decision FROM core_initial_decisions d JOIN core_accounts a USING(username)
            WHERE d.username=$1 AND d.permission=$2 AND a.active AND NOT a.is_admin AND EXISTS (
                SELECT FROM ac_installations WHERE module_id=$3 AND NOT preparing AND $2=ANY(initial_permissions))
            """, db);
        read.Parameters.AddWithValue(input.Username);
        read.Parameters.AddWithValue(input.Permission);
        read.Parameters.AddWithValue(module);
        if (await read.ExecuteScalarAsync(ct) is not string state)
            throw new KernelException(404, "Для цього користувача або дозволу немає рішення щодо міграції.");
        if (state != "review") return new { applied=false, decision=state };
        var result = input.Grant.Value ? "granted" : "preserved";
        if (input.Grant.Value)
        {
            await using var grant = new NpgsqlCommand("""
                UPDATE core_accounts SET permissions=array_append(permissions,$2), revision=revision+1
                WHERE username=$1 AND NOT ($2=ANY(permissions))
                """, db);
            grant.Parameters.AddWithValue(input.Username);
            grant.Parameters.AddWithValue(input.Permission);
            await grant.ExecuteNonQueryAsync(ct);
        }
        await using var finish = new NpgsqlCommand("UPDATE core_initial_decisions SET decision=$3 WHERE username=$1 AND permission=$2",db);
        finish.Parameters.AddWithValue(input.Username);
        finish.Parameters.AddWithValue(input.Permission);
        finish.Parameters.AddWithValue(result);
        await finish.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return new { applied=true, decision=result };
    }
}
