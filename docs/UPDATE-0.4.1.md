# OrdnerSync 0.4.1

## Netzwerkzugriff einrichten

1. Im betreffenden Windows-Konto den Job öffnen. Als Quelle oder Ziel direkt die Freigabe wie `\\Server\Freigabe` eintragen. Verbundene Netzlaufwerke werden beim Übernehmen in Freigabepfade umgewandelt. Auch Laufwerkswurzeln wie Z:\ können gespeichert werden.
2. Unter **Jobregeln → Netzwerk** die Windows-Anmeldung wählen. Der Dienst verwendet die Sitzung des Benutzers, der die Jobs speichert. Dafür muss dieser Benutzer angemeldet sein. Bei bestehenden Netzwerkjobs einmal **Jobs speichern**.
3. Für Betrieb ohne Anmeldung **Eigene Zugangsdaten** wählen und den Benutzer inklusive Server oder Domäne sowie das Kennwort eintragen. Das Konto gilt für die Netzwerkpfade dieses Jobs. Für unterschiedliche Konten separate Jobs verwenden. Bei einem Wechsel des PCs, Dienstkontos oder der Freigabe das Kennwort neu eingeben.
4. **Verbindung testen** prüft das Auflisten der Netzwerkordner über den Dienst. Zum Synchronisieren braucht das Konto zusätzlich die jeweiligen Schreib- und ggf. Löschrechte. Mit **Übernehmen** und **Jobs speichern** abschließen.

Die Oberfläche verschlüsselt das Kennwort mit dem öffentlichen Schlüssel des Dienstes. Der private Schlüssel verbleibt im Windows-Schlüsselspeicher des Dienstkontos. Der Dienst prüft die Verbindung bei jedem Abgleich erneut. Netzwerkfehler erscheinen im Protokoll.

## Windows x64

OrdnerSync-Update-0.4.1-win-x64.zip enthält OrdnerSync-Setup.exe. Für ein lokales Update das ZIP im Unterordner Update der Installation ablegen. Die automatische und manuelle Suche prüfen die aktuelle Stable-Version und die SHA-256-Prüfsumme über GitHub. Der Vollinstaller übernimmt Installation, Fehlerbehandlung und Neustart.
