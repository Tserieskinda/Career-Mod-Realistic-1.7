# Realistic Career Mode (SFS mod)

Base project for the 1.7 Career Mode work. Targets .NET Framework 4.8, patches the game with Harmony.

## Open and build in JetBrains Rider
1. Open `CareerMode.sln`. Rider restores `Microsoft.NETFramework.ReferenceAssemblies`, so net48 builds on any OS.
2. `Dependencies/` already holds the nine game DLLs from your extract (they are git-ignored).
   After a game update, re-copy them from `Spaceflight Simulator_Data/Managed`.
3. Copy `CareerMode/env.props.example` to `CareerMode/env.props` and set `ModsFolder`.
4. Build. The DLL and `Data/` are copied to `<ModsFolder>/CareerMode/` on every build.
   The folder name and the DLL name must match (`CareerMode` / `CareerMode.dll`), the loader requires it.
5. Start the game, enable the mod, and check the log for lines starting with `[CareerMode]`.

## Reference DLLs must match your installed game
`Dependencies/` now holds the **1.7** DLLs you supplied (`Assembly-CSharp.dll` is 1,299,456 bytes). Refresh them from `Spaceflight Simulator_Data/Managed/` after any game update, and run the mod on a matching game build.
`<game>/Spaceflight Simulator_Data/Managed/` (at least `Assembly-CSharp.dll`). Compiling against a different build
causes runtime `MissingFieldException`/`MissingMethodException` errors.

## Required dependency: UITools
The mod declares `UITools` as a dependency (the loader only checks that it is installed and enabled).
Copy the real `UITools.dll` from your game's `Mods/UITools` folder into `Dependencies/` before building;
the project references it but never deploys it.

## What the mod adds to the game
- Create World menu: a **Career** mode button (cloned from the Challenge button).
- Space centre (hub): a **Research & Development** panel that opens the tech tree tab.
- World scene: a small Career panel (funds now, science and Conduct science later).
- Hub: the vanilla rule that blocks the VAB until one upgrade is bought is bypassed in career.
- Starting tile also receives vanilla's own Basics parts as a safety net while part ids are unresolved.

## Layout
- `CareerMod.cs`: mod entry (`Early_Load` loads data and applies Harmony patches).
- `Core/CareerModels.cs`: classes matching the tech tree builder's **Export JSON**.
- `Core/CareerData.cs`: loads `Data/career_tech_tree.json`, builds part/tile/price indexes, validates links.
- `Core/TreeInjector.cs`, `Patches/TechTreePatches.cs`: replace the vanilla tech tree with the JSON one.
- `Core/PartResolver.cs`: maps builder part ids to game parts (exact part name, or `Data/part_aliases.json`).
- `Patches/CareerStateDiagnostics.cs`: read-only diagnostic.
- `Data/career_tech_tree.json`: placeholder (the builder's default tree, no economy). Replace it with a
  real export from the builder (Economy, then Export JSON) to get costs, science and gates.
- `docs/HOOKS.md`: where each planned feature should patch, from the decompiled game code.

## First in-game run
1. Launch with a career world. The log prints `Tree built: N tiles, X/Y parts resolved` and any unresolved ids.
2. `Data/part_catalog.txt` is written once (every game part variant). Use it to fill `Data/part_aliases.json`
   (`{"Fuel Tank@4": "<variant id from the catalog>"}`) for ids the log lists as unresolved.
3. Open the Research tab. Tile spacing is a guess: tune `TreeInjector.AnchorScaleX`.
