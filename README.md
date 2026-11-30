# BolliSoft PC-Umzugshelfer

Ein Programm von **BolliSoft** – [www.bollisoft.ch](https://www.bollisoft.ch/ueber-bollisoft)

Windows-Tool (C#/WinForms, .NET Framework 4.x, startet als Administrator), das beim PC-Aufrüsten hilft, ohne dass Daten verloren gehen.

**Bauen:** `build.bat` ausführen → `dist\BolliSoft-PCUmzugsHelfer.exe`. Dafür wird der C#-Compiler verwendet, der in Windows schon enthalten ist; ein SDK ist nicht nötig.

Bei jedem Push baut GitHub Actions die EXE automatisch. Sie steht im jeweiligen Workflow-Lauf unter **Artifacts** zum Download bereit.

## Funktionen

Der Benutzer muss keine Befehle von Hand eingeben. Alles läuft über Buttons.

1. **Programme:** Speichert alle installierten Programme mit Installationspfad und winget-ID in eine JSON-Datei. Auf dem neuen PC lädst du diese Liste: Grün heißt installiert, Rot heißt fehlt. Fehlende Programme werden über winget automatisch installiert, wenn möglich in den gespeicherten Pfad (`--location`). Fehlt winget, wird es automatisch eingerichtet. Schlägt eine Installation fehl, wird es zuerst im Standardpfad noch einmal versucht. Danach sucht das Tool automatisch nach der passenden winget-ID.
2. **Festplatte klonen:** Erkennt C: automatisch und prüft, ob die gewählte SSD für den Klon groß genug ist. Dann klont es im laufenden Windows: VSS-Schattenkopie → robocopy → neue Partition als C: eintragen → bcdboot. Andere Laufwerke behalten ihre Buchstaben. Die Wiederherstellungsumgebung wird beim ersten Start automatisch wieder aktiviert. Kopiert wird nur der belegte Platz. Optional kann C: verkleinert werden; vorher wird automatisch Platz geschaffen (Ruhezustand, Wiederherstellungspunkte). Als Zielformat geht GPT/UEFI oder MBR.
3. **Windows 11:** Der **Assistent** hilft, wenn Windows 11 das TPM nach einem Mainboard-Tausch nicht erkennt. Er prüft TPM, Startmodus, Partitionsstil, Secure Boot und BitLocker. Was unter Windows geht, erledigt er selbst: BitLocker pausieren, MBR2GPT ausführen, die Windows-11-Prüfung neu anstoßen und den Installationsassistenten von Microsoft laden. Für das BIOS sagt er genau, was einzustellen ist, passend zur CPU (AMD fTPM oder Intel PTT, CSM aus, Secure Boot an). Nach dem Neustart startet er sich beim Anmelden selbst und prüft nach. Die vollständige Anleitung öffnet der Button „Anleitung anzeigen“. Ein Klick pausiert BitLocker, prüft die Platte und wandelt sie mit MBR2GPT von MBR in GPT um. Startet direkt ins UEFI-Setup neu.
4. **Aufrüsten:** Erstellt ein Umzugspaket, auf Wunsch mit Benutzerdaten. Auf dem neuen PC stellt ein Klick alles wieder her: Treiber, WLAN-Profile, fehlende Programme und Benutzerdaten. Sichert BitLocker-Schlüssel und pausiert BitLocker. Legt einen Wiederherstellungspunkt an. Zeigt Systeminfo und Lizenzinfo.

Was keine Software übernehmen kann: Einstellungen im BIOS (CSM aus, TPM und Secure Boot an) und Hardware ab- oder anstecken.

Protokolle werden im Ordner `Logs` neben der exe gespeichert.
