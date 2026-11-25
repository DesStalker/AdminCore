using System.Text.Json;
using System.Text.RegularExpressions;

namespace AdminCore.Kernel;

public sealed record ModuleInfo(string Id, string Name, string Version, int ApiVersion, string Permission,
    bool Enabled, bool Available, string WebTag, string DesktopType, string DesktopSha256, string[] Capabilities);

public sealed record ModuleAsset(string Path, string ContentType);

public sealed class KernelException(int statusCode, string message, Exception? inner = null) : Exception(message, inner)
{
    public int StatusCode { get; } = statusCode;
}

internal sealed record Manifest(string Id, string Name, string Version, int ApiVersion, string Permission,
    string Backend, string BackendType, string Web, string WebTag, string Desktop, string DesktopType,
    string Database, string[] Capabilities)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static bool Identifier(string? value) => value is not null &&
        Regex.IsMatch(value, @"\A[a-z][a-z0-9]*(?:[.-][a-z0-9]+)*\z") && value.Length <= 100;

    internal static Manifest Parse(string json)
    {
        Manifest? m;
        try { m = JsonSerializer.Deserialize<Manifest>(json, Json); }
        catch (JsonException) { throw new KernelException(400, "Invalid manifest JSON."); }

        if (m is null || !Identifier(m.Id) || m.Id.Contains('.') || m.Id.Length > 40 ||
            string.IsNullOrWhiteSpace(m.Name) || m.Name.Length > 100 ||
            !System.Version.TryParse(m.Version, out var version) || version.Build < 0 || version.Revision >= 0 ||
            m.ApiVersion != 1 || !Identifier(m.Permission) || !m.Permission.StartsWith(m.Id + ".", StringComparison.Ordinal) ||
            !TypeName(m.BackendType) || !TypeName(m.DesktopType) ||
            m.WebTag is null || !Regex.IsMatch(m.WebTag, @"\A[a-z][a-z0-9]*(-[a-z0-9]+)+\z") ||
            m.Capabilities is null || m.Capabilities.Length > 100 ||
            m.Capabilities.Any(x => !Identifier(x) || !x.StartsWith(m.Id + ".", StringComparison.Ordinal)) ||
            m.Capabilities.Distinct().Count() != m.Capabilities.Length)
            throw new KernelException(400, "Unsupported or incomplete module manifest (Kernel API v1).");
        return m;
    }

    private static bool TypeName(string? value) => value is not null && value.Length <= 256 &&
        Regex.IsMatch(value, @"\A[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*\z");
}
