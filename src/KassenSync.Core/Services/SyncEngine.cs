using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KassenSync.Core.Models;

namespace KassenSync.Core.Services;

/// <summary>Single writer for planning, decisions, verified transfers and the durable common state.</summary>
public sealed class SyncEngine : IDisposable
{
    private readonly string _directory;
    private readonly string _journalPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly FileHashService _hash = new();
    private SyncJournal? _journal;
    private FileStream? _lease;
    private readonly Dictionary<string, CacheEntry> _cache;
    private readonly List<string> _problems = new();
    private volatile SyncOverview? _published;
    private IndexedFile[] _publishedHistory = Array.Empty<IndexedFile>();
    public Func<SyncJob, Func<Task>, Task> RunAsJob { get; init; } = (_, action) => action();
    public Action<string, bool>? NetworkPresence { get; init; }
    public event Action<SyncJob>? LiveScanStarting;
    public event Action? SettingsSaved;
    public CopyStateStore? CopyState { get; set; }
    private string? _operationId;
    private int _completedCount;
    private int _currentFile;
    private int _totalFiles;
    private string _activeName = string.Empty;
    private string? _operationFailure;
    public SyncEngine() : this(AppPaths.DataDirectory) { }
    public SyncEngine(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
        _journalPath = Path.Combine(directory, "sync-journal.json");
        try { _cache = DurableJson.Load(Path.Combine(directory, "hash-cache.json"), () => new Dictionary<string, CacheEntry>()); }
        catch (Exception ex) when (ex is JsonException or IOException)
        { _cache = new(); }
    }

