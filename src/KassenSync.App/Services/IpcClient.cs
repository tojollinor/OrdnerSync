using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using KassenSync.Core.Ipc;

namespace KassenSync.App.Services;

public sealed class IpcClient
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<T> SendAsync<T>(string type, object? payload = null, CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bool longOperation = type is IpcMessageTypes.SaveSettings or IpcMessageTypes.ApprovePlan or IpcMessageTypes.ResolveConflicts or IpcMessageTypes.RestoreBackup or IpcMessageTypes.BindFolders or IpcMessageTypes.RecopyFiles or IpcMessageTypes.DeleteFiles or IpcMessageTypes.DeleteJob;
        timeoutCts.CancelAfter(longOperation ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(3));
        await using var pipe = new NamedPipeClientStream(".", IpcConstants.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token))
        {
            connectCts.CancelAfter(TimeSpan.FromSeconds(3));
            await pipe.ConnectAsync(connectCts.Token);
        }
        using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 4096, leaveOpen: true) { AutoFlush = true };
        var request = new IpcRequest { Type = type, Payload = JsonSerializer.SerializeToElement(payload) };
        await writer.WriteLineAsync(JsonSerializer.Serialize(request, JsonOptions));
        var line = await reader.ReadLineAsync(timeoutCts.Token);
        if (string.IsNullOrWhiteSpace(line))
            throw new IOException("Der OrdnerSync-Dienst hat keine Antwort geliefert.");
        var response = JsonSerializer.Deserialize<IpcResponse>(line, JsonOptions)
                       ?? throw new IOException("Ungültige Antwort des OrdnerSync-Dienstes.");
        if (!response.Success)
            throw new InvalidOperationException(response.Error ?? "Unbekannter Dienstfehler.");
        if (typeof(T) == typeof(object)) return (T)(object)new object();
        return response.Payload.Deserialize<T>(JsonOptions)
               ?? throw new InvalidOperationException("Die Antwort konnte nicht gelesen werden.");
    }
}
