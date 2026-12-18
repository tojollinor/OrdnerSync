# OrdnerSync

OrdnerSync ist eine Windows-Anwendung aus **WPF-GUI + Windows-Dienst** für zuverlässige Dateiübertragung und Synchronisation zwischen Ordnern und USB-Zielen.

## Funktionen

- mehrere unabhängige Sync-Jobs
- Jobs aktiv/inaktiv schaltbar
- Einweg-Synchronisation `A → B`
- bidirektionale Synchronisation `A ↔ B`
- einstellbare Ersetzungs-, Versions- und Konfliktregeln pro Job
- normale Ordner und USB-Sticks als Ziel
- persistenter Wartezustand bei fehlendem USB-Laufwerk
- Nachfrage beim späteren Wiederverbinden eines wartenden USB-Ziels
- Löschweitergabe separat und standardmäßig aus; jede Löschung mit Backup und Freigabe
- periodischer Abgleich mit persistentem Plan und Wiederanlauf nach Abbruch
- Hash-Prüfung mit Prüfung auf Änderungen während des Lesens/Kopierens
- persistenter SHA-256-Zwischenspeicher nach vollständigem Pfad, Größe und Änderungsdatum
- SHA-256-Prüfung der temporär kopierten Datei vor dem finalen Ersetzen
- Erhalt der relativen Ordnerstruktur
- SQLite-Index unter `%ProgramData%\OrdnerSync`
- Migration bestehender 0.2.x-Einstellungen und Datei-Historie
- Checkbox-Auswahl mit zentraler Kopf-Checkbox
- markierte Indexeinträge können entfernt werden, ohne Quelldateien zu löschen
- erneute Prüfung ohne Umgehung der Ersetzungs- und Konfliktregeln
- Dateiübersicht nach Job filterbar
- farbige Statuspunkte für Jobs, Dateien und Dienst
- Windows-Dienststatus sowie Start/Stop/Neustart in den Einstellungen
- Infotray-Symbol, Fenster läuft beim Schließen/Minimieren im Tray weiter
- konfigurierbarer GUI-Autostart
- Kopierfortschritt als Topmost-Fenster
- Fehler immer persistent mit Bestätigung
- Erfolgsmeldungen: Aus, zeitgesteuert oder persistent mit Bestätigung
- einstellbare Dauer zeitgesteuerter Erfolgsmeldungen
- hochauflösende Logo-Darstellung aus der größten verfügbaren Icon-Ebene
- automatische oder manuelle Updateprüfung über GitHub Releases
- self-contained Windows-x64-Installer

## Sicherheit der Synchronisation

Bei bidirektionalen Jobs speichert OrdnerSync pro relativem Pfad den letzten geprüften Stand beider Seiten. Bei beidseitigen Änderungen behalten neue Jobs standardmäßig beide Versionen. Alternativ lässt sich die neueste Version, A, B, eine manuelle Entscheidung oder eine stille Sicherung ohne Abgleich wählen. Bei der Regel „Neueste Version“ bleiben innerhalb der Zeitstempeltoleranz beide Versionen erhalten. Bei gleichzeitiger Löschung und Bearbeitung stellt OrdnerSync die bearbeitete Datei auf beiden Seiten wieder her. Für den ersten Abgleich gilt eine eigene Regel.

Neue Jobs verlangen eine Vorschaufreigabe und erstellen vor Ersetzungen Backups. Löschweitergabe ist aus. Wird sie eingeschaltet, benötigen Löschungen trotzdem ein Backup und eine ausdrückliche Freigabe. Fehlende Laufwerke und unlesbare Ordner werden nicht als Löschungen behandelt. Vorhandene Jobs behalten ihre bisherigen Kopierregeln und den gespeicherten gemeinsamen Stand; neue Sicherheitsoptionen lassen sich gezielt aktivieren.

## Update 0.4.0 bedienen

Unter **Jobs → Kopierregeln, Konflikte und Sicherheit** werden Ersetzen, Versionswahl, Verhalten beim ersten Abgleich, Zeitstempel, Backups, Hash-Prüfung, Unterordnerregeln, Ausschlüsse, Zeitfenster und Geschwindigkeit eingestellt. Änderungen anschließend mit **Jobs speichern** sichern.

Unter **Abgleich und Konflikte** stehen Vorschau, Mehrfachauswahl, Freigaben, Konfliktentscheidungen, Sicherungen und Protokoll bereit. A bezeichnet die Quelle, B das Ziel. Bei Einweg-Jobs wird B niemals automatisch nach A zurückgeschrieben. Bei „Beide Versionen behalten“ behält A den ursprünglichen Namen. Die B-Version liegt je nach Jobregel als `Datei.conflict-B-ID.txt`, unter `Konflikte/B-ID/Datei.txt` oder als `Datei.txt.B-ID.conflict` vor. Bei bidirektionalen Jobs erhalten beide Seiten die zusätzliche Datei.

Neue USB-Jobs müssen über **Diese Ordner / diesen Datenträger verbinden** mit einer Ordneridentität verbunden werden. Der Laufwerksbuchstabe allein genügt dann nicht. Bei migrierten USB-Jobs wird die Identitätsprüfung nicht stillschweigend eingeschaltet.

Details zu Sicherungen, Wiederherstellung, Grenzen und Tests: [Updatehinweise](docs/UPDATE-0.4.0.md).

## Entwickeln und prüfen

Voraussetzung ist das .NET-8-SDK auf Windows:

```powershell
dotnet build OrdnerSync.sln -c Release
dotnet run --project tests/OrdnerSync.Tests -c Release --no-build
dotnet run --project tests/OrdnerSync.UiSmoke -c Release --no-build
```

Die Funktionstests arbeiten ausschließlich in `.tools/test-data`. Der Oberflächentest rendert die Fenster ohne Dienstverbindung oder Synchronisierung. CI und Release-Workflow führen beide Prüfungen aus.

## Upgrade

Bestehende Einstellungen aus OrdnerSync 0.2.x werden automatisch als **Job 1** übernommen. Da 0.2.x auf die Ausgabe an einen Wechseldatenträger ausgelegt war, wird dieser migrierte Job als USB-Ziel behandelt.

Die bestehenden internen .NET-Namespaces heißen aus Kompatibilitätsgründen vorerst weiterhin `KassenSync.*`. Sichtbare Produktnamen, Assemblies, Dienst, Datenpfade und Installer heißen **OrdnerSync**.
