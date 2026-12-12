# AmoyFeels Editor

A **native Vulkan + Dear ImGui v1.92.2 Docking** desktop editor and project hub for
[**AmoyFeels Engine**](https://github.com/amoyfeels/AmoyFeels-Engine).

Zero Electron, zero Chromium, zero Node/Vite — a single fast `.NET 10` C# studio app that
renders your game **zero-copy** straight into a dockable **Game View** Vulkan texture.

## Features (Milestone 1)

- **True Single-Window Docking Workspace** — Drag, split, snap, tab, resize, and close any
  window (`Game View`, `Projects & SDK`, `Hierarchy`, `Inspector`, `Project Files`,
  `Profiler`, `Console`, `Build & Ship`). Layout persists automatically to `~/.amoyfeels/editor-layout.ini`.
- **Edit-Mode First-Frame Scene Preview** — Opening a project immediately builds and renders
  your game's live first frame inside **Game View** (with audio muted) before you even hit Play.
- **Zero-Copy 60–120 FPS In-Process Play** — Click **▶ Play** to play directly inside the
  docked **Game View** panel with remapped mouse coordinates and keyboard input, plus
  **⏸ Pause**, **⏭ Step**, **Timescale**, and **■ Stop** (resets cleanly to Edit preview).
- **Automatic C# Hot Reload** — Watches `*.cs` files in your active project, runs incremental
  `dotnet build`, shadow-copies the DLL into a collectible `AssemblyLoadContext` (zero file locks),
  and reloads your live preview in under a second.
- **Crash Fence** — Exceptions thrown by game code during Edit Preview or Play are caught and
  shown in **Console** without closing the Editor.
- **Project Hub, SDK Switcher & NativeAOT Ship** — Create new games, open existing folders,
  switch pinned SDK versions, inspect SDK/Vulkan/AOT health, and publish hardened NativeAOT
  release builds.

## Prerequisites

1. [.NET 10 SDK](https://dotnet.microsoft.com/download)
2. Installed **AmoyFeels SDK** (`0.1.0-ci.25` or newer — includes the `amoyfeels-local` NuGet
   feed and, on macOS Apple Silicon, the bundled KosmicKrisp Vulkan runtime).

## Quick Start

```bash
git clone https://github.com/amoyfeels/AmoyFeels-Editor.git
cd AmoyFeels-Editor
dotnet run
```

If you installed a different SDK version (e.g. `0.2.0`), pass it on the command line:

```bash
dotnet run -p:AmoyFeelsVersion=0.2.0
```

## Build macOS `.app` Bundle

```bash
bash ./scripts/build-macos-app.sh
open "_dist/AmoyFeels Editor.app"
```

## Architecture

- **Engine vs. Editor split:** `AmoyFeels-Editor` consumes the published `AmoyFeels.*` SDK
  packages via `amoyfeels-local` — it never couples to Engine internals.
- **Runtime model:** The Editor runs on `.NET 10` JIT so it can dynamically load/unload your
  game's `.dll` via a collectible `AssemblyLoadContext` for instant zero-copy Play and Hot
  Reload. Games you **Ship** still compile to hardened, zero-IL **NativeAOT** binaries.

## Roadmap (Milestone 2 — Visual Editors)

- Dockable GPU-accelerated **2D Tilemap Painter** (`.atil` / `.csv` / `.tmx` / `.tmj`)
- **Sprite-Sheet & Flipbook Animation Slicer** (`AmoyFeels.Animate`)
- **Palette & 2D Lighting Previewer**
- **Story / Dialogue Graph Editor** (`AmoyFeels.Story`)
