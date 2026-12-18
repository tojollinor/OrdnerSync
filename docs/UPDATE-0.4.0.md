# OrdnerSync 0.4.0

## Regeln und Konflikte

Neue Jobs starten mit Vorschaufreigabe, Backup vor Ersetzungen, Nachfrage beim ersten Konflikt und ohne Löschweitergabe. Die Versionsregel gilt für unterschiedliche Inhalte. „Seit letztem Abgleich geänderte Seite“ erhält das frühere bidirektionale Verhalten und ist für migrierte bidirektionale Jobs voreingestellt.

Beim ersten Abgleich gibt es ohne importierten Vorzustand keine sichere Aussage, welche Seite geändert wurde. Eine eigene Startregel entscheidet deshalb unabhängig von späteren Konflikten. Gleiche Inhalte werden nicht erneut kopiert. Das Datum kann unverändert bleiben oder nach A, B, jünger oder älter angeglichen werden; Einweg-Jobs ändern dabei die Quelle nicht.

„Stiller Konflikt“ bedeutet: vorhandene Versionen sichern, Konflikt sichtbar halten, keinen Dialog öffnen und keine Seite überschreiben. „Neuere behalten“ entscheidet anhand des Änderungsdatums; innerhalb der Zeittoleranz bleiben beide Versionen erhalten. Backups lassen sich zusätzlich aktivieren. Wiederhergestellte Dateien bleiben unabhängig von diesen Regeln geschützt, bis ausdrücklich eine Entscheidung getroffen wird.

Im Dialog kann eine Entscheidung für alle aktuell angezeigten offenen Konflikte übernommen werden. In der Übersicht lassen sich mit Strg/A oder Strg/Klick mehrere Einträge auswählen. Vorschau und Entscheidungen sind an Jobkonfiguration und beide Dateiversionen gebunden. Nach einer Änderung wird eine alte Freigabe verworfen. Unaufgelöste Konflikte sind kein erfolgreicher Abgleich. Ohne laufende Oberfläche bleiben Rückfragen gespeichert.

## Zusätzliche Einstellungen

- **Unterordner:** Die längste passende relative Ordnerregel bestimmt Richtung und Ersetzungsverhalten. Einweg bedeutet A → B. Ein Archiv lässt sich dadurch nur ergänzen, während Dokumente bidirektional abgeglichen werden.
- **Ausschlüsse:** Semikolongetrennte Muster mit `*` und `?`, z. B. `~$*;*.tmp;*.lock;Archiv/*`. Ein Muster ohne Schrägstrich betrifft Dateinamen. OrdnerSync-interne Dateien werden immer ausgeschlossen.
- **Löschungen:** Aus als Standard. Fehlende bekannte Dateien werden je nach zusätzlicher Regel wieder ergänzt oder unverändert als fehlend belassen. Bei eingeschalteter Löschweitergabe sind Backup und Vorschaufreigabe immer erforderlich. Löschung gegen Inhaltsänderung ist ein Konflikt.
- **Massenänderungen:** Ab der eingestellten Anzahl oder ab dem Prozentanteil (mindestens zehn Änderungen) wird eine Freigabe verlangt. Die Grenze gilt auch für neue große Anfangsbestände.
- **Ordneridentität:** Eine `.ordnersync-root-id` in beiden Ordnern bindet den Job an diese Ordner. Neue USB-Jobs verlangen dies. Die Prüfung erkennt einen anderen Datenträger mit demselben Buchstaben. Ein kopierter Identitätsmarker ist keine hardwaregestützte Authentifizierung.
- **Umbenennungen:** Nur eindeutige Hash-Zuordnungen werden als Verschieben ausgeführt. Mehrdeutige gleiche Inhalte bleiben normale Dateien und werden nicht geraten.
- **Zeitfenster:** Lokale Rechnerzeit, Start inklusive, Ende exklusive. 22 bis 6 ist über Nacht; 0 bis 24 sowie gleiche Stunden bedeuten ganztägig. Entscheidungen und Vorschau sind auch außerhalb des Fensters möglich.
- **Geschwindigkeit:** KiB/s, 0 bedeutet unbegrenzt. Die Grenze betrifft Nutzdatenübertragungen; Hash-Prüfung und Sicherungen lesen mit Datenträgergeschwindigkeit.
- **Verknüpfungen:** Überspringen, relative Dateilinks innerhalb der Wurzel als Links kopieren oder deren Inhalt lesen. Ordnerlinks werden grundsätzlich übersprungen, um Schleifen, doppelte Pfade und unklare Löschungen zu vermeiden. Im Modus „Inhalt lesen“ werden bestehende Zielverknüpfungen nicht ersetzt. Windows benötigt zum Anlegen symbolischer Links passende Rechte bzw. den Entwicklermodus. Absolute/externe Links und Schreibpfade durch Ordnerlinks werden abgewiesen.

