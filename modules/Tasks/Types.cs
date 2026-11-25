namespace Tasks.Contracts;

internal sealed record Printer(string Id, string Name, string Location, string AdministrativeState);
internal sealed record Profile(string? DisplayName, string? Workplace, string? Contact, string? Notes);
internal sealed record Staff(string Username, string? DisplayName);
internal sealed record Ticket(long Id, string Description, string Priority, string Status, string Author,
    string? AuthorName, Profile? Profile, Printer? Printer, string? Assignee, long Revision,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);
internal sealed record Change(long Id, string Kind, string Actor, string? ActorName,
    string? Before, string? After, DateTimeOffset At);
internal sealed record Detail(Ticket Ticket, Change[] History);
internal sealed record Page(Ticket[] Items, long? NextBeforeId);
