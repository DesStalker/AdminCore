using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace AdminCore.PrinterCollector;

internal sealed class PlatformClient(HttpClient http, string username, string password)
{
    private string? version;
    private async Task Login(CancellationToken ct)
    {
        http.DefaultRequestHeaders.Authorization = null;
        using var login = await http.PostAsJsonAsync("api/auth/login", new {username, password}, ct);
        login.EnsureSuccessStatusCode();
        var session = await login.Content.ReadFromJsonAsync<JsonObject>(ct);
        if ((int?)session?["apiVersion"] != 2 || session["token"]?.GetValue<string>() is not string token)
            throw new InvalidDataException("Server requires a different collector API.");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var res = await http.GetAsync("api/modules", ct);
        res.EnsureSuccessStatusCode();
        var modules = await res.Content.ReadFromJsonAsync<JsonArray>(ct);
        version = modules?.FirstOrDefault(m => (string?)m?["id"] == "printers" && (int?)m?["apiVersion"] == 2)?["version"]?.GetValue<string>()
            ?? throw new InvalidDataException("Compatible printer module unavailable to the collector.");
    }
    public async Task Upload(JsonObject observation, CancellationToken ct)
    {
        if (version == null) await Login(ct);
        for (int attempt = 0; ; attempt++) {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/modules/printers/actions/ingest");
            request.Headers.Add("X-AdminCore-Module-Version", version);
            request.Content = JsonContent.Create(observation);
            using var res = await http.SendAsync(request, ct);
            if (attempt == 0 && res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.UpgradeRequired or HttpStatusCode.Conflict) {
                await Logout(ct); await Login(ct); continue;
            }
            res.EnsureSuccessStatusCode();
            break;
        }
    }
    public async Task Logout(CancellationToken ct)
    {
        if (http.DefaultRequestHeaders.Authorization == null) return;
        try { using var res = await http.PostAsync("api/auth/logout", null, ct); }
        finally { http.DefaultRequestHeaders.Authorization = null; version = null; }
    }
}
