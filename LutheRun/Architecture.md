Now I'll create the comprehensive skill markdown file documenting the LutheRun HTML-to-Xenon workflow:

```markdown
# LutheRun HTML-to-Xenon Pipeline - Architecture & Workflow Guide

> **Purpose**: This document provides a comprehensive reference for understanding how Lutheran Service Builder (LSB) HTML exports are parsed, transformed, and compiled into Xenon automation scripts for livestream production.

---

## Table of Contents

1. [High-Level Architecture](#high-level-architecture)
2. [The Four-Phase Pipeline](#the-four-phase-pipeline)
3. [Core Data Structures](#core-data-structures)
4. [Phase 1: HTML Parsing](#phase-1-html-parsing)
5. [Phase 2: Serviceification](#phase-2-serviceification)
6. [Phase 3: Flight Planning](#phase-3-flight-planning)
7. [Phase 4: Xenon Generation](#phase-4-xenon-generation)
8. [Element Type System](#element-type-system)
9. [Prefab System](#prefab-system)
10. [Configuration via LSBImportOptions](#configuration-via-lsbimportoptions)
11. [Extension Points & Modification Guide](#extension-points--modification-guide)
12. [Key Design Patterns](#key-design-patterns)
13. [Re-Import (Iterative Re-Import)](#re-import-iterative-re-import)

---

## High-Level Architecture

```
┌─────────────────────────────────────────────────────────────────┐
│                      INPUT: LSB HTML File                       │
│              (Lutheran Service Builder Export)                  │
└──────────────────────────┬──────────────────────────────────────┘
                           │
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│  PHASE 1: LSBParser                                             │
│  ───────────────────────────────────────────────────────────────│
│  • AngleSharp HTML DOM parsing                                  │
│  • Identify <lsb-service-element> nodes                         │
│  • Class-based dispatch (hymn, reading, liturgy, caption...)    │
│  • Recursively parse nested groups/options                      │
│  • Extract content into typed ILSBElement instances             │
│  • Wrap each in ParsedLSBElement with metadata                  │
└──────────────────────────┬──────────────────────────────────────┘
                           │
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│  PHASE 2: Serviceifier (Serviceify Pipeline)                    │
│  ───────────────────────────────────────────────────────────────│
│  • Normalize headings → captions                                │
│  • Mark communion hymns (distribution detection)                │
│  • Strip early-service-only elements (8:30 services)            │
│  • Filter by configured element types                           │
│  • Expandify: Insert anthem panels, sermon shutdowns            │
│  • Add inferred elements: Title page, copyright, liturgy off    │
│  • Insert hymn intros, reading wrappers, PIP scripts            │
│  • Assign camera postsets based on next/prev element context    │
└──────────────────────────┬──────────────────────────────────────┘
                           │
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│  PHASE 3: Flight Planning (Camera Automation)                   │
│  ───────────────────────────────────────────────────────────────│
│  • Blockify: Assign BlockType to each element                   │
│  • Assign camera requirements per block type                    │
│  • Detect conflicts (camera needed but already in use)          │
│  • Schedule camera movements at latest safe point               │
│  • Mark safe vs risky actions                                   │
└──────────────────────────┬──────────────────────────────────────┘
                           │
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│  PHASE 4: XenonGenerator                                        │
│  ───────────────────────────────────────────────────────────────│
│  • Inject seasonal macros (liturgical calendar)                 │
│  • Call XenonAutoGen() on each ParsedLSBElement                 │
│  • Attach pilot camera commands                                 │
│  • Assemble final Xenon text with proper indentation            │
│  • Output: Complete .xenon automation script                    │
└──────────────────────────┬──────────────────────────────────────┘
                           │
                           ▼
