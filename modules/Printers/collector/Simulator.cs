using System.Text.Json.Nodes;

namespace AdminCore.PrinterCollector;

internal static class Simulator
{
    internal static JsonObject Sample(int cycle) => new()
    {
        ["outcome"] = "observed", ["printerState"] = cycle % 2 == 0 ? "idle" : "processing",
        ["model"] = "Навчальний симулятор IPP", ["deviceName"] = "Демонстраційний пристрій",
        ["reasons"] = new JsonArray("none"), ["pagesCompleted"] = 320 + cycle,
        ["supplies"] = new JsonArray(new JsonObject {
            ["description"] = "Демонстраційний тонер", ["unit"] = "percent", ["level"] = 74, ["maxCapacity"] = 100 })
    };
}
