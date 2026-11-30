using System.Text.Json;
using System.Text.RegularExpressions;
using AdminCore.Contracts;

namespace AdminCore.Kernel;

public sealed record ManagedFeature(string Id, string DisplayName, string Permission, bool DefaultVisible = true,
    string? Description = null, string? Category = null);
public sealed record PermissionLabel(string DisplayName, string? Description = null);
public sealed record ShellExtension(string Id, string Slot, string Presentation, string Icon, string Title, string Permission);

public sealed record ModuleInfo(string Id, string Name, string Version, int ApiVersion, string Permission,
    bool Enabled, bool Available, string WebTag, string DesktopType, string DesktopSha256, string[] Capabilities)
{
    public ManagedFeature[] Features { get; init; } = [];
    public IReadOnlyDictionary<string, PermissionLabel> PermissionLabels { get; init; } = new Dictionary<string, PermissionLabel>();
    public string Icon { get; init; } = "module";
    public int DesktopContract { get; init; } = 1;
    public bool ShowInMenu { get; init; } = true;
    public ShellExtension[] ShellExtensions { get; init; } = [];
    public IReadOnlyDictionary<string, string> ActionPermissions { get; init; } = new Dictionary<string, string>();
    public IReadOnlyDictionary<string, string> CapabilityPermissions { get; init; } = new Dictionary<string, string>();
}

public sealed record ModuleAsset(string Path, string ContentType);
public sealed record ModuleContent(byte[] Bytes, string ContentType);

public sealed class KernelException(int statusCode, string message, Exception? inner = null) : Exception(message, inner)
{
    public int StatusCode { get; } = statusCode;
}

