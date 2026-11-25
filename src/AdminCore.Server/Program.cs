using System.Text.Json;
using System.Threading.RateLimiting;
using AdminCore.Kernel;
using AdminCore.Server;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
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
    var success = args[0] == "create-admin" ? await accounts.CreateAsync(username, password, true, [], default)
        : await accounts.RotateAdminAsync(username, password);
    Console.WriteLine(success ? "Administrator credential saved." : "Account did not satisfy command preconditions.");
    Environment.ExitCode = success ? 0 : 2;
    return;
}

await using var kernel = new ModuleKernel(core, Required("ProvisionerConnection"), Path.GetFullPath(Required("ModuleRoot")));
await kernel.InitializeAsync();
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
app.UseForwardedHeaders();
app.Use(async (context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self' blob:; style-src 'self' 'unsafe-inline'; img-src 'self' data:; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
    if (context.Request.Path.StartsWithSegments("/api")) context.Response.Headers.CacheControl = "no-store";
    try { await next(context); }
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
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
}
app.UseRouting();
app.UseRateLimiter();
app.Use(async (context, next) =>
{
    var access = context.GetEndpoint()?.Metadata.GetMetadata<Access>();
    if (access is null) { await next(context); return; }
    var header = context.Request.Headers.Authorization.ToString();
    var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..] : "";
    var account = await accounts.ResolveAsync(token, context.RequestAborted);
    if (account is null) { await Error(context, 401, "Authentication required."); return; }
    if (access.Admin && !account.IsAdmin) { await Error(context, 403, "Administrator access required."); return; }
    if (context.Request.Headers["X-AdminCore-Api"].ToString() != "1")
    {
        await Error(context, 426, "AdminCore API version 1 required."); return;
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
app.MapGet("/api/version", () => new { apiVersion = 1, version = "1.0.0" });
app.MapPost("/api/auth/login", async (Login input, CancellationToken ct) =>
{
    var result = await accounts.LoginAsync(input, ct);
    return result is { } login
        ? Results.Ok(new { login.Token, login.Account.Username, login.Account.IsAdmin, apiVersion = 1 })
        : Results.Json(new { error = "Invalid login or password." }, statusCode: 401);
}).RequireRateLimiting("login");
var user = app.MapGroup("/api").WithMetadata(new Access(false));
user.MapPost("/auth/logout", async (HttpContext h, CancellationToken ct) =>
{
    await accounts.LogoutAsync(h.Request.Headers.Authorization.ToString()[7..], ct);
    return Results.NoContent();
});
user.MapGet("/settings", async (CancellationToken ct) => new { platformName = await accounts.GetNameAsync(ct) });
user.MapGet("/modules", (HttpContext h) => kernel.List().Where(m => m.Available && m.Enabled && Current(h).Allows(m.Permission)));
user.MapGet("/modules/{id}/assets/{kind}", (string id, string kind, HttpContext h) =>
{
    var asset = kernel.GetAsset(id, kind, Current(h).Allows);
    return Results.File(asset.Path, asset.ContentType);
});
user.MapPost("/modules/{id}/actions/{action}", (string id, string action, JsonElement input, HttpContext h, CancellationToken ct) =>
    kernel.InvokeAsync(id, action, input, Current(h).Allows, ct));
user.MapPost("/broker/{id}/{capability}", (string id, string capability, JsonElement input, HttpContext h, CancellationToken ct) =>
    kernel.InvokeCapabilityAsync(id, capability, input, Current(h).Allows, ct));
var admin = app.MapGroup("/api/admin").WithMetadata(new Access(true));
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
admin.MapPost("/modules/import", async (HttpRequest request, CancellationToken ct) =>
    Results.Ok(await kernel.ImportAsync(request.Body, ct)));
admin.MapPut("/modules/{id}/enabled", async (string id, Toggle input, CancellationToken ct) =>
    input.Enabled.HasValue ? Results.Ok(await kernel.SetEnabledAsync(id, input.Enabled.Value, ct)) : Results.BadRequest(new { error = "enabled required." }));
admin.MapPost("/users", async (CreateAccount input, CancellationToken ct) =>
{
    try
    {
        return await accounts.CreateAsync(input.Username, input.Password, false, input.Permissions ?? [], ct)
            ? Results.StatusCode(201) : Results.Conflict(new { error = "Username already exists." });
    }
    catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
});
await app.RunAsync();

static Account Current(HttpContext h) => (Account)h.Items[typeof(Account)]!;
static Task Error(HttpContext h, int status, string error) => Results.Json(new { error }, statusCode: status).ExecuteAsync(h);
internal sealed record Access(bool Admin);
internal sealed record Toggle(bool? Enabled);
