---
name: plugin-erstellen
description: Baut eine bestehende .NET/WPF-Anwendung zu einem mySmartWorkSpace-Plugin um oder legt ein neues Plugin an (plugin.json, IPlugin, Werkzeuge, Ansicht, Hintergrund-Browser, Tests). Verwenden, wenn der Nutzer ein Plugin für mySmartWorkSpace/Sparky erstellen, anpassen oder prüfen will.
---

# Plugin für mySmartWorkSpace erstellen

Quelle der Wahrheit ist `docs/plugins.md` im Repository mySmartWorkSpace. Lies sie zuerst vollständig. Das Beispiel `03-App/samples/SamplePlugin` zeigt alle Bausteine, `03-App/tests/MySmartWorkSpace.E2E.Tests/PluginE2ETests.cs` den Test gegen die echte App.

## Vorgehen

1. **Klären (kurz, per Rückfrage nur wenn nötig):** Welche Anwendung? Welche Funktionen soll Sparky (die KI) nutzen dürfen? Welche Daten dürfen nie zur KI? Gibt es folgenreiche Aktionen (Freigeben, Löschen, Senden)? Soll die Anwendung eigenständig lauffähig bleiben?
2. **Ziel-Zuschnitt festlegen** und dem Nutzer in wenigen Sätzen vorlegen, bevor du Code änderst:
   - Folgenreiche Aktionen nur über die Plugin-Ansicht (Klick des Nutzers, bestehende Bestätigungslogik der Anwendung bleibt), **nicht** als KI-Werkzeug.
   - Vertrauliche Inhalte: `ResultVisibility.DisplayOnly` oder gar kein Werkzeug.
   - Keine zusätzlichen Host-Abfragen für Aktionen, die die Anwendung schon selbst streng absichert.
3. **Arbeitsbranch** im Repo der Anwendung anlegen (nie direkt auf `main`).
4. **Umbau** gemäß Abschnitt „Bestehende WPF-Anwendung zum Plugin machen“ in `docs/plugins.md`: UI-Bibliothek auslagern, Plugin-Projekt (net8.0-windows, `EnableDynamicLoading`, Abstractions ohne Kopie in den Ausgabeordner), `plugin.json`, `IPlugin`, Browser-Abstraktion, Einzelinstanz-Mutex bei gemeinsamen Daten, Badge.
5. **Werkzeuge** als `PluginTool` mit `[Description]` an allen Parametern; Delegates liefern `Task<string>`; Fehlertexte ohne vertrauliche Inhalte.
6. **Prüfen:**
   - Bestehende Tests der Anwendung laufen unverändert.
   - Plugin-Ordner bauen und in eine Test-Datenumgebung legen (`MYSMARTWORKSPACE_DATA_DIR`), App mit `--smoke-test <Datei>` starten: Ergebnis `OK`, `plugins.log` enthält `[<id>] Geladen`.
   - Installationsweg prüfen: mit `build/publish-plugin.ps1 -Share <Temp-Share>` veröffentlichen und mit `MYSMARTWORKSPACE_PLUGIN_SOURCE=<Temp-Share>` testen (Beispiel: `Plugin_IsInstalledAndUpdatedFromTheShare` in `PluginE2ETests.cs`). Nie auf den echten Share veröffentlichen, ohne dass der Nutzer es verlangt.
   - Checkliste „Datenschutz und Sicherheit“ aus `docs/plugins.md` Punkt für Punkt durchgehen und das Ergebnis berichten.
   - Echte folgenreiche Aktionen **nie** in Tests oder Abnahmen ausführen (Trockenlauf-Modus der Anwendung nutzen).
7. **Anleitung korrigieren:** Stößt du beim Umbau auf Lücken oder Fehler in `docs/plugins.md`, ändere sie im selben Zug im Repo mySmartWorkSpace.
8. **Veröffentlichen (nur auf Wunsch des Nutzers):** `03-App/build/publish-plugin.ps1` (siehe `docs/plugins.md`, „Veröffentlichen (Autor)“). Anwender installieren das Plugin danach in der App mit einem Klick. Bei Anwendungen mit eigenem Release-Skript das Plugin dort mit der gleichen Version mit veröffentlichen (Vorbild: `build-installer.ps1`/`build-plugin.ps1` in FreigabeHub).

## Fallstricke

- WPF-Projekte haben `System.IO` nicht als implizites Using: bei Bedarf `<Using Include="System.IO" />`.
- `async () => { … }` ohne Rückgabewert ergibt `Task`, nicht `Task<string>`: `async Task<string> () => …` schreiben.
- Die Abstractions-DLL nicht in den Plugin-Ordner kopieren (`Private="false"`).
- Das Repo liegt teils auf Pfaden über 260 Zeichen: zum Bauen ein kurzes Laufwerk mit `subst X: <Repo>` verwenden.
