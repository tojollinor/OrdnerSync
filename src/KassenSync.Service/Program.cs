using KassenSync.Core.Services;
using KassenSync.Service;

if (args.Any(x => string.Equals(x, "--install-service", StringComparison.OrdinalIgnoreCase)))
{
    Environment.ExitCode = ServiceInstaller.Install();
    return;
}

if (args.Any(x => string.Equals(x, "--uninstall-service", StringComparison.OrdinalIgnoreCase)))
{
    Environment.ExitCode = ServiceInstaller.Uninstall();
    return;
}

if (args.Any(x => string.Equals(x, "--start-service", StringComparison.OrdinalIgnoreCase)))
{
    Environment.ExitCode = ServiceInstaller.Start();
    return;
}

if (args.Any(x => string.Equals(x, "--stop-service", StringComparison.OrdinalIgnoreCase)))
{
    Environment.ExitCode = ServiceInstaller.Stop();
    return;
}

if (args.Any(x => string.Equals(x, "--restart-service", StringComparison.OrdinalIgnoreCase)))
{
    Environment.ExitCode = ServiceInstaller.Restart();
    return;
}

if (args.Any(x => string.Equals(x, "--enable-autostart", StringComparison.OrdinalIgnoreCase)))
{
    Environment.ExitCode = ServiceInstaller.SetAutoStart(true);
    return;
}

if (args.Any(x => string.Equals(x, "--disable-autostart", StringComparison.OrdinalIgnoreCase)))
{
    Environment.ExitCode = ServiceInstaller.SetAutoStart(false);
    return;
}

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(options => options.ServiceName = ServiceInstaller.ServiceName);
builder.Services.AddSingleton<SettingsStore>();
builder.Services.AddSingleton<IndexDatabase>();
builder.Services.AddSingleton<FileHashService>();
builder.Services.AddSingleton<FileStabilityService>();
builder.Services.AddSingleton<FolderIndexer>();
builder.Services.AddSingleton<TargetPathService>();
builder.Services.AddSingleton<FileCopyService>();
builder.Services.AddSingleton<CopyStateStore>();
builder.Services.AddSingleton<JobRuntimeStateStore>();
builder.Services.AddSingleton(provider => new SyncEngine
{
    CopyState = provider.GetRequiredService<CopyStateStore>(),
    RunAsJob = NetworkSession.Run,
    NetworkPresence = provider.GetRequiredService<JobRuntimeStateStore>().UpdateTargetPresence
});
builder.Services.AddHostedService<Worker>();
builder.Services.AddHostedService<SyncHostedService>();
builder.Services.AddHostedService<IpcServerHostedService>();

var host = builder.Build();
await host.Services.GetRequiredService<IndexDatabase>().InitializeAsync();
await host.Services.GetRequiredService<SyncEngine>().ImportLegacyAsync(
    host.Services.GetRequiredService<IndexDatabase>(), await host.Services.GetRequiredService<SettingsStore>().LoadAsync());
await host.RunAsync();
