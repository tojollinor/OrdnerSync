using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using KassenSync.App.Models;
using KassenSync.Core.Ipc;
using KassenSync.Core.Models;
using KassenSync.Core.Services;

namespace KassenSync.App;

public partial class MainWindow
{
    private SyncOverview? _overview;
    private string? _overviewStamp;
    private readonly HashSet<string> _notifiedConflicts = new();
    private bool _conflictDialogOpen;

    private async Task RefreshSyncOverviewAsync()
    {
        var overview = await _client.SendAsync<SyncOverview>(IpcMessageTypes.GetOverview);
        var stamp = JsonSerializer.Serialize(overview);
        bool changed = stamp != _overviewStamp;
        _overviewStamp = stamp; _overview = overview;
        if (changed) ApplyPlanFilter();
        var selectedBackup = (BackupsGrid.SelectedItem as BackupEntry)?.Id;
        if (changed)
        {
            BackupsGrid.ItemsSource = overview.Backups.OrderByDescending(x => x.CreatedUtc).ToArray();
            BackupsGrid.SelectedItem = overview.Backups.FirstOrDefault(x => x.Id == selectedBackup);
            SyncEventsGrid.ItemsSource = overview.Events;
        }
        int conflicts = overview.Items.Count(x => x.Action == PlanAction.Conflict);
        int errors = overview.Items.Count(x => x.Status.Contains("Fehler", StringComparison.Ordinal));
        PlanStatusText.Text = $"{overview.Items.Count} Einträge · {conflicts} offene Konflikte · {errors} Fehler. A = Quelle, B = Ziel. Mehrfachauswahl mit Strg/A oder Strg/Klick.\n" + string.Join("\n", overview.Problems);
        if (conflicts > 0 || errors > 0 || overview.Problems.Count > 0)
        {
            JobsStatusDot.Fill = System.Windows.Media.Brushes.Firebrick;
            JobSummaryText.Text += $" · {conflicts} Konflikte / {errors + overview.Problems.Count} Fehler";
        }
        if (!_conflictDialogOpen)
        {
            var pending = overview.Items.Where(x => x.Action == PlanAction.Conflict && !_notifiedConflicts.Contains(x.Token)
                && _settings?.Jobs.FirstOrDefault(j => j.Id == x.JobId)?.Enabled == true
                && _settings?.Jobs.FirstOrDefault(j => j.Id == x.JobId)?.Options?.Conflict != ConflictHandling.SilentBackup).ToArray();
            if (pending.Length > 0)
            {
                _notifiedConflicts.Add(pending[0].Token);
                _conflictDialogOpen = true;
                _ = Dispatcher.BeginInvoke(new Action(async () =>
                {
                    try
                    {
                        var dialog = new ConflictResolutionWindow(pending) { Owner = this };
                        if (dialog.ShowDialog() == true)
                        {
                            foreach (var token in dialog.Tokens) _notifiedConflicts.Add(token);
                            await SendSyncActionAsync(IpcMessageTypes.ResolveConflicts, new ResolveConflicts(dialog.Tokens, dialog.Choice));
                        }
                        else foreach (var item in pending) _notifiedConflicts.Add(item.Token);
                    }
                    finally { _conflictDialogOpen = false; }
                }));
            }
        }
    }