## Daten, Sicherungen und Wiederherstellung

Die Einstellungen und bisherige SQLite-Historie bleiben unter `%ProgramData%\OrdnerSync`. Neu hinzu kommen:

- `sync-journal.json`: gemeinsame Dateistände, Pläne, Freigaben, Konflikte, Wiederherstellungssperren und abgeschlossene Vorgänge;
- `hash-cache.json`: entbehrlicher Inhaltscache, der bei Beschädigung neu aufgebaut wird;
- `Backups\<Job-ID>`: versionierte, per Hash geprüfte Sicherungen mit Zuordnung im Journal;
- `sync-engine.lock`: verhindert einen zweiten Schreiber auf denselben Zustand.

Der gemeinsame Zustand wird erst nach überprüfter Übereinstimmung gespeichert. Zustandsdateien werden über eine vollständig geschriebene und auf den Datenträger geflushte temporäre Datei ersetzt. Ein beschädigtes Abgleichjournal hält die Automatik an; Konflikte werden dadurch nicht still gelöscht. Gemeinsame SHA-256-Stände werden beim ersten Dienststart aus der bisherigen Datenbank übernommen. Alte Warteschlangeneinträge bleiben als Historie gekennzeichnet; neue Aktionen stehen in der Vorschau.

Backups liegen außerhalb der Sync-Ordner und werden nicht selbst synchronisiert. Eine verpflichtende Sicherung muss gelingen, bevor die Datei ersetzt wird. Die Aufbewahrung gilt pro relativem Pfad und Seite; die letzten N Versionen bleiben erhalten. Offene stille Konflikte behalten mindestens ihre aktuelle Sicherung. Der Sicherungsordner lässt sich aus der Oberfläche öffnen. Zur direkten Wiederherstellung bleibt die Zuordnung im Journal erforderlich; daher Datenverzeichnis und Backups zusammen sichern.

Die Wiederherstellung sichert zunächst die aktuelle Version, prüft die ausgewählte Sicherung und sperrt den Pfad für automatische Entscheidungen. Hat sich der Jobordner seit der Sicherung geändert oder wurde der Job entfernt, erfolgt keine automatische Wiederherstellung an einen anderen Ort. Sicherungen eines entfernten Jobs werden bewusst aufbewahrt.

## Schutz und praktische Grenzen

Der Dienst prüft beide Wurzeln vollständig vor Schreibaktionen. Nicht erreichbare Ordner und Lesefehler führen zum Anhalten, nicht zu Löschaufträgen. Jobüberlappungen werden beim Speichern und vor dem Abgleich zurückgewiesen. Alle Engine-Schreibaktionen und Konfliktentscheidungen werden serialisiert. Vor dem Einsetzen einer Datei werden Quellinhalt und aktuelles Ziel erneut geprüft. Ein gleichzeitiger Austausch des Ziels erhält die verdrängte Version als interne `.recovery`-Datei und wird gemeldet.

