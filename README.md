# mySmartWorkSpace

[![build](https://github.com/grom-Rational/mySmartWorkSpace/actions/workflows/build.yml/badge.svg)](https://github.com/grom-Rational/mySmartWorkSpace/actions/workflows/build.yml)

Lokale Desktop-App im Stil der Claude-App mit dem Assistenten **Sparky**: Projekte, Chat-Verlauf, dauerhaftes Projektwissen und ein Browser, den du und GitHub Copilot gemeinsam bedient. Die Spezifikation steht in `01-Specifications/specification.md`.

## Starten

Voraussetzungen: .NET 10 SDK (ohne Admin im Benutzerprofil installierbar) und ein Login bei der Copilot CLI (`copilot` einmal starten und anmelden).

```powershell
cd 03-App
dotnet run --project src/MySmartWorkSpace.App
```

## Tests

```powershell
cd 03-App
dotnet test MySmartWorkSpace.slnx --filter "Category!=Live"   # Unit-, ViewModel- und Browser-/App-E2E-Tests
dotnet test MySmartWorkSpace.slnx --filter "Category=Live"    # echter Copilot (verbraucht Requests)
```

## Paket und CI

- Lokal: `03-App\build\package.ps1 -Version 1.0.0` erzeugt `03-App\artifacts\mySmartWorkSpace-1.0.0-win-x64.zip`.
- GitHub Actions (`.github/workflows/build.yml`): Tests und ZIP bei jedem Push auf `main` (ZIP als Artefakt des Laufs). Ein Tag `v*` erstellt zusätzlich ein GitHub Release mit dem ZIP.

## Bedienung

- Links: Projekt wählen oder anlegen, Chats des Projekts, gespeichertes Wissen.
- Mitte: Chat. Enter sendet, Shift+Enter fügt eine neue Zeile ein. `/remember …` speichert Wissen dauerhaft im Projekt.
- Rechts: Browser. Logins bleiben pro Projekt erhalten, Windows-SSO funktioniert automatisch.
- Daten liegen in `%LOCALAPPDATA%\mySmartWorkSpace` (Wissen als lesbare Markdown-Dateien unter `projects\<projekt>\memory`).
