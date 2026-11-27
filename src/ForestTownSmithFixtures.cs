using UnityEngine;
using System.Linq;
#if !FOREST_CLIENT
using System;
using Alta.Inventory;
using Alta.Liquid;
using Alta.Networking;
using Alta.Pages;
using MelonLoader;
#endif

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const string NativeMouldRestriction = "Mould Restriction Zone";
        const string NativeMouldRack = "Mould Rack";
        const string NativeWaterCrate = "props/alchemy/Concoction Crate";
        const string NativeDecraftingDeck = "crafting/tools/Decrafting Deck";
        const string OriginalMouldRack = "Mould Rack";
        const string WestWeaponClamp = "West Weapon Clamp";
        const string EastWeaponClamp = "East Weapon Clamp";
        const float ClampPitch = -90f;
        const float ClampYaw = 28f;
        const float BackwardsClampYaw = 208f;
        const float LeftMouldRackYaw = 208.532f;
        const float RightMouldRackYaw = 28.532f;
        static readonly Vector3 MouldRestrictionOffset = new Vector3(5.196f, 5.887f, -2.286f);
        static readonly Vector3 OriginalMouldRackOffset = new Vector3(-5.005f, 6.092f, .285f);
        static readonly Vector3 WestClampOffset = new Vector3(7.336f, 5.887f, -.846f);
        static readonly Vector3 EastClampOffset = new Vector3(9.369f, 5.887f, -1.925f);
        static readonly Vector3 LegacyWestClampOffset = new Vector3(6.5f, 5.887f, -3.5f);
        static readonly Vector3 LegacyEastClampOffset = new Vector3(9f, 5.887f, -3.5f);

        static TownStation[] StockBlacksmithFixtures() => new[]
        {
            StockTownStation("Forge Shelf", "environment/housing/Shelf Short", 1.768f, 5.887f, 1.589f, 27.378f),
            StockTownStation("Side Shelf", "environment/housing/Shelf Short", 13.005f, 5.327f, 4.700f, 80.033f),
            StockTownStation("Smelter Shelf", "environment/housing/Shelf Short", 8.126f, 5.887f, -7.846f, 118.403f),
            StockTownStation("Mould Restriction Zone", NativeMouldRestriction,
                MouldRestrictionOffset.x, MouldRestrictionOffset.y, MouldRestrictionOffset.z, 0f, bakedArt:false),
            StockTownStation(OriginalMouldRack, NativeMouldRack,
                OriginalMouldRackOffset.x, OriginalMouldRackOffset.y, OriginalMouldRackOffset.z, LeftMouldRackYaw),
            StockTownStation("Left Middle Mould Rack", NativeMouldRack, -6.289f, 6.104f, .958f, LeftMouldRackYaw, bakedArt:false),
            StockTownStation("Left Rear Mould Rack", NativeMouldRack, -7.573f, 6.104f, 1.631f, LeftMouldRackYaw, bakedArt:false),
            StockTownStation("Right Front Mould Rack", NativeMouldRack, -3.105f, 6.104f, 4.125f, RightMouldRackYaw, bakedArt:false),
            StockTownStation("Right Middle Mould Rack", NativeMouldRack, -4.389f, 6.104f, 4.798f, RightMouldRackYaw, bakedArt:false),
            StockTownStation("Right Rear Mould Rack", NativeMouldRack, -5.673f, 6.104f, 5.471f, RightMouldRackYaw, bakedArt:false),
            StockTownStation("Forge Water Box", NativeWaterCrate, 9.224f, 5.298f, -10.389f, 357.032f),
            StockTownStation("Smelter Water Box", NativeWaterCrate, 8.714f, 5.297f, -11.149f, 35f),
            StockTownStation(WestWeaponClamp, NativeDecraftingDeck, WestClampOffset.x, WestClampOffset.y, WestClampOffset.z,
                ClampYaw, bakedArt:false, pitch:ClampPitch),
            StockTownStation(EastWeaponClamp, NativeDecraftingDeck, EastClampOffset.x, EastClampOffset.y, EastClampOffset.z,
                ClampYaw, bakedArt:false, pitch:ClampPitch),
        };

        static bool BlacksmithClampMounts(TownStation station, out Vector3 former, out Vector3 mounted)
        {
            former = mounted = Vector3.zero;
            if (station == null || !station.StockMount || station.BakedArt || station.Resource != NativeDecraftingDeck) return false;
            if (station.Name == WestWeaponClamp)
            {
                former = LegacyWestClampOffset;
                mounted = WestClampOffset;
                return true;
            }
            if (station.Name != EastWeaponClamp) return false;
            former = LegacyEastClampOffset;
            mounted = EastClampOffset;
            return true;
        }

        static void UpgradeBlacksmithFixtureMounts(TownBuilding building)
        {
            foreach (var station in building.Stations)
            {
                if (!BlacksmithClampMounts(station, out var former, out var mounted) ||
                    Mathf.Abs(mounted.x) > building.HalfX || Mathf.Abs(mounted.z) > building.HalfZ)
                    continue;
                bool floorMount = Vector3.Distance(station.Offset, former) <= .03f &&
                    Quaternion.Angle(station.Rotation, Quaternion.identity) < 1f;
                bool backwards = Vector3.Distance(station.Offset, mounted) <= .03f &&
                    Quaternion.Angle(station.Rotation, ClampRotation(BackwardsClampYaw)) < 1f;
                if (!floorMount && !backwards) continue;
                if (floorMount)
                {
                    station.X = mounted.x;
                    station.Y = mounted.y;
                    station.Z = mounted.z;
                }
                station.Pitch = ClampPitch;
                station.Yaw = ClampYaw;
                station.Roll = 0f;
            }
        }

        static void UpgradeCurrentBlacksmithFixtures(ForestTownPlan plan)
        {
            foreach (var building in plan.Buildings.Where(building => building?.Prefab == "ATT_TownBlacksmith" && building.Stations != null))
            {
                UpgradeBlacksmithFixtureMounts(building);
                // Existing v6 plans may be edited. Add the five upgrades when the authored stock rack is present.
                if (!building.Stations.Any(station => station != null && station.StockMount && station.Resource == NativeMouldRack &&
                    station.Name == OriginalMouldRack && Vector3.Distance(station.Offset, OriginalMouldRackOffset) < .03f &&
                    Quaternion.Angle(station.Rotation, Quaternion.Euler(0f, LeftMouldRackYaw, 0f)) < 1f))
                    continue;
                AddMissingTownStockFixtures(building, StockBlacksmithFixtures().Where(station =>
                    station.Resource == NativeMouldRack && station.Name != OriginalMouldRack).ToArray());
            }
        }

        static Quaternion ClampRotation(float yaw) =>
            Quaternion.Euler(0f, yaw, 0f) * Quaternion.Euler(ClampPitch, 0f, 0f);

        static bool UsesStockClampPose(TownStation station, Vector3 mounted) =>
            Vector3.Distance(station.Offset, mounted) <= .03f &&
            Quaternion.Angle(station.Rotation, ClampRotation(ClampYaw)) < 1f;

