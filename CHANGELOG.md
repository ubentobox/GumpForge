# GumpForge Changelog

---

## v3.0.0 — Template Builder Studio, Live Server Link & Simulation, Roslyn Script Patcher & .NET 10
**Release Date: December 1, 2026**

### 🎨 Template Builder Studio & Approval Preview
- **Unified Style + Layout Templates (`.gftemplate`)** — Standalone, Git-friendly JSON template files supporting base-theme inheritance, exact gump ID remapping rules, role-based style slots (backgrounds, buttons, checkboxes, radios, text hues, HTML colors), and anchored added components with optional `OnResponse` C# handler snippets
- **Starter Templates Included** — Ships with *Dark Stone*, *Royal Parchment*, and *Enhanced Spellbook Utility* presets
- **Visual Template Builder Studio (`Templates → Template Builder Studio...`)** — Pick UO gump art visually via the built-in Asset Picker, define style slots and remap rules, add anchored layout components, extract templates directly from any loaded canvas, or add selected canvas elements into an active template
- **Side-by-Side Approval Preview with Partial Opt-Out** — Inspect Before & After canvases with synced zoom/pan/page, color-coded diff outlines (added/modified/opted-out), click-to-opt-out directly on the preview canvas, and a hierarchical opt-out checklist before committing (with full `Ctrl+Z` undo)
- **Batch Template Apply (`Templates → Batch Apply Template to Scripts...`)** — Filter and apply a template across multiple server `.cs` scripts with per-file review and safe deployment

