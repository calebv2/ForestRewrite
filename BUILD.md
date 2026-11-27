# Build Forest Rewrite 0.7.73

Build on Windows using PowerShell 7 and a Roslyn C# compiler with C# 8 or newer support. The build script takes the path to the .NET Framework distribution's `csc.exe` (the compiler in `Microsoft.Net.Compilers.Toolset/tasks/net472`, with its companion files).

You need a compatible A Township Tale installation with the game's `A Township Tale_Data/Managed` folder, MelonLoader 0.7.3 with its `net35` assemblies, and SyncLib 1.1.1. Install SyncLib in the game's `Mods` directory or pass its location with `-SyncLibPath`.

Download the matching 0.7.73 client or server package from [Releases](https://github.com/calebv2/ForestRewrite/releases/tag/v0.7.73) and unzip it. The compiler script copies the location bundle and prefab catalog from that DLL and compiles the C# source here into both roles. If you already have the matching `att-locations` bundle and `prefab-names.txt` catalog, you can supply them directly with `-LocationBundle` and `-LocationCatalog` in place of `-ReleaseDll`.

Run from the repository root:

```powershell
pwsh -File ./src/Build.ps1 `
  -GamePath 'D:/Games/A Township Tale' `
  -Compiler 'D:/Tools/Roslyn/tasks/net472/csc.exe' `
  -ReleaseDll 'D:/Downloads/ForestRewrite.Server.dll'
```

The build writes `build/Server/ForestRewrite.Server.dll` and `build/Client/ForestRewrite.Client.dll`. Pass `-Output` to choose another folder. The shared layout, biome, and town defaults are in `src/Defaults/`. Client builds also embed the discovery map and trail lettering artwork.

Run `pwsh -File ./src/Check-Plan.ps1` for the forest boundary geometry checks. Follow the [installation and backup instructions](README.md) before testing the build on a server.
