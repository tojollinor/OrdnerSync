using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KassenSync.App;
using KassenSync.App.Services;
using KassenSync.Core.Models;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        // Render disconnected controls: no Loaded event, service connection, registry write or synchronization.
        var app = new System.Windows.Application();
        app.Resources["AppBackgroundBrush"] = new SolidColorBrush(Color.FromRgb(164,216,255));
        var directory = Path.Combine(Directory.GetCurrentDirectory(),".tools","ui-smoke"); Directory.CreateDirectory(directory);
        var main = new MainWindow();
        var tab = (TabControl)main.FindName("MainTabs");
        tab.SelectedItem = main.FindName("SyncPlanTab");
        var plan = new SyncPlanItem { JobName="Dokumente",RelativePath="Angebote/Beispiel.docx",Action=PlanAction.Conflict,
            A=new(16384,DateTime.UtcNow.Ticks,new string('A',64)),B=new(17408,DateTime.UtcNow.AddMinutes(-20).Ticks,new string('B',64)),Status="Konflikt",Reason="Beide Seiten geändert; Auswahl erforderlich." };
        ((DataGrid)main.FindName("PlanGrid")).ItemsSource=new[]{plan};
        Render((FrameworkElement)main.Content,1280,760,Path.Combine(directory,"plan.png"));
        var job = new SyncJob { Name="Dokumente",SourceFolder=@"C:\Daten\Dokumente",TargetFolder=@"E:\Dokumente",Options=new() };
        var rules = new JobRulesWindow(job,new IpcClient());
        Render((FrameworkElement)rules.Content,790,710,Path.Combine(directory,"rules.png"));
        var conflict=new ConflictResolutionWindow(new[]{plan});
        Render((FrameworkElement)conflict.Content,770,360,Path.Combine(directory,"conflict.png"));
        Console.WriteLine("PASS: main window, rules and conflict dialog load and render without connecting to a service.");
        return 0;
    }
    private static void Render(FrameworkElement view,int width,int height,string path)
    {
        if (view is Panel panel) panel.Background = new SolidColorBrush(Color.FromRgb(164,216,255));
        view.Measure(new Size(width,height)); view.Arrange(new Rect(0,0,width,height)); view.UpdateLayout();
        var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32); bitmap.Render(view);
        var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=File.Create(path); encoder.Save(output);
    }
}
