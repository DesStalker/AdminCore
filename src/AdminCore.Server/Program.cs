using System.Text.Json;
using System.Threading.RateLimiting;
using AdminCore.Kernel;
using AdminCore.Contracts;
using AdminCore.Server;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
string Required(string key) => builder.Configuration[$"AdminCore:{key}"] ??
    throw new InvalidOperationException($"Missing AdminCore:{key} setting.");
var core = Required("CoreConnection");
var accounts = new Accounts(core);
await accounts.InitializeAsync();

// OS-local bootstrap. Read the password through stdin so it never appears in argv.
if (args is ["create-admin" or "rotate-admin", var username])
{
    var password = Console.ReadLine() ?? throw new InvalidOperationException("Password expected on stdin.");
    var success = args[0] == "create-admin" ? await accounts.CreateAsync(username, password, true, [], default) is not null
        : await accounts.RotateAdminAsync(username, password);
    Console.WriteLine(success ? "Administrator credential saved." : "Account did not satisfy command preconditions.");
    Environment.ExitCode = success ? 0 : 2;
    return;
}

await using var kernel = new ModuleKernel(core, Required("ProvisionerConnection"), Path.GetFullPath(Required("ModuleRoot")))
{
    EventDirectory = accounts.EventActorsAsync, StaffLookup = accounts.EligibleAsync,
    ApplyInitialPermissions = Accounts.OnModuleDefaultsAsync
};
await kernel.InitializeAsync();
builder.Services.AddHostedService(_ => new ModuleEventWorker(kernel));
builder.Services.Configure<ForwardedHeadersOptions>(o =>
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = 32 * 1024 * 1024);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = 429;
    options.AddPolicy("login", context => RateLimitPartition.GetSlidingWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new SlidingWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 6 }));
});
var app = builder.Build();
var releaseVersion = typeof(DesktopDistribution).Assembly.GetName().Version!.ToString(3);
app.UseForwardedHeaders();
app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self' blob:; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    if (context.Request.Path.StartsWithSegments("/api")) context.Response.Headers.CacheControl = "no-store";
    try { await next(context); }
    catch (UserAccessRestrictedException) when (!context.Response.HasStarted)
    {
        await Results.Json(new { code = "access_restricted", error = "Адміністратор тимчасово обмежив доступ користувачів. Спробуйте увійти пізніше." },
            statusCode: 503).ExecuteAsync(context);
    }
    catch (KernelException ex) when (!context.Response.HasStarted)
    {
        await Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode).ExecuteAsync(context);
    }
    catch (BadHttpRequestException ex) when (!context.Response.HasStarted)
    {
        await Results.Json(new { error = "Invalid request." }, statusCode: ex.StatusCode).ExecuteAsync(context);
    }
    catch (Exception ex) when (!context.Response.HasStarted && !context.RequestAborted.IsCancellationRequested)
    {
        // Configuration and provider exceptions may contain connection or module details.
        app.Logger.LogError("Request {TraceId} failed ({Type})", context.TraceIdentifier, ex.GetType().Name);
        await Results.Json(new { error = "Server operation failed.", traceId = context.TraceIdentifier }, statusCode: 500).ExecuteAsync(context);
    }
});
var www = Path.Combine(AppContext.BaseDirectory, "wwwroot");
if (Directory.Exists(www))
{
    var files = new PhysicalFileProvider(www);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    var webTypes = new FileExtensionContentTypeProvider();
    webTypes.Mappings.Remove(".exe");
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files, ContentTypeProvider = webTypes });
}
app.UseRouting();
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    var access = context.GetEndpoint()?.Metadata.GetMetadata<Access>();
    if (access is null) { await next(context); return; }
    context.Response.Headers.CacheControl = "private, no-store";
    var header = context.Request.Headers.Authorization.ToString();
    var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..] : "";
    var account = await accounts.ResolveAsync(token, context.RequestAborted);
    if (account is null) { await Error(context, 401, "Authentication required."); return; }
    if (access.Admin && !account.IsAdmin) { await Error(context, 403, "Administrator access required."); return; }
    if (!account.IsAdmin && account.AccessRestricted && context.GetEndpoint()?.Metadata.GetMetadata<AllowRestrictedLogout>() is null)
        throw new UserAccessRestrictedException();
    if (context.Request.Headers["X-AdminCore-Api"].ToString() is not ("1" or "2"))
    {
        await Error(context, 426, "Потрібна сумісна версія API AdminCore (1 або 2)."); return;
    }
    context.Items[typeof(Account)] = account;
    await next(context);
});
app.MapGet("/healthz", async (CancellationToken ct) =>
{
    await using var db = new NpgsqlConnection(core);
    await db.OpenAsync(ct);
    return Results.Ok(new { status = "ok" });
});
app.MapGet("/api/version", (HttpRequest r) => new { apiVersion = r.Headers["X-AdminCore-Api"] == "1" ? 1 : 2,
    minApiVersion = 1, version = releaseVersion });
