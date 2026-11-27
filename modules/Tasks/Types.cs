namespace Tasks.Contracts;

internal sealed record TicketReference(string ModuleId, string EntityType, string EntityId, string DisplayName, string? Subtitle, string? TypeName)
{
    public string Icon { get; init; } = "module";
    public MentionSpan[]? Spans { get; init; }
}
internal sealed record MentionSpan(int Start, int Length);
internal sealed record TicketMention(int Start, int Length, string ModuleId, string EntityType, string EntityId);
internal sealed record Profile(string? DisplayName, string? Workplace, string? Contact, string? Notes);
internal sealed record Staff(string Username, string? DisplayName);
internal sealed record Ticket(long Id, string Description, string Priority, string Status, string Author,
    string? AuthorName, Profile? Profile, TicketReference[] References, string? Assignee, long Revision,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    public TicketMention[] Mentions => References.SelectMany(r => (r.Spans ?? [])
        .Select(s => new TicketMention(s.Start, s.Length, r.ModuleId, r.EntityType, r.EntityId)))
        .OrderBy(s => s.Start).ToArray();
}
internal sealed record Change(long Id, string Kind, string Actor, string? ActorName,
    string? Before, string? After, DateTimeOffset At);
internal sealed record Detail(Ticket Ticket, Change[] History);
internal sealed record Page(Ticket[] Items, long? NextBeforeId);
