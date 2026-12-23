# Build Forest Rewrite 0.7.150

Build on Windows using PowerShell 7 and a Roslyn C# compiler with C# 8 or newer support. The build script takes the path to the .NET Framework distribution's `csc.exe` (the compiler in `Microsoft.Net.Compilers.Toolset/tasks/net472`, with its companion files).

You need a compatible A Township Tale installation with the game's `A Township Tale_Data/Managed` folder, MelonLoader 0.7.3 with its `net35` assemblies, and SyncLib 1.1.1. Install SyncLib in the game's `Mods` directory or pass its location with `-SyncLibPath`.

Download the matching 0.7.150 server or client package from [Releases](https://github.com/calebv2/ForestRewrite/releases/tag/v0.7.150) and unzip it. The compiler script copies the location bundle, prefab catalog and Redwoods Hollow bundle from that DLL and compiles the C# source here into both roles. If you already have the matching `att-locations` bundle, `prefab-names.txt` catalog and `redwoods-hollow` bundle, you can supply them directly with `-LocationBundle`, `-LocationCatalog` and `-HollowBundle` in place of `-ReleaseDll`.

Run from the repository root:

```powershell
pwsh -File ./src/Build.ps1 `
  -GamePath 'D:/Games/A Township Tale' `
  -Compiler 'D:/Tools/Roslyn/tasks/net472/csc.exe' `
  -ReleaseDll 'D:/Downloads/ForestRewrite.Server.dll'
```

The build writes `build/Server/ForestRewrite.Server.dll`, `build/Client/ForestRewrite.Client.dll` and the all-in-one `build/AllInOne/ForestRewrite.AllInOne.dll`. The all-in-one file holds both roles, compiled without their data, and one shared copy of the data; its loader in `src/AllInOne/` picks the role at startup. Pass `-Output` to choose another folder. The shared layout, biome, and town defaults are in `src/Defaults/`. The pinned world for seed 355373694 is in `src/Defaults/Forest355373694/`. Keep every file in `src/Defaults/` byte for byte as it is: clients and servers compare a hash of them, and `.gitattributes` stops Git from changing their line endings. Client builds also embed the discovery map and trail lettering artwork.

The Redwoods Hollow shaders are in `src/Lighting/`. Their compiled bundle is already in `src/Defaults/`, so rebuilding them with Unity is optional.

Run `pwsh -File ./src/Check-Plan.ps1` for the forest boundary geometry checks. Follow the [installation and backup instructions](README.md) before testing the build on a server.
