# ⚒️ GumpForge

**Visual Gump Editor, Script Analyzer & Live Server Inspector for Ultima Online**

GumpForge is a desktop application for designing, inspecting, and reverse-engineering Ultima Online Gump (Graphical User Menu Pop-up) interfaces. It combines a pixel-accurate visual canvas editor, a Roslyn-powered C# script interpreter, a live TCP server bridge (`GumpForgeLink.cs`), and multi-emulator code generation.

## Features

### 🎨 Visual Canvas Editor & Authentic UO Rendering
- **Pixel-Accurate Client Rendering** — Renders 9-slice `GumpBackground` borders, `GumpImage`, `GumpImageTiled` (preserving `1px` dividers and `AddBlackAlpha` 55% opacity under `GumpAlphaRegion`), `GumpButton`, and state-aware `GumpCheck` / `GumpRadio` (`InitialState ? ActiveId : InactiveId`) at native `gumpart.mul` dimensions.
- **Static Item Art (`art.mul`)** — Renders `AddItem` (`GumpItem`) elements directly from `art.mul` / `artidx.mul` or `artLegacyMUL.uop` (`0x4000 + itemId`) with full hue support.
- **UO HTML & Cliloc Formatting** — Parses and renders `<CENTER>`, `<RIGHT>`, `<BASEFONT COLOR=#...>`, `<B>`, `<BR>`, `<P>`, RGB555 colors, and Cliloc (`cliloc.enu`) `~1_val~` argument substitution with word-wrapping and optional scrollbars/backgrounds.
- **TazUO / ClassicUO Hue Pipeline** — Accurate `RGBA8888` hue translation from `hues.mul` using 5-bit red channel luminance lookup (`r >> 3`), pure-black pixel preservation, and partial-hue (`0x8000`) grayscale filtering.
- **Design Tools** — Drag-and-drop asset placement, resize handles, snap-to-grid, smart alignment guides, multi-select, grouping, distribution, z-order controls, ruler guide lines, and multi-page navigation (`Page 0` background + active page).

