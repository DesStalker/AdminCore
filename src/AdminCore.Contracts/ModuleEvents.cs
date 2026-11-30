namespace AdminCore.Contracts;

public sealed record ModuleEvent(Guid Id, string Kind, string ObjectId, string Actor, string[]? Recipients, DateTimeOffset OccurredAt);
public sealed record EventType(string Id, string DisplayName, string Permission, string Audience, string Importance)
{
    // Personal events normally name their recipients. "eligible" addresses everyone
    // allowed by this event's permission and the source's object-level access check.
    public string? RecipientSelection { get; init; }
}
public sealed record EventCategory(string Source, string Kind, string Title)
{
    public string? SourceName { get; init; }
    public string? SourceIcon { get; init; }
}

// Server dispatch only. These interfaces do not register HTTP actions or Broker capabilities.
public interface IModuleEventSource
{
    Task<bool> CanReadEventAsync(string connectionString, ModuleActor actor, ModuleEvent item, CancellationToken ct);
}

public interface IModuleEventSink
{
    Task DeliverAsync(string connectionString, string source, Guid installation, EventType type,
        ModuleEvent item, IReadOnlyList<string> recipients, CancellationToken ct);
}
