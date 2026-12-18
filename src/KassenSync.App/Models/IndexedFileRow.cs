using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using KassenSync.Core.Models;

namespace KassenSync.App.Models;

public sealed class IndexedFileRow : INotifyPropertyChanged
{
    private bool _isSelected;

    public required IndexedFile Source { get; init; }
    public string JobName { get; init; } = string.Empty;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public long Id => Source.Id;
    public string FileName => Source.FileName;
    public string RelativePath => Source.RelativePath;
    public string Size => FormatBytes(Source.SizeBytes);
    public string DetectedAt => Source.DetectedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
    public string LastCopiedAt => Source.LastCopiedAtUtc?.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss") ?? "-";
    public int CopyCount => Source.CopyCount;

    public string Status => Source.Status switch
    {
        FileTransferStatus.Indexed => "Bereit",
        FileTransferStatus.WaitingForTarget => "Wartet",
        FileTransferStatus.Copying => "Wird kopiert",
        FileTransferStatus.Copied => "Fertig",
        FileTransferStatus.Failed => "Fehler",
        FileTransferStatus.SourceMissing => "Quelle fehlt",
        FileTransferStatus.Conflict => "Konflikt",
        FileTransferStatus.Retired => "Vorversion (Historie)",
        _ => Source.Status.ToString()
    };

    public System.Windows.Media.Brush StatusBrush => Source.Status switch
    {
        FileTransferStatus.Copied => System.Windows.Media.Brushes.ForestGreen,
        FileTransferStatus.Indexed => System.Windows.Media.Brushes.Goldenrod,
        FileTransferStatus.WaitingForTarget => System.Windows.Media.Brushes.Goldenrod,
        FileTransferStatus.Copying => System.Windows.Media.Brushes.DodgerBlue,
        FileTransferStatus.Failed => System.Windows.Media.Brushes.Firebrick,
        FileTransferStatus.SourceMissing => System.Windows.Media.Brushes.Firebrick,
        FileTransferStatus.Conflict => System.Windows.Media.Brushes.Firebrick,
        _ => System.Windows.Media.Brushes.Gray
    };

    public string Error => Source.LastError ?? string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var index = 0;
        while (value >= 1024 && index < units.Length - 1)
        {
            value /= 1024;
            index++;
        }

        return index == 0 ? $"{bytes} B" : $"{value:0.##} {units[index]}";
    }
}
