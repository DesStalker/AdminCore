using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AdminCore.Desktop.Contracts;

namespace AdminCore.Desktop;

internal sealed record ModuleInfo(string Id, string Name, string Version, int ApiVersion, string DesktopType,
    string DesktopSha256, bool Enabled, bool Available, string Permission, string[] Capabilities, Dictionary<string, string> CapabilityPermissions,
    string? Icon = null, ModuleFeature[]? Features = null, bool ShowInMenu = true, ShellExtension[]? ShellExtensions = null);

internal sealed record ShellExtension(string Id, string Slot, string Presentation, string Icon, string Title, string Permission);

internal sealed record ModuleFeature(string Id, string DisplayName, string Permission, bool DefaultVisible,
    string? Description = null, string? Category = null);
internal sealed record PermissionLabel(string DisplayName, string? Description);

internal sealed record SignedInUser(string Token, string Username, bool IsAdmin, int ApiVersion);
internal sealed record GroupTag(string Id, string Name, string Color);
internal sealed record UserProfile(string Username, bool IsAdmin, string[] Permissions, string DisplayName, string Workplace,
    string Contact, string Notes, bool Active, long Revision, string[]? GroupIds = null, string[]? EffectivePermissions = null, GroupTag[]? Groups = null,
    Dictionary<string, bool>? FeatureVisibility = null)
{
    public string[] Grants => EffectivePermissions ?? Permissions;
    public override string ToString() => string.IsNullOrWhiteSpace(DisplayName) ? Username : $"{DisplayName} ({Username})";
}
internal sealed record Heartbeat(int ApiVersion, string ServerVersion, UserProfile Profile, ModuleInfo[] Modules);

internal sealed class RestrictedAccessException() : HttpRequestException(
    "Адміністратор тимчасово обмежив доступ до платформи. Спробуйте увійти пізніше.", null,
    System.Net.HttpStatusCode.ServiceUnavailable);