#if !FOREST_CLIENT
        static NetworkEntity MoveLegacyBlacksmithClamp(NetworkEntity shell, NetworkPrefab template, TownStation station,
            Vector3 anchor, Quaternion rotation)
        {
            if (!BlacksmithClampMounts(station, out var former, out var mounted) || !UsesStockClampPose(station, mounted))
                return null;
            return MoveSavedTownStation(shell, template, former, 0f, anchor, rotation, bakedArt:false);
        }

        static bool TurnSavedBlacksmithClamp(NetworkEntity shell, NetworkEntity existing, TownStation station,
            Vector3 anchor, Quaternion rotation)
        {
            if (!BlacksmithClampMounts(station, out _, out var mounted) || !UsesStockClampPose(station, mounted) ||
                Vector3.Distance(existing.transform.position, anchor) > .15f ||
                Quaternion.Angle(existing.transform.rotation, shell.transform.rotation * ClampRotation(BackwardsClampYaw)) > 2f)
                return false;
            existing.transform.rotation = rotation;
            existing.ForcePositionSync();
            MelonLogger.Msg($"FOREST_TOWN_CLAMP_TURNED name={station.Name} chunk={shell.Chunk.ChunkIdentifier} entity={existing.Identifier}");
            return true;
        }

        static NetworkEntity TownSmithFixtureParent(NetworkEntity shell, TownStation station)
        {
            if (!station.StockMount || station.Resource != NativeMouldRack) return shell;
            Vector3 zoneAnchor = shell.transform.TransformPoint(MouldRestrictionOffset);
            return shell.Children.SingleOrDefault(child => child != null && !child.IsBeingDestroyed &&
                child.Prefab?.Hash == 4900u && child.GetComponent<PositionRestrictor>() != null &&
                Vector3.Distance(child.transform.position, zoneAnchor) < .6f);
        }

        static bool EnsureTownSmithFixture(NetworkEntity entity, TownStation station, bool spawnedNow)
        {
            if (!station.StockMount) return false;
            if (station.Resource == NativeWaterCrate)
            {
                var container = entity.GetComponent<LiquidContainer>();
                if (container == null) throw new InvalidOperationException("The stock water box has no liquid container.");
                if (container.ContainedLiquid != null) return false;
                var water = Resources.Load<LiquidDefinition>("cooking/liquids/Water");
                if (water == null) throw new InvalidOperationException("The native Water definition is missing.");
                ((ILiquidContainerInternal)container).SetContent(new LiquidContent { Liquid = water, Data = water.Data });
                return true;
            }
            if (!spawnedNow || station.Resource != NativeMouldRack || station.Name != OriginalMouldRack) return false;

            var group = entity.GetComponent<PickupDockGroup>();
            var slots = group?.Components?.Where(dock => dock != null && !dock.HasDockedPickup).ToArray();
            var template = Resources.Load<GameObject>("network prefabs/props/blacksmithing/Mould")?.GetComponent<NetworkPrefab>();
            var recipes = new[] { "Pickaxe Head Mould", "Hammer Head Mould", "Chisel Mould", "Short Sword Blade Mould" };
            var definitions = recipes.Select(name => Resources.Load<MouldDefinition>("moulddefinition/" + name)).ToArray();
            if (slots == null || slots.Length < recipes.Length || template == null || definitions.Any(definition => definition == null))
                throw new InvalidOperationException("Could not prepare the stock mould rack and its starter moulds.");

            int docked = 0;
            for (int i = 0; i < definitions.Length; i++)
            {
                var mould = SpawnHelper.SpawnUnchunked(template, SpawnData.Default);
                if (mould == null) continue;
                var component = mould.GetComponent<Mould>();
                component?.SetDefinition(definitions[i]);
                if (component != null && mould.CommonPickup != null &&
                    mould.CommonPickup.DockInto(null, slots[i], 1, isInstantMovementForced:true) == PickupDock.AllowedResult.Ok)
                    docked++;
                else mould.SceneDestroy();
            }
            if (docked != definitions.Length)
                MelonLogger.Warning($"FOREST_TOWN_MOULD_STARTERS_PARTIAL docked={docked} expected={definitions.Length}");
            return docked > 0;
        }
#endif
    }
}