┌─────────────────────────────────────────────────────────────────┐
│                   OUTPUT: Xenon Script                          │
│              (Compiled by Xenon engine at runtime)              │
└─────────────────────────────────────────────────────────────────┘
```

---

## The Four-Phase Pipeline

### Entry Point: `LSBParser.Serviceify(LSBImportOptions options)`

The entire pipeline is triggered by a single call on the `LSBParser` instance after `ParseHTML()` has populated the raw elements:

```csharp
// LutheRun/Parsers/LSBParser.cs:57-75
public void Serviceify(LSBImportOptions options)
{
    int i = 0;
    ServiceElements = Serviceifier
        .NormalizeHeaddingsToCaptions(ServiceElements, options)
        .MarkCommunionHymns(options)
        .StripEarlyServiceOnly(options)
        .Filter(options)
        .ExpandifyElements(options)
        .AddAdditionalInferedElements(options)
        .AddExtraElements(options)
        .Filter(options)
        .Select(x => { x.ElementOrder = i++; return x; })
        .ToList()
        .PlanFlight(options);  // ← Phase 3 entry point
}
```

**Key Insight**: The pipeline is implemented as a fluent chain of extension methods on `List<ParsedLSBElement>`, each transforming the list in-place or returning a new list. This makes it easy to add, remove, or reorder pipeline stages.

---

## Core Data Structures

### `ParsedLSBElement` — The Pipeline Carrier

**Location**: `LutheRun/Parsers/DataModel/ParsedLSBElement.cs`

This is the central data structure that flows through all four phases. Every element in the service is wrapped in one of these:

```csharp
public class ParsedLSBElement
{
    public int ElementOrder { get; set; }                    // Position in service
    public ILSBElement LSBElement { get; set; }             // The typed content element
    public string Generator { get; set; }                   // Provenance trace
    public string XenonCode { get; set; }                   // Final output text
    public IEnumerable<IElement> SourceElements { get; set; } // Original HTML refs
    public IElement ParentSourceElement { get; set; }       // Parent HTML node
    public Guid Ancestory { get; set; }                     // Grouping ID
    public bool FilterFromOutput { get; set; }              // Skip in final output
    public bool AddedByInference { get; set; }              // Not from original HTML
    public bool ConsiderForServicification { get; set; }    // Include in processing
    internal BlockType BlockType { get; set; }              // Assigned by flight planner
    internal CameraUsage CameraUse { get; set; }            // Camera requirements
    public bool HasWingsForFlighPlanning { get; set; }      // Can host camera moves
    public Dictionary<string, object> OutOfBandInfo { get; set; } // Metadata
}
```

**Critical Fields for Extension**:
- `Generator`: Audit trail showing how the element was created/modified
- `OutOfBandInfo`: Flexible key-value store for passing metadata between pipeline stages
- `Ancestory`: Groups related elements (e.g., elements from the same HTML group)

### `ILSBElement` — The Content Contract

**Location**: `LutheRun/Elements/Interface/ILSBElement.cs`

All content types implement this interface:

```csharp
public interface ILSBElement
{
    string PostsetCmd { get; set; }
    string DebugString();
    string XenonAutoGen(LSBImportOptions options, ref int indentDepth, 
                       int indentSpace, ParsedLSBElement fullInfo, 
                       Dictionary<string, string> ExtraFiles);
    IElement SourceHTML { get; }
    BlockType BlockType(LSBImportOptions importOptions);
}
```

**Key Method**: `XenonAutoGen()` — This is where each element type generates its Xenon code. The method receives the full `ParsedLSBElement` context, allowing access to camera info, metadata, and configuration.

---

## Phase 1: HTML Parsing

### Entry: `LSBParser.ParseHTML(string path)`

**Location**: `LutheRun/Parsers/LSBParser.cs`

### DOM Discovery

The parser uses AngleSharp to parse the HTML, then locates the service structure:

```csharp
// Key DOM selectors:
var bulletin = document.All.Where(e => e.Id == "bulletin_surface").FirstOrDefault();
TopLevelServiceElements = bulletin.Children.First()
    .Children.First().Children.First()
    .Children.Where(e => e.LocalName == "lsb-service-element")
    .ToList();
