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
    bool simulate = args[0] == "simulate";
    var config = await CollectorConfig.LoadAsync(args[1], simulate, ct);
    var states = config.Devices.ToDictionary(d => d.Id, d => new SimulatedDevice(d));
    var username = Environment.GetEnvironmentVariable("ADMINCORE_COLLECTOR_USER");
    var password = Environment.GetEnvironmentVariable("ADMINCORE_COLLECTOR_PASSWORD");
    if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password)) throw new InvalidDataException("Missing collector credentials.");
    using var platform = new PlatformClient(config.Server, username, password);
    using var printerHttp = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(6), MaxResponseContentBufferSize = 1024 * 1024 };
    var reader = new IppReader(printerHttp);
    int failures;
    try {
        do {
            failures = 0;
            foreach (var device in config.Devices) {
                var packet = simulate ? states[device.Id].Sample() : await reader.PollAsync(device.Uri!, ct);
                if (packet == null) { Console.WriteLine($"{device.Id} simulator silent"); continue; }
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