    private SyncJournal Journal
    {
        get
        {
            if (_journal is not null) return _journal;
            _lease ??= new FileStream(Path.Combine(_directory, "sync-engine.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var loaded = DurableJson.Load(_journalPath, () => new SyncJournal());
            if (loaded.Format != 1) throw new InvalidDataException("Unbekanntes Abgleichformat; Automatik bleibt angehalten.");
            foreach (var state in loaded.Jobs.Values)
            {
                state.BaselineA = new(state.BaselineA, StringComparer.OrdinalIgnoreCase);
                state.BaselineB = new(state.BaselineB, StringComparer.OrdinalIgnoreCase);
                state.RestoreHolds = new(state.RestoreHolds, StringComparer.OrdinalIgnoreCase);
            }
            return _journal = loaded;
        }
    }
    private void Save()
    {
        ServiceFiles.Write(() => DurableJson.Save(_journalPath, Journal));
        Publish();
    }
    private void Publish()
    {
        _publishedHistory = DurableJson.Clone(Journal.History.OrderByDescending(x => x.DetectedAtUtc).ToArray());
        _published = DurableJson.Clone(new SyncOverview(Journal.Jobs.Values.SelectMany(x => x.Plan).ToArray(), Journal.Backups.ToArray(), Journal.Events.TakeLast(1000).Reverse().ToArray(), _problems.ToArray()));
    }
    private void Log(SyncJob job, string path, string text)
    {
        Journal.Events.Add(new(DateTime.UtcNow, job.Name, path, text));
        if (Journal.Events.Count > 10000) Journal.Events.RemoveRange(0, Journal.Events.Count - 10000);
    }

    public async Task<SyncOverview> GetOverviewAsync(CancellationToken ct = default)
    {
        if (_published is not null) return DurableJson.Clone(_published);
        await _gate.WaitAsync(ct);
        try { Publish(); return DurableJson.Clone(_published!); }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<IndexedFile>> GetHistoryAsync(CancellationToken ct = default)
    {
        if (_published is not null) return DurableJson.Clone(_publishedHistory);
        await _gate.WaitAsync(ct);
        try { return DurableJson.Clone(Journal.History.OrderByDescending(x => x.DetectedAtUtc).ToArray()); }
        finally { _gate.Release(); }
    }

    public async Task SaveSettingsAsync(SettingsStore store, AppSettings settings, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { AppSettingsValidator.Validate(settings); await store.SaveAsync(settings, ct); }
        finally { _gate.Release(); }
        SettingsSaved?.Invoke();
    }

    public async Task ImportLegacyAsync(IndexDatabase database, AppSettings settings, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Journal.LegacyImported) return;
            foreach (var job in settings.Jobs)
            {
                if (Journal.Jobs.ContainsKey(job.Id)) continue;
                var baselines = await database.GetBaselinesForJobAsync(job.Id, ct);
                if (baselines.Count == 0 || string.IsNullOrWhiteSpace(job.SourceFolder) || string.IsNullOrWhiteSpace(job.TargetFolder)) continue;
                var state = new JobJournal { Configuration = Digest(Path.GetFullPath(job.SourceFolder) + "|" + Path.GetFullPath(job.TargetFolder)) + ":" + Digest(JsonSerializer.Serialize(job)) };
                foreach (var entry in baselines) SetBaseline(state, entry.Key, new(0,0,entry.Value), new(0,0,entry.Value));
                Journal.Jobs[job.Id] = state;
                Log(job, "", "Gemeinsamen Abgleichstand aus der bisherigen Datenbank übernommen.");
            }
            Journal.LegacyImported = true; Save();
            await database.RetireLegacyQueueAsync(ct);
        }
        finally { _gate.Release(); }
    }

    public async Task RunAsync(AppSettings settings, bool execute, bool forceHash = false, CancellationToken ct = default, Func<Task<AppSettings>>? reload = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (reload is not null) settings = await reload();
            _ = Journal;
            _problems.Clear();
            Publish();
            try { AppSettingsValidator.Validate(settings); }
            catch (Exception ex) { _problems.Add(ex.Message); Publish(); return; }
            try { await RecoverSwapsAsync(settings, ct); }
            catch (IOException ex) { _problems.Add(ex.Message); Publish(); return; }
            foreach (var staged in Journal.Staging.ToArray())
            {
                var owner = settings.Jobs.FirstOrDefault(x => Inside(x.SourceFolder, staged) || Inside(x.TargetFolder, staged));
                if (Regex.IsMatch(Path.GetFileName(staged), @"\.ordnersync-(restore-)?[a-f0-9]{32}\.part$", RegexOptions.IgnoreCase) &&
                    owner is not null)
                {
                    try
                    {
                        await RunAsJob(owner, () =>
                        {
                            CheckRoots(owner);
                            RejectLinkedParents(staged);
                            if (File.Exists(staged)) File.Delete(staged);
                            Journal.Staging.Remove(staged);
                            return Task.CompletedTask;
                        });
                    }
                    catch (IOException ex) { _problems.Add("Temporäre Datei bleibt bis zur sicheren Wiederverbindung erhalten: " + ex.Message); }
                }
            }
            Save();
            foreach (var job in settings.Jobs.Where(x => x.Enabled))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await RunAsJob(job, async () =>
                    {
                        if (execute && job.LiveSync) LiveScanStarting?.Invoke(job);
                        await ScanJobAsync(job, forceHash, ct);
                        if (NetworkAccess.Shares(job).Length > 0) NetworkPresence?.Invoke(job.Id, true);
                        if (execute) await ExecuteJobAsync(job, ct);
                    });
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    if (NetworkAccess.Shares(job).Length > 0) NetworkPresence?.Invoke(job.Id, false);
                    _problems.Add($"{job.Name}: {ex.Message}");
                    if (Journal.Jobs.TryGetValue(job.Id, out var state))
                        foreach (var item in state.Plan) item.Status = "Angehalten: " + ex.Message;
                    Log(job, "", "Job angehalten: " + ex.Message);
                    Save();
                }
                finally { if (execute) FinishOperation(job); }
            }
            DurableJson.Save(Path.Combine(_directory, "hash-cache.json"), _cache);
            Publish();
        }
        finally { _gate.Release(); }
    }

    private async Task ScanJobAsync(SyncJob job, bool forceHash, CancellationToken ct)
    {
        var o = job.Options ??= SyncOptions.Legacy(job);
        CheckRoots(job);
        var rootsKey = Path.GetFullPath(job.SourceFolder) + "|" + Path.GetFullPath(job.TargetFolder);
        var configuration = Digest(rootsKey) + ":" + Digest(JsonSerializer.Serialize(job));
        if (!Journal.Jobs.TryGetValue(job.Id, out var state))
            Journal.Jobs[job.Id] = state = new();
        if (state.Configuration != configuration)
        {
            // Folder changes invalidate common state; rule changes invalidate approvals only.
            if (!state.Configuration.StartsWith(Digest(rootsKey) + ":", StringComparison.Ordinal))
            { state.BaselineA.Clear(); state.BaselineB.Clear(); }
            state.Approvals.Clear(); state.Decisions.Clear(); state.Attempts.Clear(); state.RetryAfter.Clear();
            state.Configuration = configuration;
        }
        var full = forceHash || state.LastFullHashUtc is null ||
            (o.FullHashCheckDays > 0 && DateTime.UtcNow - state.LastFullHashUtc >= TimeSpan.FromDays(o.FullHashCheckDays));
        var a = await InventoryAsync(job.SourceFolder, job, full, ct);
        var b = await InventoryAsync(job.TargetFolder, job, full, ct);
        if (full) state.LastFullHashUtc = DateTime.UtcNow;
        var paths = a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase)
            .Union(state.BaselineA.Keys, StringComparer.OrdinalIgnoreCase)
            .Union(state.BaselineB.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToArray();
        var previous = state.Plan.ToDictionary(x => x.Token);
        var plan = new List<SyncPlanItem>();
        foreach (var path in paths)
        {
            if (Excluded(path, o) || !Allowed(path, job)) continue;
            if (IgnoredLinkPath(job.SourceFolder, path, o) || IgnoredLinkPath(job.TargetFolder, path, o)) continue;
            a.TryGetValue(path, out var left); b.TryGetValue(path, out var right);
            state.BaselineA.TryGetValue(path, out var oldA); state.BaselineB.TryGetValue(path, out var oldB);
            var (action, reason) = SyncPolicy.Decide(job, path, left, right, oldA, oldB);
            if (action == PlanAction.None && left?.Hash == right?.Hash)
            {
                SetBaseline(state, path, left, right);
                continue;
            }
            var item = new SyncPlanItem { JobId = job.Id, JobName = job.Name, RelativePath = path, A = left, B = right, Action = action, Reason = reason };
            item.Token = Digest(configuration + path.ToUpperInvariant() + JsonSerializer.Serialize(new { left, right, action }));
            if (state.Decisions.TryGetValue(item.Token, out var choice))
            {
                item.Action = choice switch { ConflictChoice.SideA => left is null ? PlanAction.DeleteB : PlanAction.CopyAToB,
                    ConflictChoice.SideB => right is null ? PlanAction.DeleteA : PlanAction.CopyBToA,
                    ConflictChoice.Both => PlanAction.KeepBoth, _ => PlanAction.None };
                if (SyncPolicy.EffectiveMode(job, path) == SyncMode.OneWay && item.Action is PlanAction.CopyBToA or PlanAction.DeleteA)
                    item.Action = PlanAction.None;
                item.Reason = "Benutzerentscheidung: " + choice;
            }
            if (state.RestoreHolds.Contains(path))
            { item.Action = PlanAction.Conflict; item.Reason = "Wiederhergestellte Datei geschützt; Freigabe erforderlich."; }
            item.Approved = state.Approvals.Contains(item.Token);
            if (((job.LiveSync || o.BackupBeforeReplace) && ((item.Action == PlanAction.CopyAToB && right is not null) || (item.Action == PlanAction.CopyBToA && left is not null))) || item.Action is PlanAction.KeepBoth or PlanAction.DeleteA or PlanAction.DeleteB)
                item.Reason += " Vor dem Ersetzen/Löschen wird eine geprüfte Sicherung angelegt.";
            if (previous.TryGetValue(item.Token, out var prior)) item.Status = prior.Status;
            else item.Status = item.Action == PlanAction.Conflict ? "Konflikt" : item.Action == PlanAction.None ? "Übersprungen" : "Vorschau";
            plan.Add(item);
        }
        if (o.DetectRenames) DetectRenames(job, state, plan, a, b, configuration);
        var active = plan.Where(x => x.Action is not PlanAction.None and not PlanAction.Conflict).ToArray();
        int changed = active.Length;
        bool mass = changed >= o.MassChangeCount || (changed >= 10 && state.BaselineA.Count > 0 && changed * 100L / Math.Max(1, state.BaselineA.Count) >= o.MassChangePercent);
        foreach (var item in active)
        {
            if (!item.Approved && ((!job.LiveSync && o.PreviewRequired) || mass || item.Action is PlanAction.DeleteA or PlanAction.DeleteB))
                item.Status = mass ? "Massenänderung: Freigabe erforderlich" : "Freigabe erforderlich";
            else if (item.Status.StartsWith("Angehalten:", StringComparison.Ordinal)) item.Status = "Bereit";
        }
        state.Plan = plan;
        var live = plan.Select(x => x.Token).ToHashSet();
        state.Approvals.RemoveWhere(x => !live.Contains(x));
        foreach (var key in state.Decisions.Keys.Where(x => !live.Contains(x)).ToArray()) state.Decisions.Remove(key);
        Save();
    }

    private static void DetectRenames(SyncJob job, JobJournal state, List<SyncPlanItem> plan,
        Dictionary<string, FileSnapshot> a, Dictionary<string, FileSnapshot> b, string configuration)
    {
        foreach (var item in plan.Where(x => x.Action is PlanAction.CopyAToB or PlanAction.CopyBToA).ToArray())
        {
            bool inA = item.Action == PlanAction.CopyAToB;
            var current = inA ? a : b; var other = inA ? b : a;
            var baseline = inA ? state.BaselineA : state.BaselineB;
            if ((inA ? item.B : item.A) is not null || baseline.ContainsKey(item.RelativePath)) continue;
            var snapshot = inA ? item.A! : item.B!;
            var matches = baseline.Where(x => x.Value.Hash == snapshot.Hash && !current.ContainsKey(x.Key)
                && other.TryGetValue(x.Key, out var old) && old.Hash == snapshot.Hash).ToArray();
            if (matches.Length != 1 || plan.Count(x => (inA ? x.A : x.B)?.Hash == snapshot.Hash && (inA ? x.B : x.A) is null) != 1) continue;
            var oldPath = matches[0].Key;
            // Subfolder rules must allow the same direction at the old location as well.
            if (SyncPolicy.Decide(job, oldPath, a.GetValueOrDefault(oldPath), b.GetValueOrDefault(oldPath),
                state.BaselineA.GetValueOrDefault(oldPath), state.BaselineB.GetValueOrDefault(oldPath)).Action == PlanAction.None) continue;
            item.Action = inA ? PlanAction.RenameB : PlanAction.RenameA;
            item.RenameFrom = oldPath;
            item.Reason = "Umbenennung/Verschiebung über Inhaltshash erkannt; keine erneute Datenübertragung.";
            item.Token = Digest(configuration + item.RelativePath + oldPath + JsonSerializer.Serialize(snapshot) + JsonSerializer.Serialize(other[oldPath]));
            item.Approved = state.Approvals.Contains(item.Token);
            plan.RemoveAll(x => x.RelativePath.Equals(oldPath, StringComparison.OrdinalIgnoreCase));
        }
    }

    private async Task<Dictionary<string, FileSnapshot>> InventoryAsync(string root, SyncJob job, bool full, CancellationToken ct)
    {
        var files = new Dictionary<string, FileSnapshot>(StringComparer.OrdinalIgnoreCase);
        var directories = new Stack<string>(); directories.Push(root);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (directories.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var directory = directories.Pop();
            if (!IsShareRoot(directory) && File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Ordner wurde durch eine Verknüpfung ersetzt: {directory}");
            var resolved = Path.GetFullPath(directory);
            if (!visited.Add(resolved)) continue;
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                var relative = Path.GetRelativePath(root, path);
                if (Excluded(relative, job.Options!)) continue;
                var attributes = File.GetAttributes(path);
                bool link = (attributes & FileAttributes.ReparsePoint) != 0;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!job.IncludeSubdirectories) continue;
                    // Directory aliases would create duplicate paths and deletion ambiguities.
                    if (link) continue;
                    directories.Push(path); continue;
                }
                if (!Allowed(relative, job)) continue;
                if (link && job.Options!.Links == LinkHandling.Skip) continue;
                ValidateName(relative);
                if (!files.TryAdd(relative, await SnapshotAsync(path, full, job.Options!.Links, root, ct)))
                    throw new IOException($"Dateinamen unterscheiden sich nur in Groß-/Kleinschreibung: {relative}");
            }
        }
        return files;
    }

    private async Task<FileSnapshot> SnapshotAsync(string path, bool full, LinkHandling links, string root, CancellationToken ct)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null)
        {
            if (links == LinkHandling.CopyLink)
            {
                if (Path.IsPathRooted(info.LinkTarget) || !Inside(root, Path.GetFullPath(Path.Combine(info.DirectoryName!, info.LinkTarget))))
                    throw new IOException("Nur relative Dateiverknüpfungen innerhalb des Sync-Ordners können als Link kopiert werden.");
                return new(0, info.LastWriteTimeUtc.Ticks, Digest("LINK:" + info.LinkTarget), info.LinkTarget);
            }
            var target = info.ResolveLinkTarget(true)?.FullName;
            if (target is null || !Inside(root, target)) throw new IOException("Verknüpfung liegt außerhalb des Sync-Ordners.");
            info = new FileInfo(target);
        }
        var key = Path.GetFullPath(path).ToUpperInvariant();
        long size = info.Length, ticks = info.LastWriteTimeUtc.Ticks;
        if (!full && _cache.TryGetValue(key, out var cached) && cached.Size == size && cached.ModifiedTicks == ticks &&
            cached.Hash.Length == 64 && cached.Hash.All(Uri.IsHexDigit))
            return new(size, ticks, cached.Hash);
        var hash = await _hash.ComputeSha256Async(path, ct);
        info.Refresh();
        if (!info.Exists || info.Length != size || info.LastWriteTimeUtc.Ticks != ticks)
            throw new IOException($"Datei wurde während der Prüfung geändert: {path}");
        _cache[key] = new(size, ticks, hash);
        return new(size, ticks, hash);
    }

    private async Task<FileSnapshot?> CurrentAsync(string root, string relative, LinkHandling links, CancellationToken ct)
    {
        var path = SafePath(root, relative);
        return File.Exists(path) || new FileInfo(path).LinkTarget is not null
            ? await SnapshotAsync(path, true, links, root, ct) : null;
    }

    private static bool IsShareRoot(string path) =>
        path.StartsWith(@"\\", StringComparison.Ordinal) &&
        Path.TrimEndingDirectorySeparator(path) == Path.GetPathRoot(path);

    private void CheckRoots(SyncJob job)
    {
        foreach (var (root, identity) in new[] { (job.SourceFolder, job.Options!.SourceIdentity), (job.TargetFolder, job.Options!.TargetIdentity) })
        {
            try
            {
                if (!Path.IsPathFullyQualified(root))
                    throw new IOException("Unvollständiger Pfad. Bitte den Job erneut speichern.");
                if (IsShareRoot(root))
                {
                    // Freigabewurzeln unterstützen nicht immer die Windows-Attributabfrage.
                    using var entries = Directory.EnumerateFileSystemEntries(root).GetEnumerator();
                    entries.MoveNext();
                }
                else
                {
                    var attributes = File.GetAttributes(root);
                    if (!attributes.HasFlag(FileAttributes.Directory)) throw new IOException("Der Pfad bezeichnet eine Datei.");
                    if (attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Ordnerverknüpfung als Sync-Wurzel.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var account = job.Options.NetworkAccount ?? Environment.UserName;
                throw new IOException($"Ordner nicht erreichbar: {root}. {ex.Message} (Konto: {account}). Keine Löschungen oder Übertragungen.", ex.HResult);
            }
            if (Inside(root, _directory) || Inside(_directory, root)) throw new IOException("Sync-Ordner und OrdnerSync-Datenverzeichnis dürfen sich nicht überlappen.");
            if (job.Options.VerifyFolderIdentity || (job.Options.RequireUsbIdentity && job.TargetType == SyncTargetType.UsbDrive))
            {
                var marker = Path.Combine(root, ".ordnersync-root-id");
                if (identity is null || !File.Exists(marker) || File.ReadAllText(marker).Trim() != identity)
                    throw new IOException($"Ordneridentität fehlt oder stimmt nicht: {root}. Ordner unter den Jobregeln verbinden.");
            }
            RejectLinkedParents(root);
        }
    }

    public async Task BindFoldersAsync(SyncJob job, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            job.Options ??= new();
            string Bind(string root)
            {
                if (!Directory.Exists(root)) throw new DirectoryNotFoundException(root);
                RejectLinkedParents(root);
                var marker = Path.Combine(root, ".ordnersync-root-id");
                if (File.Exists(marker))
                {
                    var existing = File.ReadAllText(marker).Trim();
                    if (!Guid.TryParse(existing, out _)) throw new IOException("Vorhandene Ordneridentität ist ungültig; bitte prüfen: " + marker);
                    return existing;
                }
                var id = Guid.NewGuid().ToString("D");
                using var stream = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                var data = Encoding.UTF8.GetBytes(id); stream.Write(data); stream.Flush(true); return id;
            }
            job.Options.SourceIdentity = Bind(job.SourceFolder); job.Options.TargetIdentity = Bind(job.TargetFolder);
            job.Options.VerifyFolderIdentity = true;
        }
        finally { _gate.Release(); }
    }

    private async Task ExecuteJobAsync(SyncJob job, CancellationToken ct)
    {
        var state = Journal.Jobs[job.Id]; var o = job.Options!;
        int hour = DateTime.Now.Hour;
        bool within = o.StartHour == o.EndHour || (o.StartHour < o.EndHour ? hour >= o.StartHour && hour < o.EndHour : hour >= o.StartHour || hour < o.EndHour);
        if (!within) { foreach (var p in state.Plan) p.Status = "Wartet auf Zeitfenster"; Save(); return; }
        foreach (var item in state.Plan.ToArray())
        {
            ct.ThrowIfCancellationRequested();
            if (item.Action == PlanAction.None) continue;
            if (item.Action == PlanAction.Conflict)
            {
                if (o.Conflict == ConflictHandling.SilentBackup && !state.SavedConflicts.Contains(item.Token))
                {
                    await VerifyItemAsync(job, item, ct);
                    if (item.A is not null) await BackupAsync(job, item.RelativePath, SyncSide.A, item.A, ct);
                    if (item.B is not null) await BackupAsync(job, item.RelativePath, SyncSide.B, item.B, ct);
                    state.SavedConflicts.Add(item.Token); item.Status = "Konflikt gesichert; nicht abgeglichen";
                    Log(job, item.RelativePath, "Stiller Konflikt: vorhandene Versionen gesichert, keine überschrieben."); Save(); PruneBackups(job); Save();
                }
                continue;
            }
            if (!item.Approved && (item.Status.Contains("Freigabe", StringComparison.Ordinal) || (!job.LiveSync && o.PreviewRequired))) continue;
            if (state.Attempts.GetValueOrDefault(item.Token) > o.RetryCount) continue;
            if (state.RetryAfter.TryGetValue(item.Token, out var retry) && retry > DateTime.UtcNow) continue;
            try
            {
                if (CopyState is not null)
                {
                    if (_operationId is null)
                    {
                        _totalFiles = state.Plan.Count(x => x.Action is not PlanAction.None and not PlanAction.Conflict);
                        _operationId = CopyState.Begin(_totalFiles); _completedCount = 0; _currentFile = 0; _operationFailure = null;
                    }
                    _activeName = item.RelativePath;
                    CopyState.StartFile(_operationId, ++_currentFile, _totalFiles, _activeName);
                }
                CheckRoots(job);
                await VerifyItemAsync(job, item, ct);
                item.Status = "Wird ausgeführt"; Save();
                await ApplyAsync(job, item, ct);
                var a = await CurrentAsync(job.SourceFolder, item.RelativePath, o.Links, ct);
                var b = await CurrentAsync(job.TargetFolder, item.RelativePath, o.Links, ct);
                if (a?.Hash != b?.Hash && (job.Mode == SyncMode.Bidirectional || item.Action != PlanAction.CopyBToA))
                    throw new IOException("Dateien nach dem Vorgang nicht identisch; kein gemeinsamer Stand gespeichert.");
                SetBaseline(state, item.RelativePath, a, b);
                if (item.RenameFrom is not null) SetBaseline(state, item.RenameFrom, null, null);
                item.Status = "Fertig";
                _completedCount++;
                Journal.History.Add(new IndexedFile { Id = ++Journal.NextHistoryId, JobId = job.Id,
                    SourceSide = item.Action == PlanAction.CopyBToA ? SyncSide.B : SyncSide.A,
                    FileName = Path.GetFileName(item.RelativePath), RelativePath = item.RelativePath,
                    FullSourcePath = SafePath(job.SourceFolder, item.RelativePath), Sha256 = a?.Hash ?? b?.Hash ?? "",
                    SizeBytes = a?.Size ?? b?.Size ?? 0, Status = FileTransferStatus.Copied,
                    CopyCount = 1, DetectedAtUtc = DateTime.UtcNow, LastCopiedAtUtc = DateTime.UtcNow, LastError = item.Reason });
                state.Approvals.Remove(item.Token); state.Decisions.Remove(item.Token); state.Attempts.Remove(item.Token); state.RetryAfter.Remove(item.Token);
                Log(job, item.RelativePath, item.ActionText + ": " + item.Reason);
                Save();
                PruneBackups(job); Save();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if (ex is IOException && NetworkAccess.Shares(job).Length > 0 &&
                    (ex.HResult & 0xffff) is 53 or 54 or 59 or 64 or 67 or 121 or 1201 or 1222 or 1231 or 1232 or 1236 or 2250)
                {
                    _operationFailure = ex.Message;
                    throw new IOException("Netzwerkverbindung unterbrochen. Neuer Versuch beim nächsten Abgleich. " + ex.Message, ex);
                }
                int attempts = state.Attempts.GetValueOrDefault(item.Token) + 1;
                _operationFailure = ex.Message;
                state.Attempts[item.Token] = ex is UnauthorizedAccessException or InvalidDataException or NotSupportedException ? o.RetryCount + 1 : attempts;
                state.RetryAfter[item.Token] = DateTime.UtcNow.AddSeconds(Math.Min(300, 5 * Math.Pow(2, attempts)));
                item.Status = (state.Attempts[item.Token] > o.RetryCount ? "Fehler; manuell erneut prüfen: " : "Erneuter Versuch vorgesehen: ") + ex.Message;
                Log(job, item.RelativePath, item.Status); Save();
            }
        }
    }

    private void FinishOperation(SyncJob job)
    {
        if (_operationId is null || CopyState is null) return;
        if (_operationFailure is not null) CopyState.CompleteFailure(_operationId, _operationFailure);
        else if (Journal.Jobs.GetValueOrDefault(job.Id)?.Plan.Any(x => x.Action == PlanAction.Conflict || (x.Action != PlanAction.None && x.Status != "Fertig")) == true)
            CopyState.CompletePending(_operationId, "Abgleich enthält offene Konflikte oder nicht freigegebene Dateien.");
        else CopyState.CompleteSuccess(_operationId, _completedCount);
        _operationId = null;
    }

    private async Task VerifyItemAsync(SyncJob job, SyncPlanItem item, CancellationToken ct)
    {
        CheckRoots(job);
        if (await CurrentAsync(job.SourceFolder, item.RelativePath, job.Options!.Links, ct) != item.A ||
            await CurrentAsync(job.TargetFolder, item.RelativePath, job.Options.Links, ct) != item.B)
            throw new IOException("Datei seit der Vorschau/Entscheidung verändert. Neu prüfen und erneut entscheiden.");
    }

    private async Task ApplyAsync(SyncJob job, SyncPlanItem item, CancellationToken ct)
    {
        var a = SafePath(job.SourceFolder, item.RelativePath); var b = SafePath(job.TargetFolder, item.RelativePath);
        bool backup = job.Options!.BackupBeforeReplace || job.LiveSync;
        switch (item.Action)
        {
            case PlanAction.CopyAToB:
                if (backup && item.B is not null) await BackupAsync(job, item.RelativePath, SyncSide.B, item.B, ct);
                await TransferAsync(a, b, item.A!, item.B, job, ct); break;
            case PlanAction.CopyBToA:
                if (backup && item.A is not null) await BackupAsync(job, item.RelativePath, SyncSide.A, item.A, ct);
                await TransferAsync(b, a, item.B!, item.A, job, ct); break;
            case PlanAction.DeleteA:
            case PlanAction.DeleteB:
                bool deleteA = item.Action == PlanAction.DeleteA;
                await BackupAsync(job, item.RelativePath, deleteA ? SyncSide.A : SyncSide.B, (deleteA ? item.A : item.B)!, ct);
                await VerifyItemAsync(job, item, ct);
                await DeleteVerifiedAsync(deleteA ? a : b, (deleteA ? item.A : item.B)!, ct); break;
            case PlanAction.TimestampA:
            case PlanAction.TimestampB:
                await VerifyItemAsync(job, item, ct);
                File.SetLastWriteTimeUtc(item.Action == PlanAction.TimestampA ? a : b,
                    new DateTime((item.Action == PlanAction.TimestampA ? item.B : item.A)!.ModifiedTicks, DateTimeKind.Utc)); break;
            case PlanAction.KeepBoth:
                if (item.A is null || item.B is null) throw new InvalidOperationException("Bei einer Löschung bitte die vorhandene Seite wählen oder überspringen.");
                await BackupAsync(job, item.RelativePath, SyncSide.A, item.A, ct);
                await BackupAsync(job, item.RelativePath, SyncSide.B, item.B, ct);
                var folder = Path.GetDirectoryName(item.RelativePath) ?? "";
                var name = Path.GetFileName(item.RelativePath);
                var suffix = "B-" + item.Token[..12];
                var alternative = job.Options.ConflictCopy switch
                {
                    ConflictCopyMode.Subfolder => Path.Combine(folder, "Konflikte", suffix, name),
                    ConflictCopyMode.Extension => item.RelativePath + "." + suffix + ".conflict",
                    _ => Path.Combine(folder, Path.GetFileNameWithoutExtension(name) + ".conflict-" + suffix + Path.GetExtension(name))
                };
                var altA = SafePath(job.SourceFolder, alternative); var altB = SafePath(job.TargetFolder, alternative);
                if (SyncPolicy.EffectiveMode(job, item.RelativePath) == SyncMode.Bidirectional)
                    await TransferAsync(b, altA, item.B, await CurrentAsync(job.SourceFolder, alternative, job.Options.Links, ct), job, ct, true);
                await TransferAsync(b, altB, item.B, await CurrentAsync(job.TargetFolder, alternative, job.Options.Links, ct), job, ct, true);
                await TransferAsync(a, b, item.A, item.B, job, ct); break;
            case PlanAction.RenameA:
            case PlanAction.RenameB:
                var root = item.Action == PlanAction.RenameA ? job.SourceFolder : job.TargetFolder;
                var from = SafePath(root, item.RenameFrom!); var to = SafePath(root, item.RelativePath);
                var expected = (item.Action == PlanAction.RenameA ? item.B : item.A)!;
                var original = await CurrentAsync(root, item.RenameFrom!, job.Options.Links, ct);
                if (original?.Hash != expected.Hash || original.LinkTarget != expected.LinkTarget || File.Exists(to))
                    throw new IOException("Umbenennungsquelle oder Ziel inzwischen verändert.");
                RejectLinkedParents(to); Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(from, to, false); break;
        }
    }

    private async Task TransferAsync(string sourcePath, string destination, FileSnapshot source, FileSnapshot? expectedTarget,
        SyncJob job, CancellationToken ct, bool noOverwrite = false)
    {
        RejectLinkedParents(destination);
        var root = Inside(job.SourceFolder, sourcePath) ? job.SourceFolder : job.TargetFolder;
        var destRoot = Inside(job.SourceFolder, destination) ? job.SourceFolder : job.TargetFolder;
        var destRelative = Path.GetRelativePath(destRoot, destination);
        if (noOverwrite && expectedTarget is not null)
        {
            if (expectedTarget.Hash == source.Hash) return;
            throw new IOException("Der Name der zusätzlichen Konfliktversion ist bereits belegt.");
        }
        if (new FileInfo(destination).LinkTarget is not null && job.Options!.Links != LinkHandling.CopyLink)
            throw new IOException("Beim Lesen von Linkinhalten wird keine Zielverknüpfung ersetzt. Bitte den Modus 'als Link kopieren' verwenden oder separat auflösen.");
        EnsureSpace(destination, source.Size);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temp = destination + ".ordnersync-" + Guid.NewGuid().ToString("N") + ".part";
        Journal.Staging.Add(temp); Save();
        try
        {
            if (source.LinkTarget is not null)
            {
                if (!Inside(destRoot, Path.GetFullPath(Path.Combine(Path.GetDirectoryName(destination)!, source.LinkTarget))))
                    throw new IOException("Verknüpfung würde den Zielordner verlassen.");
                File.CreateSymbolicLink(temp, source.LinkTarget);
                if (await SnapshotAsync(sourcePath, true, LinkHandling.CopyLink, root, ct) != source)
                    throw new IOException("Quelldateiverknüpfung inzwischen verändert.");
            }
            else
            {
                await using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, true);
                await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true))
                {
                    var buffer = new byte[1024 * 1024]; long copied = 0; var timer = Stopwatch.StartNew();
                    while (true)
                    {
                        int read = await input.ReadAsync(buffer, ct); if (read == 0) break;
                        await output.WriteAsync(buffer.AsMemory(0, read), ct); copied += read;
                        if (_operationId is not null)
                            CopyState?.Report(_operationId, new CopyProgress(0, _activeName, _currentFile, _totalFiles, copied, source.Size,
                                source.Size == 0 ? 100 : (int)Math.Clamp(copied * 100L / source.Size, 0, 100), "copying"));
                        if (job.Options!.SpeedLimitKiB > 0)
                        {
                            double delay;
                            while ((delay = copied * 1000d / (job.Options.SpeedLimitKiB * 1024d) - timer.Elapsed.TotalMilliseconds) > 0)
                                await Task.Delay((int)Math.Clamp(Math.Ceiling(delay), 1, 250), ct);
                        }
                    }
                    output.Flush(true);
                }
                if (new FileInfo(temp).Length != source.Size || await _hash.ComputeSha256Async(temp, ct) != source.Hash)
                    throw new InvalidDataException("Kopierte Datei stimmt nicht mit dem geprüften Inhalt überein.");
                if (await SnapshotAsync(sourcePath, true, job.Options!.Links, root, ct) != source)
                    throw new IOException("Quelle während des Kopierens verändert.");
                File.SetLastWriteTimeUtc(temp, new DateTime(source.ModifiedTicks, DateTimeKind.Utc));
            }
            CheckRoots(job);
            if (await CurrentAsync(destRoot, destRelative, job.Options!.Links, ct) != expectedTarget)
                throw new IOException("Ziel während des Kopierens verändert. Keine Datei ersetzt.");
            RejectLinkedParents(destination);
            await CommitAsync(temp, destination, expectedTarget, job, ct);
        }
        finally { if (File.Exists(temp) || new FileInfo(temp).LinkTarget is not null) File.Delete(temp); Journal.Staging.Remove(temp); Save(); }
    }

    private async Task CommitAsync(string temp, string destination, FileSnapshot? expected, SyncJob job, CancellationToken ct)
    {
        if (expected is null) { File.Move(temp, destination, false); return; }
        var volumeRoot = Path.GetPathRoot(destination);
        bool renameCommit = volumeRoot is not null && !volumeRoot.StartsWith("\\\\", StringComparison.Ordinal) &&
            new DriveInfo(volumeRoot).DriveFormat is not ("NTFS" or "ReFS");
        if (expected.LinkTarget is not null || new FileInfo(temp).LinkTarget is not null || renameCommit)
        {
            await using var swapGuard = expected.LinkTarget is null
                ? new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1024 * 1024, true) : null;
            var root = Inside(job.SourceFolder, destination) ? job.SourceFolder : job.TargetFolder;
            var replacement = await SnapshotAsync(temp, true, LinkHandling.CopyLink, root, ct);
            var pending = new PendingSwap(job.Id, destination, temp, destination + ".ordnersync-" + Guid.NewGuid().ToString("N") + ".recovery", expected, replacement);
            Journal.PendingSwaps.Add(pending); Save();
            File.Move(destination, pending.Recovery, false);
            var displaced = await SnapshotAsync(pending.Recovery, true, LinkHandling.CopyLink, root, ct);
            if (displaced.Hash != expected.Hash || displaced.LinkTarget != expected.LinkTarget)
            {
                if (!File.Exists(destination) && new FileInfo(destination).LinkTarget is null) File.Move(pending.Recovery, destination, false);
                throw new IOException("Ziel gleichzeitig ausgetauscht; verdrängte Version bleibt erhalten: " + pending.Recovery);
            }
            File.Move(temp, destination, false);
            File.Delete(pending.Recovery);
            Journal.PendingSwaps.Remove(pending); Save(); return;
        }
        if (new FileInfo(destination).LinkTarget is not null) throw new IOException("Ziel wurde in eine Verknüpfung geändert.");
        // Deny concurrent writers; retain the displaced file until its content is verified.
        await using var guard = new FileStream(destination, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1024 * 1024, true);
        var guardedHash = Convert.ToHexString(await SHA256.HashDataAsync(guard, ct));
        if (guardedHash != expected.Hash) throw new IOException("Ziel unmittelbar vor dem Ersetzen geändert.");
        var recovery = destination + ".ordnersync-" + Guid.NewGuid().ToString("N") + ".recovery";
        File.Replace(temp, destination, recovery);
        if (await _hash.ComputeSha256Async(recovery, ct) != expected.Hash)
            throw new IOException("Ziel wurde gleichzeitig ausgetauscht. Die verdrängte Version ist vollständig erhalten unter: " + recovery);
        File.Delete(recovery);
    }

    private async Task RecoverSwapsAsync(AppSettings settings, CancellationToken ct)
    {
        foreach (var pending in Journal.PendingSwaps.ToArray())
        {
            var job = settings.Jobs.FirstOrDefault(x => x.Id == pending.JobId)
                ?? throw new IOException("Offener Dateiaustausch gehört zu einem entfernten Job; Wiederherstellung prüfen: " + pending.Recovery);
            await RunAsJob(job, async () =>
            {
                CheckRoots(job);
                var root = Inside(job.SourceFolder, pending.Target) ? job.SourceFolder : job.TargetFolder;
                if (!Inside(root, pending.Target) || !pending.Recovery.StartsWith(pending.Target + ".ordnersync-", StringComparison.OrdinalIgnoreCase) || !pending.Recovery.EndsWith(".recovery", StringComparison.Ordinal))
                    throw new IOException("Ungültiger Wiederherstellungspfad; Automatik angehalten.");
                RejectLinkedParents(pending.Target);
                bool targetExists = File.Exists(pending.Target) || new FileInfo(pending.Target).LinkTarget is not null;
                bool recoveryExists = File.Exists(pending.Recovery) || new FileInfo(pending.Recovery).LinkTarget is not null;
                if (recoveryExists)
                {
                    if (!targetExists) File.Move(pending.Recovery, pending.Target, false);
                    else
                    {
                        var current = await SnapshotAsync(pending.Target, true, LinkHandling.CopyLink, root, ct);
                        var old = await SnapshotAsync(pending.Recovery, true, LinkHandling.CopyLink, root, ct);
                        bool knownTarget = (current.Hash == pending.Replacement.Hash && current.LinkTarget == pending.Replacement.LinkTarget) ||
                            (current.Hash == pending.Previous.Hash && current.LinkTarget == pending.Previous.LinkTarget);
                        if (!knownTarget || old.Hash != pending.Previous.Hash || old.LinkTarget != pending.Previous.LinkTarget)
                            throw new IOException("Gleichzeitige Änderung bei unterbrochenem Dateiaustausch. Alle Versionen bleiben erhalten; bitte prüfen: " + pending.Recovery);
                        File.Delete(pending.Recovery);
                    }
                }
                else if (!targetExists) throw new IOException("Datei und interne Wiederherstellung fehlen; Automatik bleibt angehalten: " + pending.Target);
                Journal.PendingSwaps.Remove(pending); Log(job, Path.GetRelativePath(root, pending.Target), "Unterbrochenen Dateiaustausch vor dem nächsten Abgleich wiederhergestellt."); Save();
            });
        }
    }

    private async Task DeleteVerifiedAsync(string path, FileSnapshot expected, CancellationToken ct)
    {
        var recovery = path + ".ordnersync-" + Guid.NewGuid().ToString("N") + ".recovery";
        await using var guard = expected.LinkTarget is null
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1024 * 1024, true) : null;
        if (guard is not null && Convert.ToHexString(await SHA256.HashDataAsync(guard, ct)) != expected.Hash)
            throw new IOException("Datei unmittelbar vor der Löschung geändert.");
        File.Move(path, recovery, false);
        bool same = expected.LinkTarget is null ? await _hash.ComputeSha256Async(recovery, ct) == expected.Hash : new FileInfo(recovery).LinkTarget == expected.LinkTarget;
        if (!same)
        {
            if (!File.Exists(path)) File.Move(recovery, path, false);
            throw new IOException("Datei während der Löschung ausgetauscht; Version erhalten, gegebenenfalls unter: " + recovery);
        }
        File.Delete(recovery);
    }

    private async Task BackupAsync(SyncJob job, string relative, SyncSide side, FileSnapshot snapshot, CancellationToken ct)
    {
        var root = side == SyncSide.A ? job.SourceFolder : job.TargetFolder;
        var source = SafePath(root, relative);
        if (await CurrentAsync(root, relative, job.Options!.Links, ct) != snapshot) throw new IOException("Datei vor der Sicherung verändert.");
        var id = Guid.NewGuid().ToString("N");
        var created = DateTime.UtcNow;
        var storage = job.LiveSync
            ? VersionPath(root, relative, created, id) + ".bak"
            : Path.Combine(_directory, "Backups", job.Id, id + ".backup");
        var directory = Path.GetDirectoryName(storage)!;
        if (job.LiveSync) Directory.CreateDirectory(directory);
        else ServiceFiles.Write(() => Directory.CreateDirectory(directory));
        EnsureSpace(storage, snapshot.Size);
        try
        {
            if (snapshot.LinkTarget is not null)
            {
                if (job.LiveSync) DurableJson.Save(storage, snapshot);
                else ServiceFiles.Write(() => DurableJson.Save(storage, snapshot));
            }
            else
            {
                await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, true);
                await using (var output = job.LiveSync
                    ? new FileStream(storage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true)
                    : ServiceFiles.CreateBackup(storage))
                { await input.CopyToAsync(output, ct); output.Flush(true); }
                if (await _hash.ComputeSha256Async(storage, ct) != snapshot.Hash) throw new InvalidDataException("Backup-Prüfung fehlgeschlagen; Original bleibt erhalten.");
            }
            Journal.Backups.Add(new(id, job.Id, job.Name, relative, side, created, snapshot, storage, root));
            Log(job, relative, $"Version von {side} gesichert ({id})."); Save();
        }
        catch { if (File.Exists(storage)) File.Delete(storage); throw; }
    }

    private static string VersionPath(string root, string relative, DateTime created, string id) =>
        SafePath(root, Path.Combine(".ordnersync-versionen", Path.GetDirectoryName(relative) ?? "",
            $"{created:yyyyMMdd-HHmmss-fffffff}-{id[..8]}-{Path.GetFileName(relative)}"));

    private bool CentralBackup(BackupEntry entry) =>
        Inside(Path.Combine(_directory, "Backups"), entry.StoragePath);

    private static bool LocalVersion(SyncJob job, BackupEntry entry)
    {
        var root = entry.Side == SyncSide.A ? job.SourceFolder : job.TargetFolder;
        if (!string.Equals(root, entry.OriginalRoot, StringComparison.OrdinalIgnoreCase)) return false;
        var originalPath = VersionPath(root, entry.RelativePath, entry.CreatedUtc, entry.Id);
        return entry.StoragePath.Equals(originalPath + ".bak", StringComparison.OrdinalIgnoreCase) ||
            entry.StoragePath.Equals(originalPath, StringComparison.OrdinalIgnoreCase);
    }

    private void PruneBackups(SyncJob job)
    {
        var entries = Journal.Backups.Where(x => x.JobId == job.Id &&
            (job.LiveSync ? LocalVersion(job, x) : CentralBackup(x)));
        foreach (var group in entries.GroupBy(x => (x.RelativePath.ToUpperInvariant(), x.Side)))
            foreach (var entry in group.OrderByDescending(x => x.CreatedUtc).Skip(job.LiveSync ? 3 : job.Options!.BackupVersions).ToArray())
            {
                if (job.LiveSync) File.Delete(entry.StoragePath);
                else ServiceFiles.Write(() => File.Delete(entry.StoragePath));
                Journal.Backups.Remove(entry);
            }
    }

    public async Task ApproveAsync(IReadOnlyList<string> tokens, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            foreach (var state in Journal.Jobs.Values)
                foreach (var item in state.Plan.Where(x => tokens.Contains(x.Token)))
                { state.Approvals.Add(item.Token); state.Attempts.Remove(item.Token); state.RetryAfter.Remove(item.Token); item.Approved = true; item.Status = "Freigegeben"; }
            Save();
        }
        finally { _gate.Release(); }
    }

    public async Task ResolveAsync(ResolveConflicts request, AppSettings settings, CancellationToken ct = default, Func<Task<AppSettings>>? reload = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (reload is not null) settings = await reload();
            var matches = Journal.Jobs.Values.SelectMany(x => x.Plan).Where(x => request.Tokens.Contains(x.Token)).ToArray();
            if (matches.Length != request.Tokens.Distinct().Count()) throw new IOException("Konfliktauswahl ist veraltet. Vorschau aktualisieren.");
            foreach (var item in matches)
            {
                var job = settings.Jobs.Single(x => x.Id == item.JobId);
                if (Journal.Jobs[job.Id].Configuration != Digest(Path.GetFullPath(job.SourceFolder) + "|" + Path.GetFullPath(job.TargetFolder)) + ":" + Digest(JsonSerializer.Serialize(job)))
                    throw new IOException("Jobregeln wurden seit der Vorschau verändert. Bitte neu prüfen.");
                await RunAsJob(job, () => VerifyItemAsync(job, item, ct));
                if (request.Choice == ConflictChoice.Both && (item.A is null || item.B is null))
                    throw new InvalidOperationException("Bei Löschkonflikten bitte eine Seite wählen oder überspringen.");
            }
            foreach (var item in matches)
            {
                var state = Journal.Jobs[item.JobId];
                state.Decisions[item.Token] = request.Choice; state.Approvals.Add(item.Token);
                state.RestoreHolds.Remove(item.RelativePath); state.Attempts.Remove(item.Token); state.RetryAfter.Remove(item.Token);
                Log(settings.Jobs.Single(x => x.Id == item.JobId), item.RelativePath, "Benutzerentscheidung: " + request.Choice);
            }
            Save();
        }
        finally { _gate.Release(); }
    }

    public async Task RestoreAsync(string id, AppSettings settings, CancellationToken ct = default, Func<Task<AppSettings>>? reload = null)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (reload is not null) settings = await reload();
            var backup = Journal.Backups.Single(x => x.Id == id);
            var job = settings.Jobs.Single(x => x.Id == backup.JobId);
            await RunAsJob(job, async () =>
            {
                CheckRoots(job);
                if (!CentralBackup(backup) && !LocalVersion(job, backup)) throw new IOException("Ungültiger Sicherungspfad.");
                var root = backup.Side == SyncSide.A ? job.SourceFolder : job.TargetFolder;
                if (backup.OriginalRoot is not null && !Path.GetFullPath(root).Equals(Path.GetFullPath(backup.OriginalRoot), StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Der Jobordner wurde seit der Sicherung geändert. Sicherung über den Sicherungsordner am ursprünglichen Ort wiederherstellen.");
                var destination = SafePath(root, backup.RelativePath);
                var current = await CurrentAsync(root, backup.RelativePath, job.Options!.Links, ct);
                if (current is not null) await BackupAsync(job, backup.RelativePath, backup.Side, current, ct);
                var state = Journal.Jobs.GetValueOrDefault(job.Id) ?? (Journal.Jobs[job.Id] = new());
                state.RestoreHolds.Add(backup.RelativePath); state.Approvals.Clear(); state.Decisions.Clear(); Save();
                if (backup.Snapshot.LinkTarget is not null)
                {
                    if (DurableJson.Load<FileSnapshot>(backup.StoragePath, () => throw new IOException("Link-Sicherung fehlt.")) != backup.Snapshot)
                        throw new InvalidDataException("Link-Sicherung ist beschädigt.");
                    if (!Inside(root, Path.GetFullPath(Path.Combine(Path.GetDirectoryName(destination)!, backup.Snapshot.LinkTarget))))
                        throw new IOException("Gesicherte Verknüpfung würde den Sync-Ordner verlassen.");
                }
                else if (await _hash.ComputeSha256Async(backup.StoragePath, ct) != backup.Snapshot.Hash) throw new InvalidDataException("Sicherung ist beschädigt.");
                // Use a regular staged copy; source is outside the roots and is checked independently.
                var temp = destination + ".ordnersync-restore-" + Guid.NewGuid().ToString("N") + ".part";
                Journal.Staging.Add(temp); Save();
                try
                {
                    RejectLinkedParents(destination); EnsureSpace(destination, backup.Snapshot.Size); Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    if (backup.Snapshot.LinkTarget is not null) File.CreateSymbolicLink(temp, backup.Snapshot.LinkTarget);
                    else
                    {
                        await using (var input = File.OpenRead(backup.StoragePath))
                        await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        { await input.CopyToAsync(output, ct); output.Flush(true); }
                        if (await _hash.ComputeSha256Async(temp, ct) != backup.Snapshot.Hash) throw new InvalidDataException("Wiederherstellungsprüfung fehlgeschlagen.");
                        File.SetLastWriteTimeUtc(temp, new DateTime(backup.Snapshot.ModifiedTicks, DateTimeKind.Utc));
                    }
                    if (await CurrentAsync(root, backup.RelativePath, job.Options.Links, ct) != current) throw new IOException("Datei während der Wiederherstellung verändert.");
                    await CommitAsync(temp, destination, current, job, ct);
                    Log(job, backup.RelativePath, "Backup wiederhergestellt; automatisches Ersetzen bis zur Freigabe gesperrt."); Save();
                    PruneBackups(job);
                }
                finally { if (File.Exists(temp) || new FileInfo(temp).LinkTarget is not null) File.Delete(temp); Journal.Staging.Remove(temp); Save(); }
            });
        }
        finally { _gate.Release(); }
    }

    public async Task ResetRetriesAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { foreach (var s in Journal.Jobs.Values) { s.Attempts.Clear(); s.RetryAfter.Clear(); } Save(); }
        finally { _gate.Release(); }
    }

    public async Task DeleteHistoryAsync(IEnumerable<long> ids, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { var selected = ids.ToHashSet(); Journal.History.RemoveAll(x => selected.Contains(x.Id)); Save(); }
        finally { _gate.Release(); }
    }

    public async Task RemoveJobAsync(string id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { Journal.Jobs.Remove(id); Journal.History.RemoveAll(x => x.JobId == id); Save(); }
        finally { _gate.Release(); }
    }

    public async Task<int> DeleteJobAsync(SettingsStore store, IndexDatabase database, string id, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Journal.PendingSwaps.Any(x => x.JobId == id)) throw new IOException("Vor dem Entfernen des Jobs muss der unterbrochene Dateiaustausch wiederhergestellt werden.");
            var settings = await store.LoadAsync(ct);
            if (settings.Jobs.All(x => x.Id != id)) throw new InvalidOperationException("Der Job existiert nicht mehr.");
            if (settings.Jobs.Count <= 1) throw new InvalidOperationException("Mindestens ein Sync-Job muss vorhanden bleiben.");
            settings.Jobs.RemoveAll(x => x.Id == id);
            await store.SaveAsync(settings, ct);
            Journal.Jobs.Remove(id); Journal.History.RemoveAll(x => x.JobId == id); Save();
            // Backups are intentionally retained. Failure to clean old history never re-enables a removed job.
            return await database.DeleteJobDataAsync(id, ct);
        }
        finally { _gate.Release(); }
    }

    private static void SetBaseline(JobJournal s, string path, FileSnapshot? a, FileSnapshot? b)
    { if (a is null) s.BaselineA.Remove(path); else s.BaselineA[path] = a; if (b is null) s.BaselineB.Remove(path); else s.BaselineB[path] = b; }
    private static bool Allowed(string path, SyncJob job) => job.AllowedExtensions.Count == 0 || job.AllowedExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    private static bool IgnoredLinkPath(string root, string relative, SyncOptions options)
    {
        var current = Path.GetFullPath(root);
        var parts = relative.Split('\\', '/');
        for (int i = 0; i < parts.Length; i++)
        {
            current = Path.Combine(current, parts[i]);
            try
            {
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0 && (i < parts.Length - 1 || options.Links == LinkHandling.Skip)) return true;
            }
            catch (FileNotFoundException) { break; }
            catch (DirectoryNotFoundException) { break; }
        }
        return false;
    }
    private static bool Excluded(string path, SyncOptions o)
    {
        if (path.Split('\\', '/').Any(x => x.StartsWith(".ordnersync", StringComparison.OrdinalIgnoreCase)) || path.Contains(".ordnersync-", StringComparison.OrdinalIgnoreCase)) return true;
        return o.ExcludePatterns.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(pattern =>
            Regex.IsMatch(pattern.Contains('/') || pattern.Contains('\\') ? path.Replace('\\', '/') : Path.GetFileName(path),
                "^" + Regex.Escape(pattern.Replace('\\', '/')).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
    }
    private static void ValidateName(string relative)
    {
        foreach (var part in relative.Split('\\', '/'))
            if (part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(part, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)", RegexOptions.IgnoreCase))
                throw new IOException($"Dateiname auf dem Ziel nicht sicher verwendbar: {relative}");
    }
    internal static bool Inside(string root, string path) => Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Path.GetFullPath(root).TrimEnd('\\', '/').Equals(Path.GetFullPath(path).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
    private static string SafePath(string root, string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Split('\\', '/').Contains("..")) throw new IOException("Unsicherer relativer Pfad.");
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!Inside(root, full)) throw new IOException("Pfad außerhalb des Sync-Ordners.");
        RejectLinkedParents(full); return full;
    }
    private static void RejectLinkedParents(string path)
    {
        for (var parent = Directory.GetParent(path); parent is not null; parent = parent.Parent)
            if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Schreibpfad enthält eine Ordnerverknüpfung; Vorgang angehalten.");
    }
    private static void EnsureSpace(string path, long size)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(path));
        if (root is null || root.StartsWith("\\\\")) return;
        var drive = new DriveInfo(root);
        if (!drive.IsReady || drive.AvailableFreeSpace < size + 1024 * 1024) throw new IOException("Zu wenig freier Speicherplatz für die geprüfte Übertragung/Sicherung.");
    }
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public void Dispose() { _lease?.Dispose(); _gate.Dispose(); }
    public sealed record CacheEntry(long Size, long ModifiedTicks, string Hash);
}
