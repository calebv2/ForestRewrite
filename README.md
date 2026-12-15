# Forest Rewrite

An experimental, unofficial A Township Tale mod that expands the forest. It adds trails, lookout towers, a pond, an underground town and an optional 100-floor cave system.

> [!CAUTION]
> **Stop your server and make a full, restorable backup before installing or updating Forest Rewrite.** This mod changes terrain, world generation, and persistent game data. It can prevent your server from starting or joining, or leave a world save unusable. Back up the entire server and all separately stored data, including world saves, player data and maps, mods, configuration, and any mounted storage. Verify you can restore it. Test against a copy before using it on your live server.

## Map

[![Map of the Forest Rewrite trails, biomes, underground town and cave floors](Forest-Rewrite-Map.png)](Forest-Rewrite-Map.png)

The numbered squares mark the five discovery boards. Below the forest map are a plan of Redwoods Hollow and the order of the cave floors. Cave routes differ between worlds, so the map shows floor order and depth only.

## What's included

- **Forest:** surveyed trails with signposts, biomes, resources, camps and landmark encounters.
- **Discovery boards:** five stock-style map boards with sections that each player discovers.
- **Forest Pond:** a lake that walking mobs stay out of.
- **Skywatch towers:** three 30 m lookouts with a map board, a daily chest and a plank to glide from.
- **Redwoods Hollow:** an underground town at the end of the Redwoods trail, with a blacksmith, carpentry and crafting workshop, cliff cottages, mining and a fishing pond.
- **The Depths:** 100 cave floors under the Hollow, in ten themes. Every tenth floor is a camp, and bosses guard floors 50 and 100. This is off until you turn it on.
- **Night phantoms:** phantoms drift in around players in the deep forest after dark.
- **Forest detail menu:** press F9 on the PC client to lower small plants, scenery shadows and distant detail. Use the arrow keys to change a setting.

## Install version 0.7.147

You need the Windows PC game build, MelonLoader 0.7.3 and SyncLib 1.1.1. Install both separately.

1. Download the server and client packages from the [GitHub release](https://github.com/calebv2/ForestRewrite/releases/tag/v0.7.147).
2. Stop the server and replace any earlier Forest Rewrite server DLL in its `Mods` folder.
3. Each player closes the game and replaces any earlier Forest Rewrite client DLL in their own `Mods` folder.
4. Start the server, then the updated clients. Missing configuration files are created on first run.

**Update the server and every client together.** Version 0.7.73 does not work with this version on the other side.

The complete layout is made for world seed 355373694. The towers, Redwoods Hollow and the Depths only appear on that seed.

### Turn on the Depths

1. Stop the server.
2. Open `UserData/ForestRewrite/settings.json` in the server's game folder.
3. Add `"EnableDepths": true`, with a comma after the line before it.
4. Start the server.

Clients receive this setting from the server when they join. The way in is the crank lift at the far end of Redwoods Hollow. There are no teleporters, so players walk back up or bring a teleport potion.

With Extended Televator on the server and clients, floors 41 and below use its creatures. Without it, stock creatures take their place.

### Roll back

Stop the server and restore your full backup from before the install, including player map data. Reinstall the matching earlier client.

## Known limits

- The way down from camp floors 30 to 90 has not been walked one by one. Floors 10 and 20 were checked in a test world.
- The detail menu has not been measured for frame rate gains.
- Only the Windows PC build is covered here.

## Build from source

The client and server share the C# source in [src](src). See [BUILD.md](BUILD.md) for the compiler, dependencies and build commands.
