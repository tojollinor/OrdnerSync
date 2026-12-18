namespace KassenSync.Core.Models;

public enum ReplacementMode { MissingOnly, Replace }
public enum VersionPreference { Newer, Older, SideA, SideB, Both, ChangedSide }
public enum ConflictHandling { Ask, Newer, SilentBackup, SideA, SideB, Both }
public enum ConflictCopyMode { Rename, Subfolder, Extension }
public enum TimestampHandling { Leave, Newer, Older, SideA, SideB }
public enum LinkHandling { Skip, CopyLink, FollowWithinRoot }
public enum PlanAction { None, CopyAToB, CopyBToA, KeepBoth, DeleteA, DeleteB, TimestampA, TimestampB, Conflict, RenameA, RenameB }
public enum ConflictChoice { SideA, SideB, Both, Skip }

public sealed class FolderRule
{
    public string Folder { get; set; } = string.Empty;
    public SyncMode Mode { get; set; } = SyncMode.Bidirectional;
    public ReplacementMode Replacement { get; set; } = ReplacementMode.MissingOnly;
}

public sealed class SyncOptions
{
    public bool LiveSync { get; set; }
    public string? NetworkSid { get; set; }
    public string? NetworkAccount { get; set; }
    public string? NetworkSecret { get; set; }
    public ReplacementMode Replacement { get; set; } = ReplacementMode.Replace;
    public VersionPreference Version { get; set; } = VersionPreference.Newer;
    public ConflictHandling Conflict { get; set; } = ConflictHandling.Both;
    public ConflictCopyMode ConflictCopy { get; set; } = ConflictCopyMode.Rename;
    public VersionPreference FirstSync { get; set; } = VersionPreference.Both;
    public bool AskOnFirstSync { get; set; } = true;
    public TimestampHandling Timestamps { get; set; } = TimestampHandling.Leave;
    public int TimestampToleranceSeconds { get; set; } = 2;
    public bool BackupBeforeReplace { get; set; } = true;
    public int BackupVersions { get; set; } = 5;
    public bool PreviewRequired { get; set; } = true;
    public int MassChangeCount { get; set; } = 100;
    public int MassChangePercent { get; set; } = 30;
    public int FullHashCheckDays { get; set; } = 7;
    public int RetryCount { get; set; } = 3;
    public int SpeedLimitKiB { get; set; }
    public int StartHour { get; set; }
    public int EndHour { get; set; } = 24;
    public string ExcludePatterns { get; set; } = "~$*;*.tmp;*.lock";
    public LinkHandling Links { get; set; } = LinkHandling.Skip;
    public bool DetectRenames { get; set; } = true;
    public bool RestoreMissingFiles { get; set; } = true;
    public bool VerifyFolderIdentity { get; set; }
    public bool RequireUsbIdentity { get; set; } = true;
    public string? SourceIdentity { get; set; }
    public string? TargetIdentity { get; set; }
    public List<FolderRule> FolderRules { get; set; } = new();

    public static SyncOptions Legacy(SyncJob job) => new()
    {
        Version = job.Mode == SyncMode.Bidirectional ? VersionPreference.ChangedSide : VersionPreference.SideA,
        BackupBeforeReplace = false, PreviewRequired = false,
        DetectRenames = false, FullHashCheckDays = 7,
        AskOnFirstSync = job.Mode == SyncMode.Bidirectional, FirstSync = VersionPreference.SideA,
        ExcludePatterns = string.Empty, RequireUsbIdentity = false, RestoreMissingFiles = false
    };
}

public sealed record FileSnapshot(long Size, long ModifiedTicks, string Hash, string? LinkTarget = null)
{
    public string Summary => $"{Size:N0} Bytes · {new DateTime(ModifiedTicks, DateTimeKind.Utc).ToLocalTime():dd.MM.yyyy HH:mm:ss} · {Hash[..Math.Min(12, Hash.Length)]}";
}

public sealed class SyncPlanItem
{
    public string Token { get; set; } = string.Empty;
    public string JobId { get; set; } = string.Empty;
    public string JobName { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string? RenameFrom { get; set; }
    public FileSnapshot? A { get; set; }
    public FileSnapshot? B { get; set; }
    public PlanAction Action { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string Status { get; set; } = "Vorschau";
    public bool Approved { get; set; }
    public string SideA => A?.Summary ?? "Fehlt";
    public string SideB => B?.Summary ?? "Fehlt";
    public string ActionText => Action switch
    {
        PlanAction.CopyAToB => "A → B", PlanAction.CopyBToA => "B → A",
        PlanAction.KeepBoth => "Beide behalten", PlanAction.DeleteA => "A löschen",
        PlanAction.DeleteB => "B löschen", PlanAction.TimestampA => "Datum A angleichen",
        PlanAction.TimestampB => "Datum B angleichen", PlanAction.Conflict => "Entscheidung erforderlich",
        PlanAction.RenameA => "In A verschieben", PlanAction.RenameB => "In B verschieben", _ => "Überspringen"
    };
}

public sealed record BackupEntry(string Id, string JobId, string JobName, string RelativePath,
    SyncSide Side, DateTime CreatedUtc, FileSnapshot Snapshot, string StoragePath, string? OriginalRoot = null);
public sealed record SyncEvent(DateTime Utc, string Job, string Path, string Message);
public sealed record SyncOverview(IReadOnlyList<SyncPlanItem> Items, IReadOnlyList<BackupEntry> Backups,
    IReadOnlyList<SyncEvent> Events, IReadOnlyList<string> Problems);
public sealed record PlanSelection(IReadOnlyList<string> Tokens);
public sealed record ResolveConflicts(IReadOnlyList<string> Tokens, ConflictChoice Choice);
public sealed record RestoreBackup(string Id);
