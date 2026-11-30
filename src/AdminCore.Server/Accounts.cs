using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Npgsql;

namespace AdminCore.Server;

internal sealed record Account(string Username, bool IsAdmin, string[] Permissions,
    string DisplayName = "", string Workplace = "", string Contact = "", string Notes = "", bool Active = true, long Revision = 1)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool AccessRestricted { get; init; }
    public string[] EffectivePermissions { get; init; } = Permissions;
    public Dictionary<string,bool> FeatureVisibility { get; init; } = new();
    public GroupTag[] Groups { get; init; } = [];
    public IEnumerable<Guid> GroupIds => Groups.Select(g => g.Id);
    public bool Allows(string permission) => IsAdmin || EffectivePermissions.Contains(permission, StringComparer.Ordinal);
}

internal sealed record Login(string Username, string Password);
internal sealed record CreateAccount(string Username, string Password, string[]? Permissions, bool IsAdmin = false,
    string? DisplayName = null, string? Workplace = null, string? Contact = null, string? Notes = null, Guid[]? GroupIds = null, Dictionary<string,bool>? FeatureVisibility = null);
internal sealed record AccountEdit(bool? IsAdmin, bool? Active, string[]? Permissions, string? DisplayName,
    string? Workplace, string? Contact, string? Notes, long? Revision, string? Password, Guid[]? GroupIds = null, Dictionary<string,bool>? FeatureVisibility = null);

internal sealed partial class Accounts(string connection)
{
    private const string Restriction = "(SELECT value::boolean FROM core_settings WHERE name='access.restricted')";
    private readonly PasswordHasher<string> passwords = new();
    private readonly string dummy = new PasswordHasher<string>().HashPassword("", Guid.NewGuid().ToString());