internal sealed class ServerSession : IDisposable
{
    private sealed record ServerVersion(int ApiVersion);
    public const int ApiVersion = 2;
    public UserProfile? Profile
    {
        get; private set;
    }
    private ModuleInfo[] available = [];
    public Func<string, string, Task>? OpenExtension { get; set; }
    public Func<string, JsonElement, Task>? Navigate
    {
        get; set;
    }
    public Uri Origin
    {
        get;
    }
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
        http.DefaultRequestHeaders.Add("X-AdminCore-Desktop-Contract", "5");
    }

    public async Task<SignedInUser> LoginAsync(string username, string password)
    {
        using var version = await http.GetAsync("api/version");
        if ((await ReadAsync<ServerVersion>(version)).ApiVersion != ApiVersion)
            throw new InvalidOperationException("Ця версія клієнта несумісна з API сервера.");
        using var response = await http.PostAsJsonAsync("api/auth/login", new
        {
            username,
            password
        });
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

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsync("api/auth/logout", null, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }
    public async Task<T> GetAsync<T>(string relativePath)
    {
        using var response = await http.GetAsync(relativePath);
        return await ReadAsync<T>(response);
    }
    public async Task<JsonElement?> SendAsync(HttpMethod method, string relativePath, HttpContent? content = null, Dictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(method, relativePath) { Content = content };
        if (headers is not null)
            foreach (var (name, value) in headers)
                request.Headers.Add(name, value);
        using var response = await http.SendAsync(request);
        await EnsureSuccessAsync(response, default);
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent || response.Content.Headers.ContentLength == 0)
            return null;
        var bytes = await response.Content.ReadAsByteArrayAsync();
        return bytes.Length == 0 ? null : JsonSerializer.Deserialize<JsonElement>(bytes);
    }

    public async Task<Heartbeat> HeartbeatAsync()
    {
        using var response = await http.GetAsync("api/heartbeat");
        var beat = await ReadAsync<Heartbeat>(response);
        if (beat.ApiVersion != ApiVersion)
            throw new InvalidDataException("Сервер вимагає оновити клієнт.");
        Profile = beat.Profile;
        available = beat.Modules;
        return beat;
    }
    public async Task<byte[]> DownloadDesktopAsync(ModuleInfo module)
    {
        const int limit = 32 * 1024 * 1024;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"api/modules/{Uri.EscapeDataString(module.Id)}/assets/desktop");
        request.Headers.Add("X-AdminCore-Module-Version", module.Version);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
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

    public IModuleClient Bind(ModuleInfo module, JsonElement? context, CancellationToken lifetime = default,
        bool globalTrigger = false) => new ModuleClient(this, module, context, lifetime, globalTrigger);

    private sealed class ModuleClient(ServerSession session, ModuleInfo module, JsonElement? context,
        CancellationToken lifetime, bool globalTrigger) : IModuleClient
    {
        public JsonElement? Context => context;
        public CancellationToken Lifetime => lifetime;
        public Task OpenExtensionAsync(string id)
        {
            lifetime.ThrowIfCancellationRequested();
            return session.OpenExtension?.Invoke(module.Id, id) ?? throw new InvalidOperationException("Розширення недоступне.");
        }
        public void ShowSystemNotification(string id, string title, string message)
        {
            lifetime.ThrowIfCancellationRequested();
            if (!globalTrigger) throw new InvalidOperationException("Повідомлення може показувати лише глобальний елемент.");
            SystemNotifications.Show(module.Id, id, title, message);
        }
        public bool Can(string permission) => session.Profile is { } p && (p.IsAdmin || p.Grants.Contains(permission));
        public bool IsFeatureVisible(string featureId)
        {
            foreach (var target in session.available)
            {
                var feature = target.Features?.FirstOrDefault(f => f.Id == featureId);
                if (feature is not null)
                    return target.Enabled && target.Available && Can(target.Permission) && Can(feature.Permission) &&
                        (session.Profile?.FeatureVisibility?.GetValueOrDefault(featureId, feature.DefaultVisible) ?? feature.DefaultVisible);
            }
            return false;
        }
        public bool HasCapability(string moduleId, string capability) => session.available.FirstOrDefault(m => m.Id == moduleId) is { } target &&
            target.Capabilities.Contains(capability) && Can(target.CapabilityPermissions.GetValueOrDefault(capability, target.Permission));
        public Task NavigateAsync(string moduleId, JsonElement data)
        {
            lifetime.ThrowIfCancellationRequested();
            return session.Navigate?.Invoke(moduleId, data.Clone()) ?? throw new InvalidOperationException("Навігація недоступна.");
        }
        public async Task<T> InvokeAsync<T>(string operation, object? arguments = null,
            CancellationToken cancellationToken = default)
        {
            string path = $"api/modules/{Uri.EscapeDataString(module.Id)}/actions/{Uri.EscapeDataString(operation)}";
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(arguments ?? new object()) };
            request.Headers.Add("X-AdminCore-Module-Version", module.Version);
            using var scope = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
            using var response = await session.http.SendAsync(request, scope.Token);
            var result = await ReadAsync<T>(response, scope.Token);
            scope.Token.ThrowIfCancellationRequested();
            return result;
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
        if (response.IsSuccessStatusCode)
            return;
        string message = $"Помилка сервера HTTP {(int)response.StatusCode}.";
        try
        {
            var data = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
            if (data.ValueKind == JsonValueKind.Object && new[] { "code", "error" }.Any(key =>
                data.TryGetProperty(key, out var code) && code.ValueKind == JsonValueKind.String && code.GetString() == "access_restricted"))
                throw new RestrictedAccessException();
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
        var localized = message switch
        {
            "Invalid login or password." => "Перевірте логін і пароль.",
            "Administrator access required." => "Потрібні права адміністратора.",
            "Authentication required." => "Сеанс завершився. Увійдіть знову.",
            "Module permission required." or "Operation permission required." => "Для цієї дії бракує дозволу.",
            "Module is disabled or unavailable." => "Модуль тимчасово недоступний.",
            "Module is not installed." => "Модуль не встановлено.",
            "Module version changed or was not supplied. Refresh the module catalog." => "Змінилася версія модуля. Відкрийте його знову.",
            "Module initialization failed. Check migration, package and provisioning access." => "Не вдалося встановити пакет. Перевірте сумісність і журнал сервера.",
            "Invalid .acmod archive or component." or "Invalid manifest JSON." or "Unsupported or incomplete module manifest." =>
                "Пакет не пройшов перевірку. Перевірте формат .acmod, маніфест і сумісність версії.",
            "Upgrade failed. The previous module and database were retained." =>
                "Оновлення не вдалося. Попередня версія модуля та його дані збережені.",
            "Module is already installed." => "Модуль уже встановлено. Для нової версії оберіть «Оновити пакет».",
            "Username already exists." => "Цей логін вже використовується.",
            _ when message.All(c => c < 128) => response.StatusCode switch
            {
                HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => "Сервер відхилив запит. Перевірте введені дані або сумісність пакета.",
                HttpStatusCode.Conflict => "Стан даних змінився або операція конфліктує з наявним записом. Перечитайте картку чи список модулів.",
                HttpStatusCode.Forbidden => "Для цієї дії бракує дозволу.",
                HttpStatusCode.NotFound => "Запитаний ресурс недоступний.",
                HttpStatusCode.TooManyRequests => "Забагато спроб. Зачекайте й повторіть дію.",
                _ => $"Сервер не виконав операцію (HTTP {(int)response.StatusCode})."
            },
            _ => message
        };
        throw new HttpRequestException(localized, null, response.StatusCode);
    }

    public void Dispose() => http.Dispose();
}
