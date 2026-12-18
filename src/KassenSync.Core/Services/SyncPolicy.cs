using KassenSync.Core.Models;

namespace KassenSync.Core.Services;

public static class SyncPolicy
{
    public static (PlanAction Action, string Reason) Decide(SyncJob job, string path,
        FileSnapshot? a, FileSnapshot? b, FileSnapshot? baselineA, FileSnapshot? baselineB)
    {
        var o = job.Options ?? SyncOptions.Legacy(job);
        var rule = o.FolderRules.OrderByDescending(x => x.Folder.Length).FirstOrDefault(x =>
            path.Replace('\\', '/').StartsWith(x.Folder.Trim('/', '\\').Replace('\\', '/') + "/", StringComparison.OrdinalIgnoreCase));
        var mode = rule?.Mode ?? job.Mode;
        var replacement = rule?.Replacement ?? o.Replacement;
        if (a is null && b is null) return (PlanAction.None, "Auf beiden Seiten gelöscht.");
        if (job.LiveSync && mode == SyncMode.Bidirectional)
        {
            if (a is null || b is null)
                return (a is null ? PlanAction.CopyBToA : PlanAction.CopyAToB, "Laufender Abgleich: fehlende Datei ergänzen.");
            if (a.Hash == b.Hash && a.LinkTarget == b.LinkTarget)
                return (PlanAction.None, "Inhalte identisch.");
            if (rule?.Replacement == ReplacementMode.MissingOnly)
                return (PlanAction.None, "Unterordnerregel erlaubt nur Ergänzungen.");
            if (a.ModifiedTicks != b.ModifiedTicks)
                return (a.ModifiedTicks > b.ModifiedTicks ? PlanAction.CopyAToB : PlanAction.CopyBToA,
                    "Laufender Abgleich: neuere Datei übernehmen.");
            bool changedA = baselineA?.Hash != a.Hash;
            bool changedB = baselineB?.Hash != b.Hash;
            if (changedA != changedB)
                return (changedA ? PlanAction.CopyAToB : PlanAction.CopyBToA, "Gleiche Zeit, nur eine Seite geändert.");
            return (PlanAction.KeepBoth, "Gleiche Zeit und unterschiedliche Inhalte. Beide behalten.");
        }
        if (a is null || b is null)
        {
            var survivor = a ?? b!;
            var oldSurvivor = a is null ? baselineB : baselineA;
            var oldMissing = a is null ? baselineA : baselineB;
            if (mode == SyncMode.Bidirectional && oldMissing is not null && oldSurvivor is not null &&
                (oldSurvivor.Hash != survivor.Hash || oldSurvivor.LinkTarget != survivor.LinkTarget))
                return (a is null ? PlanAction.CopyBToA : PlanAction.CopyAToB,
                    "Löschung und Bearbeitung gleichzeitig. Bearbeitete Version auf beiden Seiten erhalten.");
            if (oldMissing is not null && !job.PropagateDeletes && !o.RestoreMissingFiles)
                return (PlanAction.None, "Früher synchronisierte Datei fehlt; gemäß Jobregel weder wiederherstellen noch löschen.");
            if (oldMissing is not null && job.PropagateDeletes)
            {
                if (oldSurvivor?.Hash != survivor.Hash)
                    return (PlanAction.Conflict, "Löschung auf einer Seite, Inhaltsänderung auf der anderen.");
                if (mode == SyncMode.OneWay && a is not null)
                    return (PlanAction.CopyAToB, "Ziel fehlt; Quelle wiederherstellen.");
                return (a is null ? PlanAction.DeleteB : PlanAction.DeleteA, "Bestätigte Löschung seit dem letzten Abgleich.");
            }
            if (mode == SyncMode.OneWay && a is null)
                return (PlanAction.None, "Nur im Ziel vorhanden; keine Rückübertragung.");
            return (a is null ? PlanAction.CopyBToA : PlanAction.CopyAToB, "Fehlende Datei ergänzen; Löschweitergabe ist aus.");
        }
        if (a.Hash == b.Hash && a.LinkTarget == b.LinkTarget)
        {
            if (a.LinkTarget is not null) return (PlanAction.None, "Identische Dateiverknüpfungen; keine Metadaten am Linkziel verändern.");
            if (Math.Abs(a.ModifiedTicks - b.ModifiedTicks) <= TimeSpan.FromSeconds(o.TimestampToleranceSeconds).Ticks || o.Timestamps == TimestampHandling.Leave)
                return (PlanAction.None, "Inhalt identisch; kein erneutes Kopieren.");
            bool preferA = o.Timestamps switch
            {
                TimestampHandling.SideA => true, TimestampHandling.SideB => false,
                TimestampHandling.Older => a.ModifiedTicks < b.ModifiedTicks, _ => a.ModifiedTicks > b.ModifiedTicks
            };
            return !preferA && mode == SyncMode.OneWay ? (PlanAction.None, "Einweg: Datum der Quelle bleibt erhalten.") : (preferA ? PlanAction.TimestampB : PlanAction.TimestampA, "Identischer Inhalt; nur das Änderungsdatum angleichen.");
        }
        if (replacement == ReplacementMode.MissingOnly)
            return (PlanAction.None, "Nur fehlende Dateien kopieren; vorhandene Versionen bleiben erhalten.");
        if (baselineA is null && baselineB is null)
            return o.AskOnFirstSync
                ? (PlanAction.Conflict, "Erster Abgleich ohne gemeinsamen Vorzustand.")
                : Direction(Select(o.FirstSync, a, b, o, "Regel für den ersten Abgleich"), mode);
        bool bothChanged = baselineA?.Hash != a.Hash && baselineB?.Hash != b.Hash;
        if (mode == SyncMode.Bidirectional && bothChanged)
            return o.Conflict switch
            {
                ConflictHandling.Both => (PlanAction.KeepBoth, "Beide Seiten geändert. Beide Versionen behalten."),
                ConflictHandling.SideA => (PlanAction.CopyAToB, "Beide Seiten geändert. A bevorzugen."),
                ConflictHandling.SideB => (PlanAction.CopyBToA, "Beide Seiten geändert. B bevorzugen."),
                ConflictHandling.Newer when Math.Abs(a.ModifiedTicks - b.ModifiedTicks) <= TimeSpan.FromSeconds(o.TimestampToleranceSeconds).Ticks
                    => (PlanAction.KeepBoth, "Zeitstempel innerhalb der Toleranz. Beide Versionen behalten."),
                ConflictHandling.Newer => Select(VersionPreference.Newer, a, b, o, "Beide Seiten geändert; neuere Version behalten"),
                ConflictHandling.SilentBackup => (PlanAction.Conflict, "Still protokollierter Konflikt; beide Versionen werden gesichert."),
                _ => (PlanAction.Conflict, "Beide Seiten unabhängig geändert; Auswahl erforderlich.")
            };
        if (o.Version == VersionPreference.ChangedSide)
            return Direction(baselineA?.Hash != a.Hash ? (PlanAction.CopyAToB, "Seit dem letzten Abgleich geänderte Seite A übernehmen.")
                : (PlanAction.CopyBToA, "Seit dem letzten Abgleich geänderte Seite B übernehmen."), mode);
        return Direction(Select(o.Version, a, b, o, "Eingestellte Versionsregel"), mode);
    }