```

### Class-Based Dispatch

The core parsing logic is in `_ParseLSBServiceElement()`, which dispatches based on HTML class attributes:

| HTML Class | Parser Method | Element Type |
|---|---|---|
| `caption` | `TryParseLSBServiceElementAsCaption` | `LSBElementCaption` |
| `heading` | Direct parse | `LSBElementHeading` |
| `hymn` | `LSBElementHymn.Parse` | `LSBElementHymn` |
| `reading` | `LSBElementReading.Parse` or `LSBElementReadingComplex.Parse` | Reading types |
| `prayer` | `_ParseLSBPrayerElement` → Prefab or Liturgy | `ExternalPrefab` / `LSBElementLiturgy` |
| `proper` | `_ParseLSBProperElement` → Prefab/Introit | Various |
| `static` | `_ParseLSBStaticElement` → Prefab or Liturgy | Various |
| `shared-role` | `_ParseLSBStaticElement` | Various |
| `option-group` | `_ParseLSBOptionGroupElement` | (recursive) |
| `group` | `_ParseLSBGroupElement` | (recursive) |
| `rite-like-group` | `_ParseLSBRiteLikeGroupElement` | (recursive) |
| *(fallback)* | `LSBElementUnknown.Parse` | `LSBElementUnknown` |

### Recursive Group Handling

Groups and option-groups are recursively parsed, with only `selected` children being processed in option-groups:

```csharp
private bool _ParseLSBOptionGroupElement(IElement element, ...)
{
    var selectedelement = element.Children
        .Where(c => c.LocalName == "lsb-service-element" 
                 && c.ClassList.Contains("selected"));
    foreach (var elem in selectedelement)
        _ParseLSBServiceElement(elem, p, parent, ...);
    return true;
}
```

### Liturgy Content Parsing

Liturgy elements have special handling for responsive content:

- **Standard mode**: Groups `lsb-responsorial` and `lsb-responsorial-continued` children into `LSBElementLiturgy`
- **Responsive mode** (`UseResponsiveLiturgy`): Parses into `LSBElementResponsiveLiturgy` with leader/congregation separation

---

## Phase 2: Serviceification

### Pipeline Stages

Each stage is an extension method on `List<ParsedLSBElement>`:

#### 1. `NormalizeHeaddingsToCaptions()`

Converts all `LSBElementHeading` elements to `LSBElementCaption` for uniform handling.

#### 2. `MarkCommunionHymns()`

Detects communion distribution segments by looking for "distribution" captions, then marks subsequent hymns with `IsCommunionHymn = true`. Also detects special hymns (Agnus Dei, Sanctus) and sets `OutOfBandInfo` flags.

#### 3. `StripEarlyServiceOnly()`

Removes elements related to 8:30 early services by checking captions/hymns for "8:30" text and filtering by `Ancestory` GUID.

#### 4. `Filter()`

Applies `LSBImportOptions.Filter` to mark elements for exclusion based on their type.

#### 5. `ExpandifyElements()`

Inserts inferred automation elements:
- Anthem intro panels before anthems
- Sermon shutdown (`#liturgyoff`) after sermon captions

#### 6. `AddAdditionalInferedElements()`

Major transformation stage that:
- Inserts title page and copyright at start
- Generates copy title from first two captions (if `UseCopyTitle`)
- Inserts `#liturgyoff` commands when transitioning out of liturgy segments
- Inserts hymn intros before hymns (via `ExternalPrefabGenerator.BuildHymnIntroSlides`)
- Wraps consecutive readings/hymns with script blocks (`ScriptedWrapper`)
- Assigns camera postsets based on lookahead at next element

**Postset Logic** (key camera automation):
```csharp
// If next element is a sermon → postset to Pulpit (or Center)
// If next element is a reading → postset to Lectern
// If next element is liturgy sung → postset to Organ
// If next element is liturgy/responsive/introit/creed → postset to Center
```

#### 7. `AddExtraElements()`

Appends sub-panel definitions if configured.

---

## Phase 3: Flight Planning

### Entry: `FlightPlanner.PlanFlight()`

**Location**: `LutheRun/Pilot/FlightPlaner.cs`

### Three-Step Process

#### 1. `Blockify()`

Assigns a `BlockType` to each element based on its `ILSBElement.BlockType(options)`:

