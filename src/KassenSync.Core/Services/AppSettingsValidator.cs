using KassenSync.Core.Models;

namespace KassenSync.Core.Services;

public static class AppSettingsValidator
{
    public static void Validate(AppSettings settings)
    {
        SettingsMigration.Normalize(settings);

        if (settings.Jobs.Count == 0)
            throw new InvalidOperationException("Mindestens ein Sync-Job muss vorhanden sein.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var job in settings.Jobs)
        {
            if (string.IsNullOrWhiteSpace(job.Name))
                throw new InvalidOperationException("Jeder Sync-Job benötigt einen Namen.");

            if (!names.Add(job.Name.Trim()))
                throw new InvalidOperationException($"Der Jobname '{job.Name}' ist mehrfach vorhanden.");

            if (string.IsNullOrWhiteSpace(job.SourceFolder) || !Path.IsPathFullyQualified(job.SourceFolder))
                throw new InvalidOperationException($"Beim Job '{job.Name}' muss die Quelle ein vollständiger Ordnerpfad sein.");

            if (string.IsNullOrWhiteSpace(job.TargetFolder) || !Path.IsPathFullyQualified(job.TargetFolder))
                throw new InvalidOperationException($"Beim Job '{job.Name}' muss das Ziel ein vollständiger Ordnerpfad sein.");

            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(job.SourceFolder.Trim()));
            var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(job.TargetFolder.Trim()));

            if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Beim Job '{job.Name}' dürfen Quelle und Ziel nicht identisch sein.");

            if (IsNestedPath(source, target) || IsNestedPath(target, source))
                throw new InvalidOperationException(
                    $"Beim Job '{job.Name}' dürfen Quelle und Ziel nicht ineinander liegen.");

            job.Name = job.Name.Trim();
            job.SourceFolder = source;
            job.TargetFolder = target;
            foreach (var path in new[] { source, target }.Where(p => p.StartsWith(@"\\")))
            {
                var parts = path[2..].Split('\\');
                if (parts.Length < 2 || parts[0] is "." or "?" or "" || string.IsNullOrWhiteSpace(parts[1]))
                    throw new InvalidOperationException(@"Netzwerkpfad bitte als \\Server\Freigabe angeben.");
            }
            if (NetworkAccess.Shares(job).Length == 0 && job.Options is { } local)
                local.NetworkAccount = local.NetworkSecret = local.NetworkSid = null;
            job.AllowedExtensions = SettingsMigration.NormalizeExtensions(job.AllowedExtensions);
            ValidateOptions(job);
        }

        var active = settings.Jobs.Where(x => x.Enabled).ToArray();
        for (int i = 0; i < active.Length; i++)
            for (int j = i + 1; j < active.Length; j++)
                foreach (var first in new[] { active[i].SourceFolder, active[i].TargetFolder })
                    foreach (var second in new[] { active[j].SourceFolder, active[j].TargetFolder })
                        if (IsNestedPath(first, second) || IsNestedPath(second, first))
                            throw new InvalidOperationException($"Die aktiven Jobs '{active[i].Name}' und '{active[j].Name}' bearbeiten überlappende Ordner.");

        SettingsMigration.Normalize(settings);
    }

    private static void ValidateOptions(SyncJob job)
    {
        var o = job.Options!;
        if (!Enum.IsDefined(job.Mode) || !Enum.IsDefined(job.TargetType) || !Enum.IsDefined(o.Replacement) ||
            !Enum.IsDefined(o.Version) || !Enum.IsDefined(o.Conflict) || !Enum.IsDefined(o.ConflictCopy) ||
            !Enum.IsDefined(o.FirstSync) || !Enum.IsDefined(o.Timestamps) || !Enum.IsDefined(o.Links))
            throw new InvalidOperationException("Ungültige Sync-Regel.");
        if (o.BackupVersions is < 1 or > 1000 || o.MassChangeCount < 1 || o.MassChangePercent is < 1 or > 100 ||
            o.TimestampToleranceSeconds is < 0 or > 60 || o.FullHashCheckDays is < 0 or > 365 ||
            o.RetryCount is < 0 or > 20 || o.SpeedLimitKiB < 0 || o.StartHour is < 0 or > 23 || o.EndHour is < 0 or > 24)
            throw new InvalidOperationException("Ungültige Grenzwerte in den Jobregeln.");
        o.FolderRules ??= new(); o.ExcludePatterns ??= string.Empty;
        foreach (var rule in o.FolderRules)
        {
            rule.Folder = rule.Folder.Trim().Trim('/', '\\');
            if (string.IsNullOrWhiteSpace(rule.Folder) || Path.IsPathRooted(rule.Folder) || rule.Folder.Split('/', '\\').Contains("..") ||
                !Enum.IsDefined(rule.Mode) || !Enum.IsDefined(rule.Replacement))
                throw new InvalidOperationException("Unterordnerregeln benötigen einen relativen Ordnerpfad und gültige Regeln.");
        }
        if (o.FolderRules.GroupBy(x => x.Folder.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1))
            throw new InvalidOperationException("Unterordnerregeln sind mehrfach vorhanden.");
    }

    private static bool IsNestedPath(string parent, string candidate)
    {
        var normalizedParent = parent.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        var normalizedCandidate = candidate.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        return normalizedCandidate.StartsWith(
            normalizedParent,
            StringComparison.OrdinalIgnoreCase);
    }
}