    public static SyncMode EffectiveMode(SyncJob job, string path) => job.Options!.FolderRules.OrderByDescending(x => x.Folder.Length).FirstOrDefault(x =>
        path.Replace('\\', '/').StartsWith(x.Folder.Trim('/', '\\').Replace('\\', '/') + "/", StringComparison.OrdinalIgnoreCase))?.Mode ?? job.Mode;

    private static (PlanAction, string) Direction((PlanAction Action, string Reason) result, SyncMode mode)
        => mode == SyncMode.OneWay && result.Action == PlanAction.CopyBToA
            ? (PlanAction.None, "Einweg: bevorzugte Zielversion behalten, Quelle nicht verändern.") : result;

    private static (PlanAction, string) Select(VersionPreference choice, FileSnapshot a, FileSnapshot b, SyncOptions o, string reason)
    {
        if (choice == VersionPreference.Both) return (PlanAction.KeepBoth, reason + ": beide behalten.");
        if (choice is VersionPreference.Newer or VersionPreference.Older &&
            Math.Abs(a.ModifiedTicks - b.ModifiedTicks) <= TimeSpan.FromSeconds(o.TimestampToleranceSeconds).Ticks)
            return (PlanAction.Conflict, "Unterschiedlicher Inhalt bei gleichen oder zu nahen Zeitstempeln; keine automatische Auswahl.");
        bool preferA = choice switch
        {
            VersionPreference.SideA => true, VersionPreference.SideB => false,
            VersionPreference.Older => a.ModifiedTicks < b.ModifiedTicks, _ => a.ModifiedTicks > b.ModifiedTicks
        };
        return (preferA ? PlanAction.CopyAToB : PlanAction.CopyBToA, reason + (preferA ? ": A behalten." : ": B behalten."));
    }
}
