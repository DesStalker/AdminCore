using AdminCore.Kernel;

namespace AdminCore.Server;

internal sealed class ModuleEventWorker(ModuleKernel kernel) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
            await kernel.DispatchEventsAsync(stoppingToken);
    }
}
