using System;
using System.Collections.Generic;
using System.Collections;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.IO;
using Path = System.IO.Path;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Alta.Chunks;
using Alta.Forests;
using Alta.Networking;
using Alta.Populations;
using Alta.Saving;
using Alta.Static;
using ATT.Saving;
using HarmonyLib;
using MelonLoader;
using Newtonsoft.Json;
using UnityEngine;

#if FOREST_CLIENT
[assembly: MelonInfo(typeof(ForestRewrite.ForestRewriteMod),"ForestRewrite.Client",ForestRewrite.ForestRewriteMod.ModVersion,"Caleb")]
#else
[assembly: MelonInfo(typeof(ForestRewrite.ForestRewriteMod),"ForestRewrite.Server",ForestRewrite.ForestRewriteMod.ModVersion,"Caleb")]
#endif
[assembly: MelonGame("Alta","A Township Tale")]
[assembly: MelonOptionalDependencies("SyncLib")]

namespace ForestRewrite
{
    public sealed class Settings
    {
        public bool Enabled=false;
        public int RandomPointCount=4000;
        public int HardLimit=4500;
        public float FillSpacing=5;
        public float EdgeInset=12;
        public int EnemiesPerFolder=4;
        public int CreaturesPerFolder=2;
        public int ActiveEnemyLimit=24;
        // Landmark and structure mob populations spawn in the numbers the stock forest authored,
        // instead of sharing the ambient per-chunk and per-region caps.
        // Off by default. Both are left out of the saved settings and the layout identity unless set.
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool CapLandmarkMobs=false;
        // Build scenery caches for unvisited chunks in the background after startup.
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool SkipJoinCacheFill=false;
        // Phantoms drift in around players in the deep forest at night. Off only when set.
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool SkipNightPhantoms=false;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool EnableDepths=false;
        public int ActiveCreatureLimit=32;
        public int SpawnAttemptsPerTick=1;
        public double MinimumSpawnIntervalSeconds=3;
        // Generation-core encounters have their own spawners outside the population system.
        public bool DisableEncounterDynamics=false;
        public float MapEdgeHillHeight=60;
        public float MapEdgeHillWidth=220;
        public float MapEdgeHillCrestInset=55;
        public float BiomeRegionSize=480;
        public int HarvestableTreesPerChunk=16;
        public int LandmarkCount=18;
        public float LandmarkSpacing=300;
        public bool EnableForestCave=false;
        [JsonProperty(DefaultValueHandling = DefaultValueHandling.Ignore)]
        public bool EnableForestLake=false;
    }
    public sealed partial class ForestRewriteMod : MelonMod
    {
        internal const string ModVersion="0.7.150";
        const string NativeCache="The Forest", Prefix="ForestRewrite-v6.2-";
        static Settings settings;
        static ForestLayout localLayout;
        static string identity;
        static string directory;
        static bool ready;
        sealed class State
        {
            public readonly CancellationTokenSource SceneryLifetime = new CancellationTokenSource();
            public Boundary Mask;
            public TerrainInfo Terrain;
            public string Cache, StaticKey;
            public ForestLayout Layout;
            public GameObject LakeWater;
            public Vector2 LakeCenter;
            public float LakeScale;
            public ForestLakePlacement LakePlacement;
            public GameObject BaseRiver;
            public List<BaseRiverRoute.Grade> BaseRiverGrades;
            public ForestTownPlan Town;
            public ForestBoundaryRidge Ridge;
            public HollowSite Hollow;
            public readonly List<GameObject> Watchtowers = new List<GameObject>();
            public BaseRiverRoute.Grade TownTerrain;
            public TrailLayout Trail;
#if FOREST_CLIENT
            public Action ReleaseRiverJoins;
            public List<TownVisual> TownVisuals;
            public ForestCacheRefresh CacheRefresh;
            public readonly Dictionary<string,Task<InstructionSet>> SceneryRequests=new Dictionary<string,Task<InstructionSet>>();
#else
            public Action RetireLayoutOffer;
#endif
        }
        static readonly Dictionary<ForestGenerator,State> states=new Dictionary<ForestGenerator,State>();
#if FOREST_CLIENT
        // Forests left unmodified for this session because the server could not be confirmed.
        static readonly HashSet<ForestGenerator> nativeFallback=new HashSet<ForestGenerator>();
#endif
        static readonly AsyncLocal<ForestGenerator> terrainScope=new AsyncLocal<ForestGenerator>();
        static readonly AsyncLocal<ForestGenerator> fillScope=new AsyncLocal<ForestGenerator>();
        sealed class ForestJob : MainThreadJobHandler.Entry
        {
            internal Func<IEnumerable> Factory;
            internal IEnumerator Iterator;
            internal CancellationToken Cancellation;
            internal bool CountsSampling;
            internal readonly TaskCompletionSource<bool> Completion=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public override TaskAwaiter<bool> GetAwaiter(){return Completion.Task.GetAwaiter();}
        }
        static readonly ConcurrentQueue<ForestJob> fillJobs=new ConcurrentQueue<ForestJob>();
        static ForestJob currentJob;
        static int completedFillJobs;
#if !FOREST_CLIENT
        static readonly HashSet<BasicPopulation> populations=new HashSet<BasicPopulation>();
        static readonly Dictionary<BasicPopulation,double> nextSpawn=new Dictionary<BasicPopulation,double>();
#endif
        static readonly Dictionary<ForestGenerator,SemaphoreSlim> chunkLocks=new Dictionary<ForestGenerator,SemaphoreSlim>();
        static readonly Dictionary<string,FieldInfo> fields=new Dictionary<string,FieldInfo>();
        static readonly Dictionary<uint,float> pieceRadii=new Dictionary<uint,float>();
#if !FOREST_CLIENT
        static readonly System.Random populationRandom=new System.Random();
        static readonly HashSet<ForestGenerator> audited=new HashSet<ForestGenerator>();
#endif
        public override void OnUpdate()
        {
#if !FOREST_CLIENT
            UpdateExploration();
            UpdateDepths();
#endif
            if(!ready)return;
            UpdateCaveMarkers();
            UpdateDepthsLiftCranks();
            // Pump through MelonLoader, whose Update is independent of streamed scene objects.
            var timer=System.Diagnostics.Stopwatch.StartNew();
            while(timer.Elapsed.TotalMilliseconds<1.5 && (currentJob!=null || fillJobs.TryDequeue(out currentJob))) {
                try {
                    if(currentJob.Cancellation.IsCancellationRequested){currentJob.Completion.TrySetResult(false);currentJob=null;continue;}
                    if(currentJob.Iterator==null)currentJob.Iterator=currentJob.Factory().GetEnumerator();
                    if(!currentJob.Iterator.MoveNext()){(currentJob.Iterator as IDisposable)?.Dispose();currentJob.Completion.TrySetResult(true);if(currentJob.CountsSampling)completedFillJobs++;currentJob=null;}
                }catch(Exception e){currentJob.Completion.TrySetException(e);currentJob=null;MelonLogger.Error("FOREST_REWRITE_SAMPLE_FAILED: "+e);}
            }
            RecordForestWork("jobs",timer.Elapsed.TotalMilliseconds);
            ReportForestWork();
#if FOREST_CLIENT
            UpdateForestDetail();
            UpdateFarTrees();
            UpdateForestTownVisuals();
            return;
#else
            StartStandaloneSceneryWorker();
            if(!NetworkSceneManager.IsServer)return;
            if(!sceneryWorkerMode) {
                RefillEnemyPopulations();
                ReleaseExpiredMobRespawns();
                RunAmbientSpawns();
                RunNativeSpawnRetry();
                RunDailyChestRefills();
                RunNightPhantoms();
                RunDepthsCreatures();
                PruneForestMobTracking();
            }
            foreach(var forest in states.Keys.ToArray()) {
                var task=forest.GetGenerationAsync();
                if(task.Status==TaskStatus.RanToCompletion && audited.Add(forest))
                {
                    if(sceneryWorkerMode) _ = ExportSceneryCaches(forest,task.Result);
                    else _ = AuditChunks(forest,task.Result);
                }
            }
#endif
        }
        static bool ForestSchedulePrefix(Func<IEnumerable> getTask,CancellationToken cancellationToken,ref MainThreadJobHandler.Entry __result)
        {
            if(fillScope.Value==null)return true;
            var job=new ForestJob {Factory=getTask,Cancellation=cancellationToken,CountsSampling=true};fillJobs.Enqueue(job);__result=job;return false;
        }
#if !FOREST_CLIENT
        static async Task AuditChunks(ForestGenerator forest,ForestGeneration generation)
        {
            if(bakedTrials.ContainsKey(forest)){MelonLogger.Msg("FOREST_BAKED_TRIAL: procedural scenery prewarm/audit skipped");await SmokeBakedTrial(forest);return;}
            try {
                var chunks=LocationChunk.AllLocationChunks.OfType<OverworldChunk>().Where(c=>Overlaps(forest,c)).ToArray();
                var targets=chunks.Where(c=>(c.GridXIndex==42 && (c.GridZIndex==48||c.GridZIndex==49))||(c.GridXIndex==63 && (c.GridZIndex==55||c.GridZIndex==54))).ToList();
                targets.AddRange(chunks.Where(c=>(c.GridXIndex==42 && c.GridZIndex>=34 && c.GridZIndex<=53)||(c.GridXIndex==44 && c.GridZIndex==34)||(c.GridXIndex==47 && c.GridZIndex==51)));
                targets.Add(chunks.OrderBy(c=>c.Bounds.center.z).First());
                targets.Add(chunks.OrderByDescending(c=>c.Bounds.center.z).First());
                if(File.Exists(Path.Combine(directory,"RunSceneryAudit.once"))) {
                File.Delete(Path.Combine(directory,"RunSceneryAudit.once"));
                foreach(var chunk in targets.Distinct()) {
                    var instructions=await BuildChunk(forest,chunk,generation);
                    MelonLogger.Msg("FOREST_REWRITE_AUDIT chunk="+chunk.ChunkIdentifier+" instructions="+instructions.GetInstructions().Count());
                }
                MelonLogger.Msg("FOREST_REWRITE_AUDIT_COMPLETE completedSamplingJobs="+completedFillJobs);
                }
                string encounterAudit=Path.Combine(directory,"RunOriginalEncounterAudit.once");
                if(File.Exists(encounterAudit)) {File.Delete(encounterAudit);await AuditOriginalEncounters(forest);}
                await PrewarmScenery(forest,generation,chunks);
                if(File.Exists(Path.Combine(directory,"RunBiomePaintAudit.once"))) {File.Delete(Path.Combine(directory,"RunBiomePaintAudit.once"));AuditBiomePaint(generation);}
                if(File.Exists(Path.Combine(directory,"RunWellAudit.once"))) {File.Delete(Path.Combine(directory,"RunWellAudit.once"));await AuditWells(forest);}
                if(File.Exists(Path.Combine(directory,"RunFeaturedAudit.once"))) {File.Delete(Path.Combine(directory,"RunFeaturedAudit.once"));await AuditFeaturedSites(forest);}
                if(File.Exists(Path.Combine(directory,"RunPhase123Audit.once"))) {File.Delete(Path.Combine(directory,"RunPhase123Audit.once"));await AuditPhase123(forest,generation);}
                if(File.Exists(Path.Combine(directory,"RunNativeContentAudit.once"))) {
                    File.Delete(Path.Combine(directory,"RunNativeContentAudit.once"));
                    await AuditNativeContent(forest);
                }
                if(File.Exists(Path.Combine(directory,"RunParityAudit.once"))) {
                    File.Delete(Path.Combine(directory,"RunParityAudit.once"));
                    await AuditNativeStructures(forest);
                }
                if(File.Exists(Path.Combine(directory,"RunExplorationAudit.once"))) {
                    File.Delete(Path.Combine(directory,"RunExplorationAudit.once"));
                    await AuditLandmarks(forest);
                }
                if(File.Exists(Path.Combine(directory,"RunCoverageRepairAudit.once"))) {
                    File.Delete(Path.Combine(directory,"RunCoverageRepairAudit.once"));
                    var mushroomCenter=generation.BiomeSphereManager.Spheres.First(s=>s.Biome.name=="Great Mushroom Biome").Origin;
                    foreach(var chunk in chunks.Where(c=>(c.GridXIndex==44 && c.GridZIndex==34)||(c.GridXIndex==47 && c.GridZIndex==51)||c.Bounds.Contains(mushroomCenter))) {
                        bool held=chunk.IsForceLoaded;try {await chunk.ForceLoad();await Task.Delay(20000);WriteNativeContentAudit("coverage-repair-"+chunk.ChunkIdentifier+".csv",chunk);}finally{chunk.IsForceLoaded=held;}
                    }
                    MelonLogger.Msg("FOREST_REWRITE_COVERAGE_REPAIR_AUDIT_COMPLETE");
                }
                if(File.Exists(Path.Combine(directory,"RunTreeAudit.once"))) {
                    bool fresh=File.ReadAllText(Path.Combine(directory,"RunTreeAudit.once")).Contains("fresh");
                    File.Delete(Path.Combine(directory,"RunTreeAudit.once"));
                    await AuditTreePopulations(forest,generation,fresh);
                }
            }catch(Exception e){MelonLogger.Error("FOREST_REWRITE_AUDIT_FAILED: "+e);}
        }
#endif
        static FieldInfo Field(Type type,string name) { string key=type.FullName+"."+name; if(!fields.TryGetValue(key,out var field)){field=AccessTools.Field(type,name);if(field==null)throw new MissingFieldException(key);fields[key]=field;}return field; }
        static T Get<T>(object obj,string name) {return (T)Field(obj.GetType(),name).GetValue(obj);}
        static void Set(object obj,string name,object value) {Field(obj.GetType(),name).SetValue(obj,value);}
        static MethodInfo Method(Type type,string name,Type[] parameters=null) {return AccessTools.Method(type,name,parameters)??throw new MissingMethodException(type.FullName,name);}
        static object Call(object obj,string name,params object[] args) {return Method(obj.GetType(),name).Invoke(obj,args);}
        static bool Target(ForestGenerator forest) {return ready && forest!=null && (forest.Cache==NativeCache || forest.Cache.StartsWith(Prefix,StringComparison.Ordinal));}
        static bool Modified(ForestGenerator forest) {return forest!=null && states.ContainsKey(forest);}
        static State For(ForestGenerator forest) {return states[forest];}
        static Vector3 V(Point p) {return new Vector3((float)p.x,(float)p.y,(float)p.z);}
        static string CacheHash(string content) {using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(content))).Replace("-","").Substring(0,20);}
        static void InstallMissingDefaults()
        {
            EmbeddedDefaults.Install(directory,ForestAssets.Assembly,path=>MelonLogger.Msg("FOREST_REWRITE_DEFAULT_INSTALLED "+path));
        }

        public override void OnInitializeMelon()
        {
            directory=Path.Combine(Environment.CurrentDirectory,"UserData","ForestRewrite");
#if FOREST_CLIENT
            var harmony=new HarmonyLib.Harmony("caleb.att.forest-rewrite.client");
#else
            var harmony=new HarmonyLib.Harmony("caleb.att.forest-rewrite.server");
#endif
            try { RegisterForestDiscoveryMap(); }
            catch(Exception e) { MelonLogger.Error("FOREST_MAP_REGISTRATION_FAILED (saved player maps may not load): "+e); }
#if FOREST_CLIENT
            // A dedicated server running the client half would build the forest but never offer it, so players would see none.
            if(Environment.GetCommandLineArgs().Any(value=>string.Equals(value,"/start_server",StringComparison.OrdinalIgnoreCase))) {
                MelonLogger.Error("FOREST_WRONG_ROLE: this is a dedicated server, but only the Forest Rewrite client is installed. Use ForestRewrite.Server.dll or the all-in-one file here. The stock forest is used until then.");
                return;
            }
#endif
            try {
                InstallMissingDefaults();
                localLayout=ParseForestLayout(layoutFileNames.Select(name=>File.ReadAllText(Path.Combine(directory,name))).ToArray());
                settings=localLayout.Settings;
                identity=localLayout.Identity;
                MelonLogger.Msg("FOREST_CUSTOM_CAVES_DISABLED: entrances, portals and saved custom floor restoration disabled; standard caves unchanged.");
                if(!settings.Enabled){MelonLogger.Msg("ForestRewrite disabled. Review settings and plan before enabling.");return;}
                if(MelonMod.RegisteredMelons.Any(m=>m.Info.Name=="ForestExpansion"))throw new InvalidOperationException("Remove ForestExpansion before enabling ForestRewrite.");
#if !FOREST_CLIENT
                LoadMobLimits();
                ApplyForestPopulationLimits();
                InitializeNativeContent();
                sceneryWorkerMode=File.Exists(Path.Combine(directory,"SceneryWorker.json"));
                InitializeStandaloneSceneryWorker(harmony);
#endif
                foreach(string name in new[]{"outline","terrain","seed","sizeX","sizeZ","forestGeneration","randomPointCount","hardLimit","cache","entrances","initialMaximumNearbyDistance","maximumNearbyDistance","generation"})Field(typeof(ForestGenerator),name);
                foreach(string name in new[]{"SetupConstants","GenerateInternalAsync","GenerateTerrain","GenerateAsync","GetChunkInstructionsAsync"})Method(typeof(ForestGenerator),name);
#if !FOREST_CLIENT
                Patch(harmony,typeof(Player),"GetRespawnPoint",nameof(ResetRetiredTownSpawn));
#endif
#if FOREST_CLIENT
                HollowCreatureAudio.Install(harmony);
#endif
                Patch(harmony,typeof(ForestGenerator),"GenerateAsync","GeneratePrefix");
                Patch(harmony,typeof(ForestGenerator),"WeightToEdge",null,"HillNodesPostfix");
                Patch(harmony,typeof(BiomeSphereGenerator),"Modify","BiomeRegionsPrefix");
                harmony.Patch(Method(typeof(BiomeSphereManager),"GetBiome",new[]{typeof(SimplexNoise),typeof(System.Random),typeof(Vector3),typeof(float).MakeByRefType()}),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(SharedBiome)));
                harmony.Patch(Method(typeof(BiomeSphereManager),"GetBiome",new[]{typeof(SimplexNoise),typeof(System.Random),typeof(Vector3),typeof(IEnumerable<ForestBiome>),typeof(float).MakeByRefType()}),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(SharedBiomeOptions)));
                Patch(harmony,typeof(BiomeSwitchFilter),"Filter","SharedBiomeSwitch");
