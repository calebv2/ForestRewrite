using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Forests;
using Alta.Static;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const float ScenerySupportTolerance = .25f;
        static readonly Dictionary<uint, SceneryGroundProfile> sceneryGroundProfiles =
            new Dictionary<uint, SceneryGroundProfile>();

        sealed class SceneryGroundProfile
        {
            public string Name;
            public Bounds Bounds;
            public bool Found, Protected, GroundProp, TerrainFoliage;
        }

        readonly struct ScenerySupport
        {
            public readonly Vector3 Position;
            public readonly string Status;
            public readonly float Gap;

            public ScenerySupport(Vector3 position, string status, float gap = 0)
            {
                Position = position;
                Status = status;
                Gap = gap;
            }

            public bool Lowered => Status == "lowered";
        }

        static SceneryGroundProfile SceneryGroundingProfile(uint id)
        {
            if (sceneryGroundProfiles.TryGetValue(id, out var result)) return result;
            var prefab = StaticEnvironmentPiece.Load(id)?.Prefab;
            result = new SceneryGroundProfile { Name = prefab ? prefab.name : "" };
            sceneryGroundProfiles.Add(id, result);
            if (!prefab) return result;
            string name = result.Name.ToLowerInvariant();
            // Bridges, cliff parts and terrain inserts have authored offsets and may
            // intentionally span gaps. The forest ground height is not their support.
            result.Protected = prefab is GenerationCore || name.Contains("bridge") || name.Contains("cliff")
                || name.StartsWith("terrain_", StringComparison.Ordinal) || name.Contains("arch")
                || name.Contains("overhang") || name.Contains("hanging") || name.Contains("ledge");
            if (result.Protected) return result;
            var root = prefab.transform;
            result.GroundProp = name.Contains("boulder") || name.Contains("rock") || name.Contains("bush")
                || name.Contains("shrub") || name.Contains("pebble");
            result.TerrainFoliage = name.StartsWith("fern", StringComparison.Ordinal) ||
                name.StartsWith("undergrowth", StringComparison.Ordinal) || name.StartsWith("stick clusters", StringComparison.Ordinal) ||
                name.StartsWith("grass", StringComparison.Ordinal) || name.StartsWith("flower", StringComparison.Ordinal);
            if (name == "grass bush forest large" || name == "dried grass bush forest large")
            {
                // Stock Windows/Android LOD0 meshes in prefab-root space. The
                // dedicated server retains only an interaction trigger for these bushes.
                result.Bounds.SetMinMax(new Vector3(-2.252f, -.294f, -2.459f),
                    new Vector3(1.859f, 1.704f, 2.020f));
                result.Found = true;
                return result;
            }
            if (name == "dried grass bush forest")
            {
                result.Bounds.SetMinMax(new Vector3(-1.289f, -.268f, -.870f),
                    new Vector3(.992f, .721f, 1.380f));
                result.Found = true;
                return result;
            }
            if (name == "bramble vine clump 01")
            {
                // Native Bramble generation uses a bush ground-placement profile.
                result.GroundProp = true;
                result.Bounds.SetMinMax(new Vector3(-2.266f, -2.512f, -2.795f),
                    new Vector3(1.879f, 2.612f, 2.197f));
                result.Found = true;
                return result;
            }
            var renderers = root.GetComponentsInChildren<LODGroup>(true)
                .SelectMany(group => group.GetLODs().Take(1).SelectMany(level => level.renderers))
                .Where(renderer => renderer != null).ToArray();
            var filters = renderers.Length == 0 ? root.GetComponentsInChildren<MeshFilter>(true)
                : renderers.Select(renderer => renderer.GetComponent<MeshFilter>()).Where(filter => filter != null).ToArray();

            void Include(Transform part, Bounds bounds)
            {
                for (int i = 0; i < 8; i++)
                {
                    var point = root.InverseTransformPoint(part.TransformPoint(BoundsCorner(bounds, i)));
                    if (result.Found) result.Bounds.Encapsulate(point);
                    else { result.Bounds = new Bounds(point, Vector3.zero); result.Found = true; }
                }
            }

            if (result.GroundProp)
            {
                foreach (var collider in root.GetComponentsInChildren<MeshCollider>(true))
                    if (collider.enabled && !collider.isTrigger && collider.sharedMesh != null)
                        Include(collider.transform, collider.sharedMesh.bounds);
                foreach (var collider in root.GetComponentsInChildren<BoxCollider>(true))
                    if (collider.enabled && !collider.isTrigger)
                        Include(collider.transform, new Bounds(collider.center, collider.size));
            }
            if (!result.Found)
                foreach (var filter in filters)
                    if (filter.sharedMesh != null && !filter.name.Equals("Impostor", StringComparison.OrdinalIgnoreCase))
                        Include(filter.transform, filter.sharedMesh.bounds);
            return result;
        }

        static Vector3 BoundsCorner(Bounds bounds, int corner) => bounds.center + Vector3.Scale(bounds.extents,
            new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1));

        static bool IsForestRoadBramble(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.IndexOf("Bramble Obstacle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Bramble Vine Clump", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Bramble Bush", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static float TrailSceneryPadding(object instruction, float radius)
        {
            if (instruction is SpawnInstruction spawn)
            {
                var name = TrailSceneryName(Get<uint>(spawn, "contentId"));
                if (IsForestRoadBramble(name) || name.IndexOf("grass bush forest", StringComparison.OrdinalIgnoreCase) >= 0)
                    return Mathf.Max(5f, Mathf.Min(radius + 2f, 35f));
            }
            return Mathf.Min(radius, 35f);
        }

        static readonly Dictionary<uint, string> trailSceneryNames = new Dictionary<uint, string>();

        static string TrailSceneryName(uint id)
        {
            if (!trailSceneryNames.TryGetValue(id, out var name))
                trailSceneryNames[id] = name = StaticEnvironmentPiece.Load(id)?.Prefab?.name ?? "";
            return name;
        }

        static bool FiniteScenery(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        static bool FiniteScenery(Vector3 value) => FiniteScenery(value.x) && FiniteScenery(value.y) && FiniteScenery(value.z);
        static bool FiniteScenery(Quaternion value) =>
            FiniteScenery(value.x) && FiniteScenery(value.y) && FiniteScenery(value.z) && FiniteScenery(value.w);

        static ScenerySupport MeasureScenerySupport(ForestGenerator forest, SpawnInstruction instruction, Vector3 position)
        {
            uint id = Get<uint>(instruction, "contentId");
            var rotation = Get<Quaternion>(instruction, "rotation");
            var scale = Get<Vector3>(instruction, "scale");
            if (!FiniteScenery(position) || !FiniteScenery(rotation) || !FiniteScenery(scale))
                return new ScenerySupport(position, "invalid-transform");
            var profile = SceneryGroundingProfile(id);
            if (string.IsNullOrEmpty(profile.Name)) return new ScenerySupport(position, "missing-prefab");
            if (profile.Protected) return new ScenerySupport(position, "authored");
            if (!profile.Found) return new ScenerySupport(position, "no-contact-bounds");
            var bounds = profile.Bounds;
            if (bounds.size.y > 12 || Mathf.Max(bounds.size.x, bounds.size.z) > 24)
                return new ScenerySupport(position, "large");
            float lowest = float.PositiveInfinity, highest = float.NegativeInfinity;
            for (int i = 0; i < 8; i++)
            {
                float y = (rotation * Vector3.Scale(BoundsCorner(bounds, i), scale)).y;
                lowest = Mathf.Min(lowest, y);
                highest = Mathf.Max(highest, y);
            }
            if (highest - lowest > 16) return new ScenerySupport(position, "large");

            var terrain = For(forest).Terrain;
            float support = terrain.GetHeightAtPosition(position.x, position.z);
            if (!FiniteScenery(support)) return new ScenerySupport(position, "invalid-height");
            if (profile.GroundProp)
            {
                // A stone or bush resting on the higher side of a slope should not
                // be pulled down merely because the pivot samples the lower side.
                for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                    {
                        var offset = rotation * Vector3.Scale(new Vector3(bounds.center.x + x * bounds.extents.x * .6f,
                            bounds.min.y, bounds.center.z + z * bounds.extents.z * .6f), scale);
                        float height = terrain.GetHeightAtPosition(position.x + offset.x, position.z + offset.z);
                        if (FiniteScenery(height)) support = Mathf.Max(support, height);
                    }
            }
            // Some scattered plants have a positive offset from their pivot to
            // their lowest mesh vertex. Test that base against the ground too.
            if (profile.GroundProp || profile.TerrainFoliage) support -= Mathf.Max(0, lowest);
            float gap = position.y - support;
            if (gap <= ScenerySupportTolerance) return new ScenerySupport(position, "supported", gap);
            position.y = support;
            return new ScenerySupport(position, "lowered", gap);
        }

        static (uint Id, Vector3 Position, Quaternion Rotation, Vector3 Scale) SceneryPlacementKey(
            SpawnInstruction instruction, Vector3 position)
        {
            var rotation = Get<Quaternion>(instruction, "rotation");
            if (rotation.w < 0 || (rotation.w == 0 && (rotation.x < 0 || (rotation.x == 0
                && (rotation.y < 0 || (rotation.y == 0 && rotation.z < 0))))))
                rotation = new Quaternion(-rotation.x, -rotation.y, -rotation.z, -rotation.w);
            return (Get<uint>(instruction, "contentId"), position, rotation, Get<Vector3>(instruction, "scale"));
        }

        static InstructionSet RemoveDuplicateScenery(Instruction[] planned, InstructionSet original)
        {
            // Identical instances in one instruction set have the same lifetime.
            // Preserve authored overlaps between different pieces and between chunks.
            var seen = new HashSet<(uint, Vector3, Quaternion, Vector3)>();
            InstructionSet filtered = null;
            for (int i = 0; i < planned.Length; i++)
            {
                var instruction = planned[i];
                if (instruction is SpawnInstruction spawn
                    && !seen.Add(SceneryPlacementKey(spawn, Get<Vector3>(spawn, "position"))))
                {
                    if (filtered == null)
                    {
                        filtered = new InstructionSet();
                        for (int previous = 0; previous < i; previous++) filtered.Add(planned[previous]);
                    }
                }
                else filtered?.Add(instruction);
            }
            return filtered ?? original;
        }
    }
}