| BlockType | Typical Elements |
|---|---|
| `LITURGY_CORPERATE` | Liturgy, ResponsiveLiturgy, Introit |
| `READING` | Reading, ReadingComplex |
| `SERMON` | Sermon captions |
| `HYMN` | Hymns |
| `HYMN_INTRO` | Hymn intro slides |
| `ANTHEM` | Anthem panels |
| `CREED` | Creed prefabs |
| `TITLEPAGE` | Title/copyright |
| `OPENING` | Opening elements |
| `UNKNOWN` | Unrecognized elements |

#### 2. `AsignCameraUseage()`

Maps each `BlockType` to camera requirements:

```csharp
// Example: Reading block
case BlockType.READING:
    cams.AddRequirement(CameraID.LECTERN, "reading");
    cams.FreeCamera(CameraID.PULPIT);
    cams.FreeCamera(CameraID.CENTER);
    cams.FreeCamera(CameraID.ORGAN);
    cams.FreeCamera(CameraID.BACK);
    break;
```

Each block type declares:
- **Required cameras**: Which cameras must be in specific presets
- **Freed cameras**: Which cameras are available for movement

#### 3. `AsignSequencialStateBasedConflicts()`

Tracks camera state across the service:
- Detects when a required camera is already in use for a different preset
- Marks conflicts as `AllConflicts` (all) or `UnResolvedConflicts` (different preset)

#### 4. `AssignCameraMovementsAtLatestPossiblePoint()`

For each element's camera requirements:
- Finds the latest preceding element that can host a camera move
- Marks as `SafeActions` if no conflict, `RiskyActions` if conflict exists
- Records which element order the camera move should happen before

---

## Phase 4: Xenon Generation

### Entry: `XenonGenerator.CompileToXenonMappedToSource()`

**Location**: `LutheRun/Generators/XenonGenerator.cs`

### Generation Process

#### 1. Header & Seasonal Macros

```csharp
// Extract service date from captions → determine liturgical season
var smreq = XenonGenerator.ApplySeasonalMacroText(fullservice);

// Inject seasonal theme variables
sb.AppendLine($"#var(\"{themeLib}@{macro.Key}\", ```{macro.Value}```)");
```

#### 2. Per-Element Generation

For each `ParsedLSBElement` (not filtered):

```csharp
// Call the element's Xenon generation method
sb.AppendLine(se.LSBElement?.XenonAutoGen(options, ref indentDepth, 
                                          indentSpace, se, extraFileContents));

// Attach pilot camera commands if any
GeneratePilotCommand(sb, ref indentDepth, indentSpace, options, se);

// Store the generated code
se.XenonCode = sb.ToString();
```

#### 3. Pilot Command Generation

If the element has camera actions:

```xenon
>>pilot{
    <0>{
        run[CENTER](FRONT)@15:FRONT;
        run[LECTERN](READING)@15:READING;
    }
}
```

Risky actions are commented out with a manual update marker:
```xenon
/// </MANUAL_UPDATE name='Flight Planner Stalled'>
//> run[ORGAN](ORGAN)@15:ORGAN;
```

---

## Element Type System

### Hierarchy

```
ILSBElement (Interface)
├── ExternalElement (Abstract Base)
│   ├── ExternalPrefab
│   ├── ScriptedWrapper
│   └── InsertTitlepage
│
├── LSBElementCaption
├── LSBElementHeading
├── LSBElementHymn
├── LSBElementLiturgy
├── LSBElementLiturgySung
├── LSBElementResponsiveLiturgy
├── LSBElementReading
├── LSBElementReadingComplex
├── LSBElementIntroit
├── LSBElementUnknown
├── LSBElementUnknownFromContent
├── LSBElementAcknowledments
└── LSBElementIsPrefab
```

### Key Element Types

#### `LSBElementHymn`
- Parses caption, subcaption, copyright
- Extracts image URLs (screen, print, retina) with inferred names
- Parses text verses (numbered stanzas, doxological verses)
- Generates either image hymns (`#stitchedimage`) or text hymns (`#texthymn`)
- Supports PIP (Picture-in-Picture) mode with script wrappers

#### `LSBElementReadingComplex`
- Parses reading title, reference, and content
- Handles responsive readings (spoken/sung responses)
- Supports full-package readings with title slides and scripts
- Can pull alternate translation text (ESV/NIV) from Concord library

