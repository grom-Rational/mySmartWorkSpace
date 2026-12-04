# ArchitectureGraph

Gesamtübersicht der Anwendung und Plugin-Architektur aus `03-App`.

```mermaid
flowchart TB
    User[Benutzer]

    subgraph APP["MySmartWorkSpace.App · WPF · Composition Root"]
        UI["MainWindow · Chat · Sidebar · sichtbarer Browser · Plugin-Ansichten"]
        VM["MainViewModel · MVVM · Projekte · Chats · Wissen · Agent-Turns"]
        SettingsUI["SettingsWindow · App- und Plugin-Verwaltung"]
        Render["Markdown · Diagramm- und Chart-Rendering"]
        Startup["App.xaml.cs · Start-up · Verdrahtung · Shutdown"]
        Update["Velopack UpdateService"]

        UI --> VM
        UI --> SettingsUI
        VM --> Render
        Startup --> UI
        Startup --> VM
        Startup --> Update
    end

    User --> UI

    subgraph CORE["MySmartWorkSpace.Core · SDK-freie Domain und Ports"]
        Ports["Ports · IAgentPort · IBrowserSurface / IBrowserPort<br/>Persistence · IActionApproval · IUserDisplay"]
        Domain["Domain-Modelle · Projekte · Chats · Messages · Attachments"]
        Toolbox["AgentToolbox · knowledge_* · browser_*"]
        Registry["SkillRegistry · SkillContext · ISkill · AgentTool"]
        Builtins["Built-in Skills · Wissen · Browser"]
        DynamicSkills["ScriptSkills · SiteSkills"]
        RenderPolicy["Sanitizing · Render-Limits · Chart-Spec"]

        Registry --> Builtins
        Registry --> DynamicSkills
        Registry --> Toolbox
        Toolbox --> Ports
        Ports --> Domain
    end

    VM -->|"verwendet"| Ports
    Render --> RenderPolicy

    subgraph ADAPTERS["Adapter und Infrastruktur"]
        Copilot["MySmartWorkSpace.Copilot<br/>CopilotAgent · CopilotTools"]
        SDK["Microsoft.Copilot.SDK<br/>lokale Agent-Runtime"]
        Browser["App.Browser<br/>WebView2Browser · sichtbarer Browser"]
        Office["MySmartWorkSpace.Skills.Office<br/>ExcelSkill · Workbook · URL-Auflösung"]
        Repositories["File-Repositories<br/>Projekte · Chats · Wissen · Einstellungen"]

        Copilot --> SDK
        Copilot -->|"implementiert IAgentPort"| Ports
        Browser -->|"implementiert Browser-Ports"| Ports
        Repositories -->|"implementieren Persistence-Ports"| Ports
        Office --> Registry
    end

    Startup -->|"baut Registry"| Registry
    Startup --> Copilot
    Startup --> Browser
    Startup --> Repositories
    Startup --> Office
    Copilot -->|"macht Skill-Tools zu Custom Tools"| Registry

    subgraph PLUGINS["Pluginwelt · MySmartWorkSpace.PluginHost + Erweiterungen"]
        API["Plugin.Abstractions · versionierter Vertrag<br/>IPlugin · IPluginView · PluginTool · IPluginHost · IPluginBrowser"]
        Manager["PluginManager · Discovery · Manifest- und Versionsprüfung<br/>isoliertes Laden · Timeouts · Fehlerisolation · Shutdown"]
        PluginSkills["PluginSkill · PluginToolInterceptor<br/>Tool-Präfix · Freigabe · Fehlerbehandlung · DisplayOnly"]
        HostSkill["PluginsHostSkill<br/>plugins_list · plugins_open_view"]
        HostServices["PluginHostServices<br/>Host-Einstellungen · Log · Badge · OpenView · DataDirectory"]
        PluginViews["Plugin-Views und Settings<br/>Sidebar · Hauptbereich · Navigate(target)"]
        PluginBrowser["IPluginBrowserFactory<br/>gemeinsame WebView2-Umgebung · Background Browser"]
        Store["PluginStore und Katalog<br/>Share scannen · ZIP/SHA-256 prüfen<br/>Install · Update · Remove für Neustart vormerken"]
        Sample["samples/SamplePlugin<br/>Beispiel mit Tools · View · Badge · Settings"]
        Extensions["Externe Plugin-Pakete<br/>plugin.json · DLLs · eigene Abhängigkeiten"]

        Manager -->|"lädt über Vertrag"| API
        Manager --> HostServices
        Manager --> PluginSkills
        Manager --> HostSkill
        Manager --> Store
        Manager -->|"stellt Host-Tools bereit"| HostSkill
        Manager -->|"erstellt Skills aus Plugin-Tools"| PluginSkills
        PluginSkills -->|"Registrierung"| Registry
        HostSkill -->|"öffnet Plugin-Ansicht"| PluginViews
        PluginViews -->|"ViewRequested / AttachPlugins"| UI
        HostServices --> PluginBrowser
        PluginBrowser --> Browser
        Sample -. "implementiert" .-> API
        Extensions -. "implementieren" .-> API
        Sample -->|"wird vom Host geladen"| Manager
        Extensions -->|"werden vom Host geladen"| Manager
        Store -->|"installiert / aktualisiert"| Manager
    end

    Startup -->|"LoadAllAsync · AddPlugins"| Manager
    SettingsUI -->|"Katalog · Enable · Update · Remove"| Manager
    Manager -->|"PluginLoadContext isoliert DLLs"| Extensions

    subgraph STORAGE["Dateispeicher · DataLayout unter %LOCALAPPDATA%/mySmartWorkSpace"]
        ProjectFiles["projects/{id}/ · project.json · instructions.md<br/>memory/*.md · chats/{threadId}/ · Attachments · Browser-Profil"]
        CopilotFiles["copilot/ · Copilot-Sitzungszustand"]
        PluginFiles["plugins/{id}/ · Manifest und DLLs<br/>plugins.json · plugins.log"]
        PluginData["plugin-data/{id}/ · Plugin-eigene Daten"]
        SkillFiles["skills/ · globale Skills<br/>projects/{id}/skills/ · Projekt-Skills"]
    end

    Repositories --> ProjectFiles
    Copilot --> CopilotFiles
    Manager --> PluginFiles
    HostServices --> PluginData
    DynamicSkills --> SkillFiles

    PluginSource["Plugin-Quelle · Share / konfigurierter Ordner"]
    PluginSource -->|"Katalog und Pakete"| Store
    Store -->|"Staging · Aktivierung beim nächsten Start"| PluginFiles

    subgraph QUALITY["Tests und Auslieferung · 03-App"]
        UnitTests["xUnit · Core · App · Skills · PluginHost"]
        E2ETests["E2E · Smoke · Browser · Excel · Plugins · Rendering"]
        Packaging["build/package.ps1 · self-contained win-x64"]
    end

    UnitTests -. "testen" .-> CORE
    UnitTests -. "testen" .-> PLUGINS
    E2ETests -. "testen" .-> APP
    E2ETests -. "testen" .-> PLUGINS
    Packaging -. "paketiert" .-> APP
    Packaging -. "paketiert" .-> PLUGINS
```
