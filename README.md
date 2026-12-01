# mySmartWorkSpace

[![build](https://github.com/grom-Rational/mySmartWorkSpace/actions/workflows/build.yml/badge.svg)](https://github.com/grom-Rational/mySmartWorkSpace/actions/workflows/build.yml)

Windows-Desktop-App mit dem Assistenten **Sparky**. Du chattest mit Sparky, und Sparky bedient für dich einen Browser, den ihr beide gemeinsam nutzt. Abläufe, die einmal funktioniert haben, merkt sich Sparky dauerhaft. Im Hintergrund arbeitet GitHub Copilot.

## Funktionen

- **Chat mit Sparky**: Antworten erscheinen live, Tool-Aufrufe sind im Verlauf sichtbar. Chats bleiben über Neustarts hinweg erhalten.
- **Gemeinsamer Browser** (WebView2): Sparky navigiert, klickt, füllt Formulare aus und liest Seiten. Du kannst jederzeit selbst eingreifen. Logins bleiben gespeichert, die Anmeldung mit dem Windows-Konto (SSO) läuft automatisch. Der Browser lässt sich abdocken, z. B. auf einen zweiten Monitor.
- **Wissen**: Mit „Merk dir …“ oder `/remember …` speichert Sparky Wissen dauerhaft. Gespeichertes Wissen siehst du in der Seitenleiste und kannst es dort anzeigen oder löschen.
- **Website-Skills**: Sparky lernt selbst, wie einzelne Websites bedient werden, und wird dadurch mit der Zeit schneller.
- **Excel**: Sparky liest Excel-Dateien aus SharePoint/OneDrive, die im Browser geöffnet sind, und durchsucht sie.
- **Sicherheit**: Vor kritischen Aktionen wie Freigeben, Löschen, Senden, Buchen oder Bezahlen fragt Sparky nach. Du entscheidest mit **Erlauben** oder **Ablehnen**.
- **Projekte**: „Allgemein“ für die tägliche Arbeit, „Archiv“ für erledigte Chats (dort nur lesbar).

## Installation (für Anwender)

1. Die aktuelle ZIP-Datei unter [Releases](https://github.com/grom-Rational/mySmartWorkSpace/releases) herunterladen und in einen beliebigen Ordner entpacken.
2. `mySmartWorkSpace.exe` starten. Installation und Administratorrechte sind nicht nötig.
3. Beim ersten Start **„Mit GitHub anmelden“** wählen und den angezeigten Code auf GitHub eingeben.

Voraussetzungen:
- Windows 10/11 (x64)
- Microsoft Edge WebView2 Runtime (in Windows 11 und aktuellem Edge enthalten)
- GitHub-Konto mit Copilot-Berechtigung

**Update:** App schließen und den Ordner durch die neue Version ersetzen. Deine Daten bleiben erhalten.

## Bedienung

| Bereich | Inhalt |
|---|---|
| Links | Projekt („Allgemein“/„Archiv“), Chats, gespeichertes Wissen, Version |
| Mitte | Chat: **Enter** sendet, **Shift+Enter** fügt eine neue Zeile ein |
| Rechts | Browser, gemeinsam mit Sparky genutzt (abdockbar) |

Rechtsklick-Menüs:
- **Chat**: Archivieren, Wiederherstellen (im Archiv) oder Löschen (auch mit **Entf**).
- **Wissen**: Anzeigen oder Löschen. Gelöschtes Wissen landet 30 Tage lang im Papierkorb `memory\.trash`.

Logins, MFA und Captchas erledigst du selbst im Browser. Passwörter bekommt Sparky nicht zu sehen.

## Eigene Skills (ohne Programmierung)

Ein Skill ist ein Ordner unter `%LOCALAPPDATA%\mySmartWorkSpace\skills\<name>\`:

```
zeiterfassung/
  SKILL.md          Kopf mit name, description, url (optional, * als Platzhalter) + Anleitung in Markdown
  scripts/book.js   JavaScript, läuft im aktuellen Browser-Tab; der Rückgabewert geht an Sparky
```

Neue oder geänderte Skills gelten ab dem nächsten Chat. Skripte, deren Name ein kritisches Wort enthält oder die in `SKILL.md` unter `confirm:` stehen, laufen erst nach deiner Bestätigung. Details stehen in der [Spezifikation, Abschnitt 6](01-Specifications/specification.md).

## Daten

Alle Daten liegen lokal in `%LOCALAPPDATA%\mySmartWorkSpace`. Der Ordner lässt sich mit der Umgebungsvariablen `MYSMARTWORKSPACE_DATA_DIR` ändern.

```
projects\<projekt>\memory\*.md        Wissen (lesbares Markdown)
projects\<projekt>\chats\             Chat-Verläufe
projects\<projekt>\browser-profile\   Browser-Logins
skills\                               globale und gelernte Website-Skills
copilot\                              Sitzungen von GitHub Copilot
```

## Bekannte Grenzen

- Inhalte in iframes und im Shadow-DOM erkennt Sparky nicht.
- Sparky kann keine Dateien hochladen.
- Excel-Dateien kann Sparky nur lesen und sieht dabei den zuletzt gespeicherten Stand.

---

## Entwicklung

Voraussetzungen: .NET 10 SDK (ohne Admin im Benutzerprofil installierbar) und ein Login bei der Copilot CLI (`copilot` einmal starten und anmelden).

```powershell
cd 03-App
dotnet run --project src/MySmartWorkSpace.App
```

Ist die App noch nicht angemeldet, übernimmt sie im Speicher die Anmeldung der Copilot CLI (die Copilot-Runtime im Modus „Empty“ liest den Windows-Anmeldespeicher sonst nicht). Alternativ meldet man sich in der App selbst an.

Liegt der Klon in einem tief verschachtelten Ordner, kann der Build an der Windows-Pfadlänge (260 Zeichen) scheitern (`MSB3030` bei `copilot-voice-assets`). Abhilfe: Klon in einen kürzeren Pfad legen oder per `subst X: <Klon-Ordner>` bauen.

### Repository

| Ordner | Inhalt |
|---|---|
| `01-Specifications/` | [Spezifikation](01-Specifications/specification.md) (fachlich und technisch) |
| `02-Prototype/` | Wegwerf-Spikes |
| `03-App/src/` | App nach Ports & Adapters: `Core` (Domäne, Ports, Persistenz, Skills, Agent), `Copilot` (Adapter zum Copilot SDK), `Skills.Office` (Excel), `App` (WPF/MVVM, WebView2) |
| `03-App/tests/` | `Core.Tests`, `Skills.Tests`, `App.Tests`, `E2E.Tests` |
| `03-App/tools/` | `HiddenDesktopHost`: startet den Testprozess der E2E-Tests auf einem unsichtbaren Desktop |

### Tests

```powershell
cd 03-App
dotnet test MySmartWorkSpace.slnx --filter "Category!=Live"   # Unit-, ViewModel- und Browser-/App-E2E-Tests
dotnet test MySmartWorkSpace.slnx --filter "Category=Live"    # echter Copilot (verbraucht Requests)
```

**E2E-Tests im Hintergrund:** Die E2E-Tests öffnen echte Fenster (WebView2, die App selbst). Lokal laufen sie deshalb automatisch auf einem eigenen, unsichtbaren Windows-Desktop (`tools/HiddenDesktopHost`, eingebunden über `RunSettingsFilePath` in `E2E.Tests.csproj`). Du kannst währenddessen ungestört weiterarbeiten, die Tests selbst sind unverändert (echter Browser, echte App, echte Eingabeereignisse). Zum Beobachten oder Debuggen: `$env:MSWS_E2E_VISIBLE = '1'` setzen, dann laufen die Fenster sichtbar. Auf GitHub Actions ist der Hintergrundmodus aus. Wird eine eigene Settings-Datei übergeben, hat diese Vorrang.

### Kommandozeilen-Schalter

| Schalter | Wirkung |
|---|---|
| `--smoke-test <datei>` | Startet die App, prüft sie und schreibt das Ergebnis in die Datei (für E2E-Tests) |
| `--sparky-gallery` | Zeigt alle Sparky-Darstellungen |
| `--render-png <datei> [größe]` | Speichert Sparky als PNG |
| `--render-icon` | Erzeugt das App-Icon |

Das Modell lässt sich mit der Umgebungsvariablen `GROM_MODEL` überschreiben.

### Paket und Release

- Lokal: `03-App\build\package.ps1 -Version 1.0.0` erzeugt `03-App\artifacts\mySmartWorkSpace-1.0.0-win-x64.zip` (self-contained).
- GitHub Actions (`.github/workflows/build.yml`): Bei jedem Push auf `main` laufen die Tests, und das ZIP wird als Artefakt des Laufs gebaut. Ein Tag `v*` erstellt zusätzlich ein GitHub Release mit dem ZIP.
