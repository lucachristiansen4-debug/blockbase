# BlockBase

BlockBase ist ein Launcher für Minecraft Java Edition. Er verwaltet getrennte Instanzen mit eigenen Welten, Mods und Einstellungen.

## Funktionen

- Instanzen erstellen und Modpacks von Modrinth importieren
- Mods über Modrinth suchen sowie lokale `.jar`-Mods hinzufügen
- Mods aktivieren oder deaktivieren und verfügbare Modrinth-Updates installieren
- RAM pro Instanz festlegen
- Instanzen sichern und aus einer Sicherung wiederherstellen
- Minecraft Java mit dem offiziellen Microsoft-Konto starten; BlockBase-Profile werden nur vorübergehend angelegt und nach dem Schließen des Minecraft-Launchers entfernt
- Neue BlockBase-Versionen über den Knopf **UPDATE** suchen und installieren
- Fehlerberichte als überprüfbaren E-Mail-Entwurf vorbereiten, optional mit kurzem Logauszug

## Installer bauen

Auf Windows mit .NET Framework 4.x:

```powershell
.\BuildBlockBase.ps1
```

Der Installer wird als `BlockBase-Setup.exe` erstellt.

## Releases

Jeder Commit auf `main` startet den Workflow in `.github/workflows/release.yml`. Der Workflow baut den Installer und veröffentlicht ein GitHub-Release mit einer automatisch erhöhten Patch-Version. Das Release muss die Datei `BlockBase-Setup.exe` enthalten; der Launcher prüft die von GitHub gemeldete SHA-256-Prüfsumme, bevor er sie installiert.

Die Basisversion steht in `VERSION`. Für einen Versionssprung auf eine neue Haupt- oder Neben-Version kann dieser Wert angepasst werden.