internal sealed record Manifest(string Id, string Name, string Version, int ApiVersion, string Permission,
    string Backend, string BackendType, string Web, string WebTag, string Desktop, string DesktopType,
    string Database, string[] Capabilities, Dictionary<string, string>? ActionPermissions = null,
    Dictionary<string, string>? CapabilityPermissions = null, Dictionary<string, string>? Upgrades = null, string? Icon = null,
    ReferenceProvider[]? ReferenceProviders = null, int DesktopContract = 1, ManagedFeature[]? Features = null, Dictionary<string, PermissionLabel>? PermissionLabels = null,
    bool ShowInMenu = true, ShellExtension[]? ShellExtensions = null, EventType[]? EventTypes = null, bool ReceivesEvents = false,
    string[]? InitialPermissions = null)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static bool Identifier(string? value) => value is not null &&
        Regex.IsMatch(value, @"\A[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*\z") && value.Length <= 100;
    internal static bool OperationName(string? value) => value is { Length: <= 100 } &&
        Regex.IsMatch(value, @"\A[a-z][A-Za-z0-9]*(?:[.-][A-Za-z0-9]+)*\z");

    internal static Manifest Parse(string json)
    {
        Manifest? m;
        try { m = JsonSerializer.Deserialize<Manifest>(json, Json); }
        catch (JsonException) { throw new KernelException(400, "Invalid manifest JSON."); }

        if (m is null || !Identifier(m.Id) || m.Id.Contains('.') || m.Id.Length > 40 ||
            string.IsNullOrWhiteSpace(m.Name) || m.Name.Length > 100 || (m.Icon is not null && !Identifier(m.Icon)) ||
            !System.Version.TryParse(m.Version, out var version) || version.Build < 0 || version.Revision >= 0 ||
            m.ApiVersion is not (1 or 2) || m.DesktopContract is < 1 or > 5 || !Identifier(m.Permission) || !m.Permission.StartsWith(m.Id + ".", StringComparison.Ordinal) ||
            !TypeName(m.BackendType) || !TypeName(m.DesktopType) ||
            m.WebTag is null || !Regex.IsMatch(m.WebTag, @"\A[a-z][a-z0-9]*(-[a-z0-9]+)+\z") ||
            m.Capabilities is null || m.Capabilities.Length > 100 ||
            m.Capabilities.Any(x => !Identifier(x) || !x.StartsWith(m.Id + ".", StringComparison.Ordinal)) ||
            m.Capabilities.Distinct().Count() != m.Capabilities.Length)
            throw new KernelException(400, "Unsupported or incomplete module manifest.");
        if (m.ApiVersion == 2 && (!m.ValidPermissions(m.ActionPermissions) || !m.ValidPermissions(m.CapabilityPermissions) ||
            !m.CapabilityPermissions!.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(m.Capabilities)))
            throw new KernelException(400, "Module API v2 requires permission maps for all operations.");
        if (m.ApiVersion == 1 && (m.ActionPermissions is not null || m.CapabilityPermissions is not null))
            throw new KernelException(400, "Operation permission maps require module API v2.");
        bool Label(string? s, int max) => !string.IsNullOrWhiteSpace(s) && s.Length <= max && !s.Any(char.IsControl);
        var permissions = (m.ActionPermissions?.Values.AsEnumerable() ?? []).Concat(m.CapabilityPermissions?.Values.AsEnumerable() ?? [])
            .Append(m.Permission).ToHashSet(StringComparer.Ordinal);
        if (m.InitialPermissions is { Length: > 0 } defaults &&
            (m.ApiVersion != 2 || defaults.Length != 1 || defaults[0] != m.Permission))
            throw new KernelException(400, "Initial access may declare only the module's base permission.");
        if (m.ShellExtensions is { } slots && (m.ApiVersion != 2 || m.DesktopContract < 5 || slots.Length > 16 ||
            slots.Any(s => s is null || !Identifier(s.Id) || !s.Id.StartsWith(m.Id + ".", StringComparison.Ordinal) ||
                s.Id[(m.Id.Length + 1)..].Contains('.') ||
                !Label(s.Title, 100) || !Identifier(s.Icon) || !permissions.Contains(s.Permission) ||
                (s.Slot, s.Presentation) is not (("toolbar","popover") or ("workspace","panel") or ("profile","settings"))) ||
            slots.DistinctBy(s => s.Id).Count() != slots.Length))
            throw new KernelException(400, "Invalid shell extension.");
        if (m.EventTypes is { } events && (m.ApiVersion != 2 || events.Length > 64 ||
            events.Any(e => e is null || e.Id is not { Length: > 0 and <= 100 } ||
                !Regex.IsMatch(e.Id, @"\A[a-z][a-z0-9]*(?:[-_][a-z0-9]+)*\z") || !Label(e.DisplayName, 140) ||
                !permissions.Contains(e.Permission) || e.Audience is not ("personal" or "broadcast") ||
                (e.RecipientSelection != null && (e.RecipientSelection != "eligible" || e.Audience != "personal")) ||
                e.Importance is not ("normal" or "critical")) || events.DistinctBy(e => e.Id).Count() != events.Length))
            throw new KernelException(400, "Invalid module event type.");
        if (m.Features is { } features && (features.Length > 64 ||
            features.Any(f => f is null || !Identifier(f.Id) || !f.Id.StartsWith(m.Id + ".", StringComparison.Ordinal) ||
                !Label(f.DisplayName, 100) || (f.Description is not null && !Label(f.Description,300)) ||
                (f.Category is not null && !Label(f.Category,80)) || !permissions.Contains(f.Permission)) ||
            features.Select(f => f.Id).Distinct(StringComparer.Ordinal).Count() != features.Length))
            throw new KernelException(400, "Invalid managed feature declaration.");
        if (m.PermissionLabels is { } labels && (labels.Count > 200 || labels.Any(x => !permissions.Contains(x.Key) ||
            x.Value is null || !Label(x.Value.DisplayName, 100) || (x.Value.Description is not null && !Label(x.Value.Description, 300)))))
            throw new KernelException(400, "Invalid permission label.");
        if (m.ReferenceProviders is { } providers && (m.ApiVersion != 2 || providers.Length > 16 ||
            providers.Any(p => p is null || !Identifier(p.EntityType) || p.EntityType.Contains('.') ||
                string.IsNullOrWhiteSpace(p.DisplayName) || p.DisplayName.Length > 100 || p.DisplayName.Any(char.IsControl) ||
                !m.Capabilities.Contains(p.SearchCapability) || !m.Capabilities.Contains(p.LookupCapability) ||
                p.SearchCapability == p.LookupCapability || (p.Icon is not null && !Identifier(p.Icon)) ||
                (p.CategoryName is not null && !Label(p.CategoryName,100))) ||
            providers.Select(p => p.EntityType).Distinct(StringComparer.Ordinal).Count() != providers.Length))
            throw new KernelException(400, "Invalid reference provider type, label or capability registration.");
        if (m.Upgrades is { } upgrades && (upgrades.Count > 50 || upgrades.Keys.Any(v => !System.Version.TryParse(v, out var prior) ||
            prior.Build < 0 || prior.Revision >= 0 || prior >= version)))
            throw new KernelException(400, "Invalid upgrade version map.");
        return m;
    }

    private bool ValidPermissions(IReadOnlyDictionary<string, string>? map) => map is { Count: <= 200 } &&
        map.All(x => OperationName(x.Key) && Identifier(x.Value) && x.Value.StartsWith(Id + ".", StringComparison.Ordinal));

    private static bool TypeName(string? value) => value is not null && value.Length <= 256 &&
        Regex.IsMatch(value, @"\A[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*\z");
}

internal sealed record ReferenceProvider(string EntityType, string DisplayName, string SearchCapability, string LookupCapability,
    string? CategoryName = null, string? Icon = null);
