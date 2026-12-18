# OrdnerSync 0.4.2

Unter **Jobregeln → Kopieren / Konflikte** bei einem bidirektionalen Job **Laufender Abgleich** aktivieren, übernehmen und die Jobs speichern.

Windows-Änderungsmeldungen lösen nach rund 750 ms eine Prüfung aus. Zusätzlich prüft der Dienst drei Sekunden nach Abschluss eines Durchlaufs erneut. Der Modus übernimmt auch beim ersten Abgleich automatisch die neuere Datei und ergänzt fehlende Dateien. Bei gleichen Zeitstempeln gewinnt die eindeutig geänderte Seite. Bei unklarer Reihenfolge bleiben beide Versionen erhalten. Die Vorschaufreigabe und Löschweitergabe entfallen in diesem Modus. Der Schutz vor Massenänderungen bleibt aktiv.

Vor dem Überschreiben sichert OrdnerSync pro Datei und Seite die letzten drei ersetzten Versionen unter `.ordnersync-versionen`. Die Namen enthalten Zeitstempel und Kennung und enden zum Beispiel auf `keyboard.layout.bak`. Der Sicherungsordner ist vom Abgleich ausgeschlossen. Über **Abgleich und Konflikte** lassen sich Sicherungen wiederherstellen.

## Update für Windows x64

`OrdnerSync-Update-0.4.2-win-x64.zip` enthält `OrdnerSync-Setup.exe`. Das ZIP im Unterordner `Update` der Installation ablegen. Die automatische und manuelle Suche prüfen die aktuelle Stable-Version und die SHA-256-Prüfsumme über GitHub. Installation, Fehlerbehandlung und Neustart erfolgen über denselben Vollinstaller wie beim Online-Update.
