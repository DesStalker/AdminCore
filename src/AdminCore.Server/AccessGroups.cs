using System.Text.RegularExpressions;
using AdminCore.Kernel;
using Npgsql;

namespace AdminCore.Server;

internal sealed record GroupTag(Guid Id, string Name, string Color);
internal sealed record AccessGroup(Guid Id, string Name, string Color, string[] Permissions, long Revision, long MemberCount);
internal sealed record GroupEdit(string? Name, string? Color, string[]? Permissions, long? Revision);

internal sealed partial class Accounts
{
    private const string GroupColumns = "id,name,color,permissions,revision," +
        "(SELECT count(*) FROM core_group_members m WHERE m.group_id=core_access_groups.id)";
    private static AccessGroup ReadGroup(NpgsqlDataReader row) =>
        new(row.GetGuid(0),row.GetString(1),row.GetString(2),row.GetFieldValue<string[]>(3),row.GetInt64(4),row.GetInt64(5));

    public async Task<List<AccessGroup>> GroupsAsync(CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var query = new NpgsqlCommand($"SELECT {GroupColumns} FROM core_access_groups ORDER BY lower(name),id",db);
        await using var rows = await query.ExecuteReaderAsync(ct);
        var groups = new List<AccessGroup>();
        while (await rows.ReadAsync(ct)) groups.Add(ReadGroup(rows));
        return groups;
    }

    public async Task<AccessGroup> SaveGroupAsync(Guid? existing, GroupEdit change, CancellationToken ct)
    {
        var name = change.Name?.Trim();
        if (name is null || name.Length is <1 or >80 || name.Any(char.IsControl) ||
            change.Color is null || !Regex.IsMatch(change.Color,@"\A#[0-9A-Fa-f]{6}\z") ||
            change.Permissions is not { Length: <=128 } grants ||
            grants.Any(p => p is null || !Regex.IsMatch(p,@"\A[a-z0-9][a-z0-9._-]{0,95}\z")))
            throw new KernelException(400,"Перевірте назву, колір та дозволи групи.");
        if (existing.HasValue && !change.Revision.HasValue)
            throw new KernelException(400,"Вкажіть поточну ревізію групи.");
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        var statement = existing.HasValue
            ? "UPDATE core_access_groups SET name=$2,color=$3,permissions=$4,revision=revision+1 WHERE id=$1 AND revision=$5"
            : "INSERT INTO core_access_groups (id,name,color,permissions) VALUES ($1,$2,$3,$4)";
        await using var cmd = new NpgsqlCommand(statement+" RETURNING "+GroupColumns,db);
        cmd.Parameters.AddWithValue(existing ?? Guid.NewGuid());
        cmd.Parameters.AddWithValue(name);
        cmd.Parameters.AddWithValue(change.Color.ToUpperInvariant());
        cmd.Parameters.AddWithValue(grants.Distinct().Order(StringComparer.Ordinal).ToArray());
        if (existing.HasValue) cmd.Parameters.AddWithValue(change.Revision!.Value);
        try
        {
            await using var rows = await cmd.ExecuteReaderAsync(ct);
            if (!await rows.ReadAsync(ct)) throw GroupChanged();
            return ReadGroup(rows);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new KernelException(409,"Група з такою назвою вже існує.");
        }
    }

    public async Task DeleteGroupAsync(Guid id, long revision, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("DELETE FROM core_access_groups WHERE id=$1 AND revision=$2",db);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(revision);
        if (await cmd.ExecuteNonQueryAsync(ct)!=1) throw GroupChanged();
    }

    private static KernelException GroupChanged() => new(409,"Групу змінено або видалено. Оновіть каталог.");

    private static async Task SetGroupMembershipAsync(NpgsqlConnection db, string username, Guid[] ids, CancellationToken ct)
    {
        if (ids.Length > 128) throw new KernelException(400,"Забагато призначених груп.");
        await using var remove = new NpgsqlCommand("DELETE FROM core_group_members WHERE username=$1 AND NOT (group_id=ANY($2))",db);
        remove.Parameters.AddWithValue(username);
        remove.Parameters.AddWithValue(ids);
        await remove.ExecuteNonQueryAsync(ct);
        await using var add = new NpgsqlCommand("""
            INSERT INTO core_group_members(username,group_id)
            SELECT $1, unnest($2::uuid[]) ON CONFLICT DO NOTHING
            """,db);
        add.Parameters.AddWithValue(username);
        add.Parameters.AddWithValue(ids);
        try { await add.ExecuteNonQueryAsync(ct); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation) { throw GroupChanged(); }
    }
}
