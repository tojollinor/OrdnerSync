# Releases

## 0.4.2

- [Laufender bidirektionaler Abgleich und drei lokale .bak-Versionen je Datei und Seite](docs/UPDATE-0.4.2.md)

## 0.4.1

- Laufwerkswurzeln und direkte Freigaben als Quelle und Ziel
- Netzlaufwerke beim Speichern in UNC-Pfade auflösen
- Windows-Sitzung oder verschlüsselte Zugangsdaten pro Job, Verbindungstest und automatische Wiederverbindung
- [Einrichtung und ZIP-Update](docs/UPDATE-0.4.1.md)

## 0.4.0

- fehlende Dateien ergänzen oder vorhandene ersetzen; neuere, ältere, A-, B- oder beide Versionen behalten
- persistenter Hash-Zwischenspeicher und optional periodische/manuelle vollständige Inhaltsprüfung
- gemeinsame Abgleichstände aus 0.3.x übernehmen; bisheriges Verhalten bestehender Jobs erhalten
- Konfliktdialog mit Sammelentscheidung, stille Konfliktsicherung oder automatische Auswahl der neueren Version; bei Zeitgleichheit beide Versionen behalten
- Vorschau mit Filtern, Mehrfachauswahl, versiongebundenen Freigaben und nachvollziehbaren Begründungen
- geprüfte Backups mit Aufbewahrung je Datei/Seite; geschützte Wiederherstellung
- getrennte Behandlung identischer Inhalte und unterschiedlicher Zeitstempel
- Schutz vor Massenänderungen, falschen USB-/Ordnerzielen, überlappenden Jobs und unvollständigen Verzeichnisprüfungen
- Umbenennungen und Verschiebungen über Inhaltshash erkennen
- Unterordnerregeln, Ausschlussmuster, Dateilink-Regeln, Zeitfenster und Geschwindigkeitsgrenze
- optionale Löschweitergabe mit Sicherung/Freigabe und Vorrang für gleichzeitige Bearbeitungen
- persistentes Wiederanlaufjournal, serialisierte Schreibzugriffe, Quell-/Zielprüfungen während des Kopierens, Speicherplatzprüfung und begrenzte Wiederholungen
- automatisierte Funktionstests und Oberflächenprüfung in Build und Release integriert

## 0.3.9

- beschädigte Branding-Assets aus 0.3.8 ersetzt
- vollständiges vom Nutzer geliefertes Logo unverändert als echtes PNG-Asset auf der Über-Seite eingebunden
- bestätigtes Windows-ICO unverändert als Binärdatei eingebunden; keine Build-Generierung oder automatische Überschreibung mehr
- separates sauberes PNG für das kleine Logo in der Hauptansicht verwendet
- CI prüft PNG-/ICO-Signaturen und Mindestgrößen vor dem Build
- bidirektionaler Modus bleibt als Beta gekennzeichnet


## 0.3.8

- Über-Seite verwendet das gelieferte vollständige OrdnerSync-Rasterlogo inklusive Schriftzug direkt als Asset
- keine Vektor-Nachzeichnung und keine ICO-zu-PNG-Konvertierung mehr für die große Logo-Darstellung
- Windows-Icon wird aus dem bestätigten Logo-Motiv mit transparentem Außenbereich und vollständig deckendem eigentlichen Symbol erzeugt
- Desktop-, Fenster-, Taskleisten-, Tray- und Installer-Icon verwenden dasselbe deckende Symbol
- bidirektionaler Sync ist in Oberfläche und Jobliste als Beta gekennzeichnet


## 0.3.7

- GUI-Logo vollständig als native WPF-Vektorgrafik neu aufgebaut
- unscharfes Hochskalieren kleiner ICO-Frames in der Oberfläche entfernt
- fehlerhafte ICO-zu-PNG-Konvertierung und die dadurch entstehenden Farbpixel entfernt
- Hauptansicht und Über-Seite verwenden dieselbe skalierbare Vektorgrafik
- Windows-ICO bleibt ausschließlich für Titelleiste, Desktop, Taskleiste, Tray und Installer zuständig


## 0.3.6

- ursprüngliches OrdnerSync-Logo wieder als verbindliche Mastergrafik verwendet
- CI überschreibt das vorhandene OrdnerSync.ico nicht mehr mit einer vereinfachten Nachzeichnung
- Hauptfenster und Fenstersymbol verwenden wieder direkt das originale ICO
- Über-Seite verwendet eine aus dem originalen ICO abgeleitete hochauflösende PNG-Darstellung
- Desktop-, Taskleisten-, Tray-, Fenster- und Installer-Symbole basieren wieder auf demselben ursprünglichen Logo


## 0.3.5

