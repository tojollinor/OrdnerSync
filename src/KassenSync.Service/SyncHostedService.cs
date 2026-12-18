using KassenSync.Core.Services;
using KassenSync.Core.Models;
using System.Threading.Channels;

namespace KassenSync.Service;

public sealed class SyncHostedService(SyncEngine engine, SettingsStore settingsStore,
    JobRuntimeStateStore runtime, ILogger<SyncHostedService> logger) : BackgroundService
{
    private readonly Channel<bool> _changes = Channel.CreateBounded<bool>(1);
    private readonly List<FileSystemWatcher> _watchers = new();

    private void Wake() => _changes.Writer.TryWrite(true);

    private void Changed(object sender, FileSystemEventArgs args)
    {
        if (args.Name?.Contains(".ordnersync", StringComparison.OrdinalIgnoreCase) != true)
            Wake();
    }

    private void Watch(SyncJob job)
    {
        // Called inside the job's Windows session, including for protected SMB shares.
        foreach (var root in new[] { job.SourceFolder, job.TargetFolder })
        {
            try
            {
                var watcher = new FileSystemWatcher(root) { IncludeSubdirectories = job.IncludeSubdirectories };
                _watchers.Add(watcher);
                watcher.Changed += Changed;
                watcher.Created += Changed;
                watcher.Deleted += Changed;
                watcher.Renamed += Changed;
                watcher.Error += (_, _) => Wake();
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                logger.LogDebug(ex, "Ordner wird periodisch geprüft: {Root}", root);
            }
        }
    }

    private void StopWatching()
    {
        foreach (var watcher in _watchers) watcher.Dispose();
        _watchers.Clear();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        engine.SettingsSaved += Wake;
        engine.LiveScanStarting += Watch;
        try { await MonitorAsync(stoppingToken); }
        finally
        {
            engine.SettingsSaved -= Wake;
            engine.LiveScanStarting -= Watch;
            StopWatching();
        }
    }

    private async Task MonitorAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            StopWatching();
            int seconds = 30;
            try
            {
                var settings = await settingsStore.LoadAsync(stoppingToken);
                seconds = settings.RescanIntervalSeconds;
                await engine.RunAsync(settings, true, ct: stoppingToken, reload: async () =>
                {
                    var latest = await settingsStore.LoadAsync(stoppingToken);
                    AppSettingsValidator.Validate(latest);
                    if (latest.Jobs.Any(job => job.Enabled && job.LiveSync)) seconds = 3;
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
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
            try
            {
                await _changes.Reader.ReadAsync(timeout.Token);
                await Task.Delay(750, stoppingToken);
                _changes.Reader.TryRead(out _);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }
        }
    }
}
