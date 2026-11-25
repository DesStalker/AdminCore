using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AdminCore.Desktop.Contracts;

namespace AdminCore.Desktop;

internal sealed record ModuleInfo(string Id, string Name, string Version, int ApiVersion, string DesktopType,
    string DesktopSha256, bool Enabled, bool Available);

internal sealed record SignedInUser(string Token, string Username, bool IsAdmin, int ApiVersion);

internal sealed class ServerSession : IDisposable
{
    private sealed record ServerVersion(int ApiVersion);
    public const int ApiVersion = 1;
    public Uri Origin { get; }
    private readonly HttpClient http;

    public ServerSession(string address)
    {
        if (!Uri.TryCreate(address.Trim(), UriKind.Absolute, out var origin) ||
            !(origin.Scheme == Uri.UriSchemeHttps || (origin.Scheme == Uri.UriSchemeHttp && origin.IsLoopback)) ||
            origin.AbsolutePath != "/" || origin.UserInfo.Length != 0 ||
            origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new ArgumentException("Введіть HTTPS-адресу сервера. Для локального сервера також доступний HTTP.");
        Origin = origin;
        http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = origin,
            Timeout = TimeSpan.FromSeconds(30)
        };
        http.DefaultRequestHeaders.Add("X-AdminCore-Api", ApiVersion.ToString());
    }

    public async Task<SignedInUser> LoginAsync(string username, string password)
    {
        using var version = await http.GetAsync("api/version");
        if ((await ReadAsync<ServerVersion>(version)).ApiVersion != ApiVersion)
            throw new InvalidOperationException("Ця версія клієнта несумісна з API сервера.");
        using var response = await http.PostAsJsonAsync("api/auth/login", new { username, password });
        var user = await ReadAsync<SignedInUser>(response);
        if (user.ApiVersion != ApiVersion || string.IsNullOrEmpty(user.Token))
            throw new InvalidDataException("Сервер повернув несумісний сеанс.");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", user.Token);
        return user;
    }

    public async Task<ModuleInfo[]> GetModulesAsync()
    {
        using var response = await http.GetAsync("api/modules");
        return await ReadAsync<ModuleInfo[]>(response);
    }

    public async Task LogoutAsync()
    {
        using var response = await http.PostAsync("api/auth/logout", null);
        await EnsureSuccessAsync(response, default);
    }

    public async Task<byte[]> DownloadDesktopAsync(string moduleId)
    {
        const int limit = 32 * 1024 * 1024;
        string path = $"api/modules/{Uri.EscapeDataString(moduleId)}/assets/desktop";
        using var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead);
        await EnsureSuccessAsync(response, default);
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("Desktop-компонент перевищує 32 МіБ.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (output.Length + read > limit)
                throw new InvalidDataException("Desktop-компонент перевищує 32 МіБ.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    public IModuleClient Bind(string moduleId) => new ModuleClient(http, moduleId);

    private sealed class ModuleClient(HttpClient http, string moduleId) : IModuleClient
    {
        public async Task<T> InvokeAsync<T>(string operation, object? arguments = null,
            CancellationToken cancellationToken = default)
        {
            string path = $"api/modules/{Uri.EscapeDataString(moduleId)}/actions/{Uri.EscapeDataString(operation)}";
            using var response = await http.PostAsJsonAsync(path, arguments ?? new object(), cancellationToken);
            return await ReadAsync<T>(response, cancellationToken);
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct = default)
    {
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<T>(ct)
            ?? throw new InvalidDataException("Сервер надіслав порожню відповідь.");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        string message = $"Помилка сервера HTTP {(int)response.StatusCode}.";
        try
        {
            var data = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            foreach (var name in new[] { "detail", "message", "error", "title" })
            {
                if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty(name, out var value) &&
                    value.ValueKind == JsonValueKind.String)
                {
                    message = value.GetString()!;
                    break;
                }
            }
        }
        catch (JsonException) { }
        throw new HttpRequestException(message, null, response.StatusCode);
    }

    public void Dispose() => http.Dispose();
}