- Windows-Icon mit zusätzlicher Sicherheitszone erzeugt, damit das Motiv in kleinen Iconstufen vollständig sichtbar bleibt
- halbtransparente Pixel innerhalb der Logoform weiterhin vollständig deckend erzeugt
- Hauptfenster verwendet konsistent das in der Anwendung eingebettete Windows-Icon statt eines separaten WPF-ICO-Ladevorgangs
- Desktop-, Taskleisten-, Fenster- und Installer-Symbol stammen weiterhin aus derselben reproduzierbaren ICO-Pipeline


## 0.3.4

- Beim Löschen eines Sync-Jobs werden dessen OrdnerSync-Indexeinträge vollständig entfernt
- Warteschlangen-, USB-Warte- und bidirektionale Sync-Baseline-Daten des Jobs werden bereinigt
- Verwaiste jobbezogene Index- und Laufzeitdaten werden beim Dienststart automatisch entfernt
- Jobliste, Dateiliste, Filter und Indexzähler aktualisieren sich unmittelbar nach der Löschung
- Bestätigungsdialog stellt klar, dass Dateien in Quell- und Zielordnern nicht gelöscht werden
- Ein später neu angelegter Job mit denselben Pfaden kann Dateien wieder neu indexieren und verarbeiten


## 0.3.3

- Windows-ICO wird reproduzierbar aus dem OrdnerSync-Logo erzeugt
- Desktop, Taskleiste, Fenster und Installer verwenden dieselbe Logoform
- halbtransparente Flächen im eigentlichen Logo entfernt
- Meldungsfenster rahmenlos dargestellt
- Info-, Erfolgs-, USB- und Fehlermeldungen in ihren Fenstern zentriert
- Update-Erfolgsmeldung ebenfalls rahmenlos und zentriert
- neue Standard-Hintergrundfarbe #A4D8FF
- bisheriger 0.3.2-Standard #EAF6FF wird beim Upgrade auf #A4D8FF migriert


## 0.3.2

- sichtbares Logo in Hauptfenster und Über-Seite vollständig als Vektorgrafik umgesetzt
- defekte ICO-Darstellung beeinflusst die GUI nicht mehr
- Dienst-Autostart in den Einstellungen aktivierbar/deaktivierbar
- deaktivierter Dienst-Autostart bedeutet manueller Start, nicht deaktivierter Dienst
- frei wählbare Hintergrundfarbe für OrdnerSync-Fenster und Meldungen
- Farbauswahl per Dialog, HEX-Feld und Standard-Schaltfläche
- neues Standard-Theme in hellem Blau (#EAF6FF)


## 0.3.1

- Darstellungsfehler bei der Anzeigedauer behoben
- Jobfilter sauber ausgerichtet und mit stabiler Höhe dargestellt
- Autostart-Beschriftung eindeutig als GUI-/Fenster-Autostart formuliert
- Hinweis ergänzt, dass der Windows-Dienst unabhängig automatisch startet
- Updateprüfung sprachlich als Start der Oberfläche präzisiert
- Logo-Rendering wählt passende ICO-Ebenen statt der fehlerhaften größten Ebene


## 0.3.0

- mehrere unabhängige Sync-Jobs
- Jobs aktiv/inaktiv
- normale Ordner oder USB-Sticks als Ziel
- Einweg- und bidirektionale Synchronisation
- SHA-256-basierter gemeinsamer Sync-Stand und Konflikterkennung
- keine automatische Löschweitergabe
- persistente USB-Wartezustände mit „Später“ sowie „Ja/Nein“ beim Wiederverbinden
- persistente Fehlermeldungen mit großem OK
- Erfolgsmeldungen: Aus, zeitgesteuert oder persistent mit Bestätigung
- frei einstellbare Dauer zeitgesteuerter Erfolgsmeldungen von 1 bis 60 Sekunden
- Jobfilter in der Dateiübersicht
- zentrale Kopf-Checkbox für alle sichtbaren Einträge
- markierte Indexeinträge löschbar, ohne Quelldateien anzutasten
- farbige Statuspunkte für Dateien, Jobs und Dienst
- Infotray mit Weiterlauf der GUI
- verbessertes Logo-Rendering in Hauptfenster und Über-Seite
- zusätzliche SHA-256-Verifikation der Zielkopie vor dem finalen Ersetzen
- Migration des bisherigen Einzeljobs und Dateiindexes auf die Mehrjob-Struktur

## 0.2.0

- Umbenennung von KassenSync in OrdnerSync
- Übernahme des bisherigen Dateiindexes und der Einstellungen
- OrdnerSync-Logo als App-, Fenster- und Installer-Branding
- stabile Checkbox-Auswahl für einzelne Dateien
- Über-Seite
- Dienststatus sowie Start/Stop/Neustart in den Einstellungen
- Auto-Update auf `tojollinor/OrdnerSync`

