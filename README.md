# mySmartWorkSpace

[![build](https://github.com/grom-Rational/mySmartWorkSpace/actions/workflows/build.yml/badge.svg)](https://github.com/grom-Rational/mySmartWorkSpace/actions/workflows/build.yml)

**Dein Assistent Sparky für die tägliche Büroarbeit.** Du schreibst Sparky, was du brauchst. Sparky bedient dafür einen Browser, den ihr gemeinsam nutzt, liest Dateien und Bilder, die du ihm gibst, und merkt sich, was er einmal gelernt hat. Im Hintergrund arbeitet GitHub Copilot.

## In 3 Minuten startklar

1. **Installieren:** `mySmartWorkSpace-Setup.exe` aus `\\sdelanfiler15\pe\PE_BereichElektronik\Software Installation\mySmartWorkSpace\Latest` starten. Keine Administratorrechte nötig.
2. **Anmelden:** Beim ersten Start **„Mit GitHub anmelden“** klicken und den angezeigten Code auf GitHub eingeben. Auf PCs ohne angemeldete Copilot CLI fragt die App einmal, ob die Anmeldung unverschlüsselt im Datenordner (`%LOCALAPPDATA%\mySmartWorkSpace\copilot`, nur für dein Windows-Konto lesbar) gespeichert werden darf. Ohne Zustimmung bleibt die Anmeldung nicht erhalten.
3. **Loslegen:** Einfach schreiben, zum Beispiel:
   - „Öffne das Intranet und such mir die Telefonnummer von Frau Meier.“
   - „Fass mir dieses PDF in fünf Punkten zusammen.“ (Datei vorher anhängen)
   - „Merk dir: Unser Teammeeting ist dienstags um 9:30 Uhr.“

Voraussetzungen: Windows 10/11 (x64) und ein GitHub-Konto mit Copilot-Berechtigung.

## Was Sparky kann

### Arbeiten im Browser
- **Gemeinsamer Browser** (rechts): Sparky navigiert, klickt, füllt Formulare aus und liest Seiten, auch in eingebetteten Fenstern und Dialogen. Du kannst jederzeit selbst eingreifen. Logins bleiben gespeichert, die Anmeldung mit dem Windows-Konto (SSO) läuft automatisch. Der Browser lässt sich abdocken, z. B. auf einen zweiten Monitor.
- **Website-Skills**: Sparky lernt selbst, wie einzelne Websites bedient werden, und wird dadurch mit der Zeit schneller.
- **Freigabe neuer Websites und Dateien**: Neue Websites öffnet Sparky erst nach deiner Freigabe („Einmal erlauben“, „Immer für … erlauben“, „Ablehnen“). Lokale Dateien liest er nur aus dem Arbeitsordner des Chats, nie von Netzwerkpfaden und nie aus den App-Ordnern (Browser-Profil, Chats, Wissen). Websites mit „Immer erlauben“ verwaltest du unter Einstellungen › Allgemein.
- **Schutz vor versteckten Anweisungen (Prompt-Injection)**: Was Sparky aus Webseiten, Excel, Dateien, Skript-Ergebnissen und Textanhängen liest, bereinigt die App von unsichtbaren Zeichen (zum Beispiel für dich unsichtbarer Text) und kennzeichnet es für das Modell als reine Daten. Bei vielen entfernten Zeichen steht im Aktivitätsblock eine Warnung. Das senkt das Risiko, ersetzt aber nicht die Freigaben.
- **Excel**: Sparky liest Excel-Dateien aus SharePoint/OneDrive, die im Browser geöffnet sind, und durchsucht sie.

### Dateien und Bilder
- **Anhänge**: Bilder (PNG, JPG, GIF, WebP) und Dokumente (PDF, TXT, CSV, MD) gibst du Sparky über die **Büroklammer**, per **Drag & Drop** in den Chat oder mit **Strg+V** (auch Screenshots aus der Zwischenablage). Bis zu 5 Dateien mit je 10 MB pro Nachricht. Sparky liest den Inhalt, beschreibt Bilder und erkennt Text darin. Die Dateien bleiben im Chat; ein Doppelklick öffnet sie.

### Chat und Wissen
- **Chat mit Sparky**: Antworten erscheinen live. Was Sparky gerade tut, siehst du in einem Aktivitäts-Block im Chat: seine Gedanken (soweit das Modell sie liefert), jeden Schritt mit Argumenten und Ergebnis, Dauer und Fehlversuche. Der Block ist während der Arbeit offen und klappt danach zu einer Zeile zusammen („14 Schritte · 1 Min 12 s · 1 Fehler“). Chats bleiben über Neustarts hinweg erhalten (Schritte mit gekürzten Ergebnissen, Gedanken nicht).
- **Hinweise während der Arbeit**: Das Eingabefeld bleibt aktiv, solange Sparky arbeitet. Ein Hinweis (**Enter**) erreicht Sparky vor seinem nächsten Schritt, ohne dass du abbrechen musst. **Stopp** bricht weiter komplett ab.
- **Diagramme, Bilder und HTML im Chat**: Sparky zeichnet Balken-, Linien-, XY-, Kreis-, Radar- und weitere Diagramme (` ```chart `), Flowcharts und andere Mermaid-Diagramme (` ```mermaid `), HTML-Karten/-Tabellen (` ```html `), SVG (` ```svg `) und Bilder (Markdown-Bilder aus dem Projektordner oder als Data-URL; Bilder aus dem Web erst nach Klick auf „Bild laden“). Jede Darstellung hat Aktionen: Kopieren, PNG speichern, Vergrößern, Daten als Tabelle kopieren und bei HTML/SVG „Code anzeigen“. Die Darstellung passt sich Hell/Dunkel an. Ungültige Angaben erscheinen als Quelltext mit roter Fehlerursache. HTML wird bereinigt und ohne Skripte und ohne Netzzugriff dargestellt. Gerendert wird offline in einem unsichtbaren, isolierten WebView2; gespeichert wird nur der Text, nach einem Neustart wird neu gezeichnet. Grenzen: höchstens 5000 Datenpunkte, 15 s Renderzeit, 2000 px Breite. Mindmaps lassen sich nicht als SVG speichern.
- **Wissen**: Mit „Merk dir …“ oder `/remember …` speichert Sparky Wissen dauerhaft. Über **Wissen** in der Seitenleiste kannst du Einträge suchen, lesen und löschen. Jedes Speichern steht als Zeile im Chat („Wissen gespeichert · Anzeigen · Rückgängig“). Ohne deine Bitte speichert Sparky nur nach deiner Freigabe (Karte mit dem Text). Die App merkt sich, woher ein Eintrag stammt; ein Eintrag, den jemand außerhalb der App verändert hat, wird nicht befolgt.
- **Chat-Archiv**: Unter **Chats** wechselst du zwischen **Aktiv** und **Archiv**. Archivierte Chats sind nur lesbar und lassen sich wiederherstellen.
- **Dateien aus dem Arbeitsordner im Chat**: Bitte Sparky etwa „Liste die Dateien auf und zeig mir `chart.png`“. Bilder erscheinen direkt im Chat, PDF- und Textdateien als Karten zum Öffnen. Eine Kopie bleibt im Chat, auch wenn das Original später gelöscht wird. Ein Klick auf einen Pfad in der Liste öffnet den Ordner bzw. den Ordner der Datei im Windows-Explorer.
- **Arbeitsordner**: Neue Chats haben einen eigenen Ordner; bestehende behalten ihren bisherigen Projektordner. Über **Arbeitsordner** im Chatkopf oder auf Anfrage an Sparky kannst du den Ordner wechseln, ohne Dateien zu verschieben. Passende Chats können denselben Ordner verwenden. Sparky räumt nur den temporären Unterordner eines Auftrags automatisch auf. Python-Skripte starten erst nach deiner Freigabe und laufen mit deinen Windows-Rechten, nicht in einer Sandbox. Sparky bietet kein PowerShell-Werkzeug an. Nicht leere, nicht mehr geteilte App-Ordner kannst du im selben Chat-Löschdialog ausdrücklich zum Mitlöschen auswählen. Eingebundene oder noch geteilte Ordner bleiben erhalten.
- **Angeheftete Chats**: Bis zu fünf aktive Chats lassen sich per Rechtsklick anpinnen. Sie stehen oben und bleiben nach einem Neustart angepinnt. Über das Pin-Symbol oder das Kontextmenü löst du sie wieder; beim Archivieren wird der Pin entfernt.

### Sicherheit
- Vor kritischen Aktionen wie Freigeben, Löschen, Senden, Buchen oder Bezahlen fragt Sparky nach. Du entscheidest mit **Erlauben** oder **Ablehnen**.
- Logins, MFA und Captchas erledigst du selbst im Browser. Passwörter bekommt Sparky nicht zu sehen.
- Alle Daten bleiben lokal auf deinem Rechner (siehe [Daten](#daten)).

## Installation und Update

**Installieren:** `mySmartWorkSpace-Setup.exe` aus `\\sdelanfiler15\pe\PE_BereichElektronik\Software Installation\mySmartWorkSpace\Latest` starten. Das kleine Startprogramm kopiert das eigentliche Setup mit Fortschrittsanzeige auf deinen Rechner, prüft es und startet es. Die App landet in `%LOCALAPPDATA%\mySmartWorkSpaceApp`, Startmenü und Desktop erhalten eine Verknüpfung. Fehlt die Edge WebView2 Runtime, installiert das Setup sie mit.

**Update:** Beim Start prüft die App den Ordner auf dem Share. Gibt es eine neue Version, fragt sie, ob sie jetzt aktualisieren soll („Später“ ist möglich), und startet danach neu. Ist der Share nicht erreichbar, startet die App ohne Meldung. Deine Daten bleiben erhalten.

**Deinstallieren:** Windows-Einstellungen > Apps. Die Deinstallation fragt, ob auch deine Daten (`%LOCALAPPDATA%\mySmartWorkSpace`: Projekte, Chats, Wissen, Skills, Browser-Login) gelöscht werden sollen.

**Portable Alternative:** Die ZIP-Datei (z. B. unter [Releases](https://github.com/grom-Rational/mySmartWorkSpace/releases)) in einen beliebigen Ordner entpacken und `mySmartWorkSpace.exe` starten. Das ZIP aktualisiert sich nicht selbst (Ordner durch die neue Version ersetzen) und nutzt dieselben Daten wie die installierte Version.

## Bedienung

| Bereich | Inhalt |
|---|---|
| Links | Plugins, Chats mit **Aktiv / Archiv**, Wissen und Konfiguration. Plugins und Chats lassen sich über ihre Überschriften einklappen. Die Chatliste zeigt zunächst sieben Einträge; der geöffnete Chat bleibt sichtbar |
| Mitte | Chat, Plugin oder Wissensübersicht; im Chat darunter Eingabefeld, Büroklammer und Modell-Auswahl |
| Rechts | Browser, gemeinsam mit Sparky genutzt (abdockbar). Die Laschen an den Seiten klappen Navigation und Browser ein oder aus |

| Taste / Aktion | Wirkung |
|---|---|
| **Enter** | Senden (während Sparky arbeitet: Hinweis an Sparky) |
| **Shift+Enter** | Neue Zeile |
| **Strg+V** | Text, Dateien oder Screenshot einfügen |
| Dateien in den Chat ziehen | Als Anhang hinzufügen |
| **Strg + Plus / Minus** oder **Strg + Mausrad** | Chat oder Plugin vergrößern bzw. verkleinern; der Browser behält seinen eigenen Zoom |
| **Strg + 0** | Zoom im Chat bzw. Plugin zurücksetzen |
| **Stopp** | Sparky komplett abbrechen |

Chat, Plugin-Ansicht und Browser speichern ihre Zoomstufe unabhängig voneinander und stellen sie beim nächsten Start wieder her. Für Chat und Plugins sind 50 bis 200 Prozent möglich.

Rechtsklick-Menüs:
- **Chat**: Anpinnen oder Pin lösen, Archivieren, Wiederherstellen (im Archiv) oder Löschen (auch mit **Entf**).
- **Wissen**: In der Wissensübersicht auswählen und lesen oder löschen. Gelöschtes Wissen landet 30 Tage lang im Papierkorb `memory\.trash`.

## Eigene Skills (ohne Programmierung)

Ein Skill ist ein Ordner unter `%LOCALAPPDATA%\mySmartWorkSpace\skills\<name>\`:

```
zeiterfassung/
  SKILL.md          Kopf mit name, description, url (optional, * als Platzhalter) + Anleitung in Markdown
  scripts/book.js   JavaScript, läuft im aktuellen Browser-Tab; der Rückgabewert geht an Sparky
```

Neue oder geänderte Skills gelten ab dem nächsten Chat. Skripte, deren Name ein kritisches Wort enthält oder die in `SKILL.md` unter `confirm:` stehen, laufen erst nach deiner Bestätigung. Von Sparky gelernte Website-Skripte speichert und startet die App nur nach deiner Freigabe: Die Karte im Chat zeigt eine Zusammenfassung, die automatische Prüfung der App und den Code (bei Änderungen als Diff). Bei Auffälligkeiten ist „Ablehnen“ voreingestellt. Details stehen in der [Spezifikation, Abschnitt 6](01-Specifications/specification.md).

## Plugins

Plugins binden andere Anwendungen ein: Sparky bekommt deren Werkzeuge, und die Anwendung kann eine eigene Ansicht in der App mitbringen.

**Für Anwender:** **Plugin hinzufügen** in der Seitenleiste öffnet die Plugin-Verwaltung. Unter „Verfügbar“ auf **Installieren** klicken und die App neu starten. Updates und Entfernen gehen genauso (Knöpfe „Aktualisieren“ und „Entfernen“); ein roter Punkt bei **Konfiguration** zeigt Neues an. Die Plugins liegen im Unterordner `plugins` des Release-Ordners auf dem Share (`...\mySmartWorkSpace\Latest\plugins\<id>\<id>-<version>.zip`).

**Für Entwickler:** Veröffentlichen mit `03-App\build\publish-plugin.ps1`. Anleitung: [docs/plugins.md](docs/plugins.md), Beispiel: [03-App/samples/SamplePlugin](03-App/samples/SamplePlugin).

## Daten

Alle Daten liegen lokal in `%LOCALAPPDATA%\mySmartWorkSpace`. Der Ordner lässt sich mit der Umgebungsvariablen `MYSMARTWORKSPACE_DATA_DIR` ändern.

```
projects\<projekt>\memory\*.md        Wissen (lesbares Markdown)
projects\<projekt>\chats\             Chat-Verläufe (Anhänge in chats\<chat>\attachments\)
workspaces\<id>\                      Von der App verwaltete Chat-Arbeitsordner
projects\<projekt>\browser-profile\   Browser-Logins
skills\                               globale und gelernte Website-Skills
plugins\<name>\                       Plugins (plugin.json + DLLs), plugins.json = deaktivierte, plugins.log = Protokoll
plugin-data\<id>\                     eigene Daten der Plugins
copilot\                              Sitzungen von GitHub Copilot
```

## Bekannte Grenzen

- Inhalte im Shadow-DOM erkennt Sparky nicht.
- Sparky kann keine Dateien auf Websites hochladen.
- Word-, Excel- und PowerPoint-Dateien lassen sich noch nicht im Chat anhängen (Tipp: als PDF speichern).
- Excel-Dateien im Browser kann Sparky nur lesen und sieht dabei den zuletzt gespeicherten Stand.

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

**Wo liegt welcher Build?**

| Ort | Inhalt |
|---|---|
| Share `...\mySmartWorkSpace\Latest` | Freigegebene Version für Anwender (Setup + Updates), per `deploy.ps1` |
| [GitHub Releases](https://github.com/grom-Rational/mySmartWorkSpace/releases) | ZIP + Setup je Tag `v*` |
| [GitHub Actions](https://github.com/grom-Rational/mySmartWorkSpace/actions/workflows/build.yml) | Artefakte jedes Pushs auf `main` (Lauf öffnen > „Artifacts“) |
| `03-App\artifacts\` | Lokale Builds aus `package.ps1` / `package-setup.ps1` |

- Lokal: `03-App\build\package.ps1 -Version 1.0.0` erzeugt `03-App\artifacts\mySmartWorkSpace-1.0.0-win-x64.zip` (self-contained).
- Setup: `03-App\build\package-setup.ps1 -Version 1.0.0` ruft `package.ps1` auf und erzeugt mit [Velopack](https://velopack.io) (`dotnet vpk`, als lokales Tool in `03-App\dotnet-tools.json` fest verdrahtet) den Ordner `03-App\artifacts\releases` (Setup.exe, Update-Pakete, Index-Dateien) und das Startprogramm `mySmartWorkSpace-Setup.exe` (`03-App\tools\SetupLauncher`, eigenständig veröffentlicht, ohne Versionsnummer und deterministisch gebaut, damit die Datei in jedem Release byte-identisch bleibt und Virenscanner/SmartScreen sie nach dem ersten Mal kennen; `publish-to-share.ps1` überschreibt sie dann nicht). Neben der Setup.exe liegt `mySmartWorkSpaceApp-win-Setup.exe.sha256`, gegen die das Startprogramm die lokale Kopie prüft. Die doppelte Copilot-Runtime-Datei `runtime.node` (identisch zu `copilot_runtime.dll`, 159 MB) wird nicht mitveröffentlicht (`DeleteDuplicateCopilotRuntime` in `MySmartWorkSpace.App.csproj`). Mit `-Feed <Share>` werden frühere Releases einbezogen, sodass kleine Delta-Pakete entstehen. Mit `-SignParams '<signtool-Parameter>'` werden die Dateien signiert (derzeit unsigniert, falls AppLocker/SmartScreen blockieren, ein Zertifikat beschaffen).
- GitHub Actions (`.github/workflows/build.yml`): Bei jedem Push auf `main` laufen Build, Unit-Tests und drei E2E-Gruppen (Browser, Rendern, App/Plugins) parallel. Jede E2E-Gruppe liefert eigene Testergebnisse; die Veröffentlichung wartet auf alle Gruppen. ZIP und Setup werden als Artefakte des Laufs gebaut (`mySmartWorkSpace-setup-<Version>`). Ein Tag `v*` erstellt zusätzlich ein GitHub Release mit ZIP und Setup.exe.
- Veröffentlichen für die Anwender: GitHub Actions erreicht den internen Share nicht. Der Release-Ordner ist `\\sdelanfiler15\pe\PE_BereichElektronik\Software Installation\mySmartWorkSpace\Latest` (auch Update-Quelle der App). Nach einem erfolgreichen Lauf `03-App\build\publish-to-share.ps1 -Version <Version>` ausführen (lädt das Artefakt mit der GitHub CLI `gh` oder nimmt es mit `-Source <Ordner>` aus einem manuellen Download bzw. aus `03-App\artifacts\releases` eines lokalen `package-setup.ps1`-Laufs und kopiert es auf den Share; die Index-Datei kommt zuletzt, ältere Versionen bleiben erhalten). Eine Version, die nicht höher als die aktuelle ist, wird abgelehnt (`-Force` überschreibt das). Plugins gehören in `Latest\plugins` (`build\publish-plugin.ps1`).
- Release in einem Schritt: `03-App\build\deploy.ps1 -Version <Version>` führt Tests, Build (`package-setup.ps1` mit dem Share als Feed für Delta-Pakete) und `publish-to-share.ps1` aus. Der Share wird mehrfach geprüft (erreichbar und beschreibbar mit bis zu 5 Versuchen, `-ReachAttempts`/`-ReachDelaySeconds`; vor dem Veröffentlichen und danach), jede Datei wird in Blöcken kopiert, dabei gehasht und vor dem Sichtbarwerden auf die Größe geprüft; vom Share wird nicht zurückgelesen (das erste Lesen einer frisch geschriebenen Datei hängt dort minutenlang), am Ende werden die Dateien dieser Version und die Index-Dateien nur noch auf Vorhandensein und Größe verglichen. Bei langem Repo-Pfad wird automatisch ein kurzes Laufwerk eingehängt (`-NoShortPath` schaltet das ab). Nach erfolgreichem Ablegen und Prüfen werden die Pakete älterer Versionen und `.partial`-Reste vom Share entfernt (der Index nennt dann nur die neue Version, Clients laden das Vollpaket; MSI und `plugins` bleiben unberührt; `-KeepOldVersions` lässt alles stehen und erzeugt Delta-Pakete). `-SkipTests`, `-SkipBuild` und `-Share <lokaler Ordner>` (Probelauf) sind möglich. Installiert wird nichts.
- Rollback: Den früheren Stand mit einer **neuen, höheren** Version bauen und veröffentlichen (installierte Clients gehen nie auf eine niedrigere Version zurück).
- Test-Hinweis: Der Update-Ort lässt sich für Tests über die Umgebungsvariable `MYSMARTWORKSPACE_UPDATE_SOURCE` auf einen lokalen Ordner umlenken. Die Update-Prüfung läuft nur in einer per Setup (oder Portable.zip von Velopack) installierten App.
- Pfadlänge: Der Build scheitert bei sehr tiefen Repo-Pfaden (Windows-Limit 260 Zeichen im `obj`-Ordner des Copilot-Projekts). Abhilfe: Repo-Ordner z. B. mit `subst S: <Repo>` kurz einbinden und von dort bauen.
