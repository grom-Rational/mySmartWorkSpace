# Plugins für mySmartWorkSpace

Ein Plugin bringt eine bestehende Anwendung (z. B. FreigabeHub) in mySmartWorkSpace: Sparky bekommt **Werkzeuge** der Anwendung, und die Anwendung kann eine **eigene Ansicht** im Hauptbereich mitbringen (Seitenleisten-Eintrag mit Badge). Diese Anleitung beschreibt Konzept, Schnittstelle und den Umbau einer bestehenden WPF-Anwendung zum Plugin.

## Überblick

| Thema | Regel |
|---|---|
| Form | .NET-Bibliothek (DLL) plus `plugin.json` in einem Ordner |
| Ort | `%LOCALAPPDATA%\mySmartWorkSpace\plugins\<ordner>\` (bzw. `MYSMARTWORKSPACE_DATA_DIR\plugins`) |
| Laufzeit | im Prozess der App, jedes Plugin in einem eigenen `AssemblyLoadContext` |
| Geteilt mit der App | nur `MySmartWorkSpace.Plugin.Abstractions` und das .NET/WPF-Framework |
| Laden | alles im Plugin-Ordner wird beim App-Start automatisch geladen (Ordner gilt als vertrauenswürdig) |
| Ändern | Ordner kopieren/ersetzen/löschen, wirksam nach Neustart; Deaktivieren in der Plugin-Übersicht (Zahnrad unten links) |
| Fehler | werden pro Plugin abgefangen; ein fehlerhaftes Plugin erscheint mit Meldung in der Übersicht, der Rest läuft weiter |
| Protokoll | `%LOCALAPPDATA%\mySmartWorkSpace\plugins.log` |

**Vertrauen:** Plugins laufen mit den vollen Rechten der App. Nur Plugins von vertrauenswürdigen Quellen in den Ordner legen.

## Ordner und Manifest

```
plugins\
  meinplugin\
    plugin.json
    MeinPlugin.dll
    MeinPlugin.deps.json        (entsteht mit EnableDynamicLoading)
    weitere eigene Abhängigkeiten …
```

`plugin.json`:

```json
{
  "id": "meinplugin",
  "name": "Mein Plugin",
  "version": "1.0.0",
  "description": "Ein Satz: wofür das Plugin da ist (steht auch im Prompt von Sparky).",
  "assembly": "MeinPlugin.dll",
  "entryType": "MeinFirma.MeinPlugin.PluginEntry",
  "abstractionsVersion": "1.0"
}
```

- `id`: Kleinbuchstaben, Ziffern und `-`, mit Buchstabe am Anfang, höchstens 32 Zeichen. Reserviert: `knowledge`, `browser`, `skill`, `site`, `excel`, `plugin`, `plugins`, `scripts`, `memory`. Die id ist Präfix der Werkzeugnamen (`-` wird zu `_`).
- `assembly`: relativer Dateiname im Plugin-Ordner.
- `entryType`: voll qualifizierter Name der `IPlugin`-Klasse. Optional, wenn die DLL genau eine öffentliche `IPlugin`-Klasse enthält.
- `abstractionsVersion`: Version der Schnittstelle, gegen die gebaut wurde. Die Hauptversion muss übereinstimmen, die Nebenversion darf nicht höher sein als die der App.

## Projekt einrichten

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0-windows</TargetFramework>   <!-- net8 oder höher; die App läuft auf net10 -->
    <UseWPF>true</UseWPF>
    <EnableDynamicLoading>true</EnableDynamicLoading>   <!-- schreibt .deps.json: der Host findet so die eigenen Abhängigkeiten -->
  </PropertyGroup>
  <ItemGroup>
    <!-- aus dem lokalen Paket-Feed (siehe unten) oder während der Entwicklung per Projektreferenz -->
    <PackageReference Include="MySmartWorkSpace.Plugin.Abstractions" Version="1.0.0" PrivateAssets="all" ExcludeAssets="runtime" />
    <!-- oder: <ProjectReference Include="…\MySmartWorkSpace.Plugin.Abstractions.csproj" Private="false" /> -->
  </ItemGroup>
</Project>
```

