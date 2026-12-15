#if !FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Alta.Caves;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static readonly HashSet<string> migratedEncounters=new HashSet<string>();
        static readonly HashSet<string> executedEncounters=new HashSet<string>();
        static readonly HashSet<Chunk> migratingChunks=new HashSet<Chunk>();
        static readonly Dictionary<PopulationDefinition,PopulationDefinition> reducedDefinitions=new Dictionary<PopulationDefinition,PopulationDefinition>();
        static readonly HashSet<PopulationSample> nativeSamples=new HashSet<PopulationSample>();
        static string encounterJournal;
        static void InitializeNativeContent()
        {
            // One journal for every layout. Keys already name the chunk, core, seed and position, so a
            // boundary or settings edit must not start an empty record and regenerate saved encounters.
            encounterJournal=System.IO.Path.Combine(directory,"native-encounters.txt");
            var journals=new List<string>();
            if(File.Exists(encounterJournal))journals.Add(encounterJournal);
            // Carry over records written by builds that named the journal after the layout identity.
            journals.AddRange(Directory.GetFiles(directory,"native-encounters-*.txt"));
            foreach(var journal in journals)
                foreach(var line in File.ReadAllLines(journal))
                    if(!string.IsNullOrWhiteSpace(line))migratedEncounters.Add(line);
            if(journals.Count>0)MelonLogger.Msg($"FOREST_ENCOUNTER_JOURNAL entries={migratedEncounters.Count} files={journals.Count}");
        }
        static void AddMushroomRegions(ForestGeneration generation)
        {
            if(generation.BiomeSphereManager.Spheres.Any(s=>s.Biome.name=="Great Mushroom Biome"))return;
            var biome=Resources.LoadAll<ForestBiome>("forestbiome").Single(b=>b.name=="Great Mushroom Biome");
            var starts=generation.Nodes.Take(generation.Entrances.Count).Select(n=>n.Position).ToArray();
            if(starts.Length==0)throw new InvalidDataException("Forest entrances missing for mushroom progression.");
            float max=generation.Nodes.Max(n=>DistanceToStarts(n.Position,starts));
            var selected=new List<Node>();var random=new System.Random(unchecked((int)generation.Seed+6606420));
            foreach(var node in generation.Nodes.Skip(generation.Entrances.Count).OrderBy(n=>n.Index)) {
                if(selected.Count==6)break;
                if(DistanceToStarts(node.Position,starts)<max*0.45f || !For(generation.Generator).Mask.Allows(node.Position.x,node.Position.y,210))continue;
                if(selected.Any(n=>Vector2.Distance(n.Position,node.Position)<650))continue;
                selected.Add(node);
                generation.BiomeSphereManager.Register(new BiomeSphere(random.Next(),node.Position3d,200,4,biome));
            }
            MelonLogger.Msg("FOREST_REWRITE_MUSHROOM_REGIONS count="+selected.Count+" radius=200 minimumProgress=45%; existing nodes retained");
            if(selected.Count==0)throw new InvalidDataException("No eligible Great Mushroom region within this outline.");
        }
        static string EncounterKey(GenerationCore core)
        {
            var p=core.transform.position;
            return FormattableString.Invariant($"{core.Chunk.ChunkIdentifier}|{core.name.Replace("(Clone)","")}|{core.Seed}|{p.x:F2}|{p.y:F2}|{p.z:F2}");
        }
        static void NativeDynamicCompleted(GenerationCore __instance,bool __state)
        {
            if(__state && NetworkSceneManager.IsServer && __instance.Chunk!=null)executedEncounters.Add(EncounterKey(__instance));
        }
        static void NativeContentLoaded(Chunk chunk)
        {
            if(!ready || sceneryWorkerMode || !NetworkSceneManager.IsServer || !(chunk is OverworldChunk location))return;
            ForestTownContentLoaded(location);
            SpawnForestMapBoards(location);
            DailyChestChunkLoaded(location);
            DepthsLiftChunkLoaded(location);
            if(settings.DisableEncounterDynamics || !states.Keys.Any(f=>Overlaps(f,location)) || !migratingChunks.Add(chunk))return;
            _ = MigrateEncounterContent(chunk);
        }
        static async Task MigrateEncounterContent(Chunk chunk)
        {
            // Chunk fires BeganUnloading before it waits on this gate. Join that wait
            // so migration cannot leave a stale force-load flag after another holder exits.
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void WaitForMigration(Chunk unloading) => unloading.UnloadingGate.Add(completion.Task);
            chunk.BeganUnloading += WaitForMigration;
            try {
                await Task.Yield();
                int added=0;var completed=new List<string>();
                foreach(var core in SceneGenerationCores().Where(c=>c!=null && c.Chunk==chunk && IsForestData(c.SpawnData)).ToArray()) {
                    string key=EncounterKey(core);
                    try {
                        if(IsPlannedWellCore(core))added+=EnsureWellMechanism(core);
                        if(core.name.StartsWith("Camp GCore",StringComparison.Ordinal))added+=AddCampLoot(core,key,completed);
                        if(!migratedEncounters.Contains(key) && !executedEncounters.Contains(key) && !IsRestoredStructure(core)) {
                            using(RandomState.Push(core.Seed))core.GenerateDynamic();
                            added++;
                        }
                        // An old chunk save and journal entry can outlive missing dynamic parts.
                        added+=ReconcileLandmarkMechanism(core);
                        completed.Add(key);
                    } catch(Exception error) {
                        MelonLogger.Error($"FOREST_REWRITE_ENCOUNTER_RECONCILE_FAILED chunk={chunk.ChunkIdentifier} core={core.name}: {error}");
                    }
                }
                if(added==0 && completed.All(key=>migratedEncounters.Contains(key)))return;
                await chunk.Save();
                foreach(var key in completed)migratedEncounters.Add(key);
                string temporary=encounterJournal+".tmp";
                File.WriteAllLines(temporary,migratedEncounters.OrderBy(k=>k));
                if(File.Exists(encounterJournal)){
                    try{File.Replace(temporary,encounterJournal,null);}
                    catch(IOException){File.Copy(temporary,encounterJournal,true);}
                }else File.Move(temporary,encounterJournal);
                if(added>0)MelonLogger.Msg("FOREST_REWRITE_ENCOUNTER_MIGRATION chunk="+chunk.ChunkIdentifier+" restored="+added+" saved=true");
            }catch(Exception e){MelonLogger.Error("FOREST_REWRITE_ENCOUNTER_MIGRATION_FAILED: "+e);}
            finally {
                chunk.BeganUnloading -= WaitForMigration;
                migratingChunks.Remove(chunk);
                completion.TrySetResult(true);
            }
        }
        static bool HasWellMechanism(Vector3 position)
        {
            return SceneNetworkEntities().Any(e=>e!=null && !e.IsBeingDestroyed &&
                Vector3.Distance(e.transform.position,position)<3 && CleanPrefabName(e)=="Water Well Dynamic");
        }
        static int EnsureWellMechanism(GenerationCore core)
        {
            if(HasWellMechanism(core.transform.position))return 0;
            var prefab=Resources.Load<GameObject>("network prefabs/environment/town structures/Water Well Dynamic")?.GetComponent<NetworkPrefab>();
            if(prefab==null)throw new InvalidDataException("Native water well mechanism prefab missing.");
            var entity=SpawnHelper.Spawn(prefab,core.SpawnData,core.Chunk,core.transform.position,core.transform.rotation);
            if(entity==null)throw new InvalidOperationException("Native water well mechanism could not spawn.");
            InvalidateSceneScans();
            executedEncounters.Add(EncounterKey(core));
            MelonLogger.Msg("FOREST_REWRITE_WELL_MECHANISM restored="+core.transform.position+" nativeLiquid=true");
            return 1;
        }
        static int AddCampLoot(GenerationCore core,string key,List<string> completed)
        {
            var data=core.SpawnData as ForestNodeMapSpawnData;
            if(data==null)return 0;
            var state=For(data.Forest.Generator);int added=0;
            var random=new System.Random(core.Seed^660612);
            for(int slot=0;slot<4;slot++) {
                string lootKey=key+"|camp-loot066|"+slot;
                if(migratedEncounters.Contains(lootKey)){completed.Add(lootKey);continue;}
                string path=slot<2?"network prefabs/environment/cave structures/parts/Crate":"network prefabs/digging mounds/Digging Dirt Mound";
                var prefab=Resources.Load<GameObject>(path)?.GetComponent<NetworkPrefab>();
                if(prefab==null)throw new InvalidDataException("Missing camp loot prefab: "+path);
                for(int attempt=0;attempt<24;attempt++) {
                    float angle=(float)random.NextDouble()*Mathf.PI*2;
                    float radius=core.Radius+2+slot*1.5f+(float)random.NextDouble()*3;
                    var p=core.transform.position+new Vector3(Mathf.Cos(angle)*radius,0,Mathf.Sin(angle)*radius);
                    if(!state.Mask.Allows(p.x,p.z,2) || TrailBlocks(data.Forest.Generator,p,2f))continue;
                    float h=state.Terrain.GetHeightAndNormalAtPosition(p.x,p.z,out var normal);
                    p.y=h;
                    if(normal.y<0.92f || !((OverworldChunk)core.Chunk).Bounds.Contains(p))continue;
                    var hits=Physics.RaycastAll(p+Vector3.up*3,Vector3.down,4,~0,QueryTriggerInteraction.Ignore)
                        .Where(hit=>Mathf.Abs(hit.point.y-h)<0.5f && hit.normal.y>0.92f).OrderByDescending(hit=>hit.point.y).ToArray();
                    if(hits.Length==0)continue;
                    p=hits[0].point;
                    if(Physics.CheckSphere(p+Vector3.up*0.85f,0.6f,~0,QueryTriggerInteraction.Ignore))continue;
                    var loot=SpawnHelper.Spawn(prefab,core.SpawnData,core.Chunk,p,Quaternion.Euler(0,(float)random.NextDouble()*360,0));
                    if(loot==null)continue;
                    completed.Add(lootKey);added++;break;
                }
            }
            if(added>0)MelonLogger.Msg("FOREST_REWRITE_CAMP_LOOT chunk="+core.Chunk.ChunkIdentifier+" added="+added+" groundChecked=true");
            return added;
        }
        static bool OurNativePopulation(PopulationSample sample)
        {
            if(sample?.Parent==null || sample.Chunk==null || sample.Definition==null)return false;
            if(OurCave(sample.Chunk.GetComponent<ICaveLayer>()))return true;
            return sample.Chunk.ProceduralStreamer is ForestChunk fc && fc.Forests.Any(Modified);
        }
        static bool NativePopulationBudget(PopulationSample __instance,out int __state)
        {
            __state=0;
            if(!ready || !NetworkSceneManager.IsServer || !OurNativePopulation(__instance))return true;
            bool surfaceMob=__instance.Chunk is OverworldChunk && IsNativeMob(__instance);
            if(nativeSamples.Add(__instance) && surfaceMob) {
                crowdFrame=-1;
                foreach(var entity in __instance.SpawnedEntities.Keys)TrackNativeMob(__instance,entity);
                __instance.NewEntitySpawned-=NativeCreatureSpawned;
                __instance.NewEntitySpawned+=NativeCreatureSpawned;
            }
            if(!surfaceMob)return true;
            var chunk=(OverworldChunk)__instance.Chunk;
            if(!ForestMobRespawnReady(chunk,NativeMobKind(__instance)))return false;
            // The half dome's own six defenders are authored as part of the encounter.
            if(IsDomeDefender(__instance)) {__state=__instance.CurrentPopulation;return true;}
            bool poisonPlant=IsNativePoisonPopulation(__instance);
            if(((__instance.Definition.name=="Spriggull Population" && settings.CapLandmarkMobs) || poisonPlant) && !reducedDefinitions.ContainsValue(__instance.Definition)) {
                var original=__instance.Definition;
                if(!reducedDefinitions.TryGetValue(original,out var reduced)) { reduced=UnityEngine.Object.Instantiate(original);reduced.name=original.name;Set(reduced,"percentageOfPopulationSpawned",original.PercentageOfPopulationSpawned*0.5f);reducedDefinitions.Add(original,reduced); }
                Set(__instance,"<Definition>k__BackingField",reduced);
                MelonLogger.Msg("FOREST_REWRITE_HALF_POPULATION definition="+original.name+" fraction="+reduced.PercentageOfPopulationSpawned);
            }

            int kind=NativeMobKind(__instance);
            bool gotera=IsNativeGotera(__instance);
            float fraction=__instance.Definition.PercentageOfPopulationSpawned;

            // Native populations store an abundance, then ceil(abundance * fraction)
            // when spawning. Keep saved excess actors alive and only allow one new spawn
            // at a time, shared with the basic forest population budget.
            int visible=__instance.SpawnedEntities.Count;
            if(NativeSpawnTarget(__instance)<=visible)return false;
            __state=__instance.CurrentPopulation;
            // Landmark mobs fill to their authored numbers one at a time through the retry queue;
            // only capped builds and poison plants share the ambient per-chunk pacing and room.
            bool paced=poisonPlant || settings.CapLandmarkMobs;
            if((paced ? !CrowdReady(chunk,kind) : !chunk.IsFullyLoaded) || (poisonPlant && !ForestPoisonHasRoom(chunk)) || (paced && !CrowdRoom(chunk,kind,gotera)))return false;
            Set(__instance,"<CurrentPopulation>k__BackingField",NativeAbundanceLimit(visible+1,fraction,__state));
            if(paced)CrowdSpent(chunk,kind);else crowdFrame=-1;
            return true;
        }
        static bool IsNativeGotera(PopulationSample sample) =>
            sample.Definition.name.IndexOf("Gotera",StringComparison.OrdinalIgnoreCase)>=0;
        static int NativeSpawnTarget(PopulationSample sample)
        {
            int authoredTarget=Mathf.CeilToInt(sample.CurrentPopulation*sample.Definition.PercentageOfPopulationSpawned);
            if(IsDomeDefender(sample) || (!settings.CapLandmarkMobs && !IsNativePoisonPopulation(sample)))return authoredTarget;
            int kind=NativeMobKind(sample);
            int limit=Math.Min(ForestMobChunkLimit(kind),IsNativeGotera(sample)?CrowdPolicy.GoteraPerChunk:kind==1?3:2);
            int target=Math.Min(authoredTarget,limit);
            return IsNativePoisonPopulation(sample) && sample.Chunk is OverworldChunk chunk
                ? Math.Min(PoisonPlantsPerChunk,DeathFernSpawnTarget(target,chunk.GridXIndex,chunk.GridZIndex))
                : target;
        }
        static int NativeAbundanceLimit(int visibleLimit,float fraction,int current)
        {
            if(Mathf.CeilToInt(current*fraction)<=visibleLimit)return current;
            int limited=Mathf.FloorToInt(visibleLimit/fraction);
            if(Mathf.CeilToInt(limited*fraction)>visibleLimit)limited--;
            return Math.Max(0,limited);
        }
        static void PreserveNativePopulation(PopulationSample __instance,int __state)
        {
            // A crowded point defers a creature. The saved population count remains available for the next tick.
            if(__state<=0)return;
            if(__state>__instance.CurrentPopulation)Set(__instance,"<CurrentPopulation>k__BackingField",__state);
            QueueNativeSpawnRetry(__instance);
        }
        static async Task AuditNativeContent(ForestGenerator owner)
        {
            var mushroom=owner.GetGenerated().BiomeSphereManager.Spheres.First(s=>s.Biome.name=="Great Mushroom Biome");
            var chunk=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().First(c=>c.Bounds.Contains(mushroom.Origin));
            bool forced=chunk.IsForceLoaded;
            try {
                var load=chunk.ForceLoad();if(await Task.WhenAny(load,Task.Delay(60000))!=load)throw new TimeoutException("Mushroom audit load timeout");
                await load;await Task.Delay(3000);
                var cores=UnityEngine.Object.FindObjectsOfType<GenerationCore>().Where(c=>c.Chunk==chunk).Select(c=>c.name).ToArray();
                MelonLogger.Msg("FOREST_REWRITE_MUSHROOM_AUDIT chunk="+chunk.ChunkIdentifier+" cores="+string.Join(";",cores));
                var instructions=await BuildChunk(owner,chunk,owner.GetGenerated());
                var pieces=instructions.GetInstructions().OfType<Alta.Static.SpawnInstruction>().Select(i=>Alta.Static.StaticEnvironmentPiece.Load(Get<uint>(i,"contentId"))).Where(p=>p?.Prefab!=null);
                File.WriteAllLines(System.IO.Path.Combine(directory,"mushroom-static-content.csv"),new[]{"prefab,instructions"}.Concat(pieces.GroupBy(p=>p.Prefab.name).OrderBy(g=>g.Key).Select(g=>g.Key+","+g.Count())));
                WriteNativeContentAudit("mushroom-content.csv",chunk);
                for(int i=0;i<60 && (forestCave==null || !forestCave.Chunk.IsFullyLoaded);i++)await Task.Delay(1000);
                if(forestCave==null || !forestCave.Chunk.IsFullyLoaded)throw new TimeoutException("Populated cave not ready for audit");
                await Task.Delay(3000);
                WriteNativeContentAudit("cave-content.csv",forestCave.Chunk);
                var samples=nativeSamples.Where(p=>OurNativePopulation(p) && p.Chunk==forestCave.Chunk).ToArray();
                File.WriteAllLines(System.IO.Path.Combine(directory,"cave-populations.csv"),new[]{"definition,current,maximum,spawned"}.Concat(samples.Select(p=>p.Definition.name+","+p.CurrentPopulation+","+p.MaximumPopulation+","+p.SpawnedEntities.Count)));
                MelonLogger.Msg("FOREST_REWRITE_NATIVE_CONTENT_AUDIT cavePopulations="+samples.Length+" caveSpawned="+samples.Sum(p=>p.SpawnedEntities.Count)+" layers="+UnityEngine.Object.FindObjectsOfType<CaveLayerStreamer>().Count(c=>OurCave(c)));
            }finally{chunk.IsForceLoaded=forced;}
        }
        static void WriteNativeContentAudit(string name,Chunk chunk)
        {
            var entities=UnityEngine.Object.FindObjectsOfType<NetworkEntity>().Where(e=>e.Chunk==chunk && e.Prefab!=null);
            File.WriteAllLines(System.IO.Path.Combine(directory,name),new[]{"prefab,count"}.Concat(entities.GroupBy(NativePrefabName).OrderBy(g=>g.Key).Select(g=>g.Key+","+g.Count())));
        }
        static string NativePrefabName(NetworkEntity entity) =>
            System.Text.RegularExpressions.Regex.Replace(entity.Prefab?.name ?? entity.name,@"^\d+ - |\(Clone\)$","");
    }
}
#endif







