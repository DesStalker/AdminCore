using System.Text.RegularExpressions;
using AdminCore.Contracts;
using AdminCore.Kernel;
using Npgsql;

namespace AdminCore.Server;

internal sealed partial class Accounts
{
    private const string Effective = "ARRAY(SELECT DISTINCT permission FROM core_grants WHERE username=a.username ORDER BY permission)";
    private const string Tags = """
        (SELECT COALESCE(jsonb_agg(jsonb_build_object('Id',g.id,'Name',g.name,'Color',g.color) ORDER BY g.name,g.id),'[]'::jsonb)
         FROM core_group_members m JOIN core_access_groups g ON g.id=m.group_id WHERE m.username=a.username)
        """;
    private const string Columns = "a.username,a.is_admin,a.permissions,a.display_name,a.workplace,a.contact,a.notes,a.active,a.revision," + Effective + "," + Tags + ",a.feature_visibility";
    private static Account ReadAccount(NpgsqlDataReader r) => new(r.GetString(0), r.GetBoolean(1), r.GetFieldValue<string[]>(2),
        r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetBoolean(7), r.GetInt64(8)) {
            EffectivePermissions=r.GetFieldValue<string[]>(9),
            Groups=System.Text.Json.JsonSerializer.Deserialize<GroupTag[]>(r.GetString(10))!,
            FeatureVisibility=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,bool>>(r.GetString(11))!
        };

    internal static void ValidateVisibility(Dictionary<string,bool>? values, IReadOnlySet<string> known,
        IReadOnlyDictionary<string,bool>? previous = null)
    {
        if (values is null) return;
        if (values.Count > 1024 || values.Any(x => !known.Contains(x.Key) &&
            !(previous?.TryGetValue(x.Key, out bool kept) == true && kept == x.Value)))
            throw new ArgumentException("Невідома керована функція. Оновіть каталог модулів.");
    }

    private static void ValidateProfile(string? name, string? work, string? contact, string? notes)
    {
        if (name?.Length > 120 || work?.Length > 160 || contact?.Length > 240 || notes?.Length > 1600 ||
            new[] {name,work,contact,notes}.Any(x => x?.Contains('\0') == true))
            throw new ArgumentException("Перевірте довжину полів профілю.");
    }

    public async Task<List<Account>> ListAsync(CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand($"SELECT {Columns} FROM core_accounts a ORDER BY lower(a.username)", db);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        var result = new List<Account>();
        while (await rows.ReadAsync(ct)) result.Add(ReadAccount(rows));
        return result;
    }

    public async Task<IReadOnlyList<ModuleUser>> EligibleAsync(string permission, string basePermission, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand($"""
            SELECT username,display_name FROM core_accounts a WHERE active AND
            (is_admin OR (NOT {Restriction} AND {Effective} @> ARRAY[$1::text,$2::text])) ORDER BY username
            """, db);
        cmd.Parameters.AddWithValue(permission);
        cmd.Parameters.AddWithValue(basePermission);
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        var result = new List<ModuleUser>();
        while (await rows.ReadAsync(ct)) result.Add(new(rows.GetString(0), rows.GetString(1)));
        return result;
    }

    internal async Task<IReadOnlyList<ModuleActor>> EventActorsAsync(CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand($"SELECT username,is_admin,{Effective} FROM core_accounts a WHERE active AND (is_admin OR NOT {Restriction})", db);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var result = new List<ModuleActor>();
        while (await reader.ReadAsync(ct)) result.Add(new(reader.GetString(0), reader.GetBoolean(1), reader.GetFieldValue<string[]>(2)));
        return result;
    }

    private static async Task<Account> ReadSavedAsync(NpgsqlConnection db, string username, CancellationToken ct)
    {
        await using var read = new NpgsqlCommand($"SELECT {Columns} FROM core_accounts a WHERE username=$1", db);
        read.Parameters.AddWithValue(username);
        await using var row = await read.ExecuteReaderAsync(ct);
        await row.ReadAsync(ct);
        return ReadAccount(row);
    }