#if !FOREST_CLIENT
                Patch(harmony,typeof(Chunk),"ContentIsFullyLoaded",null,"LoadedTreesPostfix");
                Patch(harmony,typeof(Chunk),"ContentIsFullyLoaded",null,"LoadedResourcesPostfix");
                Patch(harmony,typeof(Chunk),"ContentIsFullyLoaded",null,"LoadedEnemiesPostfix");
                Patch(harmony,typeof(Chunk),"ContentIsFullyLoaded",null,"DeepResourcesLoaded");
#endif
                harmony.Patch(Method(typeof(MainThreadJobHandler),"Schedule",new[]{typeof(Func<IEnumerable>),typeof(CancellationToken)}),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(ForestSchedulePrefix)));
                Patch(harmony,typeof(ForestGenerator),"Wipe","WipePrefix");
                Patch(harmony,typeof(ForestGenerator),"GetChunkInstructionsAsync","ChunkPrefix");
                Patch(harmony,typeof(ForestGenerator),"RequestStatic","StaticPrefix");
                Patch(harmony,typeof(ForestGenerator),"ReleaseStatic",null,"ReleaseBakedChunk");
                Patch(harmony,typeof(ForestGenerator),"RequestDynamic","DynamicPrefix");
                Patch(harmony,typeof(ForestGenerator),"OnDestroy",null,"DestroyPostfix");
                Patch(harmony,typeof(TerrainAccess),"ApplyHeights",nameof(HeightPrefix),nameof(HeightApplied));
                Patch(harmony,typeof(TerrainAccess),"ApplySplat","SplatPrefix");
                harmony.Patch(AccessTools.Constructor(typeof(SpawnParameters),new[]{typeof(ForestGeneration),typeof(PointNormal),typeof(SpawnData)}),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(SafeSpawnParameters)));
                Patch(harmony,typeof(SpawnInstruction),"Execute","PlacementPrefix","SceneryPerformancePostfix");
                harmony.Patch(Method(typeof(InstructionSet),"Execute",new[]{typeof(object),typeof(int)}),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(ApplyForestSceneryPrefix)));
                harmony.Patch(Method(typeof(InstructionSet),"Execute",new[]{typeof(object),typeof(Task),typeof(int)}),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(InstructionBudgetPrefix)));
                Patch(harmony,typeof(ForestGCoreInstruction),"Execute","PlacementPrefix");
                Patch(harmony,typeof(RiverGCoreInstruction),"Execute","PlacementPrefix");
                Patch(harmony,typeof(SplineInstruction),"Execute","SplinePrefix");
                harmony.Patch(Method(typeof(RiverMeshTest),"Generate",new[]{typeof(RiverGeneration)}),postfix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(RiverMeshPostfix)));
                var riverCollision=typeof(RiverCollision).GetMethods(BindingFlags.Instance|BindingFlags.NonPublic).Single(m=>m.Name.EndsWith("GenerateGlobal",StringComparison.Ordinal));
                harmony.Patch(riverCollision,postfix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(RiverCollisionPostfix)));
                harmony.Patch(Method(typeof(WaterfallEffectGenerator),"Generate",new[]{typeof(RiverGeneration)}),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(WaterfallsPrefix)),finalizer:new HarmonyMethod(typeof(ForestRewriteMod),nameof(WaterfallsFinalizer)));
                harmony.Patch(Method(typeof(GenerationCore),"Generate"),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(CorePrefix)),
                    finalizer:new HarmonyMethod(typeof(ForestRewriteMod),nameof(CoreTerrainScopeEnd)));
