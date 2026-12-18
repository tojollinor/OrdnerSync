using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using KassenSync.Core.Ipc;
using KassenSync.Core.Models;
using KassenSync.Core.Services;

namespace KassenSync.Service;

public sealed class IpcServerHostedService(
    IndexDatabase database,
    SettingsStore settingsStore,
    JobRuntimeStateStore runtimeStateStore,
    SyncEngine engine,
    ILogger<IpcServerHostedService> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var pipe = CreatePipe();
                try { await pipe.WaitForConnectionAsync(stoppingToken); }
                catch { await pipe.DisposeAsync(); throw; }
                _ = Task.Run(async () =>
                {
                    await using (pipe)
                    {
                        try { await HandleClientAsync(pipe, stoppingToken); }
                        catch (Exception ex) when (ex is not OperationCanceledException) { logger.LogWarning(ex, "IPC client disconnected."); }
                    }
                }, CancellationToken.None);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "IPC server error.");
                await Task.Delay(500, stoppingToken);
            }
        }
    }

    private static NamedPipeServerStream CreatePipe()
    {
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            PipeAccessRights.ReadWrite,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl,
            AccessControlType.Allow));

        return NamedPipeServerStreamAcl.Create(
            IpcConstants.PipeName,
            PipeDirection.InOut,
            NamedPipeServerStream.MaxAllowedServerInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous,
            0,
            0,
            security);
    }

    private async Task HandleClientAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(stream, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        var line = await reader.ReadLineAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(line)) return;

        IpcResponse response;
        try
        {
            var request = JsonSerializer.Deserialize<IpcRequest>(line, JsonOptions)
                          ?? throw new InvalidOperationException("Ungültige IPC-Anfrage.");
            string? sid = null;
            if (request.Type is IpcMessageTypes.SaveSettings or IpcMessageTypes.TestNetwork or IpcMessageTypes.BindFolders)
                ((NamedPipeServerStream)stream).RunAsClient(() =>
                {
                    using var identity = WindowsIdentity.GetCurrent();
                    sid = identity.User!.Value;
                });
            response = await HandleRequestAsync(request, cancellationToken, sid);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "IPC request failed.");
            response = IpcResponse.Fail(ex.Message);
        }

        await writer.WriteLineAsync(JsonSerializer.Serialize(response, JsonOptions));
    }

    private async Task<IpcResponse> HandleRequestAsync(IpcRequest request, CancellationToken cancellationToken, string? sid)
    {
        void SetIdentity(SyncJob job)
        {
            job.Options ??= SyncOptions.Legacy(job);
            job.Options.NetworkSid = NetworkAccess.Shares(job).Length > 0 && job.Options.NetworkSecret is null ? sid : null;
        }
        switch (request.Type)
        {
            case IpcMessageTypes.NetworkKey:
                return IpcResponse.Ok(NetworkSession.PublicKey());
            case IpcMessageTypes.TestNetwork:
            {
                var job = request.Payload.Deserialize<SyncJob>(JsonOptions)!;
                SetIdentity(job);
                await NetworkSession.Run(job, () =>
                {
                    foreach (var path in new[] { job.SourceFolder, job.TargetFolder }.Where(p => p.StartsWith(@"\\")))
                    {
                        using var entries = Directory.EnumerateFileSystemEntries(path).GetEnumerator();
                        entries.MoveNext();
                    }
                    return Task.CompletedTask;
                });
                return IpcResponse.Ok("Verbindung erfolgreich. Der Dienst kann die Netzwerkordner lesen.");
            }
            case IpcMessageTypes.GetStatus:
                return IpcResponse.Ok(new ServiceStatus(true, DateTime.UtcNow));
            case IpcMessageTypes.GetFiles:
                return IpcResponse.Ok((await database.GetAllAsync(cancellationToken)).Concat(await engine.GetHistoryAsync(cancellationToken)).ToArray());
            case IpcMessageTypes.GetOverview:
                return IpcResponse.Ok(await engine.GetOverviewAsync(cancellationToken));
            case IpcMessageTypes.ScanPreview:
            case IpcMessageTypes.VerifyAll:
            {
                // The UI polls completion; long scans must not hold the pipe or freeze the UI.
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await engine.ResetRetriesAsync(cancellationToken);
                        await engine.RunAsync(await settingsStore.LoadAsync(cancellationToken), false,
                            request.Type == IpcMessageTypes.VerifyAll, cancellationToken,
                            async () => await settingsStore.LoadAsync(cancellationToken));
                    }
                    catch (Exception ex) { logger.LogError(ex, "Preview failed."); }
                }, cancellationToken);
                return IpcResponse.Ok(new { started = true });
            }
            case IpcMessageTypes.ApprovePlan:
                await engine.ApproveAsync(request.Payload.Deserialize<PlanSelection>(JsonOptions)!.Tokens, cancellationToken);
                return IpcResponse.Ok(new { approved = true });
            case IpcMessageTypes.ResolveConflicts:
                await engine.ResolveAsync(request.Payload.Deserialize<ResolveConflicts>(JsonOptions)!, await settingsStore.LoadAsync(cancellationToken), cancellationToken, async () => await settingsStore.LoadAsync(cancellationToken));
                return IpcResponse.Ok(new { resolved = true });
            case IpcMessageTypes.RestoreBackup:
                await engine.RestoreAsync(request.Payload.Deserialize<RestoreBackup>(JsonOptions)!.Id, await settingsStore.LoadAsync(cancellationToken), cancellationToken, async () => await settingsStore.LoadAsync(cancellationToken));
                return IpcResponse.Ok(new { restored = true });
            case IpcMessageTypes.BindFolders:
            {
                var job = request.Payload.Deserialize<SyncJob>(JsonOptions)!;
                SetIdentity(job);
                await NetworkSession.Run(job, () => engine.BindFoldersAsync(job, cancellationToken));
                return IpcResponse.Ok(job);
            }
            case IpcMessageTypes.GetSettings:
                return IpcResponse.Ok(await settingsStore.LoadAsync(cancellationToken));
            case IpcMessageTypes.GetJobRuntimeStates:
                return IpcResponse.Ok(runtimeStateStore.GetAll());
            case IpcMessageTypes.SaveSettings:
            {
                var settings = request.Payload.Deserialize<AppSettings>(JsonOptions)
                               ?? throw new InvalidOperationException("Einstellungen konnten nicht gelesen werden.");
                AppSettingsValidator.Validate(settings);
                foreach (var job in settings.Jobs) SetIdentity(job);
                await engine.SaveSettingsAsync(settingsStore, settings, cancellationToken);
                return IpcResponse.Ok(settings);
            }
            case IpcMessageTypes.RecopyFiles:
            {
                var recopy = request.Payload.Deserialize<RecopyRequest>(JsonOptions)
                             ?? throw new InvalidOperationException("Dateiauswahl konnte nicht gelesen werden.");
                await engine.ResetRetriesAsync(cancellationToken);
                _ = Task.Run(async () => await engine.RunAsync(await settingsStore.LoadAsync(cancellationToken), false, ct: cancellationToken), cancellationToken);
                return IpcResponse.Ok(new { queued = recopy.FileIds.Distinct().Count() });
            }
            case IpcMessageTypes.DeleteFiles:
            {
                var delete = request.Payload.Deserialize<DeleteFilesRequest>(JsonOptions)
                             ?? throw new InvalidOperationException("Dateiauswahl konnte nicht gelesen werden.");
                var deleted = await database.DeleteByIdsAsync(delete.FileIds, cancellationToken);
                await engine.DeleteHistoryAsync(delete.FileIds, cancellationToken);
                return IpcResponse.Ok(new { deleted });
            }
            case IpcMessageTypes.DeleteJob:
            {
                var delete = request.Payload.Deserialize<DeleteJobRequest>(JsonOptions)
                             ?? throw new InvalidOperationException("Job konnte nicht gelesen werden.");
                var deletedFiles = await engine.DeleteJobAsync(settingsStore, database, delete.JobId, cancellationToken);
                runtimeStateStore.Remove(delete.JobId);
                return IpcResponse.Ok(new { deletedFiles });
            }
            case IpcMessageTypes.DeferJob:
            {
                var control = request.Payload.Deserialize<JobControlRequest>(JsonOptions)
                              ?? throw new InvalidOperationException("Job konnte nicht gelesen werden.");
                runtimeStateStore.Defer(control.JobId);
                return IpcResponse.Ok(runtimeStateStore.Get(control.JobId));
            }
            case IpcMessageTypes.ResumeJob:
            {
                var control = request.Payload.Deserialize<JobControlRequest>(JsonOptions)
                              ?? throw new InvalidOperationException("Job konnte nicht gelesen werden.");
                runtimeStateStore.Resume(control.JobId);
                return IpcResponse.Ok(runtimeStateStore.Get(control.JobId));
            }
            case IpcMessageTypes.DeclineJobResume:
            {
                var control = request.Payload.Deserialize<JobControlRequest>(JsonOptions)
                              ?? throw new InvalidOperationException("Job konnte nicht gelesen werden.");
                runtimeStateStore.Decline(control.JobId);
                return IpcResponse.Ok(runtimeStateStore.Get(control.JobId));
            }
            default:
                return IpcResponse.Fail($"Unbekannter IPC-Befehl: {request.Type}");
        }
    }
}
