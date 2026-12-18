using KassenSync.App.Services;
using KassenSync.Core.Ipc;
using KassenSync.Core.Models;
using KassenSync.Core.Services;
using W = System.Windows;
using C = System.Windows.Controls;

namespace KassenSync.App;

public sealed partial class JobRulesWindow : W.Window
{
    public SyncJob Job { get; }
    private readonly List<Action> _save = new();
    private readonly IpcClient _client;
    private readonly C.TextBlock _identity;
    public JobRulesWindow(SyncJob job, IpcClient client)
    {
        Job = DurableJson.Clone(job); Job.Options ??= new(); _client = client;
        var o = Job.Options;
        Title = "Jobregeln – " + job.Name; Width = 820; Height = 760; MinWidth = 650; MinHeight = 550;
        WindowStartupLocation = W.WindowStartupLocation.CenterOwner;
        SetResourceReference(C.Control.BackgroundProperty, "AppBackgroundBrush");
        var dock = new C.DockPanel { Margin = new W.Thickness(18) }; Content = dock;
        var buttons = new C.StackPanel { Orientation = C.Orientation.Horizontal, HorizontalAlignment = W.HorizontalAlignment.Right, Margin = new W.Thickness(0,12,0,0) };
        C.DockPanel.SetDock(buttons, C.Dock.Bottom); dock.Children.Add(buttons);
        var ok = new C.Button { Content = "Übernehmen", Padding = new W.Thickness(18,8,18,8), IsDefault = true };
        ok.Click += async (_, _) =>
        {
            try { await _prepareNetwork(); SaveFields(); AppSettingsValidator.Validate(new AppSettings { Jobs = new() { Job } }); DialogResult = true; }
            catch (Exception ex) { W.MessageBox.Show(this, ex.Message, "Jobregeln prüfen", W.MessageBoxButton.OK, W.MessageBoxImage.Warning); }
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(new C.Button { Content = "Abbrechen", IsCancel = true, Margin = new W.Thickness(8,0,0,0), Padding = new W.Thickness(18,8,18,8) });
        var tabs = new C.TabControl(); dock.Children.Add(tabs);
        C.StackPanel Page(string title)
        {
            var panel = new C.StackPanel { Margin = new W.Thickness(14) };
            tabs.Items.Add(new C.TabItem { Header = title, Content = new C.ScrollViewer { Content = panel, VerticalScrollBarVisibility = C.ScrollBarVisibility.Auto } });
            return panel;
        }
        var copy = Page("Kopieren / Konflikte");
        if (job.Mode == SyncMode.Bidirectional)
        {
            Check(copy, "Laufender Abgleich – neueste Datei automatisch auf beide Seiten kopieren", o.LiveSync, v => o.LiveSync = v);
            Text(copy, "Gilt auch beim ersten Abgleich und hat Vorrang vor Versionswahl, Vorschau und Löschweitergabe. Fehlende Dateien werden ergänzt. Die letzten drei ersetzten Versionen liegen je Seite als .bak-Dateien in .ordnersync-versionen. Der Schutz vor Massenänderungen bleibt aktiv.");
        }
        Text(copy, "A ist der Quellordner, B der Zielordner. Entscheidungen gelten stets für die geprüften Dateiversionen.");
        Select(copy, "Vorhandene Dateien", o.Replacement, v => o.Replacement = v,
            (ReplacementMode.MissingOnly,"Nur fehlende Dateien ergänzen"), (ReplacementMode.Replace,"Dateien auch ersetzen"));
        Select(copy, "Bei unterschiedlichen Inhalten behalten", o.Version, v => o.Version = v, Versions());
        Select(copy, "Wenn beide Seiten geändert wurden", o.Conflict, v => o.Conflict = v,
            (ConflictHandling.Both,"Beide Versionen behalten"),
            (ConflictHandling.Newer,"Neueste Version behalten (bei Zeitgleichheit beide)"),
            (ConflictHandling.SideA,"A bevorzugen (Quellordner)"),
            (ConflictHandling.SideB,"B bevorzugen (Zielordner)"),
            (ConflictHandling.Ask,"Manuell entscheiden"),
            (ConflictHandling.SilentBackup,"Ohne Dialog protokollieren und beide Versionen sichern"));
        Select(copy, "Bei „Beide Versionen behalten“ – Kopie von B", o.ConflictCopy, v => o.ConflictCopy = v,
            (ConflictCopyMode.Rename,"Umbenennen – Datei.conflict-B-ID.txt"),
            (ConflictCopyMode.Subfolder,@"In Unterordner verschieben – Konflikte\B-ID\Datei.txt"),
            (ConflictCopyMode.Extension,"Dateiendung ändern – Datei.txt.B-ID.conflict"));
        Text(copy, "A behält den Originalnamen. Bei gleichzeitiger Löschung und Bearbeitung wird die bearbeitete Datei auf beiden Seiten wiederhergestellt.");
        Check(copy, "Beim ersten Abgleich unterschiedlicher Dateien nachfragen", o.AskOnFirstSync, v => o.AskOnFirstSync = v);
        Select(copy, "Sonst beim ersten Abgleich behalten", o.FirstSync, v => o.FirstSync = v, Versions());
        Select(copy, "Identischer Inhalt, anderes Änderungsdatum", o.Timestamps, v => o.Timestamps = v,
            (TimestampHandling.Leave,"Datum unverändert lassen"), (TimestampHandling.Newer,"Auf jüngeres Datum angleichen"),
            (TimestampHandling.Older,"Auf älteres Datum angleichen"), (TimestampHandling.SideA,"Datum von A übernehmen"), (TimestampHandling.SideB,"Datum von B übernehmen"));
        Number(copy, "Zeitstempel-Toleranz in Sekunden (0–60)", o.TimestampToleranceSeconds, v => o.TimestampToleranceSeconds = v);
        Check(copy, "Löschungen weitergeben (mit Backup und einzelner Freigabe)", Job.PropagateDeletes, v => Job.PropagateDeletes = v);
        Check(copy, "Fehlende früher synchronisierte Dateien wieder ergänzen, wenn Löschweitergabe aus ist", o.RestoreMissingFiles, v => o.RestoreMissingFiles = v);
        Text(copy, "Ein unerreichbarer Ordner gilt niemals als gelöscht. Bei Löschung gegen Inhaltsänderung entsteht ein Konflikt.");
        NetworkPage(Page("Netzwerk"));
        var safe = Page("Sicherheit / Backups");
        Check(safe, "Vorschau vor jeder Übertragung freigeben", o.PreviewRequired, v => o.PreviewRequired = v);
        Check(safe, "Vor jedem Ersetzen ein geprüftes Backup erstellen", o.BackupBeforeReplace, v => o.BackupBeforeReplace = v);
        Number(safe, "Aufbewahrte Backup-Versionen je Datei und Seite (1–1000)", o.BackupVersions, v => o.BackupVersions = v);
        Number(safe, "Massenänderung ab Anzahl Dateien", o.MassChangeCount, v => o.MassChangeCount = v);
        Number(safe, "Oder ab Prozent (ab 10 Änderungen)", o.MassChangePercent, v => o.MassChangePercent = v);
        Number(safe, "Vollständige Hash-Prüfung alle Tage (0 = nur manuell)", o.FullHashCheckDays, v => o.FullHashCheckDays = v);
        Number(safe, "Wiederholungen bei vorübergehenden Fehlern (0–20)", o.RetryCount, v => o.RetryCount = v);
        Check(safe, "Umbenennungen und Verschieben anhand des Inhalts erkennen", o.DetectRenames, v => o.DetectRenames = v);
        var verifyIdentity = Check(safe, "Identität beider Ordner prüfen (bei neuen USB-Jobs immer erforderlich)", o.VerifyFolderIdentity, v => o.VerifyFolderIdentity = v);
        _identity = new C.TextBlock { TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0,8,0,8) }; safe.Children.Add(_identity); UpdateIdentity();
        var bind = new C.Button { Content = "Diese Ordner / diesen Datenträger verbinden …", HorizontalAlignment = W.HorizontalAlignment.Left, Padding = new W.Thickness(10,7,10,7) };
        bind.Click += async (_, _) =>
        {
            if (W.MessageBox.Show(this, $"Diese Ordner als richtige Sync-Ordner bestätigen?\n\nA: {Job.SourceFolder}\nB: {Job.TargetFolder}\n\nEine kleine Identitätsdatei wird in beiden Ordnern angelegt.", "Ordner verbinden", W.MessageBoxButton.YesNo, W.MessageBoxImage.Question) != W.MessageBoxResult.Yes) return;
            try
            {
                await _prepareNetwork();
                SaveFields();
                var bound = await _client.SendAsync<SyncJob>(IpcMessageTypes.BindFolders, Job);
                o.SourceIdentity = bound.Options!.SourceIdentity; o.TargetIdentity = bound.Options.TargetIdentity;
                o.VerifyFolderIdentity = true; verifyIdentity.IsChecked = true; UpdateIdentity();
            }
            catch (Exception ex) { W.MessageBox.Show(this, ex.Message, "Ordner verbinden"); }
        };
        safe.Children.Add(bind);
        var timing = Page("Zeit / Filter");
        Number(timing, "Geschwindigkeitsgrenze in KiB/s (0 = unbegrenzt)", o.SpeedLimitKiB, v => o.SpeedLimitKiB = v);
        Number(timing, "Zeitfenster ab Stunde (0–23, lokale Rechnerzeit)", o.StartHour, v => o.StartHour = v);
        Number(timing, "Zeitfenster bis Stunde (0–24; 0 bis 24 = immer)", o.EndHour, v => o.EndHour = v);
        Text(timing, "Zeitfenster über Mitternacht sind möglich, beispielsweise 22 bis 6. Gleiche Anfangs- und Endstunde bedeutet ganztägig.");
        Label(timing, "Ausschlussmuster; mit Semikolon trennen, * und ? möglich");
        var excludes = new C.TextBox { Text = o.ExcludePatterns }; timing.Children.Add(excludes); _save.Add(() => o.ExcludePatterns = excludes.Text);
        Text(timing, "Beispiele: ~$*;*.tmp;*.lock;Archiv/* . OrdnerSync-Arbeitsdateien und Sicherungen sind immer ausgeschlossen.");
        Select(timing, "Verknüpfungen", o.Links, v => o.Links = v,
            (LinkHandling.Skip,"Überspringen (empfohlen)"), (LinkHandling.CopyLink,"Relative Dateilinks als Link kopieren"),
            (LinkHandling.FollowWithinRoot,"Dateilinks innerhalb des Ordners als Inhalt lesen"));
        Text(timing, "Ordnerlinks werden übersprungen, damit keine Schleifen oder mehrfachen Pfade entstehen. Dateilinks außerhalb des Sync-Ordners werden nicht verfolgt. Im Modus 'als Inhalt lesen' werden bestehende Zielverknüpfungen nicht ersetzt.");
        var folders = Page("Unterordner");
        Text(folders, "Relative Ordnerpfade, z. B. Dokumente oder Archiv/2026. Die längste passende Regel gewinnt. Einweg bedeutet A → B. Leere neue Zeilen werden nicht übernommen.");
        var rules = new System.Collections.ObjectModel.ObservableCollection<FolderRule>(o.FolderRules);
        var grid = new C.DataGrid { ItemsSource = rules, AutoGenerateColumns = false, CanUserAddRows = true, CanUserDeleteRows = true, Height = 350 };
        grid.Columns.Add(new C.DataGridTextColumn { Header = "Ordner", Binding = new System.Windows.Data.Binding("Folder"), Width = new C.DataGridLength(1, C.DataGridLengthUnitType.Star) });
        grid.Columns.Add(new C.DataGridComboBoxColumn { Header = "Richtung", ItemsSource = new[] { new Choice<SyncMode>(SyncMode.OneWay,"Einweg A → B"),new Choice<SyncMode>(SyncMode.Bidirectional,"Bidirektional") }, DisplayMemberPath="Label",SelectedValuePath="Value",SelectedValueBinding = new System.Windows.Data.Binding("Mode") });
        grid.Columns.Add(new C.DataGridComboBoxColumn { Header = "Ersetzen", ItemsSource = new[] { new Choice<ReplacementMode>(ReplacementMode.MissingOnly,"Nur ergänzen"),new Choice<ReplacementMode>(ReplacementMode.Replace,"Auch ersetzen") },DisplayMemberPath="Label",SelectedValuePath="Value", SelectedValueBinding = new System.Windows.Data.Binding("Replacement") });
        folders.Children.Add(grid);
        _save.Add(() => { grid.CommitEdit(); grid.CommitEdit(); o.FolderRules = rules.Where(x => !string.IsNullOrWhiteSpace(x.Folder)).ToList(); });
    }
    private void UpdateIdentity() => _identity.Text = $"Ordner A: {Job.Options!.SourceIdentity ?? "noch nicht verbunden"}\nOrdner B: {Job.Options.TargetIdentity ?? "noch nicht verbunden"}";
    private void SaveFields() { foreach (var save in _save) save(); }
    private static (VersionPreference,string)[] Versions() => new[] { (VersionPreference.Newer,"Neuere Version"), (VersionPreference.Older,"Ältere Version"), (VersionPreference.SideA,"Version aus A"), (VersionPreference.SideB,"Version aus B"), (VersionPreference.Both,"Beide Versionen"), (VersionPreference.ChangedSide,"Seit letztem Abgleich geänderte Seite (bisheriges Verhalten)") };
    private static void Text(C.Panel panel, string text) => panel.Children.Add(new C.TextBlock { Text = text, TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0,5,0,12) });
    private static void Label(C.Panel panel, string text) => panel.Children.Add(new C.TextBlock { Text = text, TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0,10,0,4) });
    private C.CheckBox Check(C.Panel panel, string label, bool value, Action<bool> set)
    {
        var check = new C.CheckBox { Content = label, IsChecked = value, Margin = new W.Thickness(0,8,0,6) }; panel.Children.Add(check); _save.Add(() => set(check.IsChecked == true));
        return check;
    }
    private void Number(C.Panel panel, string label, int value, Action<int> set)
    {
        Label(panel,label); var box = new C.TextBox { Text = value.ToString(), MaxWidth = 160, HorizontalAlignment = W.HorizontalAlignment.Left, MinWidth = 100 }; panel.Children.Add(box);
        _save.Add(() => { if (!int.TryParse(box.Text, out var n)) throw new InvalidOperationException("Bitte eine ganze Zahl eingeben: " + label); set(n); });
    }
    private void Select<T>(C.Panel panel, string label, T value, Action<T> set, params (T Value,string Label)[] choices) where T : struct, Enum
    {
        Label(panel,label); var box = new C.ComboBox { ItemsSource = choices.Select(x => new Choice<T>(x.Value,x.Label)).ToArray(), DisplayMemberPath = "Label", SelectedValuePath = "Value", SelectedValue = value };
        panel.Children.Add(box); _save.Add(() => set((T)box.SelectedValue));
    }
    private sealed record Choice<T>(T Value, string Label);
}