#if !FOREST_CLIENT
                Patch(harmony,typeof(GenerationCore),"GenerateDynamic","CoreDynamicPrefix","NativeDynamicCompleted");
                Patch(harmony,typeof(Chunk),"ContentIsFullyLoaded",null,"NativeContentLoaded");
                InstallDailyChestHooks(harmony);
                InstallForestPoisonHooks(harmony);
                InstallLakeMobHooks(harmony);InstallAgentGuard(harmony);InstallForestNavigationFloor(harmony);
                Patch(harmony,typeof(PopulationSample),"CheckSpawned","NativePopulationBudget","PreserveNativePopulation");
                Patch(harmony,typeof(PopulationSample),"RegisterRemoveMethod",null,"NativeMobRegistered");
                Patch(harmony,typeof(PopulationSample),"Destroy",null,"NativeSampleDestroyed");
                Patch(harmony,typeof(HealthObject),"OnKilled","ForestMobKilled");
                harmony.Patch(Method(typeof(PopulationSample),"SpawnRandom"),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(ForestEncounterSpawnScope)),
                    finalizer:new HarmonyMethod(typeof(ForestRewriteMod),nameof(ForestEncounterSpawnScopeEnd)));
                harmony.Patch(Method(typeof(PopulationSample),"RequestMove"),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(ForestEncounterMoveScope)),
                    finalizer:new HarmonyMethod(typeof(ForestRewriteMod),nameof(ForestEncounterSpawnScopeEnd)));
                Patch(harmony,typeof(PointsPopulationValue),"GetRandom",null,"ForestFixedPointsPostfix");
                Patch(harmony,typeof(SimplePopulationValue),"GetRandom",null,"ForestRandomPointsPostfix");
                Patch(harmony,typeof(ForestPopulationCreator),"Create","CreatorPrefix");
                Patch(harmony,typeof(PerChunkForestSpawner),"Create","PerChunkPrefix");
                Patch(harmony,typeof(BasicPopulationFolder),"InitializeAsServer",null,"FolderPostfix");
                Patch(harmony,typeof(PopulationPath),"InitializeAsServer",null,"PathPopulationPostfix");
                Patch(harmony,typeof(BasicPopulationFolder),"OnDestroy","FolderDestroyPrefix");
                Patch(harmony,typeof(BasicPopulationManager),"Spawn","PopulationSpawnPrefix");
                harmony.Patch(Method(typeof(Alta.Woodcutting.TreeSpawner),"Spawn",new[]{typeof(Alta.Woodcutting.PresetTree)}),
                    prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(ForestTreeRegrowth)));
                harmony.Patch(Method(typeof(BasicPopulation),"CheckSpawn",new[]{typeof(TimeSpan)}),prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(PopulationPrefix)));
                var pointMethod=typeof(ForestPopulationArea).GetMethods(BindingFlags.Instance|BindingFlags.NonPublic).Single(m=>m.Name.EndsWith("GetPoint",StringComparison.Ordinal));
                harmony.Patch(pointMethod,prefix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(TreePointPrefix)),postfix:new HarmonyMethod(typeof(ForestRewriteMod),nameof(PointPostfix)));
#endif
                InstallExplorationPatches(harmony);
                InstallDepthsPatches(harmony);
                InstallForestMapBoards(harmony);
                ready=true;
#if FOREST_CLIENT
                MelonLogger.Msg("FOREST_REWRITE_CLIENT_READY plan="+identity+"; world rendering and cave synchronization only.");
#else
                MelonLogger.Msg("FOREST_REWRITE_SERVER_READY plan="+identity+" requestedKm2="+(localLayout.Boundary.Area/1000000).ToString("F3")+"; chunk saves preserved.");
