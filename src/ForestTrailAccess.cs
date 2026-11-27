using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Alta.Forests;
using MelonLoader;
using Newtonsoft.Json;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const string TrailAccessResource = "ForestRewrite.Defaults.forest-trail-access.json";

        static void ApplyTrailAccessRamps(ForestGenerator owner, int seed, TrailLayout access,
            MountainTrailLayout oak, MountainTrailLayout townApproach)
        {
            MountainTrailDefinition[] definitions;
            try
            {
                definitions = JsonConvert.DeserializeObject<MountainTrailDefinition[]>(ReadTrailResource(TrailAccessResource));
                if (definitions == null) throw new InvalidDataException("Trail access data is empty.");
            }
            catch (Exception error)
            {
                MelonLogger.Warning("FOREST_TRAIL_ACCESS_SKIPPED: " + error.Message);
                return;
            }

            var parents = new Dictionary<string, MountainTrailLayout>(StringComparer.OrdinalIgnoreCase)
            {
                ["Entrance"] = new MountainTrailLayout { Trace = new MountainTrailTrace(access.Tracks[0]), HalfWidth = TrailHalfWidth },
                ["TownApproach"] = townApproach,
                ["OakExit"] = oak,
                [nameof(access.Mountain)] = access.Mountain,
                [nameof(access.MountainBranch)] = access.MountainBranch,
                [nameof(access.PondTrail)] = access.PondTrail,
                [nameof(access.RedwoodsTrail)] = access.RedwoodsTrail,
                [nameof(access.MushroomTrail)] = access.MushroomTrail,
                [nameof(access.SummitNorthReturn)] = access.SummitNorthReturn,
                [nameof(access.SummitSouthReturn)] = access.SummitSouthReturn,
                [nameof(access.EastTraverse)] = access.EastTraverse,
                [nameof(access.SoutheastUphill)] = access.SoutheastUphill
            };
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var definition in definitions)
            {
                if (definition == null || definition.Seed != seed) continue;
                bool groundRamp = string.Equals(definition.Parent, "Ground", StringComparison.OrdinalIgnoreCase);
                MountainTrailLayout parent = null;
                if (string.IsNullOrWhiteSpace(definition.Name) || !names.Add(definition.Name) ||
                    (!groundRamp && (string.IsNullOrWhiteSpace(definition.Parent) || !parents.TryGetValue(definition.Parent, out parent) || parent == null)))
                {
                    MelonLogger.Warning("FOREST_TRAIL_ACCESS_SKIPPED: Invalid or unavailable route for " + definition.Name);
                    continue;
                }

                var protectedTreads = parents.Values.Concat(access.AccessRamps).Where(trail => trail != null && trail != parent).ToArray();
                bool legacyParent = parent == oak || parent == townApproach || parent == parents["Entrance"];
                var ramp = ApplySurveyedTrail(owner, seed, GradedTrailKind.AccessRamp, definition,
                    CacheHash(JsonConvert.SerializeObject(definition)), "trail-access-v1", "FOREST_TRAIL_ACCESS",
                    default, parent, null, protectedTreads, verifyParent: !legacyParent);
                if (ramp != null) access.AccessRamps.Add(ramp);
            }
        }
    }
}
