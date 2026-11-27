using Tasks.Contracts;

namespace Tasks.Desktop;

internal sealed record InlineReference(int Start, TicketReference Reference)
{
    public string Label => "@" + Reference.DisplayName;
    public int End => Start + Label.Length;
}

/// <summary>Offsets are UTF-16 indices into the visible plain text, including the literal @.</summary>
internal sealed record MentionDocument(string Text, InlineReference[] Runs)
{
    public static readonly MentionDocument Empty = new("", []);

    public MentionDocument Replace(int start, int end, string value, TicketReference? add = null)
    {
        int shift = value.Length - (end - start);
        var next = new List<InlineReference>(Runs.Length + 1);
        foreach (var run in Runs)
        {
            if (run.End <= start) next.Add(run);
            else if (run.Start >= end) next.Add(run with { Start = run.Start + shift });
        }
        if (add is not null) next.Add(new InlineReference(start, add));
        return new(Text[..start] + value + Text[end..], next.OrderBy(r => r.Start).ToArray());
    }

    public (int Start, int End) AtomicRange(int anchor, int focus)
    {
        int start = Math.Min(anchor, focus), end = Math.Max(anchor, focus);
        if (start == end) return (start, end);
        foreach (var run in Runs)
        {
            if (start > run.Start && start < run.End) start = run.Start;
            if (end > run.Start && end < run.End) end = run.End;
        }
        return (start, end);
    }

    public TicketReference[] References() =>
        Runs.Select(r => r.Reference).DistinctBy(r => (r.ModuleId, r.EntityType, r.EntityId)).ToArray();

    public static MentionDocument Prefill(IEnumerable<TicketReference> references)
    {
        var doc = Empty;
        foreach (var reference in references)
        {
            if (doc.Text.Length > 0) doc = doc.Replace(doc.Text.Length, doc.Text.Length, " ");
            doc = doc.Replace(doc.Text.Length, doc.Text.Length, "@" + reference.DisplayName, reference);
        }
        return doc;
    }
}
