using System.Text.Json.Nodes;

namespace Printers.Backend;

// Both clients use the same classification. Network reachability and the last observed
// device measurements remain separate fields, including when their sample becomes stale.
internal sealed record Availability(string Tone, string Label, string Symbol)
{
    internal static Availability Classify(JsonObject printer)
    {
        string? state = (string?)printer["administrativeState"];
        switch (state)
        {
            case "planned_downtime": return new("bad", "Плановий простій", "Ⅱ");
            case "unplanned_downtime": return new("bad", "Позаплановий простій", "×");
            case "in_repair": return new("bad", "У ремонті", "×");
        }
        if ((string?)printer["freshness"] != "fresh")
            return new("muted", (string?)printer["freshness"] == "never" ? "Очікується перший звіт" : "Стан невідомий · дані застаріли", "?");
        if ((string?)printer["outcome"] == "unreachable") return new("bad", "Принтер не відповідає", "×");
        if ((string?)printer["outcome"] != "observed") return new("muted", "Помилка опитування", "?");

        var measurements = printer["measurements"];
        var reasons = (measurements?["reasons"] as JsonArray)?.Select(r => (string?)r)
            .OfType<string>().Where(r => r != "none").ToArray() ?? [];
        foreach (var reason in reasons)
        {
            string code = reason.EndsWith("-error", StringComparison.Ordinal) ? reason[..^6] : reason;
            string? label = code switch
            {
                "media-jam" => "Заминання паперу", "media-empty" => "Немає паперу",
                "toner-empty" => "Закінчився тонер", "cover-open" => "Відкрита кришка",
                "door-open" => "Відкриті дверцята", _ => null
            };
            if (label != null || reason.EndsWith("-error", StringComparison.Ordinal)) return new("bad", label ?? reason, "×");
        }
        var deviceState = (string?)measurements?["printerState"];
        if (deviceState == "stopped") return new("bad", "Технічна зупинка", "×");
        if (reasons.Any(r => r is "toner-low" or "toner-low-warning"))
            return new("warn", deviceState is "idle" or "processing" ? "Мало тонера · друк доступний" : "Мало тонера", "!");
        if (reasons.FirstOrDefault(r => !r.EndsWith("-report", StringComparison.Ordinal)) is {} warning)
            return new("warn", warning, "!");
        return deviceState switch
        {
            "processing" => new("info", "Друкує", "▶"),
            "idle" => new("good", "Готовий до друку", "✓"),
            _ => new("muted", "Стан друку невідомий", "?")
        };
    }
}
