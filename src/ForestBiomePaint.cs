using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Alta.Forests;
using UnityEngine;
using MelonLoader;
namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static string biomePaintHash="automatic";
        static readonly Dictionary<BiomeSphereManager,Dictionary<long,BiomeSphere>> paintedBiomes=new Dictionary<BiomeSphereManager,Dictionary<long,BiomeSphere>>();
        static void LoadBiomePaint(ForestGeneration forest)
        {
            var plan=BiomePaintPlan.Parse(For(forest.Generator).Layout.Files[2]);
            For(forest.Generator).LakePlacement=plan.lake;
            var cells=plan.Validate();var map=new Dictionary<long,BiomeSphere>();
            var palette=Resources.LoadAll<ForestBiome>("forestbiome").ToDictionary(b=>b.name,b=>b);
            foreach(var cell in cells.Values){
                float x=cell.x*64+32,z=cell.z*64+32;
                if(!For(forest.Generator).Mask.Allows(x,z,settings.EdgeInset))continue;
                if(!palette.TryGetValue(cell.biome,out var biome))throw new InvalidDataException("Painted biome unavailable: "+cell.biome);
                map.Add(BiomePaintPlan.Key(cell.x,cell.z),new BiomeSphere(unchecked(cell.x*73856093^cell.z*19349663),new Vector3(x,0,z),64,1,biome));
            }
            paintedBiomes[forest.BiomeSphereManager]=map;
            biomePaintHash=BiomeFingerprint(cells.Values);
            MelonLogger.Msg("FOREST_REWRITE_BIOME_PAINT loaded="+map.Count+" outsideOutlineIgnored="+(cells.Count-map.Count)+" hash="+biomePaintHash);
        }
        internal static string BiomeFingerprint(IEnumerable<BiomePaintCell> cells)
        {
            string canonical=string.Join("\n",cells.OrderBy(c=>c.x).ThenBy(c=>c.z).Select(c=>c.x+","+c.z+","+c.biome));
            return canonical.Length==0?"automatic":CacheHash(canonical);
        }
        static BiomeSphere PrimaryBiome(BiomeSphereManager manager,Vector3 point)
        {
            if(manager==null)return null;
            if(paintedBiomes.TryGetValue(manager,out var map)&&map.TryGetValue(BiomePaintPlan.KeyAt(point.x,point.z),out var biome))return biome;
            return AutomaticBiome(manager,point);
        }
#if !FOREST_CLIENT
        static void AuditBiomePaint(ForestGeneration forest)
        {
            var manager=forest.BiomeSphereManager;var map=paintedBiomes[manager];
            var point=forest.Nodes.First().Position3d;long key=BiomePaintPlan.KeyAt(point.x,point.z);
            bool existed=map.TryGetValue(key,out var previous);int checks=0;
            try{
                foreach(var biome in Resources.LoadAll<ForestBiome>("forestbiome").Where(b=>Array.IndexOf(BiomePaintPlan.Names,b.name)>=0)){
                    map[key]=new BiomeSphere(1,point,64,1,biome);
                    if(PrimaryBiome(manager,point).Biome!=biome)throw new InvalidOperationException("Paint override ignored");
                    foreach(int seed in new[]{1,77,981})if(manager.GetBiome(forest.SimplexNoise,new System.Random(seed),point,out var score)?.Biome!=biome)throw new InvalidOperationException("Paint disagrees with native biome lookup");
                    checks++;
                }
                map.Remove(key);if(PrimaryBiome(manager,point)!=AutomaticBiome(manager,point))throw new InvalidOperationException("Erase did not restore Automatic");
            }finally{if(existed)map[key]=previous;else map.Remove(key);}
            MelonLogger.Msg("FOREST_REWRITE_BIOME_PAINT_AUDIT palette="+checks+" seedsEach=3 erase=true existingPaintingPreserved=true");
        }
#endif
    }
}
