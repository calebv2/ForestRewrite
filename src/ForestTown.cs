using System;
using System.IO;
using System.Linq;
using Alta.Forests;
using Alta.Static;
using MelonLoader;
using Newtonsoft.Json;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const float TownBankBlend = 3f;
        const float TownGradeLimit = 4.8f;
        const string NativeCraftingDeck = "environment/crafting/Crafting Deck";
        const string NativeSmelter = "environment/blacksmithing/Smelter";
        const string NativeForge = "environment/blacksmithing/Forge";
        const string NativeChiselDeck = "environment/carpentry/ChiselDeck";
        const int LatestTownLayoutVersion = 6;
        const string NativeTownLectern = "pages/Lectern";
        const string NativeWedgeStorage = "environment/town structures/communal storage prefabs/Woodcut Wedge Storage";
        static readonly Vector3 LegacyWedgeOffset = new Vector3(4f, 7.2f, -1.4f);
        const float LegacySmelterYaw = 30.8f, TownSmelterYaw = 210.8f;
        const float LegacyForgeYaw = 90f, TownForgeYaw = 27.93f, TownForgePitch = -90f;
        static readonly Vector3 WestDeckOffset = new Vector3(-.233f, 4.602f, 3.738f);
        static readonly Vector3 EastDeckOffset = new Vector3(2.843f, 4.602f, 3.738f);
        static readonly Vector3 OuterWestDeckOffset = new Vector3(-3.686035f, 4.586792f, 3.680336f);
        static readonly Vector3 SmelterOffset = new Vector3(-.044f, 5.887f, -6.436f);
        static readonly Vector3 LegacyForgeOffset = new Vector3(-3.2f, 5.94f, 1.1f);
        static readonly Vector3 ForgeOffset = new Vector3(9.378f, 5.193f, .548f);
        static readonly Vector3 LegacyChiselOffset = new Vector3(-2.75f, 7.2f, 1.5f);
        static readonly Vector3 ChiselOffset = new Vector3(1.643f, 7.264f, 4.988f);
        const float LegacyChiselYaw = 90f, ChiselYaw = 142.23f;

        sealed class ForestTownPlan
        {
            public int Version = 0, Seed = -1;
            public TownBuilding[] Buildings = Array.Empty<TownBuilding>();
        }

        sealed class TownBuilding
        {
            public string Prefab = "";
            public float X = 0, Z = 0, PadY = 0, GroundDatum = 0, HalfX = 0, HalfZ = 0;
            public TownStation[] Stations = Array.Empty<TownStation>();
            [JsonIgnore] public Vector3 Position => new Vector3(X, PadY - GroundDatum, Z);

            public float EdgeDistance(float x, float z) => Mathf.Max(Mathf.Abs(x - X) - HalfX, Mathf.Abs(z - Z) - HalfZ);
        }

        sealed class TownStation
        {
            public string Name = "", Resource = "", BookCollection = "";
            public float X = 0, Y = 0, Z = 0, Yaw = 0, Pitch = 0, Roll = 0;
            public bool BakedArt = false, StockMount = false;
            [JsonIgnore] public Vector3 Offset => new Vector3(X, Y, Z);
            [JsonIgnore] public Quaternion Rotation => Quaternion.Euler(0, Yaw, 0) * Quaternion.Euler(Pitch, 0, Roll);
        }

        static void PrepareForestTown(ForestGenerator forest, int seed)
        {
            try
            {
                var plan = JsonConvert.DeserializeObject<ForestTownPlan>(For(forest).Layout.Files[3]);
                if (plan == null || plan.Version < 1 || plan.Version > LatestTownLayoutVersion || plan.Buildings == null || plan.Buildings.Length == 0)
                    throw new InvalidDataException("Invalid forest town layout.");
                if (plan.Seed != seed)
                {
                    MelonLogger.Warning($"FOREST_TOWN_SKIPPED: layout seed {plan.Seed} differs from forest seed {seed}.");
                    return;
                }
                if (plan.Version == 1)
                    UpgradeLegacyTownStations(plan);
                if (plan.Version < 3)
                    UpgradeCarpentryDeck(plan);
                if (plan.Version < 4)
                {
                    UpgradeSmelterMount(plan);
                    AddOuterWestCraftingDeck(plan);
                }
                if (plan.Version < 5)
                    UpgradeTownLecterns(plan);
                if (plan.Version < 6)
                    UpgradeTownStockFixtures(plan);
                else
                    UpgradeCurrentBlacksmithFixtures(plan);
                var state = For(forest);
                foreach (var building in plan.Buildings)
                {
                    if (building == null || string.IsNullOrWhiteSpace(building.Prefab) || building.HalfX <= 0 || building.HalfZ <= 0 ||
                        building.Stations == null || building.Stations.Any(s => s == null || string.IsNullOrWhiteSpace(s.Resource) ||
                            (!string.IsNullOrEmpty(s.BookCollection) && s.Resource != NativeTownLectern) ||
                            Mathf.Abs(s.X) > building.HalfX || Mathf.Abs(s.Z) > building.HalfZ ||
                            !HasTownMountingHeight(building, s)))
                        throw new InvalidDataException("A town building or station has invalid dimensions or placement.");
                    float footprint = new Vector2(building.HalfX, building.HalfZ).magnitude + TownBankBlend;
                    if (!state.Mask.Allows(building.X, building.Z, footprint) || LakeBlocks(forest, building.Position, footprint))
                        throw new InvalidDataException("A town pad crosses the forest boundary or lake.");
                }
                var grade = SurveyTownPads(state.Terrain, plan);
                grade.Apply(state.Terrain.TerrainData);
                state.TownTerrain = grade;
                state.Town = plan;
                MelonLogger.Msg(FormattableString.Invariant($"FOREST_TOWN_TERRAIN_READY buildings={plan.Buildings.Length} cut={grade.Cut:F2}m fill={grade.Fill:F2}m seed={seed}"));
            }
            catch (Exception error) { MelonLogger.Warning("FOREST_TOWN_SKIPPED: " + error.Message); }
        }

        static bool HasTownMountingHeight(TownBuilding building, TownStation station) =>
            station.Y > building.GroundDatum || IsAuthoredTownForge(building, station) ||
            (station.StockMount && station.Y >= building.GroundDatum - .6f);

        static TownStation StockTownStation(string name, string resource, float x, float y, float z, float yaw,
            bool bakedArt = true, float pitch = 0, float roll = 0) => new TownStation
        {
            Name = name, Resource = resource, X = x, Y = y, Z = z, Yaw = yaw, Pitch = pitch, Roll = roll,
            BakedArt = bakedArt, StockMount = true,
        };

        static void UpgradeTownStockFixtures(ForestTownPlan plan)
        {
            foreach (var building in plan.Buildings.Where(building => building?.Stations != null))
            {
                TownStation[] fixtures;
                switch (building.Prefab)
                {
                    case "ATT_TownBlacksmith":
                        UpgradeBlacksmithFixtureMounts(building);
                        fixtures = StockBlacksmithFixtures();
                        break;
                    case "ATT_TownCarpentry": fixtures = StockCarpentryFixtures(); break;
                    case "ATT_TownCrafting": fixtures = StockCraftingFixtures(); break;
                    default: continue;
                }
                AddMissingTownStockFixtures(building, fixtures);
            }
        }

        static void AddMissingTownStockFixtures(TownBuilding building, TownStation[] fixtures)
        {
            var additions = fixtures.Where(fixture => Mathf.Abs(fixture.X) <= building.HalfX && Mathf.Abs(fixture.Z) <= building.HalfZ &&
                HasTownMountingHeight(building, fixture) && !building.Stations.Any(station => station != null &&
                    (string.Equals(station.Name, fixture.Name, StringComparison.OrdinalIgnoreCase) ||
                    Vector3.Distance(station.Offset, fixture.Offset) < .35f))).ToArray();
            building.Stations = building.Stations.Concat(additions).ToArray();
        }

        static bool IsAuthoredTownSmelter(TownBuilding building, TownStation station) =>
            building.Prefab == "ATT_TownBlacksmith" && station != null && station.Resource == NativeSmelter &&
            station.BakedArt && Vector3.Distance(station.Offset, SmelterOffset) < .03f;

        static bool IsAuthoredTownForge(TownBuilding building, TownStation station) =>
            building.Prefab == "ATT_TownBlacksmith" && station != null && station.Resource == NativeForge &&
            station.BakedArt && Vector3.Distance(station.Offset, ForgeOffset) < .03f &&
            Mathf.Abs(Mathf.DeltaAngle(station.Yaw, TownForgeYaw)) < 1 &&
            Mathf.Abs(Mathf.DeltaAngle(station.Pitch, TownForgePitch)) < 1;

        static bool IsAuthoredChiselDeck(TownBuilding building,TownStation station) =>
            building.Prefab=="ATT_TownCarpentry" && station.Resource==NativeChiselDeck &&
            Vector3.Distance(station.Offset,ChiselOffset)<.03f && Mathf.Abs(Mathf.DeltaAngle(station.Yaw,ChiselYaw))<1;

        static void UpgradeCarpentryDeck(ForestTownPlan plan)
        {
            foreach(var building in plan.Buildings.Where(building=>building?.Prefab=="ATT_TownCarpentry" && building.Stations!=null))
            {
                if(building.HalfX<ChiselOffset.x || building.HalfZ<ChiselOffset.z || building.GroundDatum>=ChiselOffset.y ||
                    building.Stations.Any(station=>station!=null && Vector3.Distance(station.Offset,ChiselOffset)<.6f))
                    continue;
                var old=building.Stations.FirstOrDefault(station=>station!=null && station.Resource==NativeChiselDeck &&
                    Vector3.Distance(station.Offset,LegacyChiselOffset)<.03f && Mathf.Abs(Mathf.DeltaAngle(station.Yaw,LegacyChiselYaw))<1);
                if(old==null)continue;
                old.X=ChiselOffset.x;
                old.Y=ChiselOffset.y;
                old.Z=ChiselOffset.z;
                old.Yaw=ChiselYaw;
            }
        }

        static void UpgradeSmelterMount(ForestTownPlan plan)
        {
            foreach (var building in plan.Buildings.Where(building => building?.Stations != null))
            foreach (var station in building.Stations.Where(station => IsAuthoredTownSmelter(building,station) &&
                Mathf.Abs(Mathf.DeltaAngle(station.Yaw,LegacySmelterYaw))<1))
                station.Yaw=TownSmelterYaw;
        }

        static void AddOuterWestCraftingDeck(ForestTownPlan plan)
        {
            foreach (var building in plan.Buildings.Where(building => building?.Prefab == "ATT_TownCrafting" && building.Stations != null))
            {
                if (!building.Stations.Any(station => station != null && station.Resource == NativeCraftingDeck &&
                    station.BakedArt && Vector3.Distance(station.Offset, WestDeckOffset) < .03f) ||
                    building.Stations.Any(station => station != null && Vector3.Distance(station.Offset, OuterWestDeckOffset) < .6f) ||
                    building.HalfX < Mathf.Abs(OuterWestDeckOffset.x) || building.HalfZ < OuterWestDeckOffset.z ||
                    building.GroundDatum >= OuterWestDeckOffset.y) continue;

                building.Stations = building.Stations.Concat(new[]
                {
                    new TownStation
                    {
                        Name = "Crafting Deck (Outer West)", Resource = NativeCraftingDeck,
                        X = OuterWestDeckOffset.x, Y = OuterWestDeckOffset.y, Z = OuterWestDeckOffset.z, Yaw = 180, BakedArt = true,
                    },
                }).ToArray();
            }
        }

        static bool IsLegacyWedgeStation(TownStation station) => station != null && station.Resource == NativeWedgeStorage &&
            Vector3.Distance(station.Offset, LegacyWedgeOffset) < .03f && Mathf.Abs(Mathf.DeltaAngle(station.Yaw, 180)) < 1;

        static void UpgradeTownLecterns(ForestTownPlan plan)
        {
            foreach (var building in plan.Buildings.Where(building => building?.Stations != null))
            {
                bool carpentry = building.Prefab == "ATT_TownCarpentry";
                if (!carpentry && building.Prefab != "ATT_TownCrafting") continue;
                if (carpentry)
                    building.Stations = building.Stations.Where(station => !IsLegacyWedgeStation(station)).ToArray();

                var mount = carpentry ? new Vector3(-5.887329f, 7.164002f, 4.507607f) : new Vector3(-.934021f, 4.586792f, .704338f);
                if (building.HalfX < Mathf.Abs(mount.x) || building.HalfZ < Mathf.Abs(mount.z) || building.GroundDatum >= mount.y ||
                    building.Stations.Any(station => station != null &&
                        (station.Resource == NativeTownLectern || Vector3.Distance(station.Offset, mount) < .6f))) continue;

                building.Stations = building.Stations.Concat(new[]
                {
                    new TownStation
                    {
                        Name = carpentry ? "Carpentry Lectern" : "Crafting Lectern", Resource = NativeTownLectern,
                        X = mount.x, Y = mount.y, Z = mount.z, Yaw = carpentry ? 280.72f : 90.1258f, BakedArt = true,
                        BookCollection = carpentry ? "Chiseling Collection" : "Generic Crafting Collection",
                    },
                }).ToArray();
            }
        }

        static void UpgradeLegacyTownStations(ForestTownPlan plan)
        {
            foreach (var building in plan.Buildings.Where(building =>
                building != null && building.Stations != null))
            {
                if (building.Prefab == "ATT_TownBlacksmith" && building.HalfX >= ForgeOffset.x &&
                    building.HalfZ >= ForgeOffset.z && !building.Stations.Any(station => station != null &&
                        Vector3.Distance(station.Offset, ForgeOffset) < .6f))
                {
                    var forge = building.Stations.FirstOrDefault(station => station != null &&
                        station.Resource == NativeForge && !station.BakedArt &&
                        Vector3.Distance(station.Offset, LegacyForgeOffset) < .03f &&
                        Mathf.Abs(Mathf.DeltaAngle(station.Yaw, LegacyForgeYaw)) < 1);
                    if (forge != null)
                    {
                        forge.X = ForgeOffset.x;
                        forge.Y = ForgeOffset.y;
                        forge.Z = ForgeOffset.z;
                        forge.Yaw = TownForgeYaw;
                        forge.Pitch = TownForgePitch;
                        forge.BakedArt = true;
                    }
                }

                if (building.Prefab != "ATT_TownCrafting") continue;
                bool usesOriginalDeck = building.Stations.Any(station => station != null &&
                    station.Resource == NativeCraftingDeck && station.BakedArt &&
                    Vector3.Distance(station.Offset, WestDeckOffset) < .03f &&
                    Mathf.Abs(Mathf.DeltaAngle(station.Yaw, 180)) < 1);
                bool eastAnchorIsOccupied = building.Stations.Any(station => station != null &&
                    Vector3.Distance(station.Offset, EastDeckOffset) < .6f);
                if (!usesOriginalDeck || eastAnchorIsOccupied || building.HalfX < EastDeckOffset.x ||
                    building.HalfZ < EastDeckOffset.z || building.GroundDatum >= EastDeckOffset.y)
                    continue;
                building.Stations = building.Stations.Concat(new[]
                {
                    new TownStation
                    {
                        Name = "Crafting Deck (East)", Resource = NativeCraftingDeck,
                        X = EastDeckOffset.x, Y = EastDeckOffset.y, Z = EastDeckOffset.z, Yaw = 180, BakedArt = true,
                    },
                }).ToArray();
                MelonLogger.Msg("FOREST_TOWN_LEGACY_LAYOUT: attached the second authored crafting deck.");
            }
        }

        static BaseRiverRoute.Grade SurveyTownPads(TerrainInfo terrain, ForestTownPlan plan)
        {
            Vector3 origin = terrain.Offset, step = terrain.Unit;
            var data = terrain.TerrainData;
            int x0 = Mathf.FloorToInt((plan.Buildings.Min(b => b.X - b.HalfX) - TownBankBlend - origin.x) / step.x);
            int z0 = Mathf.FloorToInt((plan.Buildings.Min(b => b.Z - b.HalfZ) - TownBankBlend - origin.z) / step.z);
            int x1 = Mathf.CeilToInt((plan.Buildings.Max(b => b.X + b.HalfX) + TownBankBlend - origin.x) / step.x);
            int z1 = Mathf.CeilToInt((plan.Buildings.Max(b => b.Z + b.HalfZ) + TownBankBlend - origin.z) / step.z);
            if (x0 < 0 || z0 < 0 || x1 >= data.heightmapResolution || z1 >= data.heightmapResolution)
                throw new InvalidDataException("Town pads exceed the terrain data.");
            float[,] before = data.GetHeights(x0,z0,x1-x0+1,z1-z0+1);
            var after = (float[,])before.Clone();
            float cut = 0, fill = 0;
            for (int z = 0; z < after.GetLength(0); z++)
            for (int x = 0; x < after.GetLength(1); x++)
            {
                float worldX = origin.x+(x0+x)*step.x, worldZ = origin.z+(z0+z)*step.z;
                float oldHeight = before[z,x]*step.y+origin.y, height = oldHeight;
                foreach (var building in plan.Buildings)
                {
                    float distance = building.EdgeDistance(worldX,worldZ);
                    if (distance >= TownBankBlend) continue;
                    float weight = 1-Mathf.SmoothStep(0,1,(distance+1)/(TownBankBlend+1));
                    height = Mathf.Lerp(height,building.PadY-.13f,weight);
                }
                cut = Mathf.Max(cut,oldHeight-height);
                fill = Mathf.Max(fill,height-oldHeight);
                after[z,x] = (height-origin.y)/step.y;
            }
            if (Mathf.Max(cut,fill) > TownGradeLimit)
                throw new InvalidDataException(FormattableString.Invariant($"The town site exceeds {TownGradeLimit:F1}m of grading (cut={cut:F2}m, fill={fill:F2}m)."));
            return new BaseRiverRoute.Grade(x0,z0,before,after,cut,fill);
        }

        static bool TownBlocks(ForestGenerator forest, Vector3 point, float padding = 0, bool forestSurface = false)
        {
            var state=For(forest);
            // Structural placement reserves the whole Hollow. Ordinary surface life only
            // needs to clear the open approach, portal and the first part of the gallery.
            if(state.Hollow!=null && (!forestSurface || point.x < HollowJunction.x+36+padding) &&
                state.Hollow.Near(point,padding))return true;
            var town = state.Town;
            return town != null && town.Buildings.Any(building => building.EdgeDistance(point.x,point.z) < TownBankBlend+padding);
        }

        static bool TownRockOverlap(ForestGenerator forest, SpawnInstruction instruction, Vector3 position, float radius)
        {
            if (radius <= 5 || !TownBlocks(forest,position,Mathf.Min(radius,35))) return false;
            var profile = SceneryGroundingProfile(Get<uint>(instruction,"contentId"));
            if (!profile.Found || (profile.Name.IndexOf("rock",StringComparison.OrdinalIgnoreCase)<0 &&
                profile.Name.IndexOf("boulder",StringComparison.OrdinalIgnoreCase)<0)) return false;

            var rotation = Get<Quaternion>(instruction,"rotation");
            var scale = Get<Vector3>(instruction,"scale");
            var bounds = new Bounds(position + rotation * Vector3.Scale(profile.Bounds.center,scale),Vector3.zero);
            for (int corner = 0; corner < 8; corner++)
                bounds.Encapsulate(position + rotation * Vector3.Scale(BoundsCorner(profile.Bounds,corner),scale));
            return For(forest).Town.Buildings.Any(building =>
                bounds.max.x >= building.X - building.HalfX - 1 && bounds.min.x <= building.X + building.HalfX + 1 &&
                bounds.max.z >= building.Z - building.HalfZ - 1 && bounds.min.z <= building.Z + building.HalfZ + 1 &&
                bounds.max.y >= building.PadY - .25f && bounds.min.y <= building.PadY + 12);
        }

        static void RestoreTownTerrain(ForestGenerator forest)
        {
            if (!states.TryGetValue(forest,out var state) || state.TownTerrain == null || state.Terrain?.TerrainData == null) return;
            state.TownTerrain.Restore(state.Terrain.TerrainData);
        }
    }
}
