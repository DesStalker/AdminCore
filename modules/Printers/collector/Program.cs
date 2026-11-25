using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AdminCore.PrinterCollector;

if (args.Length is < 2 or > 3 || args[0] is not ("collect" or "simulate") || args.Length == 3 && args[2] != "--once")
{
    Console.Error.WriteLine("Usage: AdminCore.PrinterCollector collect|simulate CONFIG.json [--once]");
    return 2;
}
using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stopping.Cancel(); };
var ct = stopping.Token;
try {
    var config = JsonSerializer.Deserialize<CollectorConfig>(await File.ReadAllTextAsync(args[1], ct), JsonSerializerOptions.Web);
    if (config?.Server is not { IsAbsoluteUri: true } server ||
        (server.Scheme != "https" && !(server.Scheme == "http" && server.IsLoopback)) ||
        server.PathAndQuery != "/" || server.UserInfo != "" || server.Fragment != "" ||
        config.Devices == null || config.Devices.Length is < 1 or > 128 || config.IntervalSeconds is < 5 or > 240)
        throw new InvalidDataException("Invalid collector configuration.");
    bool simulate = args[0] == "simulate";
    var ids = new HashSet<string>();
    foreach (var device in config.Devices) {
        if (device?.Id == null || !Regex.IsMatch(device.Id, @"\A[a-z][a-z0-9-]{0,63}\z") || !ids.Add(device.Id) ||
            (simulate ? device.Uri != null : device.Uri is not {IsAbsoluteUri:true} uri ||
             uri.Scheme is not ("ipp" or "ipps") || uri.UserInfo != "" || uri.Query != "" || uri.Fragment != "" || uri.Host == ""))
            throw new InvalidDataException("Configure unique device IDs and explicit IPP URIs only for real collection.");
    }
    var username = Environment.GetEnvironmentVariable("ADMINCORE_COLLECTOR_USER");
    var password = Environment.GetEnvironmentVariable("ADMINCORE_COLLECTOR_PASSWORD");
    if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password)) throw new InvalidDataException("Missing collector credentials.");
    using var platformHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { BaseAddress = server, Timeout = TimeSpan.FromSeconds(20) };
    platformHttp.DefaultRequestHeaders.Add("X-AdminCore-Api", "2");
    var platform = new PlatformClient(platformHttp, username, password);
    using var printerHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 1024 * 1024 };
    var reader = new IppReader(printerHttp);
    int cycle = 0, failures;
    try {
        do {
            failures = 0;
            foreach (var device in config.Devices) {
                JsonObject packet = simulate ? Simulator.Sample(cycle) : await reader.PollAsync(device.Uri!, ct);
                packet["source"] = simulate ? "simulator" : "ipp";
                packet["deviceId"] = device.Id;
                packet["observedAt"] = DateTimeOffset.UtcNow;
                try {
                    await platform.Upload(packet, ct);
                    Console.WriteLine($"{device.Id} {packet["source"]} {packet["outcome"]} submitted");
                } catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or InvalidDataException or OperationCanceledException) {
                    failures++;
                    Console.Error.WriteLine($"{device.Id} submission failed ({ex.GetType().Name}, HTTP {(ex as HttpRequestException)?.StatusCode}).");
                }
            }
            if (args.Length == 3) break;
            cycle++;
            await Task.Delay(TimeSpan.FromSeconds(config.IntervalSeconds), ct);
        } while (!ct.IsCancellationRequested);
    } finally {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        try { await platform.Logout(limit.Token); } catch (Exception e) when (e is OperationCanceledException or HttpRequestException) { }
    }
    return failures == 0 ? 0 : 1;
} catch (OperationCanceledException) when (ct.IsCancellationRequested) { return 0; }
catch (Exception e) {
    Console.Error.WriteLine("Collector stopped: " + (e is InvalidDataException ? e.Message : e.GetType().Name));
    return 2;
}
internal sealed record CollectorConfig(Uri? Server, Device[]? Devices, int IntervalSeconds = 60);
internal sealed record Device(string Id, Uri? Uri);
