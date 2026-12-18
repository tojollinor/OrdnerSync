using KassenSync.Core.Services;

namespace KassenSync.Service;

public sealed class SyncHostedService(SyncEngine engine, SettingsStore settingsStore,
    JobRuntimeStateStore runtime, ILogger<SyncHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            int seconds = 30;
            try
            {
                var settings = await settingsStore.LoadAsync(stoppingToken);
                seconds = settings.RescanIntervalSeconds;
                await engine.RunAsync(settings, true, ct: stoppingToken, reload: async () =>
                {
                    var latest = await settingsStore.LoadAsync(stoppingToken);
                    AppSettingsValidator.Validate(latest);
                    foreach (var job in latest.Jobs)
                    {
                        if (NetworkAccess.Shares(job).Length == 0)
                            runtime.UpdateTargetPresence(job.Id, Directory.Exists(job.TargetFolder));
                        if (runtime.IsWaiting(job.Id)) job.Enabled = false;
                    }
                    return latest;
                });
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Synchronization paused: {Message}", ex.Message); }
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, seconds)), stoppingToken);
        }
    }
}