DesktopDistribution.Map(app);
app.MapPost("/api/auth/login", async (Login input, HttpRequest r, CancellationToken ct) =>
{
    var requested = r.Headers["X-AdminCore-Api"].ToString();
    if (requested is not ("" or "1" or "2")) return Results.StatusCode(426);
    var result = await accounts.LoginAsync(input, ct);
    return result is { } login
        ? Results.Ok(new { login.Token, login.Account.Username, login.Account.IsAdmin, login.Account.Permissions, apiVersion = requested == "2" ? 2 : 1 })
        : Results.Json(new { error = "Перевірте логін і пароль." }, statusCode: 401);
}).RequireRateLimiting("login");
var user = app.MapGroup("/api").WithMetadata(new Access(false));
user.MapPost("/auth/logout", async (HttpContext h, CancellationToken ct) =>
{
    await accounts.LogoutAsync(h.Request.Headers.Authorization.ToString()[7..], ct);
    return Results.NoContent();
}).WithMetadata(new AllowRestrictedLogout());
user.MapGet("/settings", async (CancellationToken ct) => new { platformName = await accounts.GetNameAsync(ct) });
IEnumerable<ModuleInfo> Catalog(HttpContext h) => kernel.List().Where(m => m.Available && m.Enabled &&
    (m.ApiVersion == 1 || h.Request.Headers["X-AdminCore-Api"] == "2") && Current(h).Allows(m.Permission))
    .Select(m => m with { ShellExtensions = m.ShellExtensions.Where(e => Current(h).Allows(e.Permission)).ToArray() });
ModuleActor Actor(HttpContext h)
{
    var a = Current(h);
    return new(a.Username,a.IsAdmin,a.EffectivePermissions,a.DisplayName,a.Workplace,a.Contact,a.Notes, (permission,ct) =>
    {
        var module = kernel.List().FirstOrDefault(m => m.Available && m.Enabled &&
            m.ActionPermissions.Values.Contains(permission) && a.Allows(m.Permission) && a.Allows(permission));
        if (module is null) throw new ModuleForbiddenException("Недостатньо прав для перегляду відповідальних.");
        return accounts.EligibleAsync(permission,module.Permission,ct);
    });
}
string? ModuleVersion(HttpContext h,string id)
{
    if (h.Request.Headers["X-AdminCore-Api"] != "2" && kernel.List().Any(m => m.Id == id && m.ApiVersion > 1))
        throw new KernelException(426,"Модуль потребує новішого клієнта.");
    return h.Request.Headers["X-AdminCore-Module-Version"].FirstOrDefault();
}
user.MapGet("/modules", Catalog);
Account SessionProfile(HttpContext h) => Current(h) with { Permissions=Current(h).EffectivePermissions };
user.MapGet("/profile", SessionProfile);
user.MapGet("/heartbeat", (HttpContext h) => new { apiVersion = h.Request.Headers["X-AdminCore-Api"] == "2" ? 2 : 1,
    serverVersion = releaseVersion, profile = SessionProfile(h), modules = Catalog(h) });
user.MapGet("/modules/{id}/assets/{kind}", async (string id, string kind, HttpContext h, CancellationToken ct) =>
{
    var desktopContract = h.Request.Headers["X-AdminCore-Desktop-Contract"].ToString() switch { "5" => 5, "4" => 4, "3" => 3, "2" => 2, _ => 1 };
    var asset = await kernel.ReadAssetAsync(id,kind,Actor(h),ModuleVersion(h,id),ct,desktopContract);
    return Results.Bytes(asset.Bytes, asset.ContentType);
});
user.MapPost("/modules/{id}/actions/{action}", (string id, string action, JsonElement input, HttpContext h, CancellationToken ct) =>
    kernel.InvokeAsync(id, action, input, Actor(h), ModuleVersion(h,id), ct));
user.MapPost("/broker/{id}/{capability}", (string id, string capability, JsonElement input, HttpContext h, CancellationToken ct) =>
    kernel.InvokeCapabilityAsync(id, capability, input, Actor(h), ModuleVersion(h,id), ct));
