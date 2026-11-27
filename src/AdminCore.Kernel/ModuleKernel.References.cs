using System.Text.Json;
using AdminCore.Contracts;

namespace AdminCore.Kernel;

public sealed partial class ModuleKernel
{
    private const int ResultsPerProvider = 20;
    private const int TotalResults = 50;

    // These methods run inside the existing module invocation. Reacquiring the lifecycle lock here
    // would deadlock a Tasks -> provider -> module call. The pinned version is stable until dispatch exits.
    private IEnumerable<(Manifest Module, ReferenceProvider Provider)> Providers(Func<string, bool> permits)
    {
        foreach (var runtime in catalog.Values.OrderBy(r => r.Installation.Manifest.Id, StringComparer.Ordinal))
        {
            var m = runtime.Installation.Manifest;
            if (!runtime.Installation.Enabled || runtime.Context is null || !permits(m.Permission)) continue;
            foreach (var p in m.ReferenceProviders ?? [])
                if (permits(m.CapabilityPermissions![p.SearchCapability]) && permits(m.CapabilityPermissions[p.LookupCapability]))
                    yield return (m, p);
        }
    }

    private sealed record Category(string ModuleId, string EntityType);

    private async Task<IReadOnlyList<ModuleReference>> SearchReferences(string query, Func<string, bool> permits,
        int depth, ModuleActor? actor, CancellationToken ct, Category? category = null)
    {
        if (query is null || query.Length > 120 || query.Any(char.IsControl))
            throw new KernelException(400, "Reference query is too long or contains invalid characters.");
        if (depth > 12) throw new KernelException(409, "Capability invocation depth exceeded.");
        var input = JsonSerializer.SerializeToElement(new { query = query.Trim(), limit = ResultsPerProvider });
        var groups = new List<ModuleReference[]>();
        var providers = Providers(permits);
        if (category is not null)
        {
            providers = providers.Where(p => p.Module.Id == category.ModuleId && p.Provider.EntityType == category.EntityType);
            if (!providers.Any()) throw new KernelException(404, "Reference category unavailable.");
        }
        foreach (var (m, provider) in providers)
        {
            ct.ThrowIfCancellationRequested();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var found = await CallAsync(m.Id, provider.SearchCapability, input, permits, true, depth, actor, m.Version, deadline.Token);
                if (found.ValueKind != JsonValueKind.Array) throw new KernelException(503, "Invalid reference search response.");
                groups.Add(found.EnumerateArray().Take(ResultsPerProvider).Select(x => Normalize(m, provider, x))
                    .DistinctBy(x => x.EntityId).ToArray());
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is KernelException or OperationCanceledException)
            {
                if (category is not null) throw new KernelException(503, "Reference category is temporarily unavailable.");
                Console.Error.WriteLine($"Reference search unavailable for {m.Id}/{provider.EntityType}.");
            }
        }
        var results = new List<ModuleReference>();
        for (var i = 0; i < ResultsPerProvider && results.Count < TotalResults; i++)
            foreach (var group in groups)
                if (i < group.Length && results.Count < TotalResults) results.Add(group[i]);
        return results;
    }

    private async Task<ModuleReference> ResolveReference(ReferenceKey key, Func<string, bool> permits, int depth,
        ModuleActor? actor, CancellationToken ct)
    {
        if (key is null || !Manifest.Identifier(key.ModuleId) || !Manifest.Identifier(key.EntityType) || !ValidText(key.EntityId, 200))
            throw new KernelException(400, "Invalid object reference.");
        var runtime = Require(key.ModuleId, permits, null, broker: true);
        var m = runtime.Installation.Manifest;
        var provider = m.ReferenceProviders?.SingleOrDefault(p => p.EntityType == key.EntityType)
            ?? throw new KernelException(404, "Reference provider is not registered.");
        if (!permits(m.CapabilityPermissions![provider.SearchCapability]))
            throw new KernelException(403, "Reference provider permission required.");
        var input = JsonSerializer.SerializeToElement(new { entityId = key.EntityId });
        var response = await CallAsync(m.Id, provider.LookupCapability, input, permits, true, depth, actor, m.Version, ct);
        var item = Normalize(m, provider, response);
        if (item.EntityId != key.EntityId) throw new KernelException(503, "Reference provider returned a different object.");
        return item;
    }

    private static bool ValidText(string? value, int limit) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= limit && !value.Any(char.IsControl);

    private static ModuleReference Normalize(Manifest m, ReferenceProvider provider, JsonElement json)
    {
        string? Field(string name) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        var id = Field("entityId");
        var name = Field("displayName");
        var subtitle = Field("subtitle");
        if (!ValidText(id, 200) || !ValidText(name, 200) || (subtitle is not null && (subtitle.Length > 240 || subtitle.Any(char.IsControl))))
            throw new KernelException(503, "Reference provider returned invalid object metadata.");
        return new(m.Id, provider.EntityType, id!, name!, subtitle, provider.DisplayName) { Icon = provider.Icon ?? "module" };
    }
}
