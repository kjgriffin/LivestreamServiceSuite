# Slide Creator Import Service - Architecture & Workflow Guide

> **Purpose**: This document provides a comprehensive reference for understanding how Slide Creator manages the project lifecycle, imports Lutheran Service Builder (LSB) HTML exports, transforms them into Xenon automation scripts, and manages the resulting project with assets and source code. This is essential for understanding how to support iterative re-importing with awareness of previous imports and active edits.

---

## Table of Contents

1. [High-Level Architecture](#high-level-architecture)
2. [Project Lifecycle Overview](#project-lifecycle-overview)
3. [The Import Pipeline](#the-import-pipeline)
4. [Core Data Structures](#core-data-structures)
5. [Asset Management System](#asset-management-system)
6. [Source Code Management](#source-code-management)
7. [Xenon Compilation & Rendering](#xenon-compilation--rendering)
8. [Project Save/Load (TrustySave)](#project-saveload-trustysave)
9. [Configuration via LSBImportOptions](#configuration-via-lsbimportoptions)
10. [Extension Points & Modification Guide](#extension-points--modification-guide)
11. [Key Design Patterns](#key-design-patterns)
12. [File Reference Map](#file-reference-map)
13. [Iterative Re-Import (Approved Design & Status)](#iterative-reimport-approved-design--status)

---

## High-Level Architecture

```
┌─────────────────────────────────────────────────────────────────┐
│                    Slide Creator Application                     │
│              (WPF Desktop Application - MainWindow)              │
└────────────────────────────┬────────────────────────────────────┘
                             │
                             ▼
┌─────────────────────────────────────────────────────────────────┐
│  IMPORT ENTRY POINT: ClickImportService()                        │
│  ───────────────────────────────────────────────────────────────│
│  • Opens file dialog for LSB HTML file                          │
│  • Creates/initializes LSBImportOptions                         │
│  • Triggers NewProject() if starting fresh                      │
│  • Orchestrates the full import pipeline                        │
└──────────────────────────┬──────────────────────────────────────┘
                           │
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│  PHASE 1: LSB Parser (LutheRun)                                 │
│  ───────────────────────────────────────────────────────────────│
│  • ParseHTML() - AngleSharp DOM parsing of LSB HTML             │
│  • Serviceify() - Transform & normalize service elements        │
│  • CompileToXenon() - Generate Xenon automation script          │
│  • Output: Xenon text + Extra file contents                     │
└──────────────────────────┬──────────────────────────────────────┘
                           │
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│  PHASE 2: Asset Loading                                         │
│  ───────────────────────────────────────────────────────────────│
│  • LoadWebAssets() - Download hymn images, reading content      │
│  • Callback: _proj.CreateImageAsset() for each image            │
│  • Assets grouped by source (LSB, User, Xenon.Core, etc.)       │
└──────────────────────────┬──────────────────────────────────────┘
                           │
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│  PHASE 3: Project Integration                                   │
│  ───────────────────────────────────────────────────────────────│
│  • Xenon text → _proj.SourceCode (main.xenon)                   │
│  • OR → ExtraSourceFiles["LSBImport.xenon"] (if ImportToNewFile)│
│  • Extra files → _proj.ExtraSourceFiles dictionary              │
│  • Assets → _proj.Assets list                                   │
│  • UI refresh: ShowProjectAssets(), UpdateEditorTreeView()      │
└──────────────────────────┬──────────────────────────────────────┘
                           │
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│  PHASE 4: Xenon Build Service                                   │
│  ───────────────────────────────────────────────────────────────│
│  • CompileProjectAsync() - Parse Xenon source to Slide objects  │
│  • RenderProjectAsync() - Render slides to RenderedSlide        │
│  • Output: List<RenderedSlide> for preview/export               │
└──────────────────────────┬──────────────────────────────────────┘
                           │
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│  OUTPUT: Project with Xenon Code + Assets + Rendered Slides     │
│              (Editable, Saveable, Exportable)                    │
└─────────────────────────────────────────────────────────────────┘
```

---

## Project Lifecycle Overview

### Project States

The `ProjectState` enum tracks the lifecycle:
```csharp
public enum ProjectState
{
    NewProject,    // Fresh project created
    Saving,        // In the process of saving
    Saved,         // Successfully saved
    Dirty,         // Unsaved changes
    LoadError,     // Error during load
}
```

### Action States

The `ActionState` enum tracks operations:
```csharp
public enum ActionState
{
    Ready,                    // Idle
    Building,                 // Compiling Xenon
    SuccessBuilding,          // Compilation successful
    ErrorBuilding,            // Compilation failed
    Exporting,                // Exporting slides
    SuccessExporting,         // Export successful
    ErrorExporting,           // Export failed
    Saving,                   // Saving project
    Downloading,              // Downloading assets
    SuccessBuilding_HotReloading, // Hot reload available
}
```

### New Project Creation

**Location**: `SlideCreater/MainWindow.xaml.cs:NewProject()`

```csharp
private async Task NewProject()
{
    if (dirty)
    {
        bool saved = await CheckSaveChanges();
        if (!saved) return;
    }
    dirty = false;
    slidelist.Items.Clear();
    previews.Clear();
    ClearProjectAssetsView();
    FocusSlide.Clear();
    _proj?.CleanupResources();
    _proj = new Project(true);  // ← Creates temp folder for assets
    _editorTabManager.RefreshAllTextViews();
    ShowProjectAssets();
    SetupLayoutsTreeVew();
    UpdateEditorTreeView();
    ProjectState = ProjectState.NewProject;
    ActionState = ActionState.Ready;
    UpdateErrorReport(new List<XenonCompilerMessage>());
}
```

**Key Points**:
- Creates `Project(true)` which initializes a temp folder for assets
- Default assets are loaded (Xenon.Core built-in assets)
- Layout manager loads default layouts
- Editor tab manager opens `main.xenon` by default

---

## The Import Pipeline

### Entry Point: `ClickImportService()`

**Location**: `SlideCreater/MainWindow.xaml.cs:1293`

The main import workflow:

```csharp
private async void ClickImportService(object sender, RoutedEventArgs e)
{
    await NewProject();  // ← Start with clean project
    OpenFileDialog ofd = new OpenFileDialog();
    ofd.Title = "Import from save of Lutheran Service Bulletin";
    ofd.Filter = "LSB Service (*.html,*.htm)|*.html;*.htm";
    if (ofd.ShowDialog() == true)
    {
        ActionState = ActionState.Building;
        LSBParser parser = new LSBParser();
        parser.LSBImportOptions = options;
        
        // Configure themes if needed
        if (options.UseThemedCreeds || options.UseThemedHymns)
        {
            var tmp = IProjectLayoutLibraryManager.GetDefaultBundledLibraries();
            options.Macros = IProjectLayoutLibraryManager.GetDefaultBundledLibraries()
                                                         .FirstOrDefault(x => x.LibName == options.ServiceThemeLib)?.Macros 
                                                         ?? new Dictionary<string, string>();
        }
        
        // PHASE 1: Parse HTML
        await parser.ParseHTML(ofd.FileName);
        
        // PHASE 2: Serviceify (transform elements)
        parser.Serviceify(options);
        
        // PHASE 3: Compile to Xenon
        parser.CompileToXenon();
        
        // PHASE 4: Load assets
        ActionState = ActionState.Downloading;
        await parser.LoadWebAssets(_proj.CreateImageAsset);
        
        MarkDirty();
        ShowProjectAssets();
        ActionState = ActionState.Ready;
        
        // PHASE 5: Integrate into project
        if (options.ImportToNewFile)
        {
            AddXenonFileToProj("LSBImport.xenon", parser.XenonText);
        }
        else
        {
            _proj.SourceCode = parser.XenonText;
            _editorTabManager.RefreshAllTextViews();
            _editorTabManager.OpenEditorWindowForFile("main.xenon", SourceEditorTabManager.SourceFileType.XENON);
        }
        
        // Add extra files
        foreach (var extrafile in parser.ExtraFileContents)
        {
            AddXenonFileToProj(extrafile.Key, extrafile.Value);
        }
    }
}
```

### The Four-Phase LutheRun Pipeline

For detailed information on the LutheRun parsing pipeline, see `LutheRun/Skill.md`. The key phases are:

1. **ParseHTML()**: DOM parsing of LSB HTML file
2. **Serviceify()**: Transform and normalize service elements
3. **CompileToXenon()**: Generate Xenon automation script
4. **LoadWebAssets()**: Download hymn images and other resources

---

## Core Data Structures

### `Project` - The Central Data Model

**Location**: `Xenon/SlideAssembly/Project.cs`

```csharp
public class Project
{
    public SlideLayout Layouts { get; set; } = new SlideLayout();
    public IProjectLayoutLibraryManager LayoutManager { get; private set; } = new XenonLayoutManager();
    public List<Slide> Slides { get; set; } = new List<Slide>();
    public Dictionary<string, List<string>> ProjectVariables = new Dictionary<string, List<string>>();
    public List<ProjectAsset> Assets { get; set; } = new List<ProjectAsset>();
    public string SourceCode { get; set; } = string.Empty;
    public string SourceConfig { get; set; } = string.Empty;
    public Dictionary<string, string> ExtraSourceFiles { get; set; } = new Dictionary<string, string>();
    public string SourceCCPUConfigFull { get; set; } = string.Empty;
    public CCPUConfig_Extended CCPUConfig { get; set; } = new CCPUConfig_Extended();
    public BMDSwitcherConfigSettings BMDSwitcherConfig { get; set; } = DefaultConfig.GetDefaultConfig();
    public XenonSuggestionService XenonSuggestionService { get; set; }
    
    private string _loadTmpPath = "";
    public string LoadTmpPath { get => _loadTmpPath; }
}
```

**Key Fields**:
- `SourceCode`: Main Xenon source code (main.xenon)
- `ExtraSourceFiles`: Additional Xenon files (keyed by filename)
- `Assets`: List of ProjectAsset objects (images, audio, video)
- `LoadTmpPath`: Temporary folder for unpacked assets
- `Slides`: Compiled slide objects (after compilation)
- `ProjectVariables`: Key-value pairs for project metadata

### `ProjectAsset` - Asset Management

**Location**: `Xenon/AssetManagment/ProjectAsset.cs`

```csharp
public class ProjectAsset
{
    public string CurrentPath { get; }  // LoadedTempPath or OriginalPath
    public string OriginalPath { get; set; }
    public string LoadedTempPath { get; set; }
    public Guid Id { get; set; }
    public string Name { get; set; }
    public string Group { get; set; } = "default";
    public string OriginalFilename { get; }
    public AssetType Type { get; set; }  // Image, Video, Audio
    public string Extension { get; set; }
    public string InternalDisplayName { get; set; }
    public string DisplayName { get; }
}
```

**Asset Groups**:
- `User`: User-added assets
- `LSB`: Assets imported from LSB service
- `Xenon.Core`: Built-in default assets
- Other custom groups as needed

### `ParsedLSBElement` - Pipeline Carrier

**Location**: `LutheRun/Parsers/DataModel/ParsedLSBElement.cs`

This is the central data structure that flows through the LutheRun pipeline. See `LutheRun/Skill.md` for detailed information.

---

## Asset Management System

### Asset Loading During Import

**Location**: `LutheRun/Parsers/LSBParser.cs:LoadWebAssets()`

```csharp
public Task LoadWebAssets(Action<Bitmap, string, string, string> addImageAsAsset)
{
    IEnumerable<IDownloadWebResource> resources = ServiceElements
        .Select(s => s?.LSBElement as IDownloadWebResource)
        .Where(s => s != null);
        
    IEnumerable<Task> tasks = resources.Select(async s =>
    {
        await s.GetResourcesFromLocalOrWeb(Path.GetDirectoryName(ServiceFileName));
        foreach (var image in s.Images)
        {
            addImageAsAsset(image.Bitmap, image.RetinaScreenURL, image.InferedName, "LSB");
        }
    });
    return Task.WhenAll(tasks);
}
```

**Key Points**:
- Elements implementing `IDownloadWebResource` can load images
- `LSBElementHymn` is the primary consumer
- Images are downloaded from URLs or loaded from local `_files` folder
- Each image is added via callback to `Project.CreateImageAsset()`

### Asset Creation in Project

**Location**: `Xenon/SlideAssembly/Project.cs:CreateImageAsset()`

```csharp
public void CreateImageAsset(Bitmap b, string sourceurl, string name, string group = "default")
{
    string tmpassetpath = System.IO.Path.Combine(LoadTmpPath, "assets", sourceurl.Split("/").Last());
    try
    {
        b.Save(tmpassetpath);
        ProjectAsset asset = new ProjectAsset()
        {
            Id = Guid.NewGuid(),
            LoadedTempPath = tmpassetpath,
            Name = name,
            OriginalPath = sourceurl,
            Type = AssetType.Image,
            Extension = System.IO.Path.GetExtension(sourceurl),
            Group = group,
        };
        Assets.Add(asset);
    }
    catch (Exception)
    {
    }
}
```

### Asset Display in UI

**Location**: `SlideCreater/MainWindow.xaml.cs:ShowProjectAssets()`

Assets are displayed in a TreeView grouped by their `Group` property:
- User group is expanded by default
- Xenon.Core group is shown last
- Each asset shows as an `AssetItemControl` with context menu options

---

## Source Code Management

### Main Source vs Extra Files

**Main Source Code** (`_proj.SourceCode`):
- Represents `main.xenon`
- Primary Xenon automation script
- Edited in the main text editor tab

**Extra Source Files** (`_proj.ExtraSourceFiles`):
- Dictionary of filename → source text
- Additional Xenon files referenced by main source
- Each gets its own editor tab
- Managed by `SourceEditorTabManager`

### Adding Xenon Files to Project

**Location**: `SlideCreater/MainWindow.xaml.cs:AddXenonFileToProj()`

```csharp
private void AddXenonFileToProj(string fname, string text)
{
    if (!_proj.ExtraSourceFiles.ContainsKey(fname))
    {
        _proj.ExtraSourceFiles[fname] = text;
        UpdateEditorTreeView();
        _editorTabManager.OpenEditorWindowForFile(fname, SourceEditorTabManager.SourceFileType.XENON);
    }
    MarkDirty();
}
```

### Editor Tab Management

**Location**: `SlideCreater/Controllers/SourceEditorTabManager.cs`

The `SourceEditorTabManager` handles:
- Opening/closing editor tabs
- Syncing editor content with project source
- Refreshing views when project changes
- Jumping to source lines from slide previews

**Key Methods**:
- `OpenEditorWindowForFile()`: Open a file in editor
- `RefreshAllTextViews()`: Sync all editors with project state
- `UpdateProjectSourceFromEditors()`: Push editor changes back to project
- `JumpToSource()`: Navigate to specific line in source file

---

## Xenon Compilation & Rendering

### Build Service Interface

**Location**: `Xenon/Compiler/XenonBuildService.cs`

```csharp
public class XenonBuildService
{
    public Project Project { get; set; }
    public List<XenonCompilerMessage> Messages { get; set; }
    
    public Task<(bool success, Project project)> CompileProjectAsync(Project proj, IProgress<int> progress);
    public Task<List<RenderedSlide>> RenderProjectAsync(Project proj, IProgress<int> progress, bool doparallel, bool fromclean);
}
```

### Compilation Workflow

**Location**: `SlideCreater/MainWindow.xaml.cs:RenderSlides()`

```csharp
private async void RenderSlides(object sender, RoutedEventArgs e)
{
    _editorTabManager.UpdateProjectSourceFromEditors();
    TryAutoSave();
    await TryFullAutoSave();
    
    builder.Messages.Clear();
    ActionState = ActionState.Building;
    
    // Compile
    var build = await builder.CompileProjectAsync(_proj, compileprogress);
    
    if (!build.success)
    {
        ActionState = ActionState.ErrorBuilding;
        return;
    }
    
    // Render
    slides = (await builder.RenderProjectAsync(build.project, rendererprogress, renderinparallel, renderclean))
        .OrderBy(s => s.Number).ToList();
    
    ActionState = ActionState.SuccessBuilding;
    UpdatePreviews();
}
```

### Hot Reload Support

**Location**: `SlideCreater/HotReloadMonitor.cs`

The hot reload system uses memory-mapped files to share rendered slides with downstream applications:

```csharp
public bool PublishReload(Project proj, List<RenderedSlide> slides)
{
    mpres = SharedMemoryRenderer.ExportSlides(proj, slides);
    PublishReady = true;
    using (var view = m_hotreloadSyncFile.CreateViewAccessor())
    {
        view.Write(0, true);
    }
    return true;
}
```

---

## Project Save/Load (TrustySave)

### Save Workflow

**Location**: `Xenon/SaveLoad/TrustySave.cs`

Projects are saved as `.trusty.zip` archives containing:
- `Readme.txt`: Version information
- `sourcecode.txt`: Main Xenon source
- `extrasource.json`: Map of extra source files
- `assets.json`: Asset metadata
- Asset files in `/assets/` folder
- `bmdconfig.json`: BMD Switcher configuration
- `ccuconfig.json`: CCU configuration

### Load Workflow

**Location**: `SlideCreater/MainWindow.xaml.cs:TrustyOpen()`

```csharp
private async Task TrustyOpen(string filename)
{
    var opened = await Xenon.SaveLoad.TrustySave.OpenTrustily(VersionInfo, filename, null, null);
    _proj = opened.project;
    
    // Load assets with progress reporting
    foreach (var assetkey in opened.assetfilemap.Keys)
    {
        var file = opened.assetfilemap[assetkey];
        var tmpassetpath = System.IO.Path.Combine(_proj.LoadTmpPath, file);
        var assetgroup = opened.assetgroups.GetValueOrDefault(assetkey, "default");
        
        ProjectAsset asset = new ProjectAsset()
        {
            Id = Guid.NewGuid(),
            Name = assetkey,
            OriginalPath = file,
            LoadedTempPath = tmpassetpath,
            Type = DetermineAssetType(file),
            Group = assetgroup,
        };
        _proj.Assets.Add(asset);
    }
    
    ShowProjectAssets();
    UpdateEditorTreeView();
}
```

---

## Configuration via LSBImportOptions

**Location**: `LutheRun/Parsers/LSBImportOptions.cs`

The `LSBImportOptions` class controls import behavior:

### Key Configuration Categories

#### Import Behavior
- `ImportToNewFile`: Import to separate file vs main.xenon
- `InferPostset`: Auto-assign camera postsets
- `UseUpNextForHymns`: Show "Up Next" panels for hymns

#### Content Parsing
- `UseComplexReading`: Use complex reading parser
- `FullPackageReadings`: Include full reading text with titles
- `UseResponsiveLiturgy`: Parse responsive liturgy
- `ReadingTextNIVOverride`/`ReadingTextESVOverride`: Bible translation

#### Automation Features
- `UsePIPHymns`: Picture-in-Picture for hymns
- `RunPIPHymnsLikeAProWithoutStutters`: Advanced PIP mode
- `UsePIPCreeds`: PIP mode for creeds
- `WrapConsecuitivePackages`: Group consecutive elements

#### Service Structure
- `UseCopyTitle`: Generate title page
- `UseMk2CopyTitle`: Modern title format
- `UseTitledEnd`: End title page
- `RemoveEarlyServiceSpecificElements`: Filter 8:30 content

#### Theming
- `UseThemedHymns`/`UseThemedCreeds`: Apply liturgical colors
- `InferSeason`: Auto-detect season from date
- `ServiceThemeLib`: Theme library name
- `Macros`: Custom theme variables

#### Camera Planning
- `FlightPlanning`: Enable camera automation
- `PlannedCameras`: Which cameras to include
- `PilotCamIdMap`: Camera ID mappings
- `PilotPresetMap`: Camera preset mappings

---

## Extension Points & Modification Guide

### Adding Support for Iterative Re-Import

> **Note (2026-11-05):** Re-import is no longer speculative — an approved design now exists. See [Iterative Re-Import (Approved Design & Status)](#iterative-reimport-approved-design--status) below and `feature-implementation-plan.md` (repo root) for the normative spec. The engine is UI-free in `LutheRun\ReImport\`; SlideCreater hosts only the WPF UI, the project write path, backup/restore, and the compile gate.

### Adding New Asset Types

1. Extend `AssetType` enum in `Xenon/AssetManagment/AssetType.cs`
2. Add handling in `AddAssetsFromPaths()` in MainWindow.xaml.cs
3. Update asset type detection regex patterns

### Adding New Import Options

1. Add property to `LSBImportOptions.cs` with `[BoolSetting]` attribute
2. Update `LSBElementFilter` if filtering new element type
3. Modify `Serviceifier.cs` pipeline if needed
4. Add UI controls in import dialog

---

## Key Design Patterns

### Fluent Pipeline Pattern

The LutheRun serviceification pipeline uses extension methods:

```csharp
ServiceElements = Serviceifier
    .NormalizeHeaddingsToCaptions(ServiceElements, options)
    .MarkCommunionHymns(options)
    .StripEarlyServiceOnly(options)
    .Filter(options)
    .ExpandifyElements(options)
    .AddAdditionalInferedElements(options)
    .AddExtraElements(options)
    .Filter(options)
    .PlanFlight(options);
```

### Strategy Pattern for Element Generation

Each `ILSBElement` implements `XenonAutoGen()` for self-generation.

### Context Propagation

`ParsedLSBElement` carries all metadata through the pipeline.

### Editor-Project Sync Pattern

`SourceEditorTabManager` maintains bidirectional sync between editors and project state.

---

## File Reference Map

| Component | Location |
|---|---|
| **Main Window** | `SlideCreater/MainWindow.xaml.cs` |
| **Import Entry** | `SlideCreater/MainWindow.xaml.cs:ClickImportService()` |
| **Project Model** | `Xenon/SlideAssembly/Project.cs` |
| **Asset Model** | `Xenon/AssetManagment/ProjectAsset.cs` |
| **Editor Manager** | `SlideCreater/Controllers/SourceEditorTabManager.cs` |
| **LSB Parser** | `LutheRun/Parsers/LSBParser.cs` |
| **Serviceifier** | `LutheRun/Serviceifier.cs` |
| **Xenon Generator** | `LutheRun/Generators/XenonGenerator.cs` |
| **Import Options** | `LutheRun/Parsers/LSBImportOptions.cs` |
| **Build Service** | `Xenon/Compiler/XenonBuildService.cs` |
| **Save/Load** | `Xenon/SaveLoad/TrustySave.cs` |
| **Hot Reload** | `SlideCreater/HotReloadMonitor.cs` |
| **LutheRun Skill** | `LutheRun/Skill.md` |

---

## Iterative Re-Import (Approved Design & Status)

> **Status (2026-11-05):** Design approved — this section supersedes the earlier speculative "Future Considerations". See `feature-implementation-plan.md` (repo root) for the full normative spec, including §10 decisions (confirmed 2026-11-05). Phase 0 is complete: marker inertness proven (W0.1), core type skeleton compiled (W0.2), marker form finalized (W0.3).

### How It Works

Re-import re-runs the LutheRun pipeline against a *new* LSB HTML export of the same service and **merges** the result into the existing project, preserving user edits:

1. **Provenance markers** (design D1): every generated element chunk is wrapped in `/// @lsb-import v1 …` / `/// @lsb-import /v1 …` comment pairs (grammar: plan §6.1; emitter sanitization: plan §D1). Markers are inert Xenon comments — **proven by the W0.1 spike** (`LutheRunTests\ReImport\LSBImportMarkerInertnessTests.cs`): marker-wrapped and plain sources produce identical compiled results (same success, slide count, `Slide.Hash()` multisets, and (ErrorName, Level) diagnostics).
2. **Import snapshot** (design D3, **mechanism A**): stored inside the `.trusty.zip` as reserved `xtra/*` entries carried by `Project.ExtraMetadata` and round-tripped explicitly by `TrustySave`:
   - `xtra/lsbimport.json` — element/region/options index (schema v1)
   - `xtra/lsbimport-base.xenon` — verbatim base text for the 3-way merge

   The round-trip is required because `SaveTrustily` writes a **fresh archive** (`FileMode.Create`) and would otherwise drop in-zip entries on every save; the load side is safe on all builds (unknown zip entries are ignored). Old builds that save simply lose the snapshot — re-import degrades to *blocked*, never corrupts.
3. **Element identity** (design D2): a deterministic per-element fingerprint (sha1 over canonical type-specific attributes + intra-type index), stable across runs. Alignment: exact fingerprint → LCS fallback with a similarity ≥ 0.7 tie-break (flagged `identityGuess` so the UI can un-associate a guessed match).
4. **Three-way diff** — 7-way classification per chunk: `UNCHANGED` / `GENERATED_UPDATED` / `USER_EDITED` / `CONFLICT` / `ADDED` / `REMOVED` / `USER_OWNED`.
5. **Merge** (Phases 3–4): rebuild text in new order, refresh markers, preserve user-owned (unmarked) regions verbatim, add/replace assets, mandatory compile-check gate, pre-merge backup zip with session-scoped restore.

### SlideCreater Responsibilities (Phase 4)

| Concern | Design |
|---|---|
| Re-import entry point | New WPF dialog — UI lives in SlideCreater only; the engine is UI-free in `LutheRun\ReImport\` (tested in `LutheRunTests`) |
| Project write path | **Replace-in-`ExtraSourceFiles`** semantics (the skip-if-exists guard at `MainWindow.xaml.cs:2384` must NOT be reused), `MarkDirty`, `RefreshAllTextViews` |
| Assets | Add/replace via `Project.CreateImageAsset`; orphans **reported only, never auto-deleted**; replaced assets restorable from the pre-merge backup (v1) |
| Safety | Pre-merge backup zip; session-scoped "Restore pre-reimport state"; mandatory compile gate with rollback; re-import runs as a background `Task` with a fresh `LSBParser` (static `elementID` guarded by a global lock) and an immutable `OptionsSnapshot` |
| Blocking rules | Projects without a snapshot (pre-feature imports) → re-import blocked, no re-baselining; element-count-changing options are pre-warned before merge |

### Key Decisions (plan §10, confirmed 2026-11-05)

- **Storage** = mechanism A (in-zip `xtra/*` via `Project.ExtraMetadata`), not a sidecar file.
- **Provenance** = `/// @lsb-import` comment markers (not an out-of-band line map — line numbers rot the moment the user edits).
- **User-owned regions** (unmarked text) are preserved verbatim, never auto-replaced; user-edited system regions are flagged conflicts.
- **Parallel re-import** = background task, fresh parser instance, immutable options snapshot, in-memory asset staging.

### Phase Map

| Phase | Scope | Status |
|---|---|---|
| 0 | Marker inertness spike (W0.1 ✅), type skeleton (W0.2 ✅), marker form + docs (W0.3 ✅) | **Done 2026-11-05** |
| 1 | `XenonMarkerWriter` (emission hook in `XenonGenerator`), `XenonMarkerParser`, HTML fixtures | Planned |
| 2 | Fingerprinter, options snapshot, snapshot writer/reader (mechanism A), import wiring | Planned |
| 3 | Aligner, 3-way differ, asset delta resolver, report assembly (in `LutheRun\ReImport`) | Planned |
| 4 | Merge runner, SlideCreater glue, backup/restore, compile gate, WPF UI | Planned |

---

This skill file provides a comprehensive reference for understanding and modifying the Slide Creator import service. It covers the architecture, data flow, key components, extension points, and the approved iterative re-import design (Phase 0 complete as of 2026-11-05; full spec in `feature-implementation-plan.md` at the repo root).