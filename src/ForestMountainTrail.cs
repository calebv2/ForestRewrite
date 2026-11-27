using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Alta.Forests;
using MelonLoader;
using Newtonsoft.Json;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const string MountainResource = "ForestRewrite.Defaults.mountain-trail.json";
        const float MountainGradeLimit = .193f;
        const float MountainTreadEarthworkLimit = 18f;
        const float MountainBankEarthworkLimit = 22f;
        const float MountainTileSize = 24f;
        const float MountainJoinLength = 48f;
        const float BranchJunctionLength = 26f;
        const float NaturalLandingLength = 10f;
        const float PondWaterClearance = .35f;
        const float PondMaxLandingClearance = 9f;
        const float PondAccessShoreBuffer = 8f;
        const float GroundAccessBlend = 3f;

        enum GradedTrailKind { Summit, Branch, Pond, Redwoods, Mushroom, SummitNorthReturn, SummitSouthReturn, EastTraverse, SoutheastUphill, AccessRamp }

        sealed class MountainTrailDefinition
        {
            public int Seed { get; set; }
            public float HalfWidth { get; set; }
            public float BankWidth { get; set; }
            public string Parent { get; set; }
            public string Name { get; set; }
            public MountainTrailPoint[] Points { get; set; }
        }

        struct MountainTrailPoint
        {
            // The game console registers a string converter for Vector3. The embedded survey uses JSON objects.
            [JsonProperty("x", Required = Required.Always)] public float X { get; set; }
            [JsonProperty("y", Required = Required.Always)] public float Y { get; set; }
            [JsonProperty("z", Required = Required.Always)] public float Z { get; set; }
        }

        sealed class MountainTrailLayout
        {
            public string Name;
            public MountainTrailTrace Trace;
            public float HalfWidth;
            public BaseRiverRoute.Grade Grade;
#if FOREST_CLIENT
            public Color[] OriginalPaint;
            public Color[] AppliedPaint;
            public RectInt PaintArea;
#endif
        }

        readonly struct MountainSegment
        {
            readonly Vector3 start;
            readonly Vector2 direction;
            readonly float inverseLengthSquared, rise;
            internal readonly Vector2 Min, Max;

            internal MountainSegment(Vector3 start, Vector3 end)
            {
                this.start = start;
                direction = new Vector2(end.x - start.x, end.z - start.z);
                inverseLengthSquared = 1 / direction.sqrMagnitude;
                rise = end.y - start.y;
                Min = new Vector2(Mathf.Min(start.x, end.x), Mathf.Min(start.z, end.z));
                Max = new Vector2(Mathf.Max(start.x, end.x), Mathf.Max(start.z, end.z));
            }

            internal float Measure(float x, float z, out float level)
            {
                var delta = new Vector2(x - start.x, z - start.z);
                float t = Mathf.Clamp01(Vector2.Dot(delta, direction) * inverseLengthSquared);
                level = start.y + t * rise;
                return (delta - t * direction).sqrMagnitude;
            }
        }

        sealed class MountainTrailTrace
        {
            readonly Dictionary<Vector2Int, List<MountainSegment>> tiles = new Dictionary<Vector2Int, List<MountainSegment>>();
            readonly MountainSegment[] segments;
            readonly Vector2 min, max;
            public readonly Vector3[] Points;

            public MountainTrailTrace(Vector3[] points)
            {
                Points = points;
                min = new Vector2(points.Min(point => point.x), points.Min(point => point.z));
                max = new Vector2(points.Max(point => point.x), points.Max(point => point.z));
                segments = new MountainSegment[points.Length - 1];
                for (int i = 0; i < segments.Length; i++)
                {
                    var segment = new MountainSegment(points[i], points[i + 1]);
                    segments[i] = segment;
                    for (int z = Tile(segment.Min.y); z <= Tile(segment.Max.y); z++)
                    for (int x = Tile(segment.Min.x); x <= Tile(segment.Max.x); x++)
                    {
                        var key = new Vector2Int(x, z);
                        if (!tiles.TryGetValue(key, out var entries))
                            tiles[key] = entries = new List<MountainSegment>();
                        entries.Add(segment);
                    }
                }
            }

            public bool Contains(Vector3 point, float radius)
                => NearbyDistanceSquared(point, radius, firstHit: true) <= radius * radius;

            public float Distance(Vector3 point, float radius)
                => Mathf.Sqrt(NearbyDistanceSquared(point, radius, firstHit: false));

            float NearbyDistanceSquared(Vector3 point, float radius, bool firstHit)
            {
                if (radius < 0 || point.x < min.x - radius || point.x > max.x + radius ||
                    point.z < min.y - radius || point.z > max.y + radius)
                    return float.PositiveInfinity;
                float square = radius * radius;
                float nearest = float.PositiveInfinity;
                for (int z = Tile(point.z - radius); z <= Tile(point.z + radius); z++)
                for (int x = Tile(point.x - radius); x <= Tile(point.x + radius); x++)
                    if (tiles.TryGetValue(new Vector2Int(x, z), out var entries))
                        foreach (var segment in entries)
                        {
                            float distance = segment.Measure(point.x, point.z, out _);
                            if (distance > square) continue;
                            if (firstHit) return distance;
                            nearest = Mathf.Min(nearest, distance);
                        }
                return nearest;
            }

            public RectInt Area(Vector3 origin, Vector3 step, float radius, int width, int height)
            {
                int x = Mathf.Max(0, Mathf.FloorToInt((min.x - radius - origin.x) / step.x));
                int z = Mathf.Max(0, Mathf.FloorToInt((min.y - radius - origin.z) / step.z));
                int lastX = Mathf.Min(width - 1, Mathf.CeilToInt((max.x + radius - origin.x) / step.x));
                int lastZ = Mathf.Min(height - 1, Mathf.CeilToInt((max.y + radius - origin.z) / step.z));
                return new RectInt(x, z, lastX - x + 1, lastZ - z + 1);
            }

            public void Raster(Vector3 origin, Vector3 step, RectInt area, float radius, Action<int, int, float, float, float, float> visit)
            {
                float radiusSquared = radius * radius;
                var squared = new float[area.height, area.width];
                var levels = new float[area.height, area.width];
                // Zero denotes an untouched grid point. Store a bias to retain true zero-distance hits.
                const float bias = .0001f;
                foreach (var segment in segments)
                {
                    int x0 = Mathf.Max(area.xMin, Mathf.CeilToInt((segment.Min.x - radius - origin.x) / step.x));
                    int z0 = Mathf.Max(area.yMin, Mathf.CeilToInt((segment.Min.y - radius - origin.z) / step.z));
                    int x1 = Mathf.Min(area.xMax - 1, Mathf.FloorToInt((segment.Max.x + radius - origin.x) / step.x));
                    int z1 = Mathf.Min(area.yMax - 1, Mathf.FloorToInt((segment.Max.y + radius - origin.z) / step.z));
                    for (int z = z0; z <= z1; z++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float distance = segment.Measure(origin.x + x * step.x, origin.z + z * step.z, out float level);
                        if (distance >= radiusSquared) continue;
                        int column = x - area.x, row = z - area.y;
                        if (squared[row, column] != 0 && distance + bias >= squared[row, column]) continue;
                        squared[row, column] = distance + bias;
                        levels[row, column] = level;
                    }
                }
                for (int z = 0; z < area.height; z++)
                for (int x = 0; x < area.width; x++)
                    if (squared[z, x] > 0)
                        visit(x, z, origin.x + (area.x + x) * step.x, origin.z + (area.y + z) * step.z,
                            Mathf.Sqrt(squared[z, x] - bias), levels[z, x]);
            }

            static int Tile(float value) => Mathf.FloorToInt(value / MountainTileSize);
        }

        static void ApplyMountainTrail(ForestGenerator owner, int seed, TrailLayout access)
        {
            access.Mountain = ApplyGradedTrail(owner, seed, GradedTrailKind.Summit, access.Tracks[1].Last());
            if (access.Mountain != null)
                access.MountainBranch = ApplyGradedTrail(owner, seed, GradedTrailKind.Branch, default, access.Mountain);
            var oak = new MountainTrailLayout { Trace = new MountainTrailTrace(access.ExitTrack), HalfWidth = TrailHalfWidth };
            access.PondTrail = ApplyGradedTrail(owner, seed, GradedTrailKind.Pond, access.ExitTrack.Last(), oak);
            if (access.PondTrail != null)
            {
                access.RedwoodsTrail = ApplyGradedTrail(owner, seed, GradedTrailKind.Redwoods, default, access.PondTrail);
                access.MushroomTrail = ApplyGradedTrail(owner, seed, GradedTrailKind.Mushroom, default, access.PondTrail, access.RedwoodsTrail);
            }
            else
            {
                MelonLogger.Warning("FOREST_REDWOODS_TRAIL_SKIPPED: The pond path junction is unavailable.");
                MelonLogger.Warning("FOREST_MUSHROOM_TRAIL_SKIPPED: The pond path junction is unavailable.");
            }
            if (access.Mountain != null)
            {
                access.SummitNorthReturn = ApplyGradedTrail(owner, seed, GradedTrailKind.SummitNorthReturn,
                    default, access.Mountain, access.MountainBranch);
                access.SummitSouthReturn = ApplyGradedTrail(owner, seed, GradedTrailKind.SummitSouthReturn,
                    default, access.Mountain, access.MountainBranch);
            }
            else
            {
                MelonLogger.Warning("FOREST_SUMMIT_NORTH_RETURN_SKIPPED: The summit trail is unavailable.");
                MelonLogger.Warning("FOREST_SUMMIT_SOUTH_RETURN_SKIPPED: The summit trail is unavailable.");
            }
            var townApproach = new MountainTrailLayout { Trace = new MountainTrailTrace(access.Tracks[1]), HalfWidth = TrailHalfWidth };
            access.EastTraverse = ApplyGradedTrail(owner, seed, GradedTrailKind.EastTraverse, default, townApproach);
            if (access.MountainBranch != null)
                access.SoutheastUphill = ApplyGradedTrail(owner, seed, GradedTrailKind.SoutheastUphill,
                    access.MountainBranch.Trace.Points.Last(), access.MountainBranch);
            else
                MelonLogger.Warning("FOREST_SOUTHEAST_UPHILL_SKIPPED: The southeast trail end is unavailable.");
            ApplyTrailAccessRamps(owner, seed, access, oak, townApproach);
        }

        static bool MountainTrackBlocks(MountainTrailLayout track, Vector3 point, float padding) =>
            track != null && track.Trace.Contains(point, track.HalfWidth + padding);

        static MountainTrailLayout ApplyGradedTrail(ForestGenerator owner, int seed, GradedTrailKind kind, Vector3 requiredStart,
            MountainTrailLayout existing = null, MountainTrailLayout adjacent = null)
        {
            var (resource, cacheTag, logTag) = kind switch
            {
                GradedTrailKind.Branch => ("ForestRewrite.Defaults.mountain-branch.json", "mountain-branch-v1", "FOREST_MOUNTAIN_BRANCH"),
                GradedTrailKind.Pond => ("ForestRewrite.Defaults.forest-pond-trail.json", "pond-trail-v1", "FOREST_POND_TRAIL"),
                GradedTrailKind.Redwoods => ("ForestRewrite.Defaults.forest-redwoods-trail.json", "redwoods-trail-v1", "FOREST_REDWOODS_TRAIL"),
                GradedTrailKind.Mushroom => ("ForestRewrite.Defaults.forest-mushroom-trail.json", "mushroom-trail-v1", "FOREST_MUSHROOM_TRAIL"),
                GradedTrailKind.SummitNorthReturn => ("ForestRewrite.Defaults.forest-summit-north-return.json", "summit-north-return-v1", "FOREST_SUMMIT_NORTH_RETURN"),
                GradedTrailKind.SummitSouthReturn => ("ForestRewrite.Defaults.forest-summit-south-return.json", "summit-south-return-v1", "FOREST_SUMMIT_SOUTH_RETURN"),
                GradedTrailKind.EastTraverse => ("ForestRewrite.Defaults.forest-east-traverse.json", "east-traverse-v1", "FOREST_EAST_TRAVERSE"),
                GradedTrailKind.SoutheastUphill => ("ForestRewrite.Defaults.forest-southeast-uphill.json", "southeast-uphill-v1", "FOREST_SOUTHEAST_UPHILL"),
                _ => (MountainResource, "mountain-trail-v1", "FOREST_MOUNTAIN_TRAIL")
            };
            try
            {
                string json = ReadTrailResource(resource);
                var definition = JsonConvert.DeserializeObject<MountainTrailDefinition>(json);
                if (definition == null) throw new InvalidDataException("Trail data is empty.");
                return ApplySurveyedTrail(owner, seed, kind, definition, CacheHash(json), cacheTag, logTag, requiredStart, existing, adjacent);
            }
            catch (Exception error)
            {
                MelonLogger.Warning(logTag + "_SKIPPED: " + error.Message);
                return null;
            }
        }

        static string ReadTrailResource(string resource)
        {
            using (var stream = typeof(ForestRewriteMod).Assembly.GetManifestResourceStream(resource))
            {
                if (stream == null) throw new InvalidDataException("Trail data is missing from this build.");
                using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
            }
        }

        static MountainTrailLayout ApplySurveyedTrail(ForestGenerator owner, int seed, GradedTrailKind kind,
            MountainTrailDefinition definition, string identity, string cacheTag, string logTag, Vector3 requiredStart,
            MountainTrailLayout existing, MountainTrailLayout adjacent, MountainTrailLayout[] protectedTreads = null,
            bool verifyParent = true)
        {
            var state = For(owner);
            MountainTrailLayout layout = null;
            bool gradingAttempted = false;
            string context = kind == GradedTrailKind.AccessRamp ? " name=" + definition.Name : "";
            try
            {
                if (definition.Seed != seed) return null;
                bool pond = kind == GradedTrailKind.Pond;
                bool groundRamp = kind == GradedTrailKind.AccessRamp && existing == null;
                bool shoreRamp = kind == GradedTrailKind.AccessRamp && string.Equals(definition.Parent, "PondTrail", StringComparison.OrdinalIgnoreCase);
                bool returnRamp = kind == GradedTrailKind.SummitNorthReturn || kind == GradedTrailKind.SummitSouthReturn;
                bool naturalLanding = pond || returnRamp || kind == GradedTrailKind.EastTraverse ||
                    kind == GradedTrailKind.SoutheastUphill || kind == GradedTrailKind.Mushroom || kind == GradedTrailKind.AccessRamp;
                if (returnRamp && !string.IsNullOrWhiteSpace(definition.Parent) &&
                    !string.Equals(definition.Parent, "summit", StringComparison.OrdinalIgnoreCase))
                {
                    if (kind != GradedTrailKind.SummitSouthReturn || !string.Equals(definition.Parent, "southeast", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("The return ramp declares an invalid parent trail.");
                    var summit = existing;
                    existing = adjacent ?? throw new InvalidDataException("The southeast trail is unavailable.");
                    adjacent = summit;
                }

                Vector3[] points = ValidateMountainTrail(owner, state, definition, kind, requiredStart, existing, returnRamp, naturalLanding,
                    shoreRamp, groundRamp, protectedTreads, out float length, out float maximumGrade);
                layout = new MountainTrailLayout { Name = definition.Name, Trace = new MountainTrailTrace(points), HalfWidth = definition.HalfWidth };
                layout.Grade = SurveyMountainGrade(owner, state, layout, definition.BankWidth, existing, adjacent, pond, naturalLanding,
                    shoreRamp, groundRamp, protectedTreads);
                gradingAttempted = true;
                layout.Grade.Apply(state.Terrain.TerrainData);
                VerifyMountainTread(state.Terrain, points, layout.HalfWidth);
                // The access road uses its own cross section. Its junction weight protects the road, and the new tread check covers the merge.
                if (existing != null && verifyParent && kind != GradedTrailKind.EastTraverse)
                    VerifyMountainTread(state.Terrain, existing.Trace.Points, existing.HalfWidth);
                if (adjacent != null) VerifyMountainTread(state.Terrain, adjacent.Trace.Points, adjacent.HalfWidth);
#if FOREST_CLIENT
                try { PaintMountainTrail(owner, state, layout, pond ? existing.Trace.Points : null, pond); }
                catch (Exception error)
                {
                    TryRestoreMountainPaint(state, layout, compareApplied: false);
                    MelonLogger.Warning(logTag + "_PAINT_FAILED" + context + ": " + error.Message);
                }
#endif
                state.StaticKey = CacheHash(state.StaticKey + "|" + cacheTag + "|" + identity);
                float rise = points[points.Length - 1].y - points[0].y;
                MelonLogger.Msg(FormattableString.Invariant($"{logTag}_READY{context} length={length:F1}m rise={rise:F1}m grade={maximumGrade:P1} cut={layout.Grade.Cut:F2}m fill={layout.Grade.Fill:F2}m"));
                return layout;
            }
            catch (Exception error)
            {
                if (gradingAttempted) ReleaseMountainTrail(state, layout);
                MelonLogger.Warning(logTag + "_SKIPPED" + context + ": " + error.Message);
                return null;
            }
        }

        static Vector3[] ValidateMountainTrail(ForestGenerator owner, State state, MountainTrailDefinition definition,
            GradedTrailKind kind, Vector3 requiredStart, MountainTrailLayout existing, bool returnRamp, bool naturalLanding,
            bool shoreRamp, bool groundRamp, MountainTrailLayout[] protectedTreads, out float length, out float maximumGrade)
        {
            var survey = definition.Points;
            if (survey == null || survey.Length < 2 || survey.Length > 2000 ||
                !(definition.HalfWidth >= 2 && definition.HalfWidth <= 4 && definition.BankWidth >= 3 && definition.BankWidth <= 8))
                throw new InvalidDataException("Mountain trail dimensions are invalid.");
            var points = survey.Select(point => new Vector3(point.X, point.Y, point.Z)).ToArray();
            var start = points[0];
            if (returnRamp || kind == GradedTrailKind.Branch || kind == GradedTrailKind.Redwoods ||
                kind == GradedTrailKind.Mushroom || kind == GradedTrailKind.EastTraverse || (kind == GradedTrailKind.AccessRamp && !groundRamp))
            {
                if (!existing.Trace.Contains(start, .05f))
                    throw new InvalidDataException("The trail does not meet its surveyed parent route.");
            }
            else if (!groundRamp)
            {
                if (Mathf.Abs(start.x - requiredStart.x) > .05f || Mathf.Abs(start.z - requiredStart.z) > .05f)
                    throw new InvalidDataException("The trail does not meet its existing path junction.");
                start = requiredStart;
            }
            float joinAdjustment = state.Terrain.GetHeightAtPosition(start.x, start.z) - points[0].y;
            if (Mathf.Abs(joinAdjustment) > 4)
                throw new InvalidDataException(FormattableString.Invariant($"Mountain trail join differs from the in-game ground by {joinAdjustment:F2}m."));

            length = 0;
            maximumGrade = 0;
            var terrain = state.Terrain;
            var min = terrain.Offset;
            var max = min + terrain.Size;
            float protectedRadius = definition.HalfWidth + Mathf.Max(terrain.Unit.x, terrain.Unit.z);
            bool pond = kind == GradedTrailKind.Pond;
            var stations = new float[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                var point = points[i];
                if (!(point.x >= min.x + protectedRadius && point.x <= max.x - protectedRadius &&
                    point.z >= min.z + protectedRadius && point.z <= max.z - protectedRadius &&
                    point.y >= min.y && point.y <= max.y))
                    throw new InvalidDataException($"Mountain trail point {i} falls outside the runtime terrain.");
                float segmentLength = i == 0 ? 0 : MountainHorizontal(point - points[i - 1]).magnitude;
                if (i != 0 && (segmentLength < .05f || segmentLength > 32))
                    throw new InvalidDataException($"Mountain trail point {i} has an invalid spacing.");
                length += segmentLength;
                stations[i] = length;
            }

            float landingAdjustment = 0;
            if (naturalLanding)
            {
                var end = points[points.Length - 1];
                float nativeGround = terrain.GetHeightAtPosition(end.x, end.z);
                if (pond)
                {
                    if (state.LakeWater == null || !LakeNear(end.x, end.z, PondMaxLandingClearance, state.LakeCenter, state.LakeScale))
                        throw new InvalidDataException("The trail's landing is outside the surveyed lake shore.");
                    if (nativeGround <= state.LakeWater.transform.position.y + .08f)
                        throw new InvalidDataException("The trail's landing is below the lake's water level.");
                }
                landingAdjustment = nativeGround - end.y;
                if (Mathf.Abs(landingAdjustment) > 4)
                    throw new InvalidDataException("The planned landing lies too far above or below the existing ground.");
            }

            for (int i = 0; i < points.Length; i++)
            {
                var point = points[i];
                point.y += joinAdjustment * (1 - Mathf.SmoothStep(0, 1, stations[i] / (groundRamp ? GroundAccessBlend : MountainJoinLength)));
                if (naturalLanding)
                    point.y += landingAdjustment * (1 - Mathf.SmoothStep(0, 1, (length - stations[i]) / (groundRamp ? GroundAccessBlend : NaturalLandingLength)));
                points[i] = point;
                if (i == 0)
                {
                    CheckClearance(point, 0);
                    continue;
                }
                var previous = points[i - 1];
                float segmentLength = MountainHorizontal(point - previous).magnitude;
                float grade = Mathf.Abs(point.y - previous.y) / segmentLength;
                if (grade > MountainGradeLimit)
                    throw new InvalidDataException(FormattableString.Invariant($"Mountain trail point {i} exceeds the uphill grade limit ({grade:P1})."));
                maximumGrade = Mathf.Max(maximumGrade, grade);
                int steps = Mathf.CeilToInt(segmentLength);
                for (int j = 1; j <= steps; j++)
                {
                    float t = (float)j / steps;
                    CheckClearance(Vector3.Lerp(previous, point, t), Mathf.Lerp(stations[i - 1], stations[i], t));
                }
            }
            return points;

            void CheckClearance(Vector3 point, float station)
            {
                // LakeBlocks adds a 3m scenery buffer. A dry pond landing uses the actual bank instead.
                float lakePadding = pond ? protectedRadius + PondWaterClearance - 3 : protectedRadius + LakeBlendWidth;
                if (shoreRamp) lakePadding = protectedRadius + definition.BankWidth + PondAccessShoreBuffer - 3;
                if (!state.Mask.Allows(point.x, point.z, protectedRadius) ||
                    LakeBlocks(owner, point, lakePadding) ||
                    TownBlocks(owner, point, protectedRadius - TownBankBlend))
                    throw new InvalidDataException(FormattableString.Invariant($"Mountain trail tread overlaps protected terrain near ({point.x:F1}, {point.z:F1})."));
                if (existing != null && station > BranchJunctionLength && existing.Trace.Contains(point, existing.HalfWidth + protectedRadius))
                    throw new InvalidDataException(FormattableString.Invariant($"The trail returns too close to its junction path near ({point.x:F1}, {point.z:F1})."));
                if (kind == GradedTrailKind.AccessRamp || kind == GradedTrailKind.Mushroom)
                {
                    float bankMargin = protectedRadius + definition.BankWidth;
                    var horizontal = new Vector2(point.x, point.z);
                    if (owner.RiverGenerator != null && owner.RiverGenerator.Distance(horizontal, true) < bankMargin)
                        throw new InvalidDataException(FormattableString.Invariant($"The access ramp overlaps a river bank near ({point.x:F1}, {point.z:F1})."));
                    if (protectedTreads != null && protectedTreads.Any(trail => trail.Trace.Contains(point, trail.HalfWidth + protectedRadius)))
                        throw new InvalidDataException(FormattableString.Invariant($"The access ramp overlaps another trail near ({point.x:F1}, {point.z:F1})."));
                }
            }
        }

        static BaseRiverRoute.Grade SurveyMountainGrade(ForestGenerator owner, State state, MountainTrailLayout layout, float bankWidth,
            MountainTrailLayout existing, MountainTrailLayout adjacent, bool pond, bool naturalLanding, bool shoreRamp,
            bool groundRamp, MountainTrailLayout[] protectedTreads)
        {
            var terrain = state.Terrain;
            var data = terrain.TerrainData;
            Vector3 step = terrain.Unit;
            // Reserve a heightmap-cell apron so the whole walking surface interpolates to the target grade.
            float cell = Mathf.Max(step.x, step.z);
            float core = layout.HalfWidth + cell;
            float radius = core + bankWidth;
            var start = layout.Trace.Points[0];
            var landing = layout.Trace.Points.Last();
            var area = layout.Trace.Area(terrain.Offset, step, radius, data.heightmapResolution, data.heightmapResolution);
            var before = data.GetHeights(area.x, area.y, area.width, area.height);
            var after = (float[,])before.Clone();
            float cut = 0, fill = 0;
            layout.Trace.Raster(terrain.Offset, step, area, radius, (x, z, wx, wz, distance, height) =>
            {
                if (!state.Mask.Contains(wx, wz)) return;
                var position = new Vector3(wx, height, wz);
                if (!pond && !shoreRamp && LakeBlocks(owner, position, LakeBlendWidth)) return;
                float safeTownEdge = MountainTownBankWeight(state, wx, wz);
                float border = (float)state.Mask.BorderDistance(wx, wz);
                float weight = (1 - Mathf.SmoothStep(0, 1, (distance - core) / bankWidth)) *
                    Mathf.SmoothStep(0, 1, border / core) * safeTownEdge;
                if (existing != null) weight *= MountainTrailJunctionWeight(existing, position, cell);
                if (adjacent != null) weight *= MountainTrailJunctionWeight(adjacent, position, cell);
                if (protectedTreads != null)
                    foreach (var trail in protectedTreads) weight *= MountainTrailJunctionWeight(trail, position, cell);
                float ground = terrain.Offset.y + before[z, x] * step.y;
                if (shoreRamp) weight *= PondDryBankWeight(state, position, ground);
                if (groundRamp)
                    weight *= Mathf.SmoothStep(0, 1, MountainHorizontal(position - start).magnitude / GroundAccessBlend);
                // Finish at the original height, with land beyond the endpoint available in either direction.
                if (naturalLanding)
                {
                    float landingLength = groundRamp ? GroundAccessBlend : NaturalLandingLength;
                    float landingWeight = Mathf.SmoothStep(0, 1, MountainHorizontal(position - landing).magnitude / landingLength);
                    if (pond)
                    {
                        // Keep the water's perimeter fixed.
                        landingWeight = PondDryBankWeight(state, position, ground) * landingWeight;
                    }
                    weight *= landingWeight;
                }
                float adjustment = (height - terrain.Offset.y - before[z, x] * step.y) * weight;
                if (distance <= layout.HalfWidth && Mathf.Abs(adjustment) > MountainTreadEarthworkLimit)
                    throw new InvalidDataException(FormattableString.Invariant($"Mountain trail tread exceeds the {MountainTreadEarthworkLimit:F0}m earthwork limit near ({wx:F1}, {wz:F1})."));
                cut = Mathf.Max(cut, -adjustment);
                fill = Mathf.Max(fill, adjustment);
                after[z, x] += adjustment / step.y;
            });
            if (Mathf.Max(cut, fill) > MountainBankEarthworkLimit)
                throw new InvalidDataException(FormattableString.Invariant($"Mountain trail apron or banks exceed the {MountainBankEarthworkLimit:F0}m earthwork limit (cut={cut:F2}m, fill={fill:F2}m)."));
            return new BaseRiverRoute.Grade(area.x, area.y, before, after, cut, fill);
        }

        static float MountainTrailJunctionWeight(MountainTrailLayout existing, Vector3 position, float cell)
        {
            float core = existing.HalfWidth + cell;
            float taper = cell * 1.5f;
            float distance = existing.Trace.Distance(position, core + taper);
            return Mathf.SmoothStep(0, 1, (distance - core) / taper);
        }

        static float PondDryBankWeight(State state, Vector3 position, float ground)
        {
            if (!LakeNear(position.x, position.z, LakeBlendWidth, state.LakeCenter, state.LakeScale)) return 1;
            float waterLevel = state.LakeWater.transform.position.y;
            if (Mathf.Min(ground, position.y) <= waterLevel + .08f) return 0;
            var delta = new Vector2(position.x, position.z) - state.LakeCenter;
            float dryClearance = -LakeSignedDistance(delta / state.LakeScale) * state.LakeScale;
            return Mathf.SmoothStep(0, 1, (dryClearance - PondWaterClearance) / 2.5f);
        }

        static float MountainTownBankWeight(State state, float x, float z)
        {
            if (state.Town == null) return 1;
            float distance = float.PositiveInfinity;
            foreach (var building in state.Town.Buildings)
                distance = Mathf.Min(distance, building.EdgeDistance(x, z));
            return Mathf.SmoothStep(0, 1, distance / TownBankBlend);
        }

        static void VerifyMountainTread(TerrainInfo terrain, Vector3[] points, float halfWidth)
        {
            for (int i = 1; i < points.Length; i++)
            {
                var a = points[i - 1];
                var b = points[i];
                var offset = MountainHorizontal(b - a);
                int samples = Mathf.CeilToInt(offset.magnitude / 1.5f);
                var across = new Vector2(-offset.y, offset.x).normalized * (halfWidth * .75f);
                for (int j = 0; j <= samples; j++)
                {
                    var point = Vector3.Lerp(a, b, (float)j / samples);
                    float center = terrain.GetHeightAtPosition(point.x, point.z);
                    float left = terrain.GetHeightAtPosition(point.x - across.x, point.z - across.y);
                    float right = terrain.GetHeightAtPosition(point.x + across.x, point.z + across.y);
                    if (!(Mathf.Abs(center - point.y) <= .55f && Mathf.Abs(left - center) <= .8f && Mathf.Abs(right - center) <= .8f))
                        throw new InvalidDataException(FormattableString.Invariant($"Graded tread is uneven near ({point.x:F1}, {point.z:F1})."));
                }
            }
        }

        static Vector2 MountainHorizontal(Vector3 value) => new Vector2(value.x, value.z);

        static void ReleaseMountainTrail(State state, MountainTrailLayout layout)
        {
            if (layout == null) return;
#if FOREST_CLIENT
            TryRestoreMountainPaint(state, layout, compareApplied: true);
#endif
            try
            {
                if (state.Terrain?.TerrainData != null) layout.Grade.Restore(state.Terrain.TerrainData);
            }
            catch (Exception error) { MelonLogger.Warning("FOREST_MOUNTAIN_TERRAIN_RESTORE_FAILED: " + error.Message); }
        }

#if FOREST_CLIENT
        static void PaintMountainTrail(ForestGenerator owner, State state, MountainTrailLayout layout, Vector3[] leadIn, bool pond)
        {
            var terrain = state.Terrain;
            var texture = terrain.Splat;
            Vector3 step = terrain.Unit * 2;
            float radius = layout.HalfWidth + 1.5f;
            var trace = leadIn == null ? layout.Trace :
                new MountainTrailTrace(leadIn.Take(leadIn.Length - 1).Concat(layout.Trace.Points).ToArray());
            layout.PaintArea = trace.Area(terrain.Offset, step, radius, texture.width, texture.height);
            var a = layout.PaintArea;
            var originalPaint = texture.GetPixels(a.x, a.y, a.width, a.height);
            var paint = (Color[])originalPaint.Clone();
            trace.Raster(terrain.Offset, step, a, radius, (x, z, wx, wz, distance, height) =>
            {
                var position = new Vector3(wx, height, wz);
                if (!state.Mask.Contains(wx, wz) || TownBlocks(owner, position, -TownBankBlend)) return;
                float foot = 1 - Mathf.SmoothStep(0, 1, (distance - layout.HalfWidth + .35f) / 1.85f);
                if (pond && LakeNear(wx, wz, LakeBlendWidth, state.LakeCenter, state.LakeScale))
                    foot *= PondDryBankWeight(state, position, terrain.GetHeightAtPosition(wx, wz));
                if (foot <= 0) return;
                int index = z * a.width + x;
                var original = paint[index];
                // Retain the stronger existing native dirt layer where the two paths meet.
                if (Mathf.RoundToInt(original.r * 255) == 5 && original.b <= 1 - foot) return;
                paint[index] = new Color(5 / 255f, original.b < .5f ? original.r : original.g, 1 - foot, original.a);
            });
            layout.OriginalPaint = originalPaint;
            texture.SetPixels(a.x, a.y, a.width, a.height, paint);
            layout.AppliedPaint = texture.GetPixels(a.x, a.y, a.width, a.height);
            texture.Apply(false, false);
        }

        static void TryRestoreMountainPaint(State state, MountainTrailLayout layout, bool compareApplied)
        {
            var texture = state.Terrain?.Splat;
            if (layout.OriginalPaint == null || texture == null) return;
            try
            {
                var a = layout.PaintArea;
                var restore = layout.OriginalPaint;
                if (compareApplied && layout.AppliedPaint != null)
                {
                    restore = texture.GetPixels(a.x, a.y, a.width, a.height);
                    for (int i = 0; i < restore.Length; i++)
                        if (restore[i].Equals(layout.AppliedPaint[i])) restore[i] = layout.OriginalPaint[i];
                }
                texture.SetPixels(a.x, a.y, a.width, a.height, restore);
                texture.Apply(false, false);
                layout.OriginalPaint = null;
                layout.AppliedPaint = null;
            }
            catch (Exception error) { MelonLogger.Warning("FOREST_MOUNTAIN_PAINT_RESTORE_FAILED: " + error.Message); }
        }
#endif
    }
}