Die Abstractions-DLL darf **nicht** in den Plugin-Ordner kopiert werden (der Host liefert sie; eine Kopie im Ordner wird ignoriert). Alle anderen Pakete (z. B. Copilot SDK, Serilog, WebView2) bringt das Plugin selbst mit und darf eigene Versionen verwenden.

Der lokale Paket-Feed entsteht mit `03-App\build\pack-abstractions.ps1` (Ausgabe: `03-App\artifacts\nuget`). Als Quelle eintragen: `dotnet nuget add source <Pfad> -n msws-local`.

## Die Schnittstelle

Alle Typen stehen im Namespace `MySmartWorkSpace.Plugins`. Das Beispiel `03-App\samples\SamplePlugin` zeigt alles in kurzer Form.

```csharp
public sealed class PluginEntry : IPlugin
{
    public Task InitializeAsync(IPluginHost host, CancellationToken ct) { … }   // Pflicht
    public IReadOnlyList<PluginTool> Tools { get; }                             // optional
    public string? Instructions => "…";                                         // optional: Hinweise für Sparky
    public IPluginView? View { get; }                                           // optional
    public FrameworkElement? CreateSettingsView() => …;                         // optional
    public Task ShutdownAsync() => …;                                           // optional
}
```

### Lebenszyklus

- Der Host erzeugt genau eine Instanz über den öffentlichen parameterlosen Konstruktor und ruft `InitializeAsync` einmal beim App-Start auf einem Hintergrundthread auf (Zeitlimit 30 Sekunden, sonst gilt das Plugin als fehlerhaft). Kurz halten, lange Arbeit im Hintergrund starten.
- Danach liest der Host `Tools`, `Instructions` und `View` einmalig.
- Beim Beenden der App wird `ShutdownAsync` aufgerufen (Zeitlimit 5 Sekunden).

### Host-Dienste (`IPluginHost`)

| Member | Zweck |
|---|---|
| `PluginId`, `DataDirectory` | eigener Datenordner `plugin-data\<id>`; **nicht** in den Plugin-Ordner schreiben |
| `Dispatcher` | UI-Thread |
| `Log(level, message, exception)` | schreibt in `plugins.log` mit der Plugin-id |
| `SetBadge(int?)` | Zahl am Seitenleisten-Eintrag, `null` blendet sie aus |
| `OpenView(target)` | holt die eigene Ansicht in den Vordergrund und ruft `Navigate(target)` auf |
| `CreateBackgroundBrowserAsync()` | unsichtbarer Browser (siehe unten) |

Der Host bietet in v1 **keinen** KI-Dienst, keinen Zugriff auf Wissen oder den sichtbaren Browser an. Ein Plugin nutzt bei Bedarf seine eigene KI-Anbindung.

### Werkzeuge für Sparky (`PluginTool`)

```csharp
new PluginTool("list_requests", "Lists open requests (id, title, amount).",
    ([Description("Maximum number of results")] int max, CancellationToken ct) => ListAsync(max, ct))
```

- Name: Kleinbuchstaben, Ziffern, `_`. Sparky sieht `<id>_<name>`, z. B. `meinplugin_list_requests`.
- Der Delegate muss **`Task<string>`** zurückgeben (bei `async`-Lambdas ggf. `async Task<string> () => …` schreiben) und darf als letzten Parameter ein `CancellationToken` haben. Parameter mit `[Description]` versehen: daraus entsteht das Schema für die KI.
- `Critical = true`: Der Host fragt vor **jedem** Aufruf durch die KI beim Nutzer nach (Erlauben/Ablehnen). Es gibt keine automatische Erkennung über Wörter im Namen.
- `ResultVisibility = ToolResultVisibility.DisplayOnly`: Das Ergebnis wird dem Nutzer im Chat gezeigt (nicht gespeichert), die KI erhält nur einen Platzhalter. Gedacht für Daten, die nie an die KI dürfen (z. B. HR-Daten).
- Exceptions im Werkzeug werden abgefangen und als Fehlertext an die KI gegeben (bei `DisplayOnly` ohne Details, die stehen im Protokoll).

