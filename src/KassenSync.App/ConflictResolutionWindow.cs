using KassenSync.Core.Models;
using W = System.Windows;
using C = System.Windows.Controls;

namespace KassenSync.App;

public sealed class ConflictResolutionWindow : W.Window
{
    public ConflictChoice Choice { get; private set; }
    public IReadOnlyList<string> Tokens { get; private set; } = Array.Empty<string>();
    public ConflictResolutionWindow(IReadOnlyList<SyncPlanItem> conflicts)
    {
        Title = "OrdnerSync – Dateikonflikt"; Width = 800; Height = 420; MinWidth = 650; MinHeight = 350;
        WindowStartupLocation = W.WindowStartupLocation.CenterOwner;
        SetResourceReference(C.Control.BackgroundProperty, "AppBackgroundBrush");
        var panel = new C.StackPanel { Margin = new W.Thickness(22) }; Content = panel;
        var first = conflicts[0];
        panel.Children.Add(new C.TextBlock { Text = first.JobName + " · " + first.RelativePath, FontSize = 19, TextWrapping = W.TextWrapping.Wrap });
        panel.Children.Add(new C.TextBlock { Text = first.Reason + "\n\nA (Quelle): " + first.SideA + "\nB (Ziel): " + first.SideB, TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0,14,0,16) });
        var all = new C.CheckBox { Content = $"Diese Entscheidung für alle {conflicts.Count} aktuell offenen Konflikte übernehmen", Margin = new W.Thickness(0,0,0,16) }; panel.Children.Add(all);
        var buttons = new C.WrapPanel(); panel.Children.Add(buttons);
        foreach (var (choice,label) in new[] { (ConflictChoice.SideA,"A behalten"), (ConflictChoice.SideB,"B behalten"), (ConflictChoice.Both,"Beide behalten"), (ConflictChoice.Skip,"Überspringen") })
        {
            var button = new C.Button { Content = label, Padding = new W.Thickness(14,8,14,8), Margin = new W.Thickness(0,0,8,8) };
            button.Click += (_,_) => { Choice = choice; Tokens = (all.IsChecked == true ? conflicts : conflicts.Take(1)).Select(x => x.Token).ToArray(); DialogResult = true; }; buttons.Children.Add(button);
        }
        var later = new C.Button { Content = "Später in der Konfliktübersicht entscheiden", Padding = new W.Thickness(14,8,14,8), IsCancel = true, HorizontalAlignment = W.HorizontalAlignment.Left, Margin = new W.Thickness(0,8,0,0) }; panel.Children.Add(later);
    }
}
