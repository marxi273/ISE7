# ISE7 – PowerShell ISE für PowerShell 7

**ISE7** ist eine Integrated Scripting Environment im Stil der klassischen Windows PowerShell ISE – aber für **PowerShell 7.6** (und zusätzlich Windows PowerShell 5.1 in eigenen Registerkarten). Gewohnte Oberfläche, gewohnte Tasten, `$psISE`-Objektmodell, Debugger, Remoting.

*English: ISE7 is a replacement for the classic Windows PowerShell ISE that runs PowerShell 7.6 (plus optional Windows PowerShell 5.1 tabs). Same layout, same shortcuts, `$psISE` object model, debugger and remoting. The UI is in German.*

## Download

Fertige Version unter **[Releases](../../releases)**: ZIP entpacken, `ISE7.exe` starten – keine Installation nötig, .NET 10 und PowerShell 7.6 sind enthalten (Windows 10/11 x64).

Beim ersten Start lädt ISE7 einmalig die CIM-Komponente von Microsoft (`Microsoft.Management.Infrastructure.Runtime.Win` von nuget.org, für `Get-CimInstance` & Co.) – deren Lizenz erlaubt keine Weitergabe in der ZIP.

Beim ersten Start kann Windows SmartScreen warnen („Unbekannter Herausgeber“) → „Weitere Informationen“ → „Trotzdem ausführen“.

## Funktionen

- Skriptbereich + Konsole wie in der ISE 5.1, Skriptbereich oben/rechts/maximiert/ausgeblendet
- **Mehrere PowerShell-Registerkarten** (Strg+T), jede in einem **eigenen Prozess** – Module mit unterschiedlichen DLL-Versionen (z. B. Exchange Online und Microsoft Graph) stören sich nicht
- **Windows-PowerShell-5.1-Registerkarten** (Strg+Umschalt+T); Skripte mit `#Requires -PSEdition Desktop` oder `Connect-PnPOnline -UseWebLogin` werden bei F5/F8 automatisch dort ausgeführt
- **Remoting**: Enter-PSSession / Exit-PSSession / Enter-PSHostProcess, Remote-Registerkarten, `psedit` für Dateien auf dem Remote-Rechner
- **Debugger**: Haltepunkte (F9), Einzelschritt (F10/F11), Variablenwerte als Tooltip, Aufrufliste
- IntelliSense (Strg+Leertaste), Tab-Vervollständigung, Snippets (Strg+J, `New-IseSnippet` …)
- **`$psISE`-Objektmodell** inkl. Add-Ons-Menü, `Out-GridView`, `Show-Command`, `Get-Help -ShowWindow`, Befehls-Add-On
- Abbrechen (Strg+Pause) – hängt ein Befehl, wird die PowerShell der Registerkarte automatisch neu gestartet
- Hell / Dunkel / wie Windows, Designs und Token-Farben, Zoom, Drucken, automatisches Speichern mit Wiederherstellung

Alle Tasten und Details: [LIESMICH.txt](LIESMICH.txt).

## Selbst bauen

Voraussetzung: .NET 10 SDK. Bauen geht auch unter Linux (`EnableWindowsTargeting`), laufen nur unter Windows.

```powershell
pwsh tools/get-extra-modules.ps1          # Archive, PSResourceGet, ThreadJob, PowerShellGet, PackageManagement
dotnet publish src/ISE7.Pwsh -c Release -r win-x64 --self-contained -o out/ISE7
dotnet publish src/ISE7      -c Release -o out/ISE7
```

Projekte:

| Ordner | Inhalt |
|---|---|
| `src/ISE7` | WPF-Oberfläche (AvalonEdit) |
| `src/ISE7.Core` | PowerShell-Host, Engine, Debugger, Prozess-Trennung über Named Pipes |
| `src/ISE7.Pwsh` | `pwsh.exe` im Programmordner (für Skripte, die sich über `$PSHOME\pwsh.exe` neu starten) |
| `src/ISE7.Test` | Konsolen-Tests für den Kern (auch unter Linux) |

## Urheberrecht und Lizenz

Copyright © 2026 **Marcel Baumann-Marx** ([marxi273](https://github.com/marxi273)). Alle Urheberrechte an ISE7 liegen beim Autor.

ISE7 ist freie Software unter der **GNU General Public License v3.0 oder später** (GPL-3.0-or-later) – siehe [LICENSE](LICENSE). Du darfst ISE7 nutzen, verändern und weitergeben; veränderte Versionen müssen ebenfalls unter der GPL mit Quellcode veröffentlicht werden und den Urheberrechtsvermerk behalten. ISE7 wird ohne jede Gewährleistung bereitgestellt.

Enthält/nutzt [PowerShell](https://github.com/PowerShell/PowerShell) (MIT), [.NET](https://github.com/dotnet/runtime) (MIT) und [AvalonEdit](https://github.com/icsharpcode/AvalonEdit) (MIT) – deren Urheberrechte liegen bei den jeweiligen Autoren. Alle Lizenztexte der mitgelieferten Komponenten: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) (wird mit `python3 tools/make-notices.py` erzeugt).

Kein offizielles Microsoft-Produkt. „PowerShell“ und „Windows“ sind Marken der Microsoft Corporation.