#### `LSBElementCaption`
- Simple text captions (sermon, bells, prelude, anthem, etc.)
- Special handling for known caption types (bells → audio command, prelude → title slide)

#### `ExternalPrefab`
- Pre-built Xenon code blocks loaded from embedded resources
- Supports placeholder replacement (`$HYMNNAME`, `$POSTSET`, etc.)
- Can be marked as auxiliary files for separate output

---

## Prefab System

### Embedded Resources

Prefabs are stored as embedded `.txt` files in `LutheRun/PrefabBlobs/`:

| Prefab | Purpose |
|---|---|
| `Mk2CopyTitle-std.txt` | Title page with service info |
| `UpNext_HTML.txt` | Hymn intro slide |
| `commonscript-pip-hymn-auto.txt` | PIP hymn automation script |
| `commonscript-pip-reading.txt` | Reading automation script |
| `Bells.txt` | Bells audio command |
| `ApostlesCreed.txt` / `NiceneCreed.txt` | Creed text |
| `LordsPrayer.txt` | Lord's Prayer |
| `AnthemPanel.txt` | Anthem automation |
| `SermonHTML.txt` | Sermon slide |

### Loading & Injection

```csharp
// Load prefab from embedded resource
var name = Assembly.GetAssembly(typeof(ExternalPrefabGenerator))
    .GetManifestResourceNames()
    .FirstOrDefault(x => x.Contains(blobfile));

var stream = Assembly.GetAssembly(typeof(ExternalPrefabGenerator))
    .GetManifestResourceStream(name);

// Replace placeholders with actual values
prefabblob = Regex.Replace(prefabblob, Regex.Escape("$HYMNNAME"), hname);
prefabblob = Regex.Replace(prefabblob, Regex.Escape("$POSTSET"), postset);
```

---

## Configuration via LSBImportOptions

**Location**: `LutheRun/Parsers/LSBImportOptions.cs`

### Key Configuration Categories

#### Parsing Behavior
- `UseComplexReading`: Use `LSBElementReadingComplex` vs simple reading
- `UseResponsiveLiturgy`: Parse liturgy with leader/congregation separation
- `FullPackageReadings`: Include full reading text with title slides
- `ReadingTextNIVOverride` / `ReadingTextESVOverride`: Bible translation preference

#### Automation Features
- `InferPostset`: Automatically assign camera postsets
- `UsePIPHymns`: Enable Picture-in-Picture for hymns
- `RunPIPHymnsLikeAProWithoutStutters`: Advanced PIP mode
- `UsePIPCreeds`: PIP mode for creeds
- `WrapConsecuitivePackages`: Group consecutive hymns/readings

#### Service Structure
- `UseCopyTitle`: Generate title page from service captions
- `UseMk2CopyTitle`: Use modern title page format
- `UseTitledEnd`: Generate end title page
- `RemoveEarlyServiceSpecificElements`: Filter 8:30 service content

#### Flight Planning
- `FlightPlanning`: Enable camera automation planning
- `PlannedCameras`: Which cameras to include (Pulpit, Center, Lectern, Organ, Back)
- `PilotCamIdMap`: Camera ID to name mapping
- `PilotPresetMap`: Camera:preset → preset name mapping

#### Theming
- `UseThemedHymns` / `UseThemedCreeds`: Apply liturgical season colors
- `InferSeason`: Auto-detect season from service date
- `ServiceThemeLib`: Xenon theme library name
- `Macros`: Custom theme variable overrides

---

## Extension Points & Modification Guide

### Adding a New Element Type

1. **Create the element class** in `LutheRun/Elements/LSB/`:
   ```csharp
   class LSBElementNewType : ILSBElement
   {
       public string PostsetCmd { get; set; }
       public IElement SourceHTML { get; private set; }
       
       public static LSBElementNewType Parse(IElement element) { ... }
       public string DebugString() { ... }
       public BlockType BlockType(LSBImportOptions options) { ... }
       public string XenonAutoGen(LSBImportOptions options, ...) { ... }
   }
   ```