    public async Task<Account> EditAsync(string username, AccountEdit change, CancellationToken ct, IReadOnlySet<string> knownFeatures)
    {
        ValidateProfile(change.DisplayName, change.Workplace, change.Contact, change.Notes);
        if (change.Permissions is { } grants && (grants.Length > 64 || grants.Any(p => p is null || !Regex.IsMatch(p, @"\A[a-z0-9][a-z0-9._-]{0,95}\z"))))
            throw new ArgumentException("Некоректні дозволи.");
        if (change.Password is { Length: <12 or >256 }) throw new ArgumentException("Пароль має містити від 12 до 256 символів.");
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        // Serialize account mutations before counting active administrators.
        await LockAccountsAsync(db, ct);
        Account old;
        await using (var find = new NpgsqlCommand($"SELECT {Columns} FROM core_accounts a WHERE username=$1 FOR UPDATE", db))
        {
            find.Parameters.AddWithValue(username);
            await using var row = await find.ExecuteReaderAsync(ct);
            if (!await row.ReadAsync(ct)) throw new KernelException(404,"Користувача не знайдено.");
            old = ReadAccount(row);
        }
        if (change.Revision.HasValue && old.Revision != change.Revision.Value)
            throw new KernelException(409,"Профіль змінився. Оновіть список.");
        ValidateVisibility(change.FeatureVisibility, knownFeatures, old.FeatureVisibility);
        var edited = old with { IsAdmin = change.IsAdmin ?? old.IsAdmin, Active = change.Active ?? old.Active,
            Permissions = change.Permissions?.Distinct().Order().ToArray() ?? old.Permissions,
            DisplayName = change.DisplayName?.Trim() ?? old.DisplayName, Workplace = change.Workplace?.Trim() ?? old.Workplace,
            Contact = change.Contact?.Trim() ?? old.Contact, Notes = change.Notes?.Trim() ?? old.Notes, Revision = old.Revision+1 };
        if (old.IsAdmin && old.Active && !(edited.IsAdmin && edited.Active))
        {
            await using var count = new NpgsqlCommand("SELECT count(*) FROM core_accounts WHERE is_admin AND active", db);
            if (Equals(await count.ExecuteScalarAsync(ct), 1L)) throw new KernelException(409,"Потрібен хоча б один активний адміністратор.");
        }
        await using var update = new NpgsqlCommand("""
            UPDATE core_accounts SET is_admin=$2,active=$3,permissions=$4,display_name=$5,workplace=$6,contact=$7,
            notes=$8,revision=revision+1,password_hash=COALESCE($9,password_hash),feature_visibility=COALESCE($10::jsonb,feature_visibility) WHERE username=$1
            """, db);
        update.Parameters.AddWithValue(username);
        update.Parameters.AddWithValue(edited.IsAdmin);
        update.Parameters.AddWithValue(edited.Active);
        update.Parameters.AddWithValue(edited.Permissions);
        foreach (var field in new[] {edited.DisplayName,edited.Workplace,edited.Contact,edited.Notes}) update.Parameters.AddWithValue(field);
        update.Parameters.Add(new NpgsqlParameter { NpgsqlDbType=NpgsqlTypes.NpgsqlDbType.Text,
            Value=change.Password is null ? DBNull.Value : passwords.HashPassword(username,change.Password) });
        update.Parameters.Add(new NpgsqlParameter { NpgsqlDbType=NpgsqlTypes.NpgsqlDbType.Text,
            Value=change.FeatureVisibility is null ? DBNull.Value : System.Text.Json.JsonSerializer.Serialize(change.FeatureVisibility) });
        await update.ExecuteNonQueryAsync(ct);
        if (change.GroupIds is not null)
            await SetGroupMembershipAsync(db,username,change.GroupIds,ct);
        if (!edited.Active || change.Password is not null)
        {
            await using var revoke = new NpgsqlCommand("DELETE FROM core_sessions WHERE username=$1", db);
            revoke.Parameters.AddWithValue(username);
            await revoke.ExecuteNonQueryAsync(ct);
        }
        if (change.Permissions is not null)
            await RememberDirectEditsAsync(db, username, old.Permissions, edited.Permissions, ct);
        if (edited.Active && !edited.IsAdmin && (!old.Active || old.IsAdmin))
            await ApplyInstalledDefaultsAsync(db, username, ct);
        edited = await ReadSavedAsync(db, username, ct);
        await tx.CommitAsync(ct);
        return edited;
    }
}
