using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AdminCore.PrinterCollector;

public sealed record Device(string Id, Uri? Uri = null, string? Name = null, string? Location = null,
    string? Model = null, string? Scenario = null, int Pages = 320, int Toner = 74, string? InitialState = null,
    string? InitialReason = null);

public sealed record CollectorConfig(Uri Server, Device[] Devices, int IntervalSeconds = 60)
{
    public static async Task<CollectorConfig> LoadAsync(string file, bool simulated, CancellationToken ct)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var contents = await File.ReadAllTextAsync(file, ct).ConfigureAwait(false);
        var cfg = JsonSerializer.Deserialize<CollectorConfig>(contents, options);
        if (cfg?.Server is not { IsAbsoluteUri:true } server ||
            (server.Scheme != "https" && !(server.Scheme == "http" && server.IsLoopback)) ||
            server.PathAndQuery != "/" || server.UserInfo.Length > 0 || server.Fragment.Length > 0 ||
            cfg.Devices is not {Length: > 0 and <= 128} || cfg.IntervalSeconds is < 5 or > 240)
            throw new InvalidDataException("Перевірте адресу сервера, пристрої та інтервал у конфігурації.");
        var ids = new HashSet<string>();
        foreach (var d in cfg.Devices) {
            if (d?.Id == null || !Regex.IsMatch(d.Id, @"\A[a-z][a-z0-9-]{0,63}\z") || !ids.Add(d.Id))
                throw new InvalidDataException("Некоректний або повторюваний ідентифікатор пристрою.");
            if (simulated) {
                if (d.Uri != null || !SimulatedDevice.Scenarios.ContainsKey(d.Scenario ?? "ready") ||
                    d.Pages < 0 || d.Toner is < 0 or > 100 || new[]{d.Name,d.Location,d.Model}.Any(x => x?.Length > 200))
                    throw new InvalidDataException($"Некоректний профіль симуляції {d.Id}.");
            } else if (d.Uri is not { IsAbsoluteUri:true } uri || uri.Scheme is not ("ipp" or "ipps") ||
                       uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.Host.Length == 0)
                throw new InvalidDataException($"Потрібна конкретна адреса IPP для {d.Id}.");
        }
        return cfg;
    }
}

public sealed class SimulatedDevice(Device device)
{
    public static IReadOnlyDictionary<string,string> Scenarios { get; } = new Dictionary<string,string>
    {
        ["ready"]="Готовий до друку", ["printing"]="Друкує", ["jam"]="Заминання паперу",
        ["paper_out"]="Немає паперу", ["low_toner"]="Мало тонера", ["offline"]="Немає відповіді",
        ["silent"]="Збір призупинено", ["recovery"]="Зв’язок відновлено"
    };
    public Device Device => device;
    public string Name => device.Name ?? "Демонстраційний пристрій";
    public string Scenario { get; private set; } = device.Scenario ?? "ready";
    public int Pages { get; private set; } = device.Pages;
    public int Toner { get; private set; } = device.Toner;
    public override string ToString() => device.Name ?? device.Id;

    public void Configure(string scenario, int pages, int toner)
    {
        if (!Scenarios.ContainsKey(scenario) || pages < 0 || toner is < 0 or > 100)
            throw new ArgumentException("Невідомий сценарій або показник поза діапазоном.");
        Scenario=scenario; Pages=pages; Toner=toner;
    }

    public JsonObject? Sample()
    {
        if (Scenario == "silent") return null;
        JsonObject result = new() {["deviceId"]=device.Id,["source"]="simulator",["observedAt"]=DateTimeOffset.UtcNow};
        if (Scenario == "offline") { result["outcome"]="unreachable"; return result; }
        if (Scenario == "printing" && Pages < int.MaxValue) Pages++;
        result["outcome"]="observed";
        result["printerState"]=Scenario switch { "jam" or "paper_out"=>"stopped", "printing"=>"processing", _=>"idle" };
        result["deviceName"]=Name;
        result["model"]=device.Model ?? "Навчальний симулятор IPP";
        if (!string.IsNullOrWhiteSpace(device.Location)) result["location"]=device.Location;
        result["pagesCompleted"]=Pages;
        var reasons = new JsonArray();
        if (Scenario == "jam") reasons.Add("media-jam-error");
        if (Scenario == "paper_out") reasons.Add("media-empty-error");
        if (Scenario == "low_toner" || Toner < 15) reasons.Add("toner-low-warning");
        if (reasons.Count == 0) reasons.Add("none");
        result["reasons"]=reasons;
        result["supplies"]=new JsonArray(new JsonObject {
            ["description"]="Демонстраційний тонер", ["unit"]="percent", ["level"]=Toner, ["maxCapacity"]=100
        });
        return result;
    }
}