2. **Register in the parser** (`LSBParser._ParseLSBServiceElement`):
   ```csharp
   else if (element.ClassList.Contains("new-type"))
   {
       ServiceElements.Add(new ParsedLSBElement
       {
           LSBElement = LSBElementNewType.Parse(element),
           Generator = $"{parGen}; (E) => E.C:new-type",
           SourceElements = element.ItemAsEnumerable(),
           ParentSourceElement = parent,
           Ancestory = p,
       });
       return true;
   }
   ```

3. **Register in the filter** (`LSBImportOptions.LSBElementFilter`):
   ```csharp
   [BoolSetting]
   public bool NewType { get; set; } = true;
   
   // In FilteredTypes getter:
   if (NewType) elements.Add(typeof(LSBElementNewType));
   ```

4. **Add camera requirements** (`FlightPlanner.AsignCameraUseage`):
   ```csharp
   case BlockType.NEW_TYPE:
       cams.AddRequirement(CameraID.CENTER, "front");
       cams.FreeCamera(CameraID.PULPIT);
       break;
   ```

### Adding a New Prefab

1. **Create the Xenon template** in `LutheRun/PrefabBlobs/`:
   - Use `$PLACEHOLDER` syntax for values to be replaced
   - Use `$>` for indentation markers

2. **Load and inject** via `ExternalPrefabGenerator`:
   ```csharp
   var prefab = new ExternalPrefab(
       PrepareBlob("MyNewPrefab"), 
       "mytype", 
       BlockType.MY_TYPE
   ) { IndentReplacementIndentifier = "$>" };
   ```

### Adding a New Serviceification Stage

1. **Create an extension method** in `Serviceifier.cs`:
   ```csharp
   public static List<ParsedLSBElement> MyNewStage(
       this List<ParsedLSBElement> service, 
       LSBImportOptions options)
   {
       // Transform the service list
       return transformedService;
   }
   ```

2. **Insert into the pipeline** (`LSBParser.Serviceify`):
   ```csharp
   ServiceElements = Serviceifier
       .NormalizeHeaddingsToCaptions(ServiceElements, options)
       .MyNewStage(ServiceElements, options)  // ← Add here
       .MarkCommunionHymns(options)
       // ... rest of pipeline
   ```

### Adding Camera Presets

1. **Update the maps** in `LSBImportOptions`:
   ```csharp
   public Dictionary<string, string> PilotPresetMap { get; set; } = new()
   {
       ["center:newpreset"] = "NEW-PRESET",
       // ...
   };
   ```

2. **Update block requirements** in `FlightPlanner.AsignCameraUseage`:
   ```csharp
   case BlockType.MY_BLOCK:
       cams.AddRequirement(CameraID.CENTER, "newpreset");
       break;
   ```

---

## Key Design Patterns

### Fluent Pipeline Pattern

The serviceification pipeline uses extension methods chained together, making it easy to:
- Add new transformation stages
- Reorder stages
- Skip stages based on configuration

### Strategy Pattern for Element Generation

Each `ILSBElement` implements `XenonAutoGen()`, allowing different element types to generate their own Xenon code with full access to context.

### Prefab Template Pattern

Embedded resources with placeholder replacement enable reusable Xenon code blocks without hardcoding.

### Context Propagation

The `ParsedLSBElement` carries all metadata through the pipeline, allowing later stages to make decisions based on earlier analysis (e.g., flight planning uses block types assigned in serviceification).

### Out-of-Band Metadata

The `OutOfBandInfo` dictionary on `ParsedLSBElement` allows passing arbitrary metadata between pipeline stages without modifying the core data structure.

---

## Re-Import (Iterative Re-Import)

> **Status (2026-11-05):** Design approved — see `feature-implementation-plan.md` (repo root) for the full normative spec. Phase 0 complete: marker inertness proven (W0.1), core type skeleton compiled (W0.2), marker form finalized against `MANUAL_UPDATE` tooling (W0.3).

