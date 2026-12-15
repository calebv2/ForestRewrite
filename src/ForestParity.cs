#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using Alta.Static;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static readonly HashSet<uint> groundedPieces=new HashSet<uint>();
        static readonly Dictionary<ForestGenerator,List<Landmark>> restoredStructures=new Dictionary<ForestGenerator,List<Landmark>>();
        static float nextEnemyRefill;
        static readonly Queue<BasicPopulation> refillQueue=new Queue<BasicPopulation>();
        static float nextParityReport;
        static bool IsGotera(NetworkPrefab prefab) => prefab!=null && IsGoteraHash(prefab.Hash);
        static int GoteraCount(BasicPopulation population) {return population.Folder.Entity.Children.Count(e=>e!=null && IsGotera(e.Prefab));}
        static void RefillEnemyPopulations()
        {
            if(refillQueue.Count==0 && Time.realtimeSinceStartup>=nextEnemyRefill) {
                nextEnemyRefill=Time.realtimeSinceStartup+1;
                foreach(var p in populations.Where(p=>!Alive(p)).ToArray())ForgetForestPopulation(p);
                foreach(var p in populations)if((Kind(p)!=0 || IsWoodcut(p.Definition) || IsResource(p.Definition)) && Ours(p))refillQueue.Enqueue(p);
            }
            if(refillQueue.Count==0)return;
            var refillTimer=System.Diagnostics.Stopwatch.StartNew();int processed=0;
            while(refillQueue.Count>0 && processed<4 && refillTimer.Elapsed.TotalMilliseconds<1.5) {
                var population=refillQueue.Dequeue();processed++;
                if(!Alive(population)||!Ours(population)||population.Folder.Entity.Chunk?.IsFullyLoaded!=true)continue;
                if(population.Folder is BasicPopulationFolder folder && Field(typeof(BasicPopulationFolder),"loadTime").GetValue(folder)!=null)continue;
                PopulationPrefix(population,TimeSpan.Zero);
            }
            RecordForestWork("refill",refillTimer.Elapsed.TotalMilliseconds);
            if(Time.realtimeSinceStartup>=nextParityReport && File.Exists(System.IO.Path.Combine(directory,"EnablePopulationDiagnostics.txt"))) {
                nextParityReport=Time.realtimeSinceStartup+30;
                var rows=new List<string>{"chunk,setup,visible,gotera,capacity,total"};
                foreach(var folder in UnityEngine.Object.FindObjectsOfType<BasicPopulationFolder>()) {
                    var p=folder.Population;if(p==null || !Alive(p) || !Ours(p))continue;
                    rows.Add(folder.Entity.Chunk.ChunkIdentifier+","+folder.Definition.name+","+p.VisiblePopulation+","+GoteraCount(p)+","+p.PopulationCap+","+p.TotalPopulation);
                }
                File.WriteAllLines(System.IO.Path.Combine(directory,"population-audit.csv"),rows);
                var entities=UnityEngine.Object.FindObjectsOfType<NetworkEntity>().Where(e=>e.Prefab!=null && e.Chunk?.ProceduralStreamer is ForestChunk fc && fc.Forests.Any(Modified));
                File.WriteAllLines(System.IO.Path.Combine(directory,"forest-entity-inventory.csv"),new[]{"prefab,count"}.Concat(entities.GroupBy(e=>e.Prefab.name).OrderBy(g=>g.Key).Select(g=>g.Key+","+g.Count())));
            }
        }
        static void RecordGrounding(uint id,float gap)
        {
            if(groundedPieces.Add(id))MelonLogger.Msg("FOREST_REWRITE_GROUNDING piece="+id+" lowered="+gap.ToString("F2")+"; native burial preserved");
        }
        static bool IsRestoredStructure(GenerationCore core)
        {
            return core!=null && IsForestData(core.SpawnData) && (core.name.StartsWith("Hebios Tower GCore",StringComparison.Ordinal) || core.name.StartsWith("Hebios Tower Crossroad Gcore",StringComparison.Ordinal) || core.name.StartsWith("Wooden Passage 01",StringComparison.Ordinal));
        }
        static void PlanNativeStructures(ForestGenerator owner,ForestGeneration forest)
        {
            // Wooden passages are now covered by the original edge pipeline. Add only
            // supplemental watchtowers here, on terrain that fits their actual footprint.
            var piece=StaticEnvironmentPiece.Load(128);
            if(!(piece?.Prefab is GenerationCore tower) || tower.name!="Hebios Tower GCore")throw new InvalidDataException("Native watchtower piece does not match its expected prefab.");
            var selected=new List<Landmark>();var random=new System.Random(unchecked((int)forest.Seed+650128));
            foreach(var node in forest.Nodes.Skip(forest.Entrances.Count).OrderBy(n=>n.Index)) {
                if(selected.Count>=8)break;
                if(node.Radius<tower.MinimumRadius || node.Radius>tower.MaximumRadius)continue;
                if(!For(owner).Mask.Allows(node.Position.x,node.Position.y,settings.EdgeInset+PieceRadius(piece.Index)) || ExplorationClearing(owner,node.Position3d,24))continue;
                if(owner.RiverGenerator!=null && owner.RiverGenerator.Distance(node.Position,true)<20)continue;
                if(selected.Any(p=>Vector2.Distance(p.Node.Position,node.Position)<400))continue;
                float center=For(owner).Terrain.GetHeightAtPosition(node.Position.x,node.Position.y);bool flat=true;
                for(int i=0;i<8;i++) {
                    float a=i*Mathf.PI/4;float h=For(owner).Terrain.GetHeightAtPosition(node.Position.x+Mathf.Cos(a)*8,node.Position.y+Mathf.Sin(a)*8);
                    if(Mathf.Abs(h-center)>1.5f){flat=false;break;}
                }
                if(!flat || Mathf.Abs(center-node.Height)>0.5f)continue;
                selected.Add(new Landmark {Node=node,Piece=piece,Yaw=(float)random.NextDouble()*360,Seed=(uint)random.Next()});
            }
            restoredStructures[owner]=selected;
            File.WriteAllLines(System.IO.Path.Combine(directory,"restoredStructures.csv"),new[]{"type,x,y,z,radius"}.Concat(selected.Select(p=>FormattableString.Invariant($"{p.Piece.Prefab.name},{p.Node.Position.x},{p.Node.Height},{p.Node.Position.y},{p.Node.Radius}"))));
            MelonLogger.Msg("FOREST_REWRITE_NATIVE_STRUCTURES "+string.Join("; ",selected.GroupBy(p=>p.Piece.Prefab.name).Select(g=>g.Key+"="+g.Count()))+" nativeLootDynamics=true");
        }
        static void AddNativeStructureInstructions(ForestGenerator owner,LocationChunk chunk,InstructionSet instructions)
        {
            if(!restoredStructures.TryGetValue(owner,out var list))return;
            foreach(var site in list.Where(p=>chunk.Bounds.Contains(p.Node.Position3d))) {
                if(instructions.GetInstructions().OfType<ForestGCoreInstruction>().Any(i=>i.Node==site.Node.Index && Get<uint>(i,"contentId")==site.Piece.Index))continue;
                instructions.Add(new ForestGCoreInstruction(site.Piece,site.Seed,site.Node.Position3d,Quaternion.Euler(0,site.Yaw,0),site.Node,null));
            }
        }
        static async Task AuditNativeStructures(ForestGenerator owner)
        {
            if(!restoredStructures.TryGetValue(owner,out var sites) || sites.Count==0){MelonLogger.Warning("FOREST_REWRITE_TOWER_AUDIT no eligible sites");return;}
            foreach(var site in sites.GroupBy(s=>s.Piece.Index).Select(g=>g.First())) {
            var chunk=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().First(c=>c.Bounds.Contains(site.Node.Position3d));
            bool previous=chunk.IsForceLoaded;
            try {
                var load=chunk.ForceLoad();if(await Task.WhenAny(load,Task.Delay(60000))!=load)throw new TimeoutException("Tower audit chunk failed to finish loading");
                await load;await Task.Delay(1500);
                var cores=UnityEngine.Object.FindObjectsOfType<GenerationCore>().Where(c=>IsRestoredStructure(c) && Vector3.Distance(c.transform.position,site.Node.Position3d)<1).ToArray();
                var entities=UnityEngine.Object.FindObjectsOfType<NetworkEntity>().Where(e=>e.Prefab!=null && e.Chunk==chunk).GroupBy(e=>e.Prefab.name).OrderBy(g=>g.Key);
                File.WriteAllLines(System.IO.Path.Combine(directory,"structure-audit-"+site.Piece.Index+".csv"),new[]{"prefab,count"}.Concat(entities.Select(g=>g.Key+","+g.Count())));
                MelonLogger.Msg("FOREST_REWRITE_TOWER_AUDIT chunk="+chunk.ChunkIdentifier+" cores="+cores.Length+" colliders="+cores.Sum(c=>c.GetComponentsInChildren<Collider>().Length));
            }finally{chunk.IsForceLoaded=previous;}
            }
        }
    }
}
#endif