    private void ApplyPlanFilter()
    {
        if (_overview is null || PlanGrid is null || PlanSearch is null || PlanFilter is null) return;
        var selected = PlanGrid.SelectedItems.Cast<SyncPlanItem>().Select(x => x.Token).ToHashSet();
        var search = PlanSearch.Text.Trim();
        var rows = _overview.Items.Where(x => search.Length == 0 || x.JobName.Contains(search, StringComparison.OrdinalIgnoreCase) || x.RelativePath.Contains(search, StringComparison.OrdinalIgnoreCase))
            .Where(x => PlanFilter.SelectedIndex switch { 1 => x.Action == PlanAction.Conflict, 2 => x.Status.Contains("Freigabe", StringComparison.Ordinal), 3 => x.Status.Contains("Fehler", StringComparison.Ordinal) || x.Status.StartsWith("Angehalten", StringComparison.Ordinal), _ => true }).ToArray();
        PlanGrid.ItemsSource = rows;
        foreach (var row in rows.Where(x => selected.Contains(x.Token))) PlanGrid.SelectedItems.Add(row);
    }
    private void PlanFilter_Changed(object sender, SelectionChangedEventArgs e) => ApplyPlanFilter();
    private void PlanSearch_Changed(object sender, TextChangedEventArgs e) => ApplyPlanFilter();
    private async void ScanPreview_Click(object sender, RoutedEventArgs e) => await SendSyncActionAsync(IpcMessageTypes.ScanPreview);
    private async void VerifyHashes_Click(object sender, RoutedEventArgs e) => await SendSyncActionAsync(IpcMessageTypes.VerifyAll);
    private async void ApprovePlan_Click(object sender, RoutedEventArgs e)
    {
        var tokens = PlanGrid.SelectedItems.Cast<SyncPlanItem>().Where(x => x.Action is not PlanAction.None and not PlanAction.Conflict).Select(x => x.Token).ToArray();
        if (tokens.Length == 0) { System.Windows.MessageBox.Show(this,"Bitte ausführbare Einträge auswählen. Konflikte über A/B/beide auflösen."); return; }
        await SendSyncActionAsync(IpcMessageTypes.ApprovePlan, new PlanSelection(tokens));
    }
    private async Task ChooseAsync(ConflictChoice choice)
    {
        var tokens = PlanGrid.SelectedItems.Cast<SyncPlanItem>().Select(x => x.Token).ToArray();
        if (tokens.Length == 0) { System.Windows.MessageBox.Show(this,"Bitte zuerst Einträge auswählen."); return; }
        await SendSyncActionAsync(IpcMessageTypes.ResolveConflicts, new ResolveConflicts(tokens,choice));
    }
    private async void ChooseA_Click(object sender, RoutedEventArgs e) => await ChooseAsync(ConflictChoice.SideA);
    private async void ChooseB_Click(object sender, RoutedEventArgs e) => await ChooseAsync(ConflictChoice.SideB);
    private async void ChooseBoth_Click(object sender, RoutedEventArgs e) => await ChooseAsync(ConflictChoice.Both);
    private async void SkipPlan_Click(object sender, RoutedEventArgs e) => await ChooseAsync(ConflictChoice.Skip);
    private async Task SendSyncActionAsync(string type, object? payload = null)
    {
        try
        {
            await _client.SendAsync<object>(type, payload);
            _overviewStamp = null; await RefreshSyncOverviewAsync();
            FooterStatusText.Text = type is IpcMessageTypes.ScanPreview or IpcMessageTypes.VerifyAll ? "Prüfung gestartet; Vorschau wird automatisch aktualisiert." : "Entscheidung gespeichert; Ausführung im nächsten Abgleich.";
        }
        catch (Exception ex) { System.Windows.MessageBox.Show(this,ex.Message,"Abgleich",MessageBoxButton.OK,MessageBoxImage.Warning); }
    }
    private void EditJobRules_Click(object sender, RoutedEventArgs e)
    {
        if (JobsGrid.SelectedItem is not SyncJobRow row) return;
        var dialog = new JobRulesWindow(row.ToModel(), _client) { Owner = this };
        if (dialog.ShowDialog() == true) { row.ApplyRules(dialog.Job); FooterStatusText.Text = "Jobregeln übernommen. Mit „Jobs speichern“ dauerhaft speichern."; }
    }
    private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsGrid.SelectedItem is not BackupEntry backup) return;
        if (System.Windows.MessageBox.Show(this,$"Version von {backup.RelativePath} auf Seite {backup.Side} wiederherstellen?\n\nDie aktuelle Datei wird vorher gesichert. Danach bleibt die wiederhergestellte Datei bis zur ausdrücklichen Konfliktentscheidung geschützt.","Version wiederherstellen",MessageBoxButton.YesNo,MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await SendSyncActionAsync(IpcMessageTypes.RestoreBackup,new RestoreBackup(backup.Id));
        await SendSyncActionAsync(IpcMessageTypes.ScanPreview);
    }
    private void OpenBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        var path = BackupsGrid.SelectedItem is BackupEntry selected
            ? Path.GetDirectoryName(selected.StoragePath)!
            : Path.Combine(AppPaths.DataDirectory,"Backups");
        if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private async void PreviewBackup_Click(object sender, RoutedEventArgs e)
    {
        if (BackupsGrid.SelectedItem is not BackupEntry backup) return;
        try
        {
            if (backup.Snapshot.LinkTarget is not null)
            { System.Windows.MessageBox.Show(this,"Gesicherte Dateiverknüpfung auf: " + backup.Snapshot.LinkTarget,"Version ansehen"); return; }
            string[] extensions = { ".txt", ".md", ".log", ".csv", ".xml", ".json", ".pdf", ".docx", ".xlsx", ".pptx", ".png", ".jpg", ".jpeg", ".bmp", ".gif" };
            if (!extensions.Contains(Path.GetExtension(backup.RelativePath), StringComparer.OrdinalIgnoreCase))
            { System.Windows.MessageBox.Show(this,"Für dieses Format gibt es keine direkte Vorschau. Über „Sicherungsordner öffnen“ kann die Datei manuell geöffnet werden.","Version ansehen"); return; }
            var folder=Path.Combine(Path.GetTempPath(),"OrdnerSyncPreview",Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
            var preview=Path.Combine(folder,Path.GetFileName(backup.RelativePath)); File.Copy(backup.StoragePath,preview,false);
            if (await new FileHashService().ComputeSha256Async(preview) != backup.Snapshot.Hash)
            { File.Delete(preview); throw new InvalidDataException("Die Sicherung ist beschädigt und wird nicht geöffnet."); }
            Process.Start(new ProcessStartInfo(preview) { UseShellExecute=true });
        }
        catch (Exception ex) { System.Windows.MessageBox.Show(this,ex.Message,"Version ansehen",MessageBoxButton.OK,MessageBoxImage.Warning); }
    }
}
