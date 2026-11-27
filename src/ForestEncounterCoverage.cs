using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Alta.Forests;
using Alta.Static;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        enum EncounterContext { Path, Large, Crossroad, DeadEnd }

        sealed class EncounterRule
        {
            public EncounterContext Context;
            public EdgeType EdgeTypes;
            public float LargeRadius;
        }

        sealed class EncounterTemplate
        {
            public StaticEnvironmentPiece Piece;
            public GenerationCore Core;
            public readonly List<EncounterRule> Rules = new List<EncounterRule>();
        }

        static EncounterTemplate[] ReadOriginalEncounters(ForestGenerator owner)
        {
            var catalog = new Dictionary<uint, EncounterTemplate>();
            foreach (var source in Get<IForestGeneration[]>(owner, "forestGeneration").OfType<ForestEncounters>())
            {
                var edgeTypes = Get<EdgeType>(source, "edgeType");
                var threshold = Get<float>(source, "largeEncounterRadiusThreshold");
                foreach (var entry in new[] { ("paths", EncounterContext.Path), ("largeEncounters", EncounterContext.Large),
                    ("crossRoads", EncounterContext.Crossroad), ("deadEnds", EncounterContext.DeadEnd) })
                {
                    var pipeline = Get<ObjectPipeline>(source, entry.Item1);
                    if (pipeline == null || !pipeline.HasInput) continue;
                    var cores = pipeline.GetAll().OfType<GenerationCore>();
                    if (Get<UnityEngine.Object>(pipeline, "input") is GenerationCore direct) cores = cores.Concat(new[] { direct });
                    foreach (var core in cores.Distinct())
                    {
                        var piece = core.CreatePiece();
                        if (piece == null) continue;
                        if (!catalog.TryGetValue(piece.Index, out var template))
                        {
                            template = new EncounterTemplate { Piece = piece, Core = core };
                            catalog.Add(piece.Index, template);
                        }
                        template.Rules.Add(new EncounterRule { Context = entry.Item2, EdgeTypes = edgeTypes, LargeRadius = threshold });
                    }
                }
            }
            return catalog.Values.OrderBy(t => t.Piece.Index).ToArray();
        }

        static void ReserveOriginalEncounters(ForestGenerator owner, ForestGeneration forest, Node[] candidates, List<Landmark> sites)
        {
            var catalog = ReadOriginalEncounters(owner);
            if (catalog.Length == 0) MelonLogger.Warning("FOREST_ORIGINAL_ENCOUNTERS: the game's forest encounter lists are empty");
            var entranceNodes = forest.Nodes.Take(forest.Entrances.Count).Select(n => n.Position).ToArray();
            var edges = forest.Edges.OrderBy(edge => edge.A.Index).ThenBy(edge => edge.B.Index).ToArray();
            var chosen = new Dictionary<uint, Landmark>();
            // Place the least flexible and largest templates before the optional repetitions.
            foreach (var template in catalog.OrderBy(t => t.Rules.Count)
                .ThenByDescending(t => PieceRadius(t.Piece.Index)).ThenBy(t => t.Piece.Index))
            {
                Landmark best = null;
                float bestScore = float.NegativeInfinity;
                foreach (var rule in template.Rules)
                {
                    if (rule.Context == EncounterContext.Path)
                    {
                        var matches = Edge.IsCheck(rule.EdgeTypes);
                        foreach (var edge in edges)
                        {
                            if (!matches(edge) || edge.IsOn(SpaceType.Open) || edge.A.Index < forest.Entrances.Count || edge.B.Index < forest.Entrances.Count) continue;
                            var position = (edge.A.Position3d + edge.B.Position3d) * 0.5f;
                            var forward = edge.B.Position3d - edge.A.Position3d;
                            forward.y = 0;
                            if (forward.sqrMagnitude < 1) continue;
                            var radius = EncounterRadius(template, (edge.A.Radius + edge.B.Radius) * 0.5f);
                            var footprint = Mathf.Max(PieceRadius(template.Piece.Index), edge.Length2d * 0.5f + radius + 12);
                            ConsiderEncounter(owner, template, sites, entranceNodes, edge.A, edge, position, radius, footprint,
                                Quaternion.LookRotation(forward).eulerAngles.y, ref best, ref bestScore);
                        }
                        continue;
                    }

                    foreach (var node in candidates)
                    {
                        if (node.IsOn(SpaceType.Open)) continue;
                        var paths = node.Paths.Where(path => path.Edge.Type != 0).ToArray();
                        if (rule.Context == EncounterContext.Large && node.Radius <= rule.LargeRadius) continue;
                        // Expanded forests have wider clearings. Use the authored radius for the
                        // encounter while retaining its required junction or dead-end topology.
                        if (rule.Context == EncounterContext.Crossroad && paths.Length <= 2) continue;
                        if (rule.Context == EncounterContext.DeadEnd && paths.Length != 1) continue;
                        if (!For(owner).Mask.Allows(node.Position.x, node.Position.y, settings.EdgeInset + PieceRadius(template.Piece.Index))) continue;
                        var radius = EncounterRadius(template, node.Radius);
                        var position = node.Position3d;
                        position.y = For(owner).Terrain.GetHeightAtPosition(position.x, position.z);
                        var footprint = Mathf.Max(12, radius + 4);
                        if (template.Piece.Index == 138 && position.y < 65) continue;
                        if ((template.Piece.Index == 86 || template.Piece.Index == 87 || template.Piece.Index == 115 ||
                            template.Piece.Index == 130 || template.Piece.Index == 138) && !FeatureSiteFits(owner, node, footprint)) continue;
                        float yaw = node.Index * 137 % 360;
                        if (rule.Context == EncounterContext.DeadEnd)
                        {
                            var forward = paths[0].To.Position3d - node.Position3d;
                            forward.y = 0;
                            if (forward.sqrMagnitude < 1) continue;
                            yaw = Quaternion.LookRotation(forward).eulerAngles.y;
                        }
                        ConsiderEncounter(owner, template, sites, entranceNodes, node, null, position, radius, PieceRadius(template.Piece.Index), yaw,
                            ref best, ref bestScore);
                    }
                }
                if (best == null) continue;
                sites.Add(best);
                chosen.Add(template.Piece.Index, best);
            }

            var rows = new List<string> { "id,prefab,contexts,planned,x,y,z" };
            foreach (var template in catalog)
            {
                var contexts = string.Join("/", template.Rules.Select(r => r.Context).Distinct());
                if (chosen.TryGetValue(template.Piece.Index, out var site))
                    rows.Add(FormattableString.Invariant($"{template.Piece.Index},{template.Core.name},{contexts},true,{site.Position.x},{site.Position.y},{site.Position.z}"));
                else
                {
                    rows.Add($"{template.Piece.Index},{template.Core.name},{contexts},false,,,");
                    MelonLogger.Warning("FOREST_ORIGINAL_ENCOUNTER_NO_SITE id=" + template.Piece.Index + " name=" + template.Core.name + " contexts=" + contexts);
                }
            }
            File.WriteAllLines(System.IO.Path.Combine(directory, "original-encounters.csv"), rows);
            MelonLogger.Msg("FOREST_ORIGINAL_ENCOUNTERS templates=" + catalog.Length + " reserved=" + chosen.Count);
        }

        static float EncounterRadius(EncounterTemplate template, float naturalRadius)
        {
            float preferred = naturalRadius;
            switch (template.Piece.Index)
            {
                case 86: preferred = 16; break; // Turabada Hub
                case 138: preferred = 18; break; // Descent Shaft
                case 115:
                case 130: preferred = 8; break; // Ruins
            }
            float minimum = Mathf.Max(1, template.Core.MinimumRadius);
            return template.Core.MaximumRadius >= minimum ? Mathf.Clamp(preferred, minimum, template.Core.MaximumRadius) : Mathf.Max(minimum, preferred);
        }

        static void ConsiderEncounter(ForestGenerator owner, EncounterTemplate template, List<Landmark> sites,
            Vector2[] entrances, Node node, Edge edge, Vector3 position, float radius, float footprint, float yaw,
            ref Landmark best, ref float bestScore)
        {
            if (!For(owner).Mask.Allows(position.x, position.z, settings.EdgeInset + footprint)) return;
            if (LakeBlocks(owner, position, footprint + LakeBlendWidth) || TrailBlocks(owner,position,footprint)) return;
            var point = new Vector2(position.x, position.z);
            float score = 10000;
            foreach (var entrance in entrances)
            {
                float distance = Vector2.Distance(entrance, point);
                if (distance < 55 + radius) return;
                score = Mathf.Min(score, distance);
            }
            foreach (var other in sites)
            {
                float distance = DistanceXZ(LandmarkPosition(other), position);
                if (distance < Mathf.Max(55, other.Radius + radius + 20)) return;
                score = Mathf.Min(score, distance);
            }
            if (score <= bestScore) return;
            bestScore = score;
            best = new Landmark {
                Node = node, Edge = edge, Piece = template.Piece, Radius = radius, Position = position, Yaw = yaw,
                Seed = unchecked((uint)(node.Index * 7919 + (edge?.B.Index ?? 0) * 131 + template.Piece.Index * 109)),
                OriginalEncounter = true
            };
        }
    }
}