LutheRun produces the base artifacts for iterative re-importing an LSB worship service: the provenance markers emitted into the Xenon text (Phase 1) and the UI-free re-import engine types in `LutheRun\ReImport\` (Phases 2–3). SlideCreater hosts the WPF UI and the project write path (Phase 4) — see `SlideCreater/Architecture.md`.

### Provenance Markers (design D1; normative grammar in plan §6.1)

Every generated element chunk is wrapped in a start/end marker pair:

```xenon
/// @lsb-import v1 id="el-0007" type="LSBElementHymn" block="HYMN" order="12" inf="false" src="a1b2c3d4e5f60718" gen="HymnParser; (E) => E has <Caption>"
image "Hymn_491_O Lord_0_7"
#caption ...
/// @lsb-import /v1 id="el-0007"
```

Rules:

- **Grammar (strict, machine-checked)**: start marker = `/// @lsb-import v1` + space-separated `key="value"` pairs; end marker = `/// @lsb-import /v1 id="…"` (id only). Start-marker keys: `id` (required), `type`, `block`, `order`, `inf` (inferred), `src` (first 16 hex chars of the source-HTML fingerprint), `gen` (Generator string, sanitized; >120 chars truncated to a hash — the full string lives in the snapshot).
- **Value sanitization**: no quotes, no newlines, and **no `/*` or `*/`** in any value. `StripComments` (`Xenon/Compiler/Lexer.cs:185–266`) processes block comments *before* single-line comments, so a stray `/*` or `*/` inside a marker value would open/terminate a block comment and swallow real code that follows.
- **Coexistence with `MANUAL_UPDATE`**: existing tooling emits `/// </MANUAL_UPDATE name='…'>` single-line comments, detected by the regex in `XMLErrorGenerator.cs:18`. The `@lsb-import` prefix is token-disjoint from that regex — W0.1 verified that MANUAL_UPDATE lines are still detected identically with or without markers.
- **Inertness (proven, W0.1)**: `LutheRunTests\ReImport\LSBImportMarkerInertnessTests.cs` proves plain vs. marker-wrapped sources compile to identical results (same success, same slide count, same `Slide.Hash()` multiset, same (ErrorName, Level) diagnostic multiset).
- **Source of truth**: markers define chunk boundaries in the live text; the JSON snapshot is only an *index*. If a user deletes or edits markers, the parser degrades gracefully — unmarked text becomes a single user-owned region (`sys:user`) and is never auto-replaced.
- **Versioning**: `v1` lets future parsers recognize unknown versions and skip them rather than corrupt.
- **System regions**: non-element regions (header comment, seasonal `#var` macros, `#scope` open/close, `>>pilot{…}` flight-plan block, `MANUAL_UPDATE` boilerplate) get system IDs `sys:header`, `sys:seasonal`, `sys:pilot`, `sys:scope-open`, `sys:scope-close`, `sys:boilerplate:n` and are diffed like chunks (a user-edited system region is a flagged conflict).

### Element Identity (design D2)

Element identity across runs is a **deterministic fingerprint**: `sha1(type.SimpleName | canonical(caption) | canonical(subcaption) | canonical(referenceOrTitle) | intraTypeIndex)` — not the unstable per-run `ElementOrder` (sequence number) or `Ancestory` (per-run Guid). The differ aligns BASE ↔ THEIRS elements by exact fingerprint match, falling back to LCS sequence alignment with a similarity ≥ 0.7 tie-break (flagged `identityGuess`). Unmatched on either side → `ADDED` (only in THEIRS) or `REMOVED` (only in BASE).

### Re-Import Engine Types (W0.2 skeleton, `LutheRun\ReImport\`)

UI-free core (classic classes, tested in `LutheRunTests`):

| Type | Role |
|---|---|
| `ChunkClassification` | 7-way chunk classification: `UNCHANGED`, `GENERATED_UPDATED`, `USER_EDITED`, `CONFLICT`, `ADDED`, `REMOVED`, `USER_OWNED` |
| `ImportChunk` | A text chunk with marker/identity/diff fields (extends the `XenonChunkMappedToSource` shape) |
| `ImportSnapshot` | The `xtra/lsbimport.json` document (elements, regions, options, source HTML); `FormatVersion` (const `CurrentFormatVersion` = 1) |
| `OptionsSnapshot` / `OptionsDelta` | Immutable `[BoolSetting]` options capture + delta |
| `ReImportResult` / `StagedAsset` | Engine outcome + in-memory staged asset payloads |
| `ReImportDiffReport` | User-facing diff report (element diffs, chunk decisions, hunks, asset deltas) |