#endif
            } catch(Exception e) { ready=false;harmony.UnpatchSelf();MelonLogger.Error("FOREST_REWRITE_DISABLED: "+e); }
        }
        static void Patch(HarmonyLib.Harmony h,Type type,string name,string prefix=null,string postfix=null) {h.Patch(Method(type,name),prefix:prefix==null?null:new HarmonyMethod(typeof(ForestRewriteMod),prefix),postfix:postfix==null?null:new HarmonyMethod(typeof(ForestRewriteMod),postfix));}

        static bool GeneratePrefix(ForestGenerator __instance,ref Task<ForestGeneration> __result)
        {
            if(!Target(__instance))return true;
#if FOREST_CLIENT
            if(nativeFallback.Contains(__instance))return true;
#endif
#if !FOREST_CLIENT
            if(standaloneSceneryWorker != null && __instance.Cache == NativeCache)
                Set(__instance, "seed", standaloneSceneryWorker.ExpectedSeed);
#endif
            // A faulted task blocks this generation; never fall back to the native save-wiping path.
            __result=Generate(__instance);return false;
        }
        static async Task<ForestGeneration> Generate(ForestGenerator forest)
        {
            string nodeCache=null;
#if FOREST_CLIENT
            string stage="forest-setup";
            var server=JoinedServerInfo.Current;
            var scene=NetworkSceneManager.Current;
            bool InSameWorld() => forest && ReferenceEquals(scene,NetworkSceneManager.Current) && ReferenceEquals(server,JoinedServerInfo.Current);
#endif
            try {
                while(Get<int>(forest,"seed")<0)await Task.Delay(100);
                int seed=Get<int>(forest,"seed");
                if(!Modified(forest)) {
                    var layout=localLayout;
#if FOREST_CLIENT
                    stage="layout-sync";
                    server=JoinedServerInfo.Current;
                    scene=NetworkSceneManager.Current;
                    var sync=await ResolveJoinedForestLayout(server,seed);
                    if(!InSameWorld())throw new OperationCanceledException("Forest connection changed during layout sync.");
                    if(sync.Outcome==LayoutSyncOutcome.Mismatch)
                        throw new InvalidDataException($"Forest Rewrite terrain mismatch for seed {seed}. {sync.Reason}. Install the matching ForestRewrite.Client.dll and reconnect.");
                    if(sync.Outcome!=LayoutSyncOutcome.Synced) {
                        // Build the unmodified game forest so the client matches a server it cannot confirm.
                        MelonLogger.Warning($"FOREST_REWRITE_NATIVE_FALLBACK seed={seed} reason={sync.Reason}; this session uses the unmodified forest.");
                        nativeFallback.Add(forest);
                        return await (Task<ForestGeneration>)Method(typeof(ForestGenerator),"GenerateAsync").Invoke(forest,null);
                    }
                    layout=sync.Layout;
                    settings=layout.Settings;
#endif
                    Prepare(forest,layout);
                }
                var state=For(forest);
                Call(forest,"SetupConstants");
                var children=Get<IForestGeneration[]>(forest,"forestGeneration");
                foreach(var child in children)child.Initialize();
#if FOREST_CLIENT
                stage="forest-nodes";
#endif
                await PrepareBakedTrial(forest);
                bool premade=bakedTrials.ContainsKey(forest);
                if(!premade)
                {
                    await UsePinnedForest(forest,state,seed);
#if FOREST_CLIENT
                    if(!InSameWorld()) throw new OperationCanceledException("Forest connection changed during terrain setup.");
#endif
                    nodeCache=CacheManager.GetCacheName("Forest Nodes "+state.Cache,null,seed);
                }
                async Task<ForestGeneration> GenerateNodes() {
                    var generated=new ForestGeneration {Generator=forest};generated.SetSeed((uint)seed);
                    // Native sorting uses a fixed 51x51 grid. Cover physical terrain size, not heightmap sample count.
                    generated.SetGroupSizes((uint)Math.Ceiling(state.Terrain.Size.x/50),(uint)Math.Ceiling(state.Terrain.Size.z/50));
                    generated.SetOutline(Get<Transform[]>(forest,"outline"),Get<Transform[]>(forest,"entrances"));
                    bool success=await (Task<bool>)Call(forest,"GenerateInternalAsync",generated);
                    if(!success || generated.Nodes.Count==0 || generated.Edges.Count==0)throw new InvalidOperationException("Native node generation did not produce a usable forest.");
                    return generated;
                }
                var manager=CacheManager.Instance;
                var result=premade?await ReadBakedMetadata(forest):await manager.GetCache(nodeCache,GenerateNodes);
#if FOREST_CLIENT
                if(!InSameWorld())throw new OperationCanceledException("Forest connection changed during node loading.");
                if(!premade && !HasForestNodes(result,seed) && server?.ConnectionInfo!=null && manager is ClientCacheManager &&
                    File.Exists(Path.Combine(Alta.Utilities.AltaIO.CacheFolder.Path,nodeCache))) {
                    // The native cache reader can return an empty forest after a bad local read.
                    MelonLogger.Warning("FOREST_NODE_CACHE_RETRY invalid local file="+nodeCache);
                    await manager.CleanCache(nodeCache);
                    if(!InSameWorld())throw new OperationCanceledException("Forest connection changed during node refresh.");
                    result=await manager.GetCache(nodeCache,GenerateNodes);
                    if(!InSameWorld())throw new OperationCanceledException("Forest connection changed during node refresh.");
                }
#endif
                if(!HasForestNodes(result,seed))
                    throw new InvalidDataException($"Forest node data unavailable for '{nodeCache ?? "baked layout"}'. Check that the installed Forest Rewrite layout and settings match the server.");
                result.Generator=forest;
#if FOREST_CLIENT
                stage="forest-biomes";
#endif
                RebuildBiomeMap(result);
                Set(forest,"cache",state.Cache+"-content066");
                state.StaticKey=CacheHash("scenery-placement-v4|encounters0712|"+biomePaintHash+"|"+forest.Cache);
                ReportBiomes(result);
                RegisterCoverage(forest,result);
                if(!premade) {
#if FOREST_CLIENT
                    stage="forest-terrain";
                    await VerifyTerrainCache(forest,state.Layout,seed);
                    if(!InSameWorld()) throw new OperationCanceledException("Forest connection changed during terrain verification.");
#endif
                    await GenerateVerifiedTerrain(forest,result,seed);
#if FOREST_CLIENT
                    if(!InSameWorld())throw new OperationCanceledException("Forest connection changed during terrain loading.");
                    stage="terrain-overlays";
#endif
                    ApplyForestLake(forest);
                    CompleteBaseRiver(forest);
                    PrepareForestTown(forest,seed);
                    ApplyForestTrail(forest,seed);
                    PrepareRedwoodsHollow(forest,seed);
                    PrepareWatchtower(forest,seed);
                    PrepareForestBoundaryRidge(state,seed);
                    SynchronizeForestTerrain(state);
                }
#if FOREST_CLIENT
                stage="scenery-setup";
#endif
                PlanExploration(forest,result);
                PlanNativeStructures(forest,result);
#if !FOREST_CLIENT
                if(!sceneryWorkerMode)
                {
                    PlanTreeGroves(forest,result);
                    PlanDailyChests(forest,result);
                }
#endif
                if(!premade) {
#if FOREST_CLIENT
                    if (state.Layout.SceneryKey != null && state.Layout.SceneryKey != state.StaticKey)
                    {
                        MelonLogger.Warning($"FOREST_CACHE_KEY_SYNC local={state.StaticKey} server={state.Layout.SceneryKey}");
                        state.StaticKey=state.Layout.SceneryKey;
                    }
                    BeginForestCacheRefresh(forest);
                    _ = PrefetchForestOnJoin(forest);
#else
                    if(state.RetireLayoutOffer==null)state.RetireLayoutOffer=await PublishForestLayout(state.Layout,seed,forest.Cache,state.StaticKey);
                    _ = PublishJoinCacheReadiness(forest);
#endif
                }
                WriteSceneryCacheIdentity(forest,nodeCache);
                MelonLogger.Msg(premade?"FOREST_PREMADE_ONLY_READY: frozen nodes and rivers loaded; procedural terrain, river visuals, global scenery and scenery prewarm disabled; runtime populations retained":"FOREST_REWRITE_GENERATED nodes="+result.NodeCount+" cache="+state.Cache+"; static chunks generated on demand; no chunk save clearing.");
                return result;
            }catch(Exception e){
#if FOREST_CLIENT
                if(InSameWorld())WriteSceneryCacheIdentity(forest,nodeCache,stage,e);
#endif
                MelonLogger.Error("FOREST_REWRITE_GENERATION_FAILED: "+e);throw;
            }
        }
        static bool HasForestNodes(ForestGeneration forest,int seed) =>
            forest?.Nodes?.Count>0 && forest.Edges?.Count>0 && forest.Entrances?.Count>0 && forest.Seed==(uint)seed;

        static void Prepare(ForestGenerator forest,ForestLayout layout)
        {
            var terrain=Get<TerrainInfo>(forest,"terrain");
            if(terrain==null || terrain.TerrainData==null)throw new InvalidOperationException("Terrain is not ready.");
            // Keep a cell of clearance from the terrain edge for interpolation and native neighbor sampling.
            double margin=Math.Max(terrain.Unit.x,terrain.Unit.z)*2;
            var mask=layout.Boundary.Clip(terrain.Offset.x+margin,terrain.Offset.z+margin,terrain.Offset.x+terrain.Size.x-margin,terrain.Offset.z+terrain.Size.z-margin);
            var cache=Prefix+CacheHash(layout.Identity+JsonConvert.SerializeObject(mask.Points));
            // Cache identity uses authored coordinates; clients download the server's generated node heights.
            // Moved handles retain old Y values in the planner. Sample the real ground at the new border.
            foreach(var p in mask.Points)p.y=terrain.GetHeightAtPosition((float)p.x,(float)p.z);
            var outline=new Transform[mask.Points.Length];var holder=new GameObject("ForestRewrite boundary");holder.transform.SetParent(forest.transform,false);
            for(int i=0;i<outline.Length;i++){var go=new GameObject("Boundary "+i);go.transform.SetParent(holder.transform,false);go.transform.position=V(mask.Points[i]);outline[i]=go.transform;}
            var original=Get<Transform[]>(forest,"outline");
            var originalMask=new Boundary(original.Select(t=>new Point(t.position.x,t.position.y,t.position.z)));
            float spacing=(float)Math.Sqrt(mask.Area/originalMask.Area);
            Set(forest,"outline",outline);Set(forest,"cache",cache);Set(forest,"randomPointCount",settings.RandomPointCount);Set(forest,"hardLimit",settings.HardLimit);
            Set(forest,"initialMaximumNearbyDistance",Get<float>(forest,"initialMaximumNearbyDistance")*spacing);
            Set(forest,"maximumNearbyDistance",Get<float>(forest,"maximumNearbyDistance")*spacing);
            foreach(var fill in forest.GetComponentsInChildren<ForestFill>(true))Set(fill,"step",settings.FillSpacing);
            states.Add(forest,new State {Mask=mask,Terrain=terrain,Cache=cache,Layout=layout});chunkLocks.Add(forest,new SemaphoreSlim(1,1));
            // A failure here must not leave a half-registered forest that a retry would treat as prepared.
            try { PrepareBiomesAndTrees(forest); }
            catch { states.Remove(forest);chunkLocks.Remove(forest);regionBiomes.Remove(forest);throw; }
            File.WriteAllText(Path.Combine(directory,"effective-plan.json"),JsonConvert.SerializeObject(new {cache,boundary=mask.Points,areaSquareKilometers=mask.Area/1000000,terrainMinimum=new Point(terrain.Offset.x,terrain.Offset.y,terrain.Offset.z),terrainSize=new Point(terrain.Size.x,terrain.Size.y,terrain.Size.z)},Formatting.Indented,new JsonSerializerSettings {ReferenceLoopHandling=ReferenceLoopHandling.Ignore}));
            MelonLogger.Msg("FOREST_REWRITE_APPLIED effectiveKm2="+(mask.Area/1000000).ToString("F3")+" points="+outline.Length);
        }
        static bool Overlaps(ForestGenerator forest,LocationChunk chunk) {var b=chunk.Bounds;return For(forest).Mask.IntersectsRect(b.min.x,b.min.z,b.max.x,b.max.z);}
        static void RegisterCoverage(ForestGenerator forest,ForestGeneration generation)
        {
            var report=new StringBuilder("chunk,centerX,centerZ,hadContent,streamer,nodeCount,forceUnloaded\n");int count=0,added=0,attached=0;
            foreach(var chunk in LocationChunk.AllLocationChunks.OfType<OverworldChunk>()) {
                if(!Overlaps(forest,chunk))continue;
                bool previous=LocationChunk.ContentLocationChunks.Contains(chunk);
                if(LocationChunk.ContentLocationChunks.Add(chunk))added++;
                if(chunk.ProceduralStreamer==null) {
                    var streamer=chunk.GetComponent<ForestChunk>()??chunk.gameObject.AddComponent<ForestChunk>();
                    Set(streamer,"chunk",chunk);Field(typeof(Chunk),"<ProceduralStreamer>k__BackingField").SetValue(chunk,streamer);attached++;
                }
                var position=chunk.Bounds.center;count++;
                report.AppendLine(string.Join(",",new[]{chunk.ChunkIdentifier,position.x.ToString(System.Globalization.CultureInfo.InvariantCulture),position.z.ToString(System.Globalization.CultureInfo.InvariantCulture),previous.ToString(),chunk.ProceduralStreamer?.GetType().Name??"none",generation.GetNodesWithinChunk(chunk).Count().ToString(),Get<bool>(chunk,"isForceUnloaded").ToString()}));
            }
            File.WriteAllText(Path.Combine(directory,"coverage.csv"),report.ToString());
            MelonLogger.Msg("FOREST_REWRITE_COVERAGE intersectingChunks="+count+" newlyRegistered="+added+" attachedStreamers="+attached);
        }
        static bool WipePrefix(ForestGenerator __instance,ref Task __result) {if(!Target(__instance))return true;MelonLogger.Warning("ForestRewrite blocks the native forest wipe because it clears whole chunk saves. Change the plan and restart the test world to generate a new cache.");__result=Task.CompletedTask;return false;}
        static bool ChunkPrefix(ForestGenerator __instance,LocationChunk chunk,ForestGeneration forest,ref Task<InstructionSet> __result)
        {
            if(!Modified(__instance))return true;
            if(bakedTrials.ContainsKey(__instance)){__result=LoadBakedChunk(__instance,chunk);return false;}
            __result=Overlaps(__instance,chunk)?BuildChunk(__instance,chunk,forest):Task.FromResult(new InstructionSet());return false;
        }
        static async Task<InstructionSet> BuildChunk(ForestGenerator owner,LocationChunk chunk,ForestGeneration forest)
        {
            if(bakedTrials.ContainsKey(owner))throw new InvalidOperationException("Procedural static generation is disabled for the premade forest.");
            string name=StaticSceneryCacheName(owner,chunk);
#if FOREST_CLIENT
            var requests=For(owner).SceneryRequests;
            if(requests.TryGetValue(name,out var active))return await active;
            foregroundSceneryRequests++;
            try {
                var load=ReadOrBuildClientScenery(owner,chunk,forest,name);
                requests.Add(name,load);
                return await load;
            } finally { requests.Remove(name); foregroundSceneryRequests--; }
#else
            return await CacheManager.Instance.GetCache<InstructionSet>(name,()=>GenerateChunkInstructions(owner,chunk,forest));
#endif
        }
        static async Task<InstructionSet> GenerateChunkInstructions(ForestGenerator owner,LocationChunk chunk,ForestGeneration forest,
            Action<Instruction[]> audit=null)
        {
            var buildTimer = System.Diagnostics.Stopwatch.StartNew();
            var cancellation = For(owner).SceneryLifetime.Token;
            var generators = Get<IForestGeneration[]>(owner, "forestGeneration");
            var bounds = chunk.Bounds;
            var terrainOffset = Alta.Utilities.SingletonBehaviour<TerrainInfo>.Instance.Offset;
            var gate = chunkLocks[owner];
            var turn = gate.WaitAsync(cancellation);
            // Plan up to two chunks off-thread while preceding chunks finish their Unity stages.
            var preparation = Array.Exists(generators, generator => generator is ForestFill)
                ? PrepareForestFillGrid(forest, bounds, terrainOffset, cancellation)
                : Task.FromResult<ForestFillGrid>(null);
            await turn;
            try
            {
                ForestFillGrid grid = null;
                var instructions = new InstructionSet();
                mushroomGiants[chunk] = new List<Vector3>();
                foreach (var generator in generators)
                {
                    cancellation.ThrowIfCancellationRequested();
                    MelonLogger.Msg("FOREST_REWRITE_STAGE chunk=" + chunk.ChunkIdentifier + " generator=" + generator.GetType().Name + " start");
                    var previous = fillScope.Value;
                    fillScope.Value = owner;
                    try
                    {
                        if (generator is ForestFill fill)
                        {
                            if (grid == null)
                            {
                                grid = await preparation;
                                cancellation.ThrowIfCancellationRequested();
                                RecordForestWork("sceneryPlanWorker", grid.PlanningMilliseconds);
                            }
                            await FillForestChunk(fill, owner, forest, chunk, instructions, grid, cancellation);
                        }
                        else await generator.GenerateStatic(forest, chunk, instructions);
                    }
                    finally { fillScope.Value = previous; }
                }
                cancellation.ThrowIfCancellationRequested();
                AddLandmarkInstructions(owner, chunk, forest, instructions);
                AddNativeStructureInstructions(owner, chunk, instructions);
                var planned = instructions.GetInstructions().ToArray();
                audit?.Invoke(planned);
                instructions = RemoveDuplicateScenery(planned, instructions);
                MelonLogger.Msg("FOREST_REWRITE_CHUNK chunk=" + chunk.ChunkIdentifier + " instructions=" + instructions.GetInstructions().Count());
                return instructions;
            }
            finally
            {
                gate.Release();
                RecordForestWork("sceneryBuildElapsed", buildTimer.Elapsed.TotalMilliseconds);
            }
        }
        static string StaticSceneryCacheName(ForestGenerator owner,LocationChunk chunk) =>
            CacheManager.GetCacheName("Forest Static FR713-"+For(owner).StaticKey,chunk,Get<int>(owner,"seed"));
        static bool StaticPrefix(ForestGenerator __instance,LocationChunk chunk,ref Task __result) {if(!Modified(__instance)||(!SceneryWorkerActive()&&Overlaps(__instance,chunk)))return true;__result=Task.CompletedTask;return false;}
        static bool DynamicPrefix(ForestGenerator __instance,LocationChunk chunk,ref Task __result) {if(!Modified(__instance)||(!SceneryWorkerActive()&&Overlaps(__instance,chunk)))return true;__result=Task.CompletedTask;return false;}
        static bool SceneryWorkerActive()
        {
#if FOREST_CLIENT
            return false;
#else
            return sceneryWorkerMode;
#endif
        }
        static void DestroyPostfix(ForestGenerator __instance)
        {
#if FOREST_CLIENT
            nativeFallback.Remove(__instance);
#endif
            // Only the modified forest owns the shared performance and population state.
            if (!states.TryGetValue(__instance, out var state)) return;
            state.SceneryLifetime.Cancel();
#if FOREST_CLIENT
            state?.CacheRefresh?.Lifetime.Cancel();
#else
            ClearDailyChestSites(__instance);
            ClearTreeGroves(__instance);
            state?.RetireLayoutOffer?.Invoke();
#endif
            state?.Ridge?.Restore();
            if(states.TryGetValue(__instance,out var hollowState))ReleaseHollow(hollowState,hollowState.Hollow);
            ClearForestPerformance();ClearBakedTrial(__instance);ReleaseForestTrail(__instance);ReleaseForestLake(__instance);ReleaseBaseRiver(__instance);RestoreTownTerrain(__instance);states.Remove(__instance);chunkLocks.Remove(__instance);regionBiomes.Remove(__instance);restoredStructures.Remove(__instance);ClearExploration(__instance);
        }

        static void HillNodesPostfix(ForestGenerator __instance,ForestGeneration result,float fade)
        {
            // The final height pass runs before biome, river and encounter modifiers.
            // Raise their shared nodes here, not the finished terrain under already placed content.
            if(!Modified(__instance)||fade<=0||settings.MapEdgeHillHeight<=0)return;
            var terrain=For(__instance).Terrain;int raised=0;
            foreach(var node in result.WorkingNodes.Skip(result.Entrances.Count)) {
                var p=node.Position;
                float edge=Mathf.Min(p.x-terrain.Offset.x,terrain.Offset.x+terrain.Size.x-p.x,p.y-terrain.Offset.z,terrain.Offset.z+terrain.Size.z-p.y);
                float slope=Mathf.Clamp01((settings.MapEdgeHillWidth-edge)/(settings.MapEdgeHillWidth-settings.MapEdgeHillCrestInset));
                float rise=settings.MapEdgeHillHeight*slope*slope*(3-2*slope)*(0.85f+0.15f*Mathf.Sin(p.x*0.013f+p.y*0.017f));
                node.Height+=rise;node.OldHeight=node.Height;if(rise>0)raised++;
            }
            MelonLogger.Msg("FOREST_REWRITE_HILLS raisedNodes="+raised+" maximumRise="+settings.MapEdgeHillHeight);
        }

        static void HeightPrefix(TerrainAccess __instance)
        {
            var forest=terrainScope.Value;
            CheckBaseHeights(forest,__instance);
            if(!Modified(forest)||For(forest).Terrain!=__instance.Terrain||__instance.Heights==null)return;
            var mask=For(forest).Mask;var old=__instance.Terrain.TerrainData.GetHeights(__instance.X,__instance.Y,__instance.HeightsWidth,__instance.HeightsHeight);
            var offset=__instance.Terrain.Offset;var unit=__instance.Terrain.Unit;
            for(int z=0;z<__instance.HeightsHeight;z++)for(int x=0;x<__instance.HeightsWidth;x++) {
                double wx=offset.x+(__instance.X+x)*unit.x,wz=offset.z+(__instance.Y+z)*unit.z;
                double distance=mask.BorderDistance(wx,wz);float blend=mask.Contains(wx,wz)?Mathf.Clamp01((float)((distance-Math.Max(unit.x,unit.z)*2)/20)):0;
                float generated=__instance.Heights[z,x];
                __instance.Heights[z,x]=Mathf.Lerp(old[z,x],generated,blend);
            }
        }
        static void SplatPrefix(TerrainAccess __instance)
        {
            var forest=terrainScope.Value;if(!Modified(forest)||For(forest).Terrain!=__instance.Terrain||__instance.Splat==null||__instance.Terrain.Splat==null)return;
            var original=new SplatData[__instance.SplatWidth,__instance.SplatHeight];
            SplatData.ToSplat(__instance.Terrain.Splat.GetPixels(__instance.X/2,__instance.Y/2,__instance.SplatWidth,__instance.SplatHeight),original);
            var offset=__instance.Terrain.Offset;var unit=__instance.Terrain.Unit;var mask=For(forest).Mask;
            for(int x=0;x<__instance.SplatWidth;x++)for(int z=0;z<__instance.SplatHeight;z++)if(!mask.Allows(offset.x+(__instance.X+x*2)*unit.x,offset.z+(__instance.Y+z*2)*unit.z,Math.Max(unit.x,unit.z)*4))__instance.Splat[x,z]=original[x,z];
        }
        static bool AllowsForestPlacement(object instruction,ForestGenerator forest,Vector3 position,float radius)
        {
            float lakePadding = instruction is ForestGCoreInstruction
                ? LandmarkLakePadding(forest, position, Get<uint>(instruction,"contentId"), radius)
                : Mathf.Min(radius, 80);
            var hollow=For(forest).Hollow;
            bool surface=hollow!=null && hollow.Near(position,5) && instruction is SpawnInstruction scenery &&
                !SceneryGroundingProfile(Get<uint>(scenery,"contentId")).Protected;
            return !LakeBlocks(forest,position,lakePadding)
                && !TownBlocks(forest,position,Mathf.Min(radius,5),surface)
                && (!(instruction is SpawnInstruction spawn) || !TownRockOverlap(forest,spawn,position,radius))
                && !TrailBlocks(forest,position,instruction is ForestGCoreInstruction ? LandmarkTrailPadding(forest,position,Get<uint>(instruction,"contentId"),radius) : TrailSceneryPadding(instruction,radius))
                && !ReservedExplorationPlacement(forest,position,radius,instruction)
                && For(forest).Mask.Allows(position.x,position.z,settings.EdgeInset+radius);
        }
        // A planned landmark was already checked against the trail with its own footprint.
        // The generic core radius adds 100 m, which capped at 35 m here and silently dropped
        // every planned camp, well, shaft or tower that sits 12-35 m from a trail.
        static float LandmarkTrailPadding(ForestGenerator forest, Vector3 position, uint pieceId, float radius)
        {
            bool Matches(Landmark site) => site.Piece.Index == pieceId &&
                Vector3.Distance(LandmarkPosition(site), position) < .1f;

            var site = landmarks.TryGetValue(forest, out var sites) ? sites.Find(Matches) : null;
            if (site == null && restoredStructures.TryGetValue(forest, out var towers)) site = towers.Find(Matches);
            if (site == null) return Mathf.Min(radius, 35f);
            float footprint = site.Radius > 0 ? site.Radius : (site.Piece.Prefab as GenerationCore)?.MaximumRadius ?? site.Node.Radius;
            return Mathf.Min(footprint, 35f);
        }
        static float LandmarkLakePadding(ForestGenerator forest, Vector3 position, uint pieceId, float radius)
        {
            bool Matches(Landmark site) => site.Piece.Index == pieceId &&
                Vector3.Distance(LandmarkPosition(site), position) < .1f;

            var site = landmarks.TryGetValue(forest, out var sites) ? sites.Find(Matches) : null;
            if (site == null && restoredStructures.TryGetValue(forest, out var towers)) site = towers.Find(Matches);
            float padding = Mathf.Min(radius, 80);
            if (site == null) return padding;

            // The generic core radius includes 100m of world-boundary safety padding.
            // For a planned core, keep its measured footprint and the entire lake bank clear.
            float plannedRadius = site.Radius > 0 ? site.Radius : site.Node.Radius;
            return Mathf.Min(padding, Mathf.Max(12, plannedRadius + 8) + LakeBlendWidth);
        }
        static bool PlacementPrefix(object __instance,object context)
        {
            var forest=context as ForestGenerator;
            if(!Modified(forest))return true;
            var position=Get<Vector3>(__instance,"position");
            float radius=PieceRadius(__instance);
            if(__instance is SpawnInstruction spawn)
            {
                if(!FiniteScenery(position) || !FiniteScenery(Get<Quaternion>(spawn,"rotation"))
                    || !FiniteScenery(Get<Vector3>(spawn,"scale"))) return false;
                radius=StaticSpawnRadius(spawn,radius);
                if(!AllowsForestPlacement(spawn,forest,position,radius)
                    || !KeepWoodlandScenery(spawn,forest,position) || !KeepDecoration(spawn,position))return false;
                try
                {
                    // Some native generators still send a pivot at the excavated terrain.
                    // A cached or already-grounded surface instruction must stay at its own height.
                    var hollow=For(forest).Hollow;
                    if(hollow!=null && hollow.TrySurface(position.x,position.z,out var surface,out _) &&
                        position.y<surface-2 && !SceneryGroundingProfile(Get<uint>(spawn,"contentId")).Protected){
                        position.y=surface;
                        Set(spawn,"position",position);
                    }
                    var support=MeasureScenerySupport(forest,spawn,position);
                    if(support.Lowered)
                    {
#if !FOREST_CLIENT
                        RecordGrounding(Get<uint>(spawn,"contentId"),position.y-support.Position.y);
#endif
                        Set(spawn,"position",support.Position);
                    }
                }
                catch(Exception error){MelonLogger.Warning("FOREST_REWRITE_SCENERY_GROUNDING_SKIPPED: "+error.Message);}
                return true;
            }
            return AllowsForestPlacement(__instance,forest,position,radius);
        }
        static float StaticSpawnRadius(SpawnInstruction instruction,float radius)
        {
            var scale=Get<Vector3>(instruction,"scale");
            return radius*Mathf.Max(Mathf.Abs(scale.x),Mathf.Abs(scale.y),Mathf.Abs(scale.z));
        }
        static float PieceRadius(object instruction) {return PieceRadius(Get<uint>(instruction,"contentId"));}
        static float PieceRadius(uint id)
        {
            if(pieceRadii.TryGetValue(id,out float radius))return radius;
            var content=StaticEnvironmentPiece.Load(id);if(content==null || content.Prefab==null)return float.MaxValue;
            var root=content.Prefab.transform;
            foreach(var filter in root.GetComponentsInChildren<MeshFilter>(true))if(filter.sharedMesh!=null) {
                var b=filter.sharedMesh.bounds;
                for(int i=0;i<8;i++){var p=b.center+Vector3.Scale(b.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1));radius=Mathf.Max(radius,root.InverseTransformPoint(filter.transform.TransformPoint(p)).magnitude);}
            }
            // Procedural encounter parts can exceed their original mesh bounds.
            if(content.Prefab is GenerationCore core)radius=Mathf.Max(radius,core.MaximumRadius+100);
            pieceRadii[id]=radius;return radius;
        }
        static bool SplinePrefix(SplineInstruction __instance,object context)
        {
            var forest=context as ForestGenerator;if(!Modified(forest))return true;
            var a=Get<Vector3>(__instance,"a");var b=Get<Vector3>(__instance,"b");var c=Get<Vector3>(__instance,"c");var d=Get<Vector3>(__instance,"d");
            var center=(a+b+c+d)/4;float radius=Mathf.Max(Vector3.Distance(center,a),Vector3.Distance(center,b),Vector3.Distance(center,c),Vector3.Distance(center,d));
            // A Bezier curve lies within its control-point convex hull; an enclosing circle is conservative.
            float footprint=radius+PieceRadius(__instance);
            var piece = StaticEnvironmentPiece.Load(Get<uint>(__instance,"contentId"));
            return (!IsForestRoadBramble(piece?.Prefab?.name) || !TrailBlocks(forest,center,footprint+2f)) &&
                !LakeBlocks(forest,center,footprint) && For(forest).Mask.Allows(center.x,center.z,settings.EdgeInset+footprint);
        }
        static void RiverMeshPostfix(RiverMeshTest __instance,RiverGeneration generation)
        {
            if(!Modified(generation.Forest.Generator))return;var mask=For(generation.Forest.Generator).Mask;
            foreach(var spline in Get<List<RamSpline>>(__instance,"splines"))foreach(var filter in spline.GetComponentsInChildren<MeshFilter>(true)) {
                var mesh=filter.sharedMesh;if(mesh==null || !mesh.isReadable)continue;var vertices=mesh.vertices;
                var world=vertices.Select(filter.transform.TransformPoint).ToArray();
                for(int sub=0;sub<mesh.subMeshCount;sub++) {
                    if(mesh.GetTopology(sub)!=MeshTopology.Triangles)continue;var indices=mesh.GetTriangles(sub);var keep=new List<int>(indices.Length);
                    for(int i=0;i<indices.Length;i+=3){var a=world[indices[i]];var b=world[indices[i+1]];var c=world[indices[i+2]];var center=(a+b+c)/3;float radius=Mathf.Max(Vector2.Distance(new Vector2(center.x,center.z),new Vector2(a.x,a.z)),Vector2.Distance(new Vector2(center.x,center.z),new Vector2(b.x,b.z)),Vector2.Distance(new Vector2(center.x,center.z),new Vector2(c.x,c.z)));if(mask.Allows(center.x,center.z,radius+2)){keep.Add(indices[i]);keep.Add(indices[i+1]);keep.Add(indices[i+2]);}}
                    mesh.SetTriangles(keep,sub);
                }
                mesh.RecalculateBounds();foreach(var collider in filter.GetComponents<MeshCollider>())if(collider.sharedMesh==mesh){collider.sharedMesh=null;collider.sharedMesh=mesh;}
            }
        }
        static void RiverCollisionPostfix(RiverCollision __instance,ForestGeneration forest)
        {
            if(!Modified(forest.Generator))return;var mask=For(forest.Generator).Mask;var spawned=Get<System.Collections.IList>(__instance,"spawned");
            for(int i=spawned.Count-1;i>=0;i--){var component=spawned[i] as Component;if(component==null)continue;var p=component.transform.position;float radius=component.transform.lossyScale.magnitude/2;if(!mask.Allows(p.x,p.z,radius+2)){component.gameObject.SetActive(false);UnityEngine.Object.Destroy(component.gameObject);spawned.RemoveAt(i);}}
        }
        static void WaterfallsPrefix(RiverGeneration generation,out List<Waterfall> __state)
        {
            __state=null;if(!Modified(generation.Forest.Generator))return;var mask=For(generation.Forest.Generator).Mask;
            __state=new List<Waterfall>(generation.WorkingWaterfalls);generation.WorkingWaterfalls.RemoveAll(w=>{var p=(w.Top.Position3d+w.Bottom.Position3d)/2;float radius=Vector2.Distance(w.Top.Position,w.Bottom.Position)/2+Mathf.Max(w.Top.Width,w.Bottom.Width)*3+20;return !mask.Allows(p.x,p.z,radius);});
        }
        static void WaterfallsFinalizer(RiverGeneration generation,List<Waterfall> __state) {if(__state!=null){generation.WorkingWaterfalls.Clear();generation.WorkingWaterfalls.AddRange(__state);}}
        static bool IsForestData(SpawnData data) =>
            data is ForestNodeMapSpawnData node ? Modified(node.Forest?.Generator) :
            data is RiverNodeMapSpawnData river && Modified(river.Forest?.Generator);
        static void CorePrefix(GenerationCore __instance,SpawnData spawnData,ref bool isModifyingTerrain,ref float radius,out ForestGenerator __state)
        {
            __state=terrainScope.Value;
            if(!ready || !IsForestData(spawnData))return;
            OverrideLandmarkRadius(__instance,ref radius);
            isModifyingTerrain=isModifyingTerrain && (IsFeaturedCore(__instance)||IsPlannedWellCore(__instance));
            if(!isModifyingTerrain || !(spawnData is ForestNodeMapSpawnData data))return;

            var owner=data.Forest.Generator;
            var mask=For(owner).Mask;
            foreach(var part in Get<GeneratablePart[]>(__instance,"parts"))
            {
                if(!(part is TerrainOffsetPart) && !(part is TerrainSplatPart))continue;
                var position=part.transform.position;
                float extent=Get<float>(part,"radius");
                if(mask.Allows(position.x,position.z,settings.EdgeInset+extent)&&!LakeBlocks(owner,position,extent+LakeBlendWidth))continue;
                isModifyingTerrain=false;
                return;
            }
            terrainScope.Value=owner;
        }
        static void CoreTerrainScopeEnd(ForestGenerator __state) {terrainScope.Value=__state;}