### 🔧 Safe Roslyn `.cs` Script Patcher & Companion Gump Scaffolder
- **In-Place Roslyn Source Patching** — Patches real ServUO/RunUO `.cs` files cleanly via syntax `TextChange`s while preserving hex/decimal formatting, patching simple constants, guarding loop/dynamic expressions, injecting `OnResponse` handler cases, and creating automatic `.bak` backups before writing
- **Companion Gump Scaffolder (Strict C# 4.0)** — Automatically detects client-synthesized items (such as `Spellbook.cs`, `Container`, and `BaseBook`) and generates a C# 4.0-compatible `<ItemName>Gump.cs` plus an `OnDoubleClick()` hook snippet

### 🔌 Live Server Link & Interactive Simulation Mode
- **Game Server Bridge (`GumpForgeLink.cs`, C# 4.0)** — Secure PIN-authenticated TCP bridge for RunUO / ServUO / Ultima-Adventures servers (`[gf` in-game targeting for players, items, and objects)
- **Multi-Gump Discovery & Fetching** — List all open gumps on a targeted player (`0x04` / `0x85`) and pull any open gump directly onto the GumpForge canvas (`0x05`)
- **Interactive Simulation (Play) Mode** — Toggle between Edit Mode and Play Mode to test page navigation, buttons, checkboxes, radio groups, and text entries live
- **Player Context Profiles** — Define character stats, skills, access levels, and item properties to evaluate Roslyn conditionals (`if/else`, `switch`, `for`, `foreach`, helper methods) accurately inside the editor

### 🖼 UO Gump Rendering Overhaul & Dockable Workspace
- **True UO Fidelity** — 9-slice background tiling, static item art support (`art.mul` / `artLegacyMUL.uop`), accurate hue remapping, cliloc localization, and UO font metrics
- **Dockable Panel Layout (`Dock.Avalonia`)** — Rearrange, resize, or reset (`View → Reset Window Layout`) Asset Browser, Canvas, Code/Analyzer, Layers, and Properties panels
- **In-App Shard Profile & Directories Manager (`File → Shard Profile & Folders...`)** — Configure UO Client Data, Server `Scripts/`, and Templates folders, editor defaults, and switch/create/delete shard profiles anytime
- **Fast Paginated Asset Browser** — Background MUL/UOP decoding & thumbnail downscaling with 150-item pagination, live progress, `FileShare.ReadWrite` file access (works even while UO client is open), and optimized Auto-Tagger
- **Enhanced Script Analyzer** — Multi-class & nested gump targeting, non-constructor layout method fallback, UO-accurate Page 1 auto-selection, and inline render status feedback
- **Platform Upgrade** — Upgraded to **.NET 10**, **Avalonia 12.2.1**, **Roslyn 5.12.0**, and Central Package Management

---

## v2.1 — Asset Intelligence & Script Analyzer
**Release Date: May 14, 2026**

### 🔍 Changed/New Asset Highlighting (Phase A)
- **SHA256 hash comparison** detects assets that are **NEW** or **CHANGED** since the last session
- Asset hashes persist in the shard profile for cross-session comparison
- Green badge for NEW assets, orange badge for CHANGED assets on thumbnails
- **"Changed" checkbox** filter to show only modified assets in the Asset Browser

### 📝 Display Name on Canvas (Phase B)
- Placing a named asset on the canvas now uses the format `"Skirt (0xEECE)"` instead of `"Gump_0xEECE"`
- Browser thumbnails also display `"Name (0xHEX)"` format for named assets

### 🏷️ Multi-Tag Filtering (Phase C)
- **Multi-tag selector** replaces the old single tag text box
- Type-to-search tag input with Enter-to-add
- Active filter tags displayed as removable badges
- **AND/OR radio toggle** — AND requires all tags, OR requires any tag
- **"Untagged" checkbox** filter to find assets with no tags assigned
- Tag badge clicks in the metadata panel now add to the multi-tag filter

### 📁 Smart Collections (Phase D)
- **Auto-include tags** — Assign tags to a collection; all assets with matching tags auto-join
- **ExcludedAssetIds** — Manually removed assets stay removed even if they have the right tags
- Collection manager shows `"X manual + Y auto = Z total"` member counts
- Auto-include tag badges with add/remove in the Collections tab

### 📜 Script Analyzer (Phase E — Proof of Concept)
- **New "Script Analyzer" tab** on the Code panel — analyze server-side gump scripts
- **ScriptIndexer** — Scans a server's Scripts directory for `.cs` files containing gump-related code
- **RoslynGumpAnalyzer** — Uses Roslyn syntax analysis to extract:
  - Class hierarchy (name, namespace, base class)
  - Constructor parameters as test variables (with type-aware input controls)
  - All gump API calls (`AddImage`, `AddButton`, `AddLabel`, etc.) with line numbers
  - Conditional branches (`if/else`, `for`, `foreach`) with element counts per branch
  - Cross-file references to other gump classes and scripts
- **Dynamic args detection** — Elements with computed arguments are flagged with ⚡ badges
- **Condition badges** — Each element shows which `if` condition controls its rendering
- **Variable test panel** — Auto-discovered constructor params shown as editable inputs (CheckBox for bool, NumericUpDown for int, TextBox for strings)

---

# GumpForge v2.0 — Release Notes

**Visual Gump Editor for Ultima Online**
Release Date: May 14, 2026

---

## 🆕 What's New in v2.0

### 🏷️ Asset Tagging System
- **Auto-Tagger** — Automatically classifies gump assets into categories (cursor, button, scroll, container, paperdoll, spell-icon, etc.) based on well-known UO ID ranges
- **30 default tag rules** covering the full gump art ID space — from cursors (0–4) to custom assets (30000+)
- **Dimension-based tagging** — Assets are also tagged by size: icon, border, large-background, header-bar, wide, tall, square
- **containers.txt integration** — Reads container definitions from your client data to tag and name container gumps automatically
- **Manual tags** — Add your own tags to any asset, with instant inline editing
- **Tag suppression** — Remove an auto-tag from an asset permanently. It won't come back when the auto-tagger runs again

### 📁 Collections
- **Create named collections** to organize assets into groups (e.g. "Login UI", "Vendor Gumps", "Spell Icons")
- **Checkbox assignment** — Toggle collection membership directly from the asset metadata panel
- **Full CRUD** — Create, rename, and delete collections from the Tag & Collection Manager

### 🔧 Tag & Collection Manager (New Window)
A dedicated 3-tab management interface accessible from **Tags → Tag & Collection Manager**:

| Tab | What it does |
|-----|-------------|
| **📐 Auto-Tag Rules** | View, edit, add, delete, enable/disable ID range → tag rules. Reset to defaults. Run the auto-tagger. |
| **🏷️ Tag Manager** | Browse all tags in use. See which assets have each tag. Rename tags globally. Delete tags. Remove a tag from all assets. |
| **📁 Collections** | Create, rename, delete collections. View member assets. Remove assets or clear a collection. |

### 🖱️ Multi-Select & Bulk Operations
- **Multi-select** assets in the Asset Browser (Ctrl+Click / Shift+Click)
- **Bulk Add Tag** — Apply a tag to all selected assets at once ("+" button or "All" button)
- **Bulk Remove Tag** — Remove a tag from all selected assets
- **Bulk Add to Collection** — Assign multiple assets to a collection simultaneously
- Selected count displayed in the metadata panel header

### 🏷️ Interactive Tag Badges
- Tags displayed as colored badges: **green** for user tags, **blue (with ⚙)** for auto-tags
- **Click** tag text → filters the Asset Browser by that tag
- **Click ✕** → removes the tag (auto-tags are permanently suppressed)

### 📋 Tags Menu
New top-level **Tags** menu in the menu bar with quick access to:
- Tag & Collection Manager
- Add/Remove Tag to Selected (with dialog)
- Run Auto-Tagger
- Edit Auto-Tag Rules
- Save Profile

---

## 📁 Shard Profiles
- **Per-shard configuration** saved as `.gfprofile` JSON files
- Stores: client data path, editor preferences (grid, snap, canvas size), all asset metadata, tags, collections, and auto-tag rules
- Profiles load automatically — your tags and collections persist across sessions
- Profile selector on first launch with create/load options

---

## 🔧 UI Improvements
- **Proportional panel layout** — Bottom panels now scale correctly across different screen resolutions
- **Properties panel scrollbar** — All property controls are now accessible on smaller screens
- **Profile window scroll fix** — "Create Profile" button is always reachable on small windows
- **Asset metadata panel** — Now correctly shows actual collection membership state (checked/unchecked)
- **Tag removal** — ✕ buttons now work reliably via proper Button controls (replaced broken PointerPressed approach)

---

## 🐛 Bug Fixes
- Fixed collection checkboxes always showing as checked regardless of actual membership
- Fixed tag removal ✕ buttons not responding to clicks in the asset metadata panel
- Fixed UI overflow issues in the Profile window (contributed via PR #1 by AkaMagician)
- Fixed Properties panel content being cut off on smaller resolutions

---

## 📊 Build Info
- **Platform:** Windows x64, self-contained (.NET 9)
- **Build:** 0 warnings, 0 errors
- **Tests:** All passing (3/3 test suites)

---

## 🚀 Getting Started
1. Download `GumpForge.App.exe` (self-contained, no .NET install required)
2. Run the EXE and create a Shard Profile pointing to your UO client data folder
3. Assets load automatically — start designing gumps!
4. Press **F1** for the built-in Quick Start Guide
