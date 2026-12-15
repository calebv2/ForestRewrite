using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Alta.Forests;
using Alta.Static;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static readonly Dictionary<BiomeSphereManager,BiomeSphere[]> biomeMaps=new Dictionary<BiomeSphereManager,BiomeSphere[]>();
        static readonly Dictionary<Alta.Chunks.LocationChunk,List<Vector3>> mushroomGiants=new Dictionary<Alta.Chunks.LocationChunk,List<Vector3>>();
        static readonly Dictionary<uint,bool> woodlandScenery=new Dictionary<uint,bool>();
        static bool IsGreatMushroom(ForestGenerator owner,Vector3 point) =>
            PrimaryBiome(owner.GetGenerated(false)?.BiomeSphereManager,point)?.Biome.name=="Great Mushroom Biome";

        internal static bool IsOrdinaryWoodlandTree(string name) => name!=null && (
            name.StartsWith("Tree_",StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("Redwood Tree",StringComparison.OrdinalIgnoreCase) ||
            name.Equals("Tree Dark Dead",StringComparison.OrdinalIgnoreCase));

        static bool KeepWoodlandScenery(SpawnInstruction instruction,ForestGenerator owner,Vector3 point)
        {
            uint id=Get<uint>(instruction,"contentId");
            if(!woodlandScenery.TryGetValue(id,out var ordinaryTree)) {
                ordinaryTree=IsOrdinaryWoodlandTree(StaticEnvironmentPiece.Load(id)?.Prefab?.name);
                woodlandScenery.Add(id,ordinaryTree);
            }
            return !ordinaryTree || !IsGreatMushroom(owner,point);
        }
        static bool KeepMushroomScenery(ForestGeneration forest,Alta.Chunks.LocationChunk chunk,SpawnParameters parameters)
        {
            if(PrimaryBiome(forest.BiomeSphereManager,parameters.position)?.Biome.name!="Great Mushroom Biome")return true;
            var piece=(parameters.prefab as StaticEnvironmentPieceInstance)?.CreatePiece();
            string name=piece?.Prefab?.name??parameters.prefab?.name??"";
            var p=parameters.position;
            if(name.IndexOf("giant_petrified_mushroom",StringComparison.OrdinalIgnoreCase)>=0){
                var giants=mushroomGiants[chunk];if(giants.Count>=3 || giants.Any(v=>DistanceXZ(v,p)<20))return false;giants.Add(p);return true;
            }
            int hash=unchecked(Mathf.FloorToInt(p.x/5)*73856093 ^ Mathf.FloorToInt(p.z/5)*19349663);
            return (hash&1)==0;
        }
        static void RebuildBiomeMap(ForestGeneration forest)
        {
            Get<List<BiomeSphere>>(forest.BiomeSphereManager,"spheres").Clear();
            Get<IDictionary>(forest.BiomeSphereManager,"sorted").Clear();
            BiomeRegionsPrefix(forest);AddMushroomRegions(forest);
            biomeMaps[forest.BiomeSphereManager]=forest.BiomeSphereManager.Spheres.ToArray();
            LoadBiomePaint(forest);
            var automatic=new List<string>{"x,y,z,biome,cellSize"};
            var terrain=For(forest.Generator).Terrain;var rows=new List<string>{"x,y,z,biome,cellSize"};
            for(float x=terrain.Offset.x+32;x<terrain.Offset.x+terrain.Size.x;x+=64)
                for(float z=terrain.Offset.z+32;z<terrain.Offset.z+terrain.Size.z;z+=64)
                    if(For(forest.Generator).Mask.Allows(x,z,settings.EdgeInset)){
                        var point=new Vector3(x,terrain.GetHeightAtPosition(x,z),z);var biome=PrimaryBiome(forest.BiomeSphereManager,point);
                        rows.Add(FormattableString.Invariant($"{x},{point.y},{z},{biome?.Biome.name},64"));
                        automatic.Add(FormattableString.Invariant($"{x},{point.y},{z},{AutomaticBiome(forest.BiomeSphereManager,point)?.Biome.name},64"));
                    }
            System.IO.File.WriteAllLines(System.IO.Path.Combine(directory,"biome-map.csv"),rows);
            System.IO.File.WriteAllLines(System.IO.Path.Combine(directory,"biome-map-auto.csv"),automatic);
        }
        static Dictionary<Node,float> RouteDepths(ForestGeneration forest)
        {
            var nodes=forest.Nodes.ToArray();var distances=nodes.ToDictionary(n=>n,n=>float.PositiveInfinity);
            var links=nodes.ToDictionary(n=>n,n=>new List<Alta.Forests.Edge>());
            foreach(var edge in forest.Edges){links[edge.A].Add(edge);links[edge.B].Add(edge);}
            var queue=new SortedSet<KeyValuePair<float,Node>>(Comparer<KeyValuePair<float,Node>>.Create((a,b)=>a.Key!=b.Key?a.Key.CompareTo(b.Key):a.Value.Index.CompareTo(b.Value.Index)));
            foreach(var node in nodes.Take(Math.Max(1,forest.Entrances.Count))){distances[node]=0;queue.Add(new KeyValuePair<float,Node>(0,node));}
            while(queue.Count>0){var current=queue.Min;queue.Remove(current);if(current.Key!=distances[current.Value])continue;
                foreach(var edge in links[current.Value]){var next=edge.A==current.Value?edge.B:edge.A;float d=current.Key+edge.Length2d;if(d>=distances[next])continue;distances[next]=d;queue.Add(new KeyValuePair<float,Node>(d,next));}}
            float max=distances.Values.Where(d=>!float.IsInfinity(d)).DefaultIfEmpty(1).Max();
            foreach(var node in nodes)if(float.IsInfinity(distances[node]))distances[node]=max;
            return distances;
        }
        static float DistanceXZ(Vector3 a,Vector3 b){return Vector2.Distance(new Vector2(a.x,a.z),new Vector2(b.x,b.z));}
        static BiomeSphere AutomaticBiome(BiomeSphereManager manager,Vector3 point)
        {
            if(!biomeMaps.TryGetValue(manager,out var spheres))return null;
            BiomeSphere first=null,second=null;float d1=float.MaxValue,d2=float.MaxValue;
            foreach(var sphere in spheres){if(sphere.Biome.name=="Great Mushroom Biome")continue;float d=DistanceXZ(point,sphere.Origin);
                if(d<d1){second=first;d2=d1;first=sphere;d1=d;}else if(d<d2){second=sphere;d2=d;}}
            uint hash=unchecked((uint)(Mathf.FloorToInt(point.x/8)*73856093 ^ Mathf.FloorToInt(point.z/8)*19349663));
            float roll=(hash%10000)/10000f;
            if(second!=null && d2-d1<24 && roll<0.5f*(1-(d2-d1)/24))first=second;
            foreach(var sphere in spheres.Where(s=>s.Biome.name=="Great Mushroom Biome")){
                float d=DistanceXZ(point,sphere.Origin);if(d<sphere.Radius-20 || (d<sphere.Radius && roll<(sphere.Radius-d)/20))return sphere;
            }
            return first;
        }
        static bool SharedBiome(BiomeSphereManager __instance,Vector3 location,ref float bestScore,ref BiomeSphere __result)
        {
            if(!biomeMaps.ContainsKey(__instance))return true;
            __result=PrimaryBiome(__instance,location);bestScore=__result==null?0:1;return false;
        }
        static bool SharedBiomeOptions(BiomeSphereManager __instance,Vector3 location,IEnumerable<ForestBiome> options,ref float bestScore,ref BiomeSphere __result)
        {
            if(!biomeMaps.ContainsKey(__instance))return true;
            var primary=PrimaryBiome(__instance,location);__result=primary!=null && options.Contains(primary.Biome)?primary:null;bestScore=__result==null?0:1;return false;
        }
        static bool SharedBiomeSwitch(BiomeSwitchFilter __instance,ForestFillCore.Setup setup,ref PointNormal pointNormal,ref float weight)
        {
            if(!biomeMaps.ContainsKey(setup.Forest.BiomeSphereManager))return true;
            var primary=PrimaryBiome(setup.Forest.BiomeSphereManager,pointNormal.point);pointNormal.biome=primary;
            if(primary==null){weight=0;return false;}
            var options=Get<Array>(__instance,"biomes");
            foreach(var entry in options)if(Get<ForestBiome>(entry,"forestBiome")==primary.Biome){if(Get<UnityEngine.Object>(entry,"set") is IFillSet set)setup.SpawnModifiers=set.SpawnModifiers;return false;}
            // Keep woodland scenery out of mushroom regions. The ambient enemy
            // setup can use its native default distribution when it has no region entry.
            if(primary.Biome.name=="Great Mushroom Biome") {
#if !FOREST_CLIENT
                if(ReferenceEquals(setup.SpawnModifiers,forestEnemySetup?.SpawnModifiers))return false;
#endif
                weight=0;
            }
            return false;
        }
        static bool MushroomChunk(Alta.Chunks.Chunk chunk)
        {
            if(!(chunk is Alta.Chunks.OverworldChunk overworld))return false;
            var owner=states.Keys.FirstOrDefault(f=>Overlaps(f,overworld));if(owner==null)return false;
            return IsGreatMushroom(owner,overworld.Bounds.center);
        }
    }
}



