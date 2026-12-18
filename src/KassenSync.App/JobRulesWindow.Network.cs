using KassenSync.Core.Ipc;
using KassenSync.Core.Services;
using C = System.Windows.Controls;
using W = System.Windows;

namespace KassenSync.App;

public sealed partial class JobRulesWindow
{
    private void NetworkPage(C.StackPanel panel)
    {
        var shares = NetworkAccess.Shares(Job);
        if (shares.Length == 0)
        {
            Text(panel, @"Für Netzlaufwerke zuerst das Laufwerk verbinden oder einen Pfad wie \\Server\Freigabe als Quelle oder Ziel eintragen.");
            return;
        }

        var options = Job.Options!;
        Text(panel, "Netzwerkzugriff für diesen Job\n" + string.Join("\n", shares));
        var windows = new C.RadioButton { Content = "Windows-Anmeldung und gespeicherte Netzwerkzugänge verwenden",
            IsChecked = options.NetworkSecret is null };
        panel.Children.Add(windows);
        Text(panel, "Der Benutzer, der den Job speichert, muss angemeldet sein. Bei Verbindungsabbrüchen versucht der Dienst es beim nächsten Abgleich erneut.");
        var alternate = new C.RadioButton { Content = "Eigene Zugangsdaten für diesen Job (auch ohne Anmeldung)",
            IsChecked = options.NetworkSecret is not null };
        panel.Children.Add(alternate);
        var fields = new C.StackPanel();
        panel.Children.Add(fields);
        Text(fields, @"Benutzername, z. B. SERVER\Benutzer oder benutzer@domain");
        var account = new C.TextBox { Text = options.NetworkAccount ?? "", Padding = new W.Thickness(5) };
        fields.Children.Add(account);
        Text(fields, options.NetworkSecret is null ? "Kennwort" : "Kennwort – leer lassen zum Beibehalten");
        var password = new C.PasswordBox { Padding = new W.Thickness(5) };
        fields.Children.Add(password);
        fields.IsEnabled = alternate.IsChecked == true;
        alternate.Checked += (_, _) => fields.IsEnabled = true;
        windows.Checked += (_, _) => fields.IsEnabled = false;
        var test = new C.Button { Content = "Verbindung testen", HorizontalAlignment = W.HorizontalAlignment.Left,
            Margin = new W.Thickness(0,16,0,8), Padding = new W.Thickness(12,6,12,6) };
        panel.Children.Add(test);
        var status = new C.TextBlock { TextWrapping = W.TextWrapping.Wrap };
        panel.Children.Add(status);

        _prepareNetwork = async () =>
        {
            if (windows.IsChecked == true)
            {
                options.NetworkSecret = options.NetworkAccount = null;
                return;
            }
            var user = account.Text.Trim();
            if (user.Length == 0) throw new InvalidOperationException("Netzwerkbenutzer eingeben.");
            using var entered = password.SecurePassword;
            if (entered.Length == 0)
            {
                if (options.NetworkSecret is null || options.NetworkAccount != user)
                    throw new InvalidOperationException("Netzwerkkennwort eingeben.");
                return;
            }
            var key = await _client.SendAsync<string>(IpcMessageTypes.NetworkKey);
            options.NetworkSecret = NetworkAccess.Encrypt(Job, user, password.Password, key);
            options.NetworkAccount = user;
            password.Clear();
        };
        test.Click += async (_, _) =>
        {
            test.IsEnabled = false;
            status.Text = "Dienst prüft den Lesezugriff …";
            try
            {
                await _prepareNetwork();
                status.Text = await _client.SendAsync<string>(IpcMessageTypes.TestNetwork, Job);
            }
            catch (Exception ex) { status.Text = "Verbindung fehlgeschlagen. " + ex.Message; }
            finally { test.IsEnabled = true; }
        };
    }

    private Func<Task> _prepareNetwork = () => Task.CompletedTask;
}