### Snapshot Storage — Mechanism A (design D3)

The import snapshot lives **inside the `.trusty.zip`** as reserved `xtra/*` entries, carried by `Project.ExtraMetadata` (`Dictionary<string,string>`, base64 values) that `TrustySave` round-trips explicitly:

- `xtra/lsbimport.json` — element/region/options index (schema v1, plan §6)
- `xtra/lsbimport-base.xenon` — verbatim base Xenon text for the 3-way merge

The round-trip is required: `SaveTrustily` (`TrustySave.cs:454–455`) creates a **fresh archive** (`FileMode.Create`) and would otherwise silently drop in-zip entries on every save; the load side is safe on all builds (unknown zip entries are ignored). Old builds that save simply lose the snapshot — re-import degrades to *blocked* (no snapshot), never corrupts.

### Phase Map

| Phase | LutheRun scope | Status |
|---|---|---|
| 0 | Inertness spike (W0.1 ✅), type skeleton (W0.2 ✅), marker form + docs (W0.3 ✅) | **Done 2026-11-05** |
| 1 | `XenonMarkerWriter` (hook in `XenonGenerator.CompileToXenonMappedToSource`, `EmitProvenance` flag), `XenonMarkerParser`, HTML fixtures | Planned |
| 2 | `ElementFingerprinter`, `OptionsHasher`, snapshot writer/reader (mechanism A), import wiring | Planned |
| 3 | `ChunkAligner`, `ThreeWayChunkDiffer`, `AssetDeltaResolver`, report assembly + engine test suite | Planned |
| 4 | (SlideCreater) merge runner, project write path, backup/restore, compile gate, WPF UI | Planned |

---

## File Reference Map

| Component | Location |
|---|---|
| **Parser** | `LutheRun/Parsers/LSBParser.cs` |
| **Serviceifier** | `LutheRun/Serviceifier.cs` |
| **Flight Planner** | `LutheRun/Pilot/FlightPlaner.cs` |
| **Xenon Generator** | `LutheRun/Generators/XenonGenerator.cs` |
| **Data Model** | `LutheRun/Parsers/DataModel/ParsedLSBElement.cs` |
| **Element Interface** | `LutheRun/Elements/Interface/ILSBElement.cs` |
| **Element Types** | `LutheRun/Elements/LSB/LSBElement*.cs` |
| **Prefabs** | `LutheRun/Elements/ExternalPrefab.cs` |
| **Prefab Generator** | `LutheRun/Elements/ExternalPrefabGenerator.cs` |
| **Prefab Blobs** | `LutheRun/PrefabBlobs/*.txt` |
| **Scripted Wrappers** | `LutheRun/Elements/ScriptedWrapper.cs` |
| **Camera Tracking** | `LutheRun/Pilot/CameraUsage.cs`, `LutheRun/Pilot/CamsUseTracker.cs` |
| **Configuration** | `LutheRun/Parsers/LSBImportOptions.cs` |
| **Re-Import Engine** | `LutheRun/ReImport/*.cs` |
| **Re-Import Tests** | `LutheRunTests/ReImport/LSBImportMarkerInertnessTests.cs` |

---

## Common Debugging Tips

1. **Trace element provenance**: Check the `Generator` field on `ParsedLSBElement` to see how an element was created/modified
2. **Check filter status**: Elements marked `FilterFromOutput = true` will not appear in Xenon output
3. **Camera conflicts**: Check `CameraUse.UnResolvedConflicts` for cameras that couldn't be scheduled
4. **Season detection**: Check Xenon output for `// Seasonal Extraction succeeded/failed` comments
5. **Manual update markers**: Look for `/// </MANUAL_UPDATE` in Xenon output for items requiring human intervention
```

This skill file provides a comprehensive reference for understanding and modifying the LutheRun HTML-to-Xenon pipeline. It covers the architecture, data flow, key components, extension points, and practical guidance for future modifications.