# Forest Rewrite

An experimental, unofficial A Township Tale mod that expands the forest and adds trails, landmarks, progressive map discovery, and a forest pond.

> [!CAUTION]
> **Stop your server and make a full, restorable backup before installing or updating Forest Rewrite.** This mod changes terrain, world generation, and persistent game data. It can prevent your server from starting or joining, or leave a world save unusable. Back up the entire server and all separately stored data, including world saves, player data and maps, mods, configuration, and any mounted storage. Verify you can restore it. Test against a copy before using it on your live server.

## Install version 0.7.73

1. Download both role packages from the [GitHub release](https://github.com/calebv2/ForestRewrite/releases/tag/v0.7.73).
2. Install MelonLoader and SyncLib separately. The release was tested on the Windows PC game build with MelonLoader 0.7.3 and SyncLib 1.1.1.
3. With the server stopped, replace any earlier Forest Rewrite server DLL with the server package's DLL in the server's Mods folder.
4. With the game closed, each player places the client package's DLL in their own Mods folder and replaces any earlier Forest Rewrite client DLL. Update all players before they join. Forest discovery uses a map ID shared by the server and client.
5. Restart the server, then launch the updated clients. The mod creates missing configuration files on first run. Keep server and client forest layout settings in sync if you customize them.

If you need to roll back, stop the server and restore your full pre-install backup, including player map data. Reinstall the matching previous client build.

## What’s included

- The surveyed forest layout, trails, resources, and landmark encounters.
- Five stock-style map boards with forest sections that players discover individually.
- Forest Pond and a server-side movement guard that keeps walking mobs out of the water.
- The server and client mod DLLs. A copy of the game and the separate mod dependencies are required.

The complete authored layout was tested locally with world seed 355373694. Some surveyed features are tied to that seed. Verify the world on a test copy before opening it to players.

## Forest map

The numbered squares mark the five discovery boards. The map also shows routes, biomes, and trail signposts.

[![Forest Rewrite map](Forest-Rewrite-Map.png)](Forest-Rewrite-Map.png)

## Build from source

The client and server share the C# source in [src](src). See [BUILD.md](BUILD.md) for the compiler, dependencies, and build commands.
