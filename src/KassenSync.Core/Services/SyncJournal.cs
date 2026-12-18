using System.Text.Json;
using KassenSync.Core.Models;

namespace KassenSync.Core.Services;

public sealed class SyncJournal
{
    public int Format { get; set; } = 1;
    public bool LegacyImported { get; set; }
    public List<string> Staging { get; set; } = new();
    public List<PendingSwap> PendingSwaps { get; set; } = new();
    public Dictionary<string, JobJournal> Jobs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<BackupEntry> Backups { get; set; } = new();
    public List<SyncEvent> Events { get; set; } = new();
    public List<IndexedFile> History { get; set; } = new();
    public long NextHistoryId { get; set; } = 1000000000;
}

public sealed record PendingSwap(string JobId, string Target, string Temporary, string Recovery,
    FileSnapshot Previous, FileSnapshot Replacement);

public sealed class JobJournal
{
    public string Configuration { get; set; } = string.Empty;
    public Dictionary<string, FileSnapshot> BaselineA { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, FileSnapshot> BaselineB { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SyncPlanItem> Plan { get; set; } = new();
    public Dictionary<string, ConflictChoice> Decisions { get; set; } = new();
    public HashSet<string> Approvals { get; set; } = new();
    public HashSet<string> SavedConflicts { get; set; } = new();
    public HashSet<string> RestoreHolds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> Attempts { get; set; } = new();
    public Dictionary<string, DateTime> RetryAfter { get; set; } = new();
    public DateTime? LastFullHashUtc { get; set; }
}

public static class DurableJson
{
    public static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Options), Options)!;
    public static T Load<T>(string path, Func<T> empty)
        => !File.Exists(path) ? empty() : JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException($"Die Zustandsdatei '{path}' ist unlesbar. Automatik bleibt angehalten.");

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Options);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