### 🧩 Template Builder, Approval Preview & Roslyn Script Patching
- **Unified Style + Layout Template Studio** — Create reusable, Git-friendly `.gftemplate` JSON presets stored in a profile-configured directory (supporting base-theme inheritance, exact GumpID remaps, semantic component slots for backgrounds/borders/buttons/checks/radios/hues/HTML/flags, and anchored structural additions with optional C# `OnResponse` snippets).
- **Canvas Extraction & Quick Creation** — Bootstrap templates directly from any gump on the canvas (`Templates → Extract Template from Current Gump`), save selected canvas elements as anchored template components, or start brand-new gumps from custom templates.
- **Interactive Approval Preview & Partial Opt-Out** — Side-by-side synced **Before / After** live visual preview with color-coded diff outlines (modified / added / opted-out), overlap warnings, two-level opt-out checklist (Category → Individual Element), direct click-to-opt-out on the After canvas, and a live **C# Patch Diff** tab.
- **Safe Roslyn `.cs` In-Place Patcher & Companion Gump Scaffolding** — Patches literal arguments, simple `const` declarations, loops (with partial loop opt-out guardrails), flags, injected components, and `OnResponse` `case` snippets while preserving dynamic expressions and writing `.bak` backups. For client-rendered items like stock `Spellbook.cs`, offers one-click companion server `Gump` scaffolding (`SpellbookGump.cs`) plus an `OnDoubleClick()` wiring snippet.
- **Batch Apply Queue** — Apply templates across multiple server `.cs` scripts (including filtering by previously applied templates), review/opt out per file or bulk-approve clean matches, and deploy all with `.bak` backups.

### 🌐 Live Game Server Link (`GumpForgeLink.cs`)
- **Universal C# 4.0 Server Script** — Drop [`GumpForgeLink.cs`](GumpForgeLink.cs) into your server's `Scripts/Custom` folder. Written in strict C# 4.0 syntax so it compiles out-of-the-box on Ultima-Adventures, RunUO 2.x, ServUO, and ModernUO.
- **Secure Staff Authentication** — Connects over TCP port `2595` using staff account credentials (`AccessLevel.Counselor` and above) with thread-safe `Timer.DelayCall` execution on the main server loop.
- **Live Server Gump Capture** — Run `[gf` (or `[GumpForge`) in-game or click **Target Any / Target Item** in GumpForge:
  - Invokes `OnDoubleClick` as the active subject player, inspects `NetState.Gumps`, and serializes the resulting `Server.Gumps.Gump` (pages, radio groups, backgrounds, tiled images, alpha regions, buttons, checks, radios, labels, cropped labels, HTML, localized Clilocs, text entries, and items) directly onto the GumpForge canvas.
  - Targeting a player (or yourself) while a gump is already open on their screen automatically captures that open gump alongside their character context.
- **Client-Rendered Gump Synthesis** — When targeting items handled natively by the UO client (where no server `Gump` is spawned), `GumpForgeLink` (and GumpForge offline) automatically synthesizes the authentic client gump layout:
  - **Spellbooks** (`Spellbook` & subclasses): Renders the multi-page spellbook gump (`0x8AC` / `2220`, Necromancy, Chivalry, Bushido, Ninjitsu, Spellweaving, Mysticism) populated with the exact spells in `book.Content`.
  - **Containers** (`Container`, `Backpack`, `Bag`, `WoodenChest`, `MetalChest`, `BankBox`): Renders the container's `GumpID` populated with all contained `Items` at their exact `(X, Y)` coordinates and hues.
  - **Books** (`BaseBook`): Renders the book cover (`500`), title, author, and page lines.
- **Deep Player & CharacterDatabase Reflection** — Targeting a player reflects their core stats, public properties/fields, all 58 `Skills` (`Skills.<Name>.Value`, `.Base`, `.Cap`), and Ultima-Adventures `CharacterDatabase` (Player Stone in `BankBox`) while automatically redacting sensitive account/network fields.

### 📜 Roslyn C# Script Analyzer & Interpreter
- **Scripts Folder Scanner** — Point GumpForge to your server's `Scripts/` directory to index all gump scripts and client-rendered item scripts.
- **Full Control-Flow & Expression Evaluation** — `ServUoParser` evaluates complex gump constructors and helper methods without needing a running server:
  - `switch` statements, `for` / `foreach` / `while` loops, and `if / else if / else` branches.
  - Helper method inlining (e.g., `AddPageButton`, `AddBlackAlpha`, `Color`, `Center`) and `: this(...)` constructor chaining.
  - Class `const` values, fields, properties, array initializers (`string[]`, `int[]`), and file-level `enum` declarations.
  - Integer arithmetic (`+`, `-`, `*`, `/`, `%`), bitwise operators (`&`, `|`, `^`, `<<`, `>>`), compound assignments (`+=`, `-=`, `*=`), unary `++` / `--`, relational boolean assignments, and `String.Format` with hex specifiers (`{0:X6}`).
- **Interactive Test Variables & Enum Selectors** — Constructor parameters are exposed in the Script Analyzer panel with `ComboBox` dropdowns for `enum` parameters (such as `AdminGumpPage`), `CheckBox` toggles for booleans, and automatic binding to the active **Player Context Profile**.

### 👤 Player Context Profiles & Simulation Mode
- **Profile Management** — Create, edit, and switch between player context profiles containing stats, skills, `AccessLevel`, and custom shard variables (e.g., `CharacterDatabase` fields).
- **Variable Auto-Import** — When targeting players or items in-game, GumpForge updates existing context variables and prompts to import newly discovered properties.
- **Design vs. Play Mode** — Toggle into Simulation Mode to test page-flip buttons (`GumpButtonType.Page`), reply buttons, checkbox toggling, radio button group exclusivity, and text entry input.

### 📂 UO Client Data Support
- **MUL Format** — Reads `gumpart.mul` / `gumpidx.mul`, `art.mul` / `artidx.mul`, `hues.mul`, `fonts.mul`, `cliloc.enu`
- **UOP Format** — Reads `gumpartLegacyMUL.uop` and `artLegacyMUL.uop` (auto-detected)

### 💻 Code Generation
Generates complete C# / script gump code for **5 targets**:
- **ServUO** (editable — two-way parse & apply back to canvas)
- **RunUO**
- **ModernUO**
- **Sphere**
- **ClassicAssist**

### 📦 Import, Export & Asset Management
- **PNG Export** (`F5`) — Render the current gump canvas to PNG
- **MUL Export** (`F6`) — Write gump art directly to `gumpart.mul`
- **Custom Import** — Import PNG images as custom gump art
- **Project Files** — Save and load `.gumpproj` project files
- **Asset Tagging & Collections** — Auto-tagger with customizable rules, manual tags, tag suppression, named collections, and multi-select bulk operations persisted in per-shard `.gfprofile` files.

## Getting Started

### Prerequisites
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later

### Build, Test & Run
```bash
dotnet build GumpForge.sln
dotnet test GumpForge.sln
dotnet run --project src/GumpForge.App
```

### Publish as Self-Contained EXE
```bash
dotnet publish src/GumpForge.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

### Connecting to Your Server (`GumpForgeLink.cs`)
1. Copy [`GumpForgeLink.cs`](GumpForgeLink.cs) into your server's `Scripts/Custom/` directory and restart the server. The console will confirm it is listening on port `2595`.
2. In GumpForge, click **Connect** in the top toolbar and log in with your staff account username and password (`localhost:2595` by default).
3. Use **Target Any / Target Player / Target Item** in GumpForge (or type `[gf` in-game) and target any player, item, container, or spellbook.

## Architecture

```
GumpForge.sln
├── GumpForgeLink.cs               # C# 4.0 server-side TCP bridge & live Gump/Player serializer
├── src/
│   ├── GumpForge.App              # Avalonia UI application (views, canvas control, asset manager, server link)
│   ├── GumpForge.Core             # Gump models, commands, undo/redo, validation, JSON serialization
│   ├── GumpForge.Formats          # Binary client readers (GumpArt, Art, UOP, Hues, Cliloc, Fonts)
│   ├── GumpForge.Generators       # Code generators (ServUO, RunUO, ModernUO, Sphere, ClassicAssist)
│   ├── GumpForge.Parsers          # Roslyn C# gump interpreter & client gump synthesizer (ServUoParser)
│   ├── GumpForge.Rendering        # SkiaSharp offscreen rendering
│   └── GumpForge.ScriptAnalysis   # Roslyn script indexer, class/branch/enum analyzer
└── tests/
    ├── GumpForge.Core.Tests
    ├── GumpForge.Formats.Tests
    └── GumpForge.Generators.Tests
```

## Tech Stack
- **UI Framework:** [Avalonia UI](https://avaloniaui.net/) 12.2.1 + `Dock.Avalonia` 12.2.0
- **MVVM:** CommunityToolkit.Mvvm 8.4.2
- **Rendering & Image Decoding:** SkiaSharp 3.119.4
- **Code Editing:** AvaloniaEdit 12.0.0 + TextMateSharp (DarkPlus theme)
- **Code Analysis:** Microsoft.CodeAnalysis.CSharp (Roslyn) 5.12.0
- **Testing:** xUnit.net v3 (Microsoft Testing Platform v2)

## License

### Creative Commons Attribution-NonCommercial 4.0 International

This work is licensed under the Creative Commons Attribution-NonCommercial 4.0
International License. To view a copy of this license, visit
http://creativecommons.org/licenses/by-nc/4.0/ or send a letter to
Creative Commons, PO Box 1866, Mountain View, CA 94042, USA.

Under this license, you are free to:
- **Share** — Copy and redistribute the material in any medium or format.
- **Adapt** — Remix, transform, and build upon the material.

Under the following terms:
- **Attribution** — You must give appropriate credit, provide a link to the license,
  and indicate if changes were made.
- **NonCommercial** — You may not use the material for commercial purposes.