Auf NTFS/ReFS werden normale Ersetzungen mit `File.Replace` ausgeführt. Für Linkaustausch und andere lokale Dateisysteme wird der kurze Umbenennungsschritt vorher im Journal festgehalten. Nach einem Abbruch wird zuerst dieser Zwischenzustand wiederhergestellt; erst danach wird neu geplant. Unbekannte zusätzliche Versionen bleiben erhalten und halten die Automatik an. Teilkopien aus protokollierten Vorgängen werden bei sicher erreichbaren, richtigen Wurzeln vor dem Wiederanlauf entfernt.

Größe und Datum erlauben die schnelle Wiederverwendung eines Hashes. Absichtliche Inhaltsänderungen mit unveränderter Größe **und** unverändertem Datum werden erst bei einer vollständigen Inhaltsprüfung erkannt. Neue Jobs prüfen standardmäßig mindestens alle sieben Tage vollständig; dies ist abschaltbar und jederzeit manuell auslösbar. Unmittelbar vor einer tatsächlichen Übertragung wird immer erneut gehasht.

Geöffnete/gesperrte oder sich verändernde Dateien werden nicht als stabile Quelle akzeptiert. Schreibfehler werden mit Warteabstand bis zur eingestellten Grenze wiederholt; anschließend bleibt ein sichtbarer Fehler, bis erneut geprüft/freigegeben wird. Es werden keine Schattenkopien offener Datenbanken erzeugt. Speicherplatz wird vor jeder Sicherung und Teilkopie geprüft; entfernte Netzdateisysteme können freie Kapazität oder atomare Ersetzungen abweichend unterstützen und müssen mit dem jeweiligen Ziel geprüft werden. Die Oberfläche bleibt über gespeicherte Status-Schnappschüsse während langer Kopien lesbar.

Das Protokoll hält die letzten 10.000 Ereignisse vor, die Oberfläche zeigt die letzten 1.000. Einweg-Jobs schreiben niemals automatisch nach A zurück; bei „beide behalten“ wird nur im Ziel eine zusätzliche B-Version angelegt.

## Prüfung

Automatisierte Tests prüfen Ersetzungs-/Versionsregeln, ersten Abgleich, Zeitgleichheit, Metadaten, Unterordnerregeln, persistente Freigaben, Konfliktauflösung, beide Versionen, stille Sicherungen, veraltete Entscheidungen, Umbenennen, Massenänderungen, Löschfreigaben, entfernte Ziele, Backup-Aufbewahrung, Wiederherstellungsschutz, falsche Ordneridentität, Cache-/Journalschäden, Vollprüfung, Dateisperren, Jobüberlappungen, Migration, Sicherungsfehler, Abbruch während einer Kopie, gleichzeitige Zieländerungen, Zeitfenster und unterbrochene Umbenennungsschritte.

Der Oberflächentest lädt und rendert Hauptfenster, Jobregeln und Konfliktdialog ohne Dienstverbindung. Die lokalen Funktionstests laufen auf Windows/NTFS in isolierten Projektordnern. Physisches Abziehen von USB-Geräten, konkrete NAS-/SMB-Server und das Erstellen symbolischer Links benötigen ergänzende Zielsystemtests; diesem Rechner fehlt das Recht zum Anlegen symbolischer Links.


## Lokales Update für Windows x64

OrdnerSync-Update-0.4.0-win-x64.zip enthält OrdnerSync-Setup.exe. Ab Version 0.4.0 berücksichtigt die automatische und manuelle Suche im Unterordner Update des Installationsverzeichnisses das ZIP der aktuellsten stabilen Version. Für Versionsvergleich und SHA-256-Prüfung benötigt OrdnerSync Zugriff auf das offizielle GitHub-Release. Installation, Neustart und Fehlerbehandlung laufen über denselben Installer wie beim Online-Update. Für den Umstieg von 0.3.x den Vollinstaller verwenden.

Bei beidseitigen Änderungen behalten neue Jobs standardmäßig beide Versionen. Die Kopie von B lässt sich umbenennen, in einen Konfliktordner verschieben oder mit der Endung .conflict versehen. Bei gleichzeitiger Löschung und Bearbeitung bleibt die bearbeitete Version erhalten.