**Wichtig:** Host-Regeln (Bestätigung, `DisplayOnly`) gelten nur für Aufrufe **durch die KI**. Klicks des Nutzers in der Plugin-Ansicht liegen vollständig in der Verantwortung des Plugins, der Host fragt dort nicht nach. Bietet das Plugin der KI bewusst **kein** Werkzeug für folgenreiche Aktionen an (z. B. Freigeben), sondern nur lesende oder vorbereitende, bleibt die eigene strengere Logik des Plugins die einzige Instanz.

### Ansicht (`IPluginView`)

`Title`, `Glyph` (ein Zeichen der Schriftart *Segoe Fluent Icons*, z. B. `"\uE8F1"`), `CreateContent()` (liefert das WPF-Control, UI-Thread, einmal pro Laden) und `Navigate(target)` (Sparky oder das Plugin verweist auf ein Element, z. B. eine Antrags-ID). Sparky öffnet Ansichten mit dem Host-Werkzeug `plugins_open_view`. Schlägt `CreateContent` fehl, zeigt der Host einen Platzhalter mit der Meldung und „Neu laden“.

Ansichten sind WPF-Controls im selben Fenster. Unbehandelte Ausnahmen in Ereignishandlern der Ansicht kann der Host nicht abfangen: dort selbst `try/catch` verwenden.

### Hintergrund-Browser (`IPluginBrowser`)

```csharp
await using var browser = await host.CreateBackgroundBrowserAsync(ct);
await browser.NavigateAsync("https://…", ct);
var json = await browser.RunScriptAsync("const r = await fetch(args.url, { credentials: 'include' }); return await r.json();", """{"url":"…"}""", ct);
var file = await browser.DownloadAsync(url, ct);
```

Der Browser nutzt dasselbe Profil wie der sichtbare Browser (gleiche Logins, Windows-/Entra-SSO), stört aber nicht den Tab des Nutzers. `RunScriptAsync` führt den Text als Rumpf von `async (args) => { … }` aus und liefert das Ergebnis als JSON. Verlangt eine Seite eine Anmeldung, kann das Plugin den Browser mit `ShowAsync()` in einem Fenster zeigen und danach mit `HideAsync()` wieder verbergen.

## Bestehende WPF-Anwendung zum Plugin machen

Ziel: die Anwendung bleibt eigenständig lauffähig, das Plugin ist ein dünner Adapter auf dieselbe Fachlogik.

