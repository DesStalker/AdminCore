using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace AdminCore.PrinterCollector;

public sealed class PlatformClient : IDisposable
{
    private readonly HttpClient http;
    private readonly string username;
    private readonly string password;
    private readonly bool management;
    private string? version;

    public PlatformClient(Uri origin, string username, string password, bool management = false)
    {
        this.username = username; this.password = password; this.management = management;
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
            { BaseAddress=origin, Timeout=TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.Add("X-AdminCore-Api", "2");
    }

    public async Task Login(CancellationToken ct)
    {
        http.DefaultRequestHeaders.Authorization = null;
        using var login = await http.PostAsJsonAsync("api/auth/login",new {username,password},ct);
        login.EnsureSuccessStatusCode();
        var session = await login.Content.ReadFromJsonAsync<JsonObject>(ct);
        if ((int?)session?["apiVersion"] != 2 || (string?)session["token"] is not string token)
            throw new InvalidDataException("Сервер потребує іншої версії API Collector.");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",token);
        bool isAdmin=(bool?)session["isAdmin"] == true;
        var permissions=session["permissions"]?.AsArray().Select(v=>(string?)v).ToHashSet() ?? [];
        bool allowed=management ? isAdmin || permissions.IsSupersetOf(["printers.view","printers.manage"])
            : !isAdmin && permissions.SetEquals(["printers.view","printers.ingest"]);
        if (!allowed) {
            await Logout(ct);
            throw new InvalidDataException(management ? "Потрібен дозвіл printers.manage." :
                "Для телеметрії увійдіть окремим обліковим записом із printers.view та printers.ingest.");
        }
        using var res = await http.GetAsync("api/modules",ct);
        res.EnsureSuccessStatusCode();
        var modules = await res.Content.ReadFromJsonAsync<JsonArray>(ct);
        version = modules?.FirstOrDefault(m => (string?)m?["id"]=="printers" && (int?)m?["apiVersion"]==2)?["version"]?.GetValue<string>()
            ?? throw new InvalidDataException("Модуль моніторингу недоступний для цього користувача.");
    }

    public Task Upload(JsonObject observation, CancellationToken ct) => Act("ingest",observation,ct);
    public Task SetState(string id, string state, string reason, DateTimeOffset? expected, CancellationToken ct)
    {
        if (!management) throw new InvalidOperationException("Окремий вхід адміністратора обов’язковий.");
        return Act("set-state",new {id,state,reason,expectedReturnAt=expected},ct);
    }

    private async Task Act(string action, object body, CancellationToken ct)
    {
        if (version == null) await Login(ct);
        for (int attempt=0;;attempt++) {
            using var req=new HttpRequestMessage(HttpMethod.Post,"api/modules/printers/actions/"+action);
            req.Headers.Add("X-AdminCore-Module-Version",version);
            req.Content=JsonContent.Create(body);
            using var res=await http.SendAsync(req,ct);
            if(attempt==0 && res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.UpgradeRequired or HttpStatusCode.Conflict){
                await Logout(ct); await Login(ct); continue;
            }
            if (!res.IsSuccessStatusCode) {
                string? reason=null;
                try { reason=(string?)(await res.Content.ReadFromJsonAsync<JsonObject>(ct))?["error"]; }
                catch (System.Text.Json.JsonException) { }
                throw new HttpRequestException(reason ?? $"Сервер повернув HTTP {(int)res.StatusCode}.",null,res.StatusCode);
            }
            return;
        }
    }

    public async Task Logout(CancellationToken ct)
    {
        if (http.DefaultRequestHeaders.Authorization == null) return;
        try { using var res = await http.PostAsync("api/auth/logout",null,ct); }
        finally { http.DefaultRequestHeaders.Authorization=null; version=null; }
    }
    public void Dispose() => http.Dispose();
}