    public async Task InitializeAsync()
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS core_accounts (
                username text PRIMARY KEY, password_hash text NOT NULL, is_admin boolean NOT NULL,
                permissions text[] NOT NULL DEFAULT '{}');
            CREATE TABLE IF NOT EXISTS core_sessions (
                token_hash bytea PRIMARY KEY, username text NOT NULL REFERENCES core_accounts ON DELETE CASCADE,
                expires_at timestamptz NOT NULL);
            CREATE INDEX IF NOT EXISTS core_sessions_expiry ON core_sessions(expires_at);
            ALTER TABLE core_accounts ADD COLUMN IF NOT EXISTS display_name text NOT NULL DEFAULT '',
                ADD COLUMN IF NOT EXISTS workplace text NOT NULL DEFAULT '', ADD COLUMN IF NOT EXISTS contact text NOT NULL DEFAULT '',
                ADD COLUMN IF NOT EXISTS notes text NOT NULL DEFAULT '', ADD COLUMN IF NOT EXISTS active boolean NOT NULL DEFAULT true,
                ADD COLUMN IF NOT EXISTS revision bigint NOT NULL DEFAULT 1,
                ADD COLUMN IF NOT EXISTS feature_visibility jsonb NOT NULL DEFAULT '{}'::jsonb;
            CREATE TABLE IF NOT EXISTS core_settings (name text PRIMARY KEY, value jsonb NOT NULL);
            INSERT INTO core_settings VALUES ('platform.name','"AdminCore"') ON CONFLICT DO NOTHING;
            INSERT INTO core_settings VALUES ('access.restricted','false') ON CONFLICT DO NOTHING;
            CREATE TABLE IF NOT EXISTS core_access_groups (
                id uuid PRIMARY KEY, name text NOT NULL, color text NOT NULL, permissions text[] NOT NULL,
                revision bigint NOT NULL DEFAULT 1);
            CREATE UNIQUE INDEX IF NOT EXISTS core_access_group_name ON core_access_groups(lower(name));
            CREATE TABLE IF NOT EXISTS core_group_members (
                username text NOT NULL REFERENCES core_accounts ON DELETE CASCADE,
                group_id uuid NOT NULL REFERENCES core_access_groups ON DELETE CASCADE,
                PRIMARY KEY(username, group_id));
            CREATE INDEX IF NOT EXISTS core_members_by_group ON core_group_members(group_id);
            CREATE TABLE IF NOT EXISTS core_initial_decisions (
                username text NOT NULL REFERENCES core_accounts ON DELETE CASCADE,
                permission text NOT NULL, decision text NOT NULL CHECK (decision IN ('granted','review','preserved')),
                PRIMARY KEY(username, permission));
            CREATE OR REPLACE VIEW core_grants AS
                SELECT username, unnest(permissions) AS permission FROM core_accounts
                UNION ALL
                SELECT m.username, unnest(g.permissions) FROM core_group_members m
                JOIN core_access_groups g ON g.id=m.group_id;
            """, db);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<Account?> CreateAsync(string username, string password, bool admin, string[] permissions, CancellationToken ct,
        string? displayName = null, string? workplace = null, string? contact = null, string? notes = null, Guid[]? groupIds = null, Dictionary<string,bool>? featureVisibility = null)
    {
        if (username is null || !Regex.IsMatch(username, @"\A[a-zA-Z0-9._-]{1,64}\z") ||
            password is null || password.Length is < 12 or > 256 || permissions.Length > 64 ||
            permissions.Any(p => p is null || !Regex.IsMatch(p, @"\A[a-z0-9][a-z0-9._-]{0,95}\z")))
            throw new ArgumentException("Use a 1–64 character login, a 12–256 character password and valid permission identifiers.");
        username = username.ToLowerInvariant();
        ValidateProfile(displayName, workplace, contact, notes);
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        await LockAccountsAsync(db, ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO core_accounts(username,password_hash,is_admin,permissions,display_name,workplace,contact,notes,feature_visibility)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9::jsonb)
            ON CONFLICT (username) DO NOTHING
            """, db);
        cmd.Parameters.AddWithValue(username);
        cmd.Parameters.AddWithValue(passwords.HashPassword(username, password));
        cmd.Parameters.AddWithValue(admin);
        cmd.Parameters.AddWithValue(permissions.Distinct().ToArray());
        foreach (var field in new[] {displayName, workplace, contact, notes}) cmd.Parameters.AddWithValue(field?.Trim() ?? "");
        cmd.Parameters.AddWithValue(System.Text.Json.JsonSerializer.Serialize(featureVisibility ?? new()));
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) return null;
        if (groupIds is {Length: >0}) await SetGroupMembershipAsync(db,username,groupIds,ct);
        if (!admin) await ApplyInstalledDefaultsAsync(db, username, ct);
        var created = await ReadSavedAsync(db, username, ct);
        await tx.CommitAsync(ct);
        return created;
    }

    public async Task<(Account Account, string Token)?> LoginAsync(Login input, CancellationToken ct)
    {
        if (input.Username is null || input.Username.Length > 64 || input.Password is null || input.Password.Length > 256)
            return null;
        var username = input.Username.ToLowerInvariant();
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        Account? account = null;
        var hash = dummy;
        await using (var cmd = new NpgsqlCommand($"SELECT password_hash,is_admin,{Effective},{Restriction} FROM core_accounts a WHERE username=$1 AND active FOR SHARE OF a", db))
        {
            cmd.Parameters.AddWithValue(username);
            await using var rows = await cmd.ExecuteReaderAsync(ct);
            if (await rows.ReadAsync(ct))
            {
                hash = rows.GetString(0);
                account = new(username, rows.GetBoolean(1), rows.GetFieldValue<string[]>(2)) { AccessRestricted = rows.GetBoolean(3) };
            }
        }
        if (passwords.VerifyHashedPassword(username, hash, input.Password) == PasswordVerificationResult.Failed || account is null)
            return null;
        if (!account.IsAdmin && account.AccessRestricted) throw new UserAccessRestrictedException();
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        await using var expired = new NpgsqlCommand("DELETE FROM core_sessions WHERE expires_at <= now()", db);
        await expired.ExecuteNonQueryAsync(ct);
        await using var insert = new NpgsqlCommand("INSERT INTO core_sessions VALUES ($1,$2,now() + interval '8 hours')", db);
        insert.Parameters.AddWithValue(Digest(token));
        insert.Parameters.AddWithValue(username);
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return (account, token);
    }

    public async Task<bool> RotateAdminAsync(string username, string password)
    {
        if (password.Length is < 12 or > 256) throw new ArgumentException("Use a 12–256 character password.");
        username = username.ToLowerInvariant();
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync();
        await using var tx = await db.BeginTransactionAsync();
        await using var update = new NpgsqlCommand("UPDATE core_accounts SET password_hash=$1 WHERE username=$2 AND is_admin", db);
        update.Parameters.AddWithValue(passwords.HashPassword(username, password));
        update.Parameters.AddWithValue(username);
        if (await update.ExecuteNonQueryAsync() != 1) return false;
        await using var revoke = new NpgsqlCommand("DELETE FROM core_sessions WHERE username=$1", db);
        revoke.Parameters.AddWithValue(username);
        await revoke.ExecuteNonQueryAsync();
        await tx.CommitAsync();
        return true;
    }

    public async Task<Account?> ResolveAsync(string token, CancellationToken ct)
    {
        if (token.Length != 64) return null;
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand($"SELECT {Columns},{Restriction} FROM core_sessions s JOIN core_accounts a USING (username) WHERE s.token_hash=$1 AND s.expires_at > now() AND a.active", db);
        cmd.Parameters.AddWithValue(Digest(token));
        await using var rows = await cmd.ExecuteReaderAsync(ct);
        return await rows.ReadAsync(ct) ? ReadAccount(rows) with { AccessRestricted = rows.GetBoolean(12) } : null;
    }

    public async Task LogoutAsync(string token, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("DELETE FROM core_sessions WHERE token_hash=$1", db);
        cmd.Parameters.AddWithValue(Digest(token));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<string> GetNameAsync(CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT value #>> '{}' FROM core_settings WHERE name='platform.name'", db);
        return (string?)await cmd.ExecuteScalarAsync(ct) ?? "AdminCore";
    }

    public async Task SetNameAsync(string value, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO core_settings(name, value) VALUES ('platform.name', to_jsonb($1::text))
            ON CONFLICT (name) DO UPDATE SET value = EXCLUDED.value
            """, db);
        cmd.Parameters.AddWithValue(value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SetRestrictionAsync(bool restricted, CancellationToken ct)
    {
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(ct);
        await using var cmd = new NpgsqlCommand("UPDATE core_settings SET value=to_jsonb($1::boolean) WHERE name='access.restricted'", db);
        cmd.Parameters.AddWithValue(restricted);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static byte[] Digest(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));
}

internal sealed class UserAccessRestrictedException : Exception;