var admin = app.MapGroup("/api/admin").WithMetadata(new Access(true));
admin.MapGet("/groups", (CancellationToken ct) => accounts.GroupsAsync(ct));
admin.MapPost("/groups", async (GroupEdit input, CancellationToken ct) =>
{
    var saved = await accounts.SaveGroupAsync(null,input,ct);
    return Results.Created($"/api/admin/groups/{saved.Id}",saved);
});
admin.MapPut("/groups/{id:guid}", (Guid id, GroupEdit input, CancellationToken ct) => accounts.SaveGroupAsync(id,input,ct));
admin.MapDelete("/groups/{id:guid}", async (Guid id, HttpRequest req, CancellationToken ct) =>
{
    if (!Guid.TryParse(req.Headers["X-Confirm-Group"],out var confirmed) || confirmed!=id ||
        !long.TryParse(req.Headers["X-Group-Revision"],out var revision))
        return Results.BadRequest(new {error="Підтвердіть видалення вибраної групи та її поточну ревізію."});
    await accounts.DeleteGroupAsync(id,revision,ct);
    return Results.NoContent();
});
admin.MapGet("/access", (HttpContext h) => new { restricted = Current(h).AccessRestricted });
admin.MapPut("/access", async (AccessSetting input, CancellationToken ct) =>
{
    if (input.Restricted is not bool restricted) return Results.BadRequest(new { error = "Вкажіть режим доступу." });
    await accounts.SetRestrictionAsync(restricted, ct);
    return Results.Ok(new { restricted });
});
admin.MapPut("/settings/platform-name", async (JsonElement input, CancellationToken ct) =>
{
    var name = input.ValueKind == JsonValueKind.Object && input.TryGetProperty("value", out var value)
        && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() : null;
    if (name is null || name.Length is < 1 or > 100 || name.Any(char.IsControl))
        return Results.BadRequest(new { error = "Platform name must contain 1–100 characters on a single line." });
    await accounts.SetNameAsync(name, ct);
    return Results.NoContent();
});
admin.MapGet("/modules", () => kernel.List());
admin.MapPost("/modules/{id}/initial-permissions/decide", (string id, InitialDecision decision, CancellationToken ct) =>
    accounts.DecideInitialAsync(id, decision, ct));
admin.MapPost("/modules/import", async (HttpRequest request, CancellationToken ct) =>
    Results.Ok(await kernel.ImportAsync(request.Body, ct)));
admin.MapPut("/modules/{id}/package", (string id, HttpRequest r, CancellationToken ct) =>
    kernel.UpgradeAsync(id,r.Headers["X-AdminCore-Module-Version"].ToString(),r.Body,ct));
admin.MapDelete("/modules/{id}", async (string id, HttpRequest r, CancellationToken ct) =>
{
    await kernel.DeleteAsync(id,r.Headers["X-AdminCore-Module-Version"].ToString(),r.Headers["X-Confirm-Module"].ToString(),ct);
    return Results.NoContent();
});
admin.MapPut("/modules/{id}/enabled", async (string id, Toggle input, CancellationToken ct) =>
    input.Enabled.HasValue ? Results.Ok(await kernel.SetEnabledAsync(id, input.Enabled.Value, ct)) : Results.BadRequest(new { error = "enabled required." }));
IReadOnlySet<string> KnownFeatures() => kernel.List().SelectMany(m => m.Features).Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
admin.MapPost("/users", async (CreateAccount input, CancellationToken ct) =>
{
    try
    {
        Accounts.ValidateVisibility(input.FeatureVisibility, KnownFeatures());
        var created = await accounts.CreateAsync(input.Username, input.Password, input.IsAdmin, input.Permissions ?? [], ct,
            input.DisplayName,input.Workplace,input.Contact,input.Notes,input.GroupIds,input.FeatureVisibility);
        return created is not null ? Results.Json(created, statusCode:201) : Results.Conflict(new { error = "Username already exists." });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
});
admin.MapGet("/users", (CancellationToken ct) => accounts.ListAsync(ct));
admin.MapPut("/users/{username}", async (string username, AccountEdit input, CancellationToken ct) =>
{
    try { return Results.Ok(await accounts.EditAsync(username,input,ct,KnownFeatures())); }
    catch (ArgumentException ex) { return Results.BadRequest(new { error=ex.Message }); }
});
await app.RunAsync();

static Account Current(HttpContext h) => (Account)h.Items[typeof(Account)]!;
static Task Error(HttpContext h, int status, string error) => Results.Json(new { error }, statusCode: status).ExecuteAsync(h);
internal sealed record Access(bool Admin);
internal sealed record AllowRestrictedLogout;
internal sealed record AccessSetting(bool? Restricted);
internal sealed record Toggle(bool? Enabled);