#if !FOREST_CLIENT
        static void ApplyForestPopulationLimits()
        {
            var limits=new Settings();
            bool tunedCrowd=mobLimitPlan.Crowd!=null;
            settings.EnemiesPerFolder=Math.Min(settings.EnemiesPerFolder,tunedCrowd?CrowdPolicy.MaxEnemiesPerChunk:limits.EnemiesPerFolder);
            settings.CreaturesPerFolder=Math.Min(settings.CreaturesPerFolder,limits.CreaturesPerFolder);
            settings.ActiveEnemyLimit=Math.Min(settings.ActiveEnemyLimit,tunedCrowd?CrowdPolicy.MaxEnemiesPerRegion:limits.ActiveEnemyLimit);
            settings.ActiveCreatureLimit=Math.Min(settings.ActiveCreatureLimit,limits.ActiveCreatureLimit);
            settings.SpawnAttemptsPerTick=Math.Min(settings.SpawnAttemptsPerTick,limits.SpawnAttemptsPerTick);
            // Clamp only after reading the legacy cache identity, which includes this saved field.
            settings.HarvestableTreesPerChunk=Mathf.Clamp(settings.HarvestableTreesPerChunk,0,4);
            MelonLogger.Msg($"FOREST_POPULATION_LIMITS enemiesChunk={settings.EnemiesPerFolder} enemiesRegion={settings.ActiveEnemyLimit} wildlifeChunk={settings.CreaturesPerFolder} wildlifeRegion={settings.ActiveCreatureLimit} regionRadiusChunks={CrowdPolicy.ActiveRegionRadius} cuttableTreesChunk={settings.HarvestableTreesPerChunk} mineables=one-per-two-chunks");
        }

        static bool CoreDynamicPrefix(GenerationCore __instance,out bool __state) {
            __state=false;
            if(!ready || !IsForestData(__instance.SpawnData))return true;
            if(settings.DisableEncounterDynamics && !IsRestoredStructure(__instance))return false;
            __state=true;return true;
        }
        static bool CreatorPrefix(ForestPopulationCreator __instance,LocationChunk chunk)
        {
            var forest=__instance.GetComponentInParent<ForestGenerator>();if(!Modified(forest))return true;if(!Overlaps(forest,chunk))return false;
            var definition=Get<PopulationSetup>(__instance,"definition");
            if(IsWoodcut(definition))return chunk is OverworldChunk location && TryTreeGrove(forest,location,out _) && !WoodcutFolders(location).Any() && ClaimFolderRequest(chunk,definition);
            if(ChunkHasPopulationFolder(chunk,d=>d==definition,false))return false;
            return ClaimFolderRequest(chunk,definition);
        }
        static bool PerChunkPrefix(PerChunkForestSpawner __instance,LocationChunk chunk) {var forest=__instance.GetComponentInParent<ForestGenerator>();return !Modified(forest)||Overlaps(forest,chunk);}
        static int Kind(BasicPopulation population)
        {
            if(population==null || population.Definition==null)return 0;
            string name=population.Definition.name;
            return string.Equals(name,"Forest Biome Enemy Setup",StringComparison.OrdinalIgnoreCase)?1:string.Equals(name,"Forest Biome Creature Setup",StringComparison.OrdinalIgnoreCase)?2:0;
        }
        static bool Alive(BasicPopulation p) {return p!=null && p.Folder!=null && p.Folder.Entity!=null && !p.Folder.Entity.IsBeingDestroyed;}
        static bool Ours(BasicPopulation p) {var streamer=p.Folder.Entity.Chunk?.ProceduralStreamer as ForestChunk;return streamer!=null && streamer.Forests.Any(Modified);}
        static void FolderPostfix(BasicPopulationFolder __instance) => TrackForestPopulation(__instance);
        static void PathPopulationPostfix(PopulationPath __instance) => TrackForestPopulation(__instance);
        static void TrackForestPopulation(IPopulationFolder folder)
        {
            if(!ready || folder.Population==null)return;
            int kind=Kind(folder.Population);
            if((kind!=0 || IsWoodcut(folder.Definition) || IsResource(folder.Definition)) &&
                populations.Add(folder.Population) && kind!=0)
                crowdFrame=-1;
        }
        static void ForgetForestPopulation(BasicPopulation population)
        {
            if(population==null)return;
            if(populations.Remove(population) && Kind(population)!=0)crowdFrame=-1;
            nextSpawn.Remove(population);
            ambientSpawnPending.Remove(population);
        }
        static void FolderDestroyPrefix(BasicPopulationFolder __instance) => ForgetForestPopulation(__instance.Population);
        static bool PopulationPrefix(BasicPopulation __instance,TimeSpan elapsed)
        {
            if(!ready || !NetworkSceneManager.IsServer || !Alive(__instance) || !Ours(__instance))return true;
            int kind=Kind(__instance);
            TrackForestPopulation(__instance.Folder);
            if(IsWoodcut(__instance.Definition))return TreePopulation(__instance,elapsed);
            if(IsForestMining(__instance.Definition) || (__instance.Folder is BasicPopulationFolder && IsResource(__instance.Definition)))
                return ResourcePopulation(__instance,elapsed);
            if(kind==0)return true;
            int target=kind==1 ? settings.EnemiesPerFolder : settings.CreaturesPerFolder;
            // Basic folder saves omit area/density; restore the configured capacity on reload.
            if(__instance.Folder is BasicPopulationFolder) {
                if(__instance.PopulationCap!=target) {
                    int oldCap=__instance.PopulationCap;
                    Field(typeof(BasicPopulation),"<PopulationCap>k__BackingField").SetValue(__instance,target);
                    __instance.TotalPopulation=Math.Max(__instance.VisiblePopulation,Math.Min(target,__instance.TotalPopulation+Math.Max(0,target-oldCap)));
                }
            }
            int cap=Math.Min(__instance.PopulationCap,target);
            if(cap<=0){__instance.TotalPopulation=0;return false;}
            int growth=elapsed>TimeSpan.Zero?__instance.Definition.SpawnRate.EvaluateGrowth(__instance,elapsed):0;
            __instance.TotalPopulation=(int)Math.Max(0,Math.Min(cap,(long)__instance.TotalPopulation+growth));
            if(!CrowdReady(__instance.Folder.Entity.Chunk,kind) || !CrowdRoom(__instance.Folder.Entity.Chunk,kind,false))return false;
            double now=Time.realtimeSinceStartup;
            if(nextSpawn.TryGetValue(__instance,out var next)&&now<next)return false;
            nextSpawn[__instance]=now+settings.MinimumSpawnIntervalSeconds;
            if(__instance.TotalPopulation<=__instance.VisiblePopulation)return false;
            int wanted=Math.Min(settings.SpawnAttemptsPerTick,__instance.TotalPopulation-__instance.VisiblePopulation);
            QueueAmbientSpawns(__instance,wanted);return false;
        }
        static void PointPostfix(ForestPopulationArea __instance,ref PointNormal? __result)
        {
            if(!ready||!__result.HasValue)return;
            var streamer=__instance.Entity?.Chunk?.ProceduralStreamer as ForestChunk;if(streamer==null)return;
            var p=__result.Value.point;var forests=streamer.Forests.Where(Modified).ToArray();
            if(forests.Length>0 && !forests.Any(f=>For(f).Mask.Allows(p.x,p.z,settings.EdgeInset)&&!LakeBlocks(f,p)&&!TownBlocks(f,p,0,true)&&!TrailBlocks(f,p,1.5f)))__result=null;
        }
        static bool PopulationSpawnPrefix(IPopulationFolder folder,ref BasicPopulationItem __result)
        {
            if(!ready || folder==null || folder.Entity==null || !(folder.Entity.Chunk?.ProceduralStreamer is ForestChunk streamer))return true;
            var forests=streamer.Forests.Where(Modified).ToArray();if(forests.Length==0)return true;
            __result=null;
            TrackForestPopulation(folder);
            int kind=Kind(folder.Population);
            if(!ForestResourceHasRoom(folder.Population))return false;
            if(folder is PopulationPath path && path.Edge==null)return false;
            if(IsWoodcut(folder.Definition) && folder is BasicPopulationFolder && folder.Entity.Chunk is OverworldChunk)
            {
                __result=SpawnGroveStand(folder,forests);
                return false;
            }
            if(kind!=0 && (!CrowdReady(folder.Entity.Chunk,kind) || !CrowdRoom(folder.Entity.Chunk,kind,false)))return false;
            var candidate=folder.PointEvaluator.GetPoint();if(!candidate.HasValue)return false;
            var ground=candidate.Value;
            var point=ground;
            var owner=forests.FirstOrDefault(f=>For(f).Mask.Allows(point.point.x,point.point.z,settings.EdgeInset));if(owner==null)return false;
            var setup=new ForestFillCore.Setup(populationRandom,owner.GetGenerated()){SpawnModifiers=folder.Definition.SpawnModifiers};float score=1;
            var manager=setup.Forest.BiomeSphereManager;
            var groundBiome=kind==1 && mobLimitPlan.Crowd?.PreferGotera==true ? PrimaryBiome(manager,ground.point) : null;
            // The native fruit setup disables fruit in most wood biomes. Supplemental food
            // coverage keeps its native fruit distribution while bypassing only that veto.
            bool supplementalFruit=folder is BasicPopulationFolder && folder.Definition.name=="Fruit Tree Setup";
            if(supplementalFruit)point.biome=setup.Forest.BiomeSphereManager.GetBiome(setup.Forest.SimplexNoise,populationRandom,point.point,out _);
            bool nativePassed=supplementalFruit || setup.SpawnModifiers.Process(setup,ref point,0.1f,ref score);
            if(!nativePassed && groundBiome==null)return false;
            var spawnData=new SpawnData(point.biome?.Generated);var parameters=new SpawnParameters(setup.Forest,point,spawnData);
            nativePassed=nativePassed && For(owner).Terrain.IsAbove(point.point,0.5f) &&
                setup.SpawnModifiers.Process(setup,ref parameters,0.1f,ref score);
            uint? preferredGotera=groundBiome!=null ? PreferredAmbientGotera(manager,groundBiome.Biome.name,ground.point) : null;
            if(!nativePassed) {
                // The native distribution may veto a mixed biome or a particular enemy at
                // this point. Preferred Gotera can still use safe, walkable terrain.
                if(!preferredGotera.HasValue || ground.normal.y<.82f || !For(owner).Terrain.IsAbove(ground.point,0.5f))return false;
                ground.biome=groundBiome;
                spawnData=new SpawnData(groundBiome.Generated);
                parameters=new SpawnParameters(setup.Forest,ground,spawnData) {
                    rotation=Quaternion.Euler(0,(float)populationRandom.NextDouble()*360,0)
                };
            }
            var prefab=nativePassed ? (kind==1 ? ResolveAmbientEnemyPrefab(parameters) : parameters.prefab as NetworkPrefab) : null;
            if(kind!=0) {
                if(!(folder.Entity.Chunk is OverworldChunk mobChunk) ||
                    !TrySurfacePopulationGround(owner,mobChunk,folder.Definition,ref parameters.position) ||
                    !ForestFloorSupportsCreature(owner,parameters.position))return false;
                string biome=(groundBiome!=null || mobLimitPlan.HasLimits || (prefab!=null && IsGoteraHash(prefab.Hash))) ?
                    PrimaryBiome(manager,parameters.position)?.Biome?.name : null;
                if(groundBiome!=null && biome!=groundBiome.Biome.name)
                    preferredGotera=PreferredAmbientGotera(manager,biome,parameters.position);
                prefab=SelectForestAmbientCreature(folder,prefab,biome,parameters.position,kind,preferredGotera);
            }
            if(prefab==null)return false;
            if(IsForestRoadBramble(prefab.name) && TrailBlocks(owner,parameters.position,5f))return false;
            prefab=ResourceVariant(folder,prefab);
            // Native timber distributions include Gotera mimics. New timber folders must not
            // become an uncapped enemy source; standard enemy folders handle forest mobs.
            if(IsWoodcut(folder.Definition) && prefab.GetComponent<Alta.Woodcutting.TreeSpawner>()==null && prefab.GetComponent<Alta.Woodcutting.WoodcutTree>()==null)return false;
            if(!For(owner).Mask.Allows(parameters.position.x,parameters.position.z,settings.EdgeInset)||LakeBlocks(owner,parameters.position)||TownBlocks(owner,parameters.position,0,true)||WatchtowerBlocks(parameters.position,2)||TrailBlocks(owner,parameters.position,1.5f))return false;
            if(IsWoodcut(folder.Definition) && (!(folder.Entity.Chunk is OverworldChunk treeChunk) ||
                !TryPlaceWoodcutRoot(owner,treeChunk,ref parameters.position)))return false;
            // Native wood-specific Gotera setups can resolve a creature without
            // using the generic enemy setup or its earlier grounding check.
            bool nativeGotera=kind==0 && IsGotera(prefab);
            if(!IsWoodcut(folder.Definition) && kind==0 && (IsResource(folder.Definition) || nativeGotera) &&
                (!(folder.Entity.Chunk is OverworldChunk spawnChunk) ||
                 !TrySurfacePopulationGround(owner,spawnChunk,folder.Definition,ref parameters.position) ||
                 (nativeGotera && !ForestFloorSupportsCreature(owner,parameters.position))))return false;
            var entity=SpawnHelper.Spawn(prefab,spawnData,folder.Entity,folder.Definition.IsClearingOnUnload?SaveMode.Ignore:SaveMode.Child,parameters.position,parameters.rotation);
            if(entity!=null){if(kind!=0)CrowdSpent(folder.Entity.Chunk,kind);if(nativePassed)setup.SpawnModifiers.Process(setup,entity,0.1f,ref score);__result=BasicPopulationItem.Create(folder.Population,entity);if(IsWoodcut(folder.Definition))RecordTreeSpawn(prefab.name);}return false;
        }
#endif
    }
}
