1. **UI auslagern.** Views/ViewModels der Anwendung in eine Klassenbibliothek (`<App>.UI`, `net8.0-windows`, WPF) verschieben. Die Exe referenziert sie weiterhin. Alles, was die Exe-Klasse `App` voraussetzt (Ressourcen, `Application.Current`-Zugriffe, Dialoge), ersetzen oder als Parameter hereinreichen. Ressourcen als `ResourceDictionary` in der Bibliothek ablegen und beim Erzeugen der Ansicht in deren `Resources` einbinden (nicht in `Application.Current.Resources` schreiben).
2. **Plugin-Projekt anlegen** (`<App>.Plugin`, siehe „Projekt einrichten“) mit Referenz auf Fachlogik und UI-Bibliothek, `plugin.json`, Klasse `IPlugin`.
3. **Browser ersetzen.** Wo die Anwendung selbst ein WebView2 erzeugt, eine kleine Abstraktion in der Fachlogik einführen (z. B. `IPageSession` mit „navigieren“, „Skript ausführen“, „herunterladen“). Die Exe implementiert sie mit ihrem WebView2, das Plugin mit `IPluginBrowser`.
4. **Werkzeuge festlegen.** Nur lesende und vorbereitende Werkzeuge für die KI anbieten. Daten, die nie zur KI dürfen: `DisplayOnly` oder gar kein Werkzeug. Folgenreiche Aktionen nur über die Ansicht.
5. **Daten und Parallelbetrieb.** Soll das Plugin dieselben Einstellungen/Protokolle wie die Exe nutzen, den vorhandenen Ordner weiterverwenden und eine **Einzelinstanz-Sperre** (benannter Mutex) in Exe **und** Plugin einbauen, damit beide nie gleichzeitig arbeiten. Neue Plugins nutzen `host.DataDirectory`.
6. **Badge** über `SetBadge` setzen, z. B. nach jeder Aktualisierung der Liste.
7. **Tests.** Fachlogik wie bisher testen. Zusätzlich: Plugin-Ordner bauen, in einen Test-Datenordner legen und die App mit `--smoke-test <Ergebnisdatei>` und `MYSMARTWORKSPACE_DATA_DIR` starten (Beispiel: `03-App\tests\MySmartWorkSpace.E2E.Tests\PluginE2ETests.cs`).
8. **Paketieren.** Ausgabeordner des Plugins (ohne `MySmartWorkSpace.Plugin.Abstractions.dll`) mit `plugin.json` als ZIP weitergeben. Installieren: Ordner nach `%LOCALAPPDATA%\mySmartWorkSpace\plugins\<id>\` entpacken, App neu starten.

### Checkliste Datenschutz und Sicherheit

- [ ] Kein Werkzeug führt eine folgenreiche Aktion aus, die das Plugin nicht selbst streng absichert (Bestätigung, Nachprüfung, Protokoll).
- [ ] Vertrauliche Inhalte (HR, Gehälter, …) laufen nie über ein Werkzeug mit `ResultVisibility.Model`.
- [ ] Fehlermeldungen von Werkzeugen enthalten keine vertraulichen Inhalte.
- [ ] Keine Zugangsdaten im Plugin-Ordner oder im Protokoll; Logins laufen über SSO bzw. das Browser-Profil.
- [ ] Das Plugin schreibt nur in `host.DataDirectory` (oder seinen bisherigen eigenen Datenordner), nicht in den Plugin-Ordner.

## Fehlersuche

| Meldung in der Plugin-Übersicht | Ursache |
|---|---|
| `plugin.json fehlt` / `ist kein gültiges JSON` | Manifest fehlt oder ist fehlerhaft |
| `… Plugin-Schnittstelle 1.x gebaut, diese App unterstützt …` | Abstractions-Version passt nicht; Plugin oder App aktualisieren |
| `enthält mehrere IPlugin-Klassen` | `entryType` im Manifest setzen |
| `muss Task<string> zurückgeben` | Werkzeug-Delegate hat einen anderen Rückgabetyp (bei `async` ohne Rückgabewert wird `Task` abgeleitet) |
| `… Typen … lassen sich nicht lesen (fehlt eine Abhängigkeit …)` | eigene Abhängigkeit oder `.deps.json` fehlt im Plugin-Ordner (`EnableDynamicLoading`) |
| `Die Initialisierung dauerte länger als 30 Sekunden` | `InitializeAsync` zu langsam; Arbeit in den Hintergrund verlagern |

Details und Stack-Traces stehen immer in `plugins.log`.

## Grenzen von Version 1

Kein Hot-Reload, keine Signierung/Aktivierungsabfrage, keine Plugins in eigenen Prozessen, kein KI-Dienst des Hosts, keine Chat-Karten und kein Tray-Hinweis durch Plugins. Unbehandelte Ausnahmen auf eigenen Threads eines Plugins können die App beenden (gleicher Prozess).
