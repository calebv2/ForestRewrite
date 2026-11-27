#if !FOREST_CLIENT
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Static;
using MelonLoader;
using UnityEngine;
namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static async Task AuditPhase123(ForestGenerator owner,ForestGeneration forest)
        {
            int samples=0;
            foreach(var node in forest.Nodes){var expected=PrimaryBiome(forest.BiomeSphereManager,node.Position3d);
                foreach(int seed in new[]{1,71,555})if(forest.BiomeSphereManager.GetBiome(forest.SimplexNoise,new System.Random(seed),node.Position3d,out var score)!=expected)throw new InvalidOperationException("Inconsistent biome selection");samples++;}
            MelonLogger.Msg("FOREST_REWRITE_SHARED_BIOME_AUDIT nodes="+samples+" randomSeeds=3 agreement=100%");
            foreach(var sphere in forest.BiomeSphereManager.Spheres.Where(s=>s.Biome.name=="Great Mushroom Biome")){
                var chunk=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().First(c=>c.Bounds.Contains(sphere.Origin));
                var instructions=await BuildChunk(owner,chunk,forest);
                var pieces=instructions.GetInstructions().OfType<SpawnInstruction>().Select(i=>StaticEnvironmentPiece.Load(Get<uint>(i,"contentId"))).Where(p=>p?.Prefab!=null).ToArray();
                int giants=pieces.Count(p=>p.Prefab.name.IndexOf("giant_petrified_mushroom",StringComparison.OrdinalIgnoreCase)>=0);
                if(giants>3)throw new InvalidOperationException("Mushroom giant budget exceeded");
                File.WriteAllLines(System.IO.Path.Combine(directory,"mushroom070-"+chunk.ChunkIdentifier+".csv"),new[]{"prefab,count"}.Concat(pieces.GroupBy(p=>p.Prefab.name).Select(g=>g.Key+","+g.Count())));
                MelonLogger.Msg("FOREST_REWRITE_MUSHROOM_DENSITY_AUDIT chunk="+chunk.ChunkIdentifier+" pieces="+pieces.Length+" giants="+giants);
            }
            for(int i=0;i<5;i++){
                var site=caveSites[i];bool held=site.SurfaceChunk.IsForceLoaded;
                try{
                    await site.SurfaceChunk.ForceLoad();
                    for(int wait=0;wait<240&&(site.Portal==null||site.Marker==null);wait++)await Task.Delay(500);
                    if(site.Portal==null||site.Marker==null)throw new TimeoutException("Visible cave entrance "+(i+1));
                    var top=caveFloors[ForestCaveId+i*100];
                    MelonLogger.Msg("FOREST_REWRITE_COLD_ENTRANCE_AUDIT cave="+(i+1)+" portal=true marker=true ready="+top.Ready+" topLoaded="+top.Streamer.Chunk.IsFullyLoaded);
                }finally{site.SurfaceChunk.IsForceLoaded=held;}
            }
            MelonLogger.Msg("FOREST_REWRITE_PHASE123_AUDIT_COMPLETE");
            foreach(var site in landmarks[owner].Where(s=>s.Radius>0).GroupBy(s=>s.Piece.Index).Select(g=>g.First())){
                var chunk=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().First(c=>c.Bounds.Contains(LandmarkPosition(site)));bool held=chunk.IsForceLoaded;
                try{
                    await chunk.ForceLoad();await Task.Delay(2000);
                    var cores=UnityEngine.Object.FindObjectsOfType<GenerationCore>().Where(c=>c.name.StartsWith(site.Piece.Prefab.name,StringComparison.Ordinal)&&Vector3.Distance(c.transform.position,LandmarkPosition(site))<1).ToArray();
                    int tents=cores.SelectMany(c=>c.GetComponentsInChildren<Transform>()).Count(t=>t.name.IndexOf("tent",StringComparison.OrdinalIgnoreCase)>=0);
                    if(cores.Length==0)throw new InvalidOperationException("Supplemental landmark missing: "+site.Piece.Prefab.name);
                    if(site.Piece.Index==114&&tents==0)throw new InvalidOperationException("Supplemental camp tents missing");
                    WriteNativeContentAudit("supplemental-"+site.Piece.Index+".csv",chunk);
                    MelonLogger.Msg("FOREST_REWRITE_SUPPLEMENTAL_AUDIT type="+site.Piece.Prefab.name+" radius="+site.Radius+" instances="+cores.Length+" tentObjects="+tents);
                }finally{chunk.IsForceLoaded=held;}
            }
            MelonLogger.Msg("FOREST_REWRITE_SUPPLEMENTAL_AUDIT_COMPLETE");
        }
    }
}
#endif
