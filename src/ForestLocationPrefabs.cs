using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Alta.Networking;
using MelonLoader;
using SyncLib.Items;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        public override void OnLateInitializeMelon()
        {
            if (RegisteredMelons.Any(mod => mod.Info.Name == "SyncLib")) HookDepthsLeaderPrefabs();
            if (RegisteredMelons.Any(mod => mod.Info.Name == "CustomizationIsland" && mod.Info.Author == "caleb"))
            {
                MelonLogger.Msg("FOREST_LOCATIONS_STANDALONE: using the installed CustomizationIsland catalog.");
                return;
            }
            if (!RegisteredMelons.Any(mod => mod.Info.Name == "SyncLib"))
            {
                MelonLogger.Warning("FOREST_LOCATIONS_SKIPPED: install SyncLib to use the town and location prefabs.");
                return;
            }

            // SyncLib keys saves by the registering mod's name, author and prefab ID.
            var locations = CreateWrapper<ForestLocationPrefabs>("CustomizationIsland", "caleb", "0.2.3");
            locations.StartLoading();
        }
    }

    public sealed class ForestLocationPrefabs : MelonMod
    {
#if FOREST_CLIENT
        const bool ServerBuild = false;
#else
        const bool ServerBuild = true;
#endif
        readonly Dictionary<string, GameObject> models = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        string[] catalog;
        string assetState = "starting";
        AssetBundleCreateRequest bundleRequest;
        AssetBundle bundle;
        Stream bundleStream;
        AssetBundleRequest modelRequest;

        internal void StartLoading()
        {
            NetworkPrefabRegistry.RegisterPrefabs += RegisterLocations;
            MelonCoroutines.Start(Preload());
        }

        IEnumerator Preload()
        {
            BeginBundleLoad();
            while (bundleRequest != null && !bundleRequest.isDone) yield return null;
            BeginModelLoad();
            while (modelRequest != null && !modelRequest.isDone) yield return null;
            CompleteModelLoad();
        }

        void BeginBundleLoad()
        {
            if (assetState != "starting") return;
            try
            {
                var assembly = typeof(ForestLocationPrefabs).Assembly;
                using (var reader = new StreamReader(assembly.GetManifestResourceStream("ForestRewrite.Locations.Catalog")))
                    catalog = reader.ReadToEnd().Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (catalog.Length == 0 || new HashSet<string>(catalog, StringComparer.Ordinal).Count != catalog.Length)
                    throw new InvalidDataException("The embedded prefab catalog is empty or contains duplicate IDs.");

                assetState = "bundle";
                // Stream the bundle out of the mapped assembly image. Copying it into a
                // 216 MB managed array left a huge block in the server's Boehm heap.
                bundleStream = assembly.GetManifestResourceStream("ForestRewrite.Locations.Bundle")
                    ?? throw new InvalidDataException("The embedded location bundle is missing.");
                if (!bundleStream.CanSeek || bundleStream.Length <= 0) throw new InvalidDataException("The embedded location bundle is unreadable.");
                bundleRequest = AssetBundle.LoadFromStreamAsync(bundleStream);
                if (bundleRequest == null) throw new InvalidOperationException("Unable to request the location bundle.");
            }
            catch (Exception error) { ReportAssetFailure(error); }
        }

        void BeginModelLoad()
        {
            if (assetState != "bundle") return;
            try
            {
                bundle = bundleRequest.assetBundle;
                assetState = "prefabs";
                modelRequest = bundle?.LoadAllAssetsAsync<GameObject>();
                if (modelRequest == null) throw new InvalidOperationException("Unable to request the location prefabs.");
            }
            catch (Exception error)
            {
                ReportAssetFailure(error);
                ReleaseBundle();
            }
            finally { bundleRequest = null; }
        }

        void CompleteModelLoad()
        {
            if (assetState != "prefabs") return;
            try
            {
                var wanted = new HashSet<string>(catalog, StringComparer.Ordinal);
                foreach (var model in modelRequest.allAssets.OfType<GameObject>())
                {
                    if (wanted.Contains(model.name)) models.Add(model.name, model);
                }
                foreach (string id in catalog)
                {
                    if (!models.TryGetValue(id, out var model) || model.GetComponentsInChildren<Collider>(true).Length == 0)
                        throw new InvalidDataException("Missing prefab or collision geometry for " + id);
                }
                assetState = "ready";
                MelonLogger.Msg($"FOREST_LOCATIONS_MODELS_READY count={models.Count}");
            }
            catch (Exception error) { ReportAssetFailure(error); }
            finally
            {
                modelRequest = null;
                ReleaseBundle();
            }
        }

        void ReportAssetFailure(Exception error)
        {
            MelonLogger.Error($"FOREST_LOCATIONS_ASSET_FAILED stage={assetState}: {error}");
            assetState = "failed";
            models.Clear();
        }

        void ReleaseBundle()
        {
            try { if (bundle != null) bundle.Unload(false); }
            catch (Exception error) { MelonLogger.Warning("FOREST_LOCATIONS_BUNDLE_RELEASE_FAILED: " + error.Message); }
            finally
            {
                bundle = null;
                // The stream must stay open while the bundle is loaded; close it after unload.
                try { bundleStream?.Dispose(); } catch (Exception) { }
                bundleStream = null;
            }
        }

        void RegisterLocations()
        {
            NetworkPrefabRegistry.RegisterPrefabs -= RegisterLocations;
            if (NetworkSceneManager.IsServer != ServerBuild)
            {
                MelonLogger.Warning("FOREST_LOCATIONS_ROLE_MISMATCH: use the ForestRewrite build for this game role.");
                return;
            }
            if (assetState != "ready" && assetState != "failed")
            {
                // SyncLib takes one support snapshot after this callback. Reading the
                // pending Unity results here completes the same preload if it ran early.
                MelonLogger.Msg($"FOREST_LOCATIONS_FINISHING_PRELOAD stage={assetState}");
                BeginBundleLoad();
                BeginModelLoad();
                CompleteModelLoad();
            }
            if (assetState != "ready")
            {
                MelonLogger.Error($"FOREST_LOCATIONS_REGISTRATION_FAILED: embedded prefabs are {assetState}.");
                return;
            }
            try
            {
                int terrain = LayerMask.NameToLayer("Terrain");
                int ground = LayerMask.NameToLayer("Ground");
                int wall = LayerMask.NameToLayer("Wall");
                int overlay = LayerMask.NameToLayer("GroundOverlay");
                int terrainWall = LayerMask.NameToLayer("TerrainWallOnly");
                if (terrain != 8 || ground != 10 || wall != 13 || overlay != 11 || terrainWall != 19)
                    throw new InvalidOperationException("Unexpected ATT collision layers.");

                var staging = new GameObject("ATT location prefab templates");
                staging.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(staging);
                var collisionLayers = new HashSet<int> { terrain, ground, wall, overlay, terrainWall };
                int registered = 0;
                foreach (string id in catalog)
                {
                    GameObject root = null;
                    try
                    {
                        root = UnityEngine.Object.Instantiate(models[id], staging.transform, false);
                        root.name = id;
                        root.SetActive(true);
                        if (root.GetComponentsInChildren<Rigidbody>(true).Length != 0 ||
                            root.GetComponentsInChildren<MonoBehaviour>(true).Length != 0)
                            throw new InvalidDataException("Location templates must contain stationary geometry.");
                        var colliders = root.GetComponentsInChildren<Collider>(true);
                        foreach (var collider in colliders)
                        {
                            collider.isTrigger = false;
                            collider.enabled = true;
                            if (!collisionLayers.Contains(collider.gameObject.layer))
                                collider.gameObject.layer = id == "CustomizationIsland" ? terrain : ground;
                            if (collider is MeshCollider mesh)
                            {
                                if (mesh.sharedMesh == null) throw new InvalidDataException("Missing location collision mesh.");
                                mesh.convex = false;
                            }
                        }
                        var prefab = this.RegisterCustomPrefab(root, id);
                        if (prefab == null)
                        {
                            UnityEngine.Object.Destroy(root);
                            continue;
                        }
#if FOREST_CLIENT
                        try { ForestRewriteMod.RegisterTownVisuals(id,root); }
                        catch (Exception error) { MelonLogger.Warning($"FOREST_TOWN_VISUAL_TEMPLATE_FAILED name={id}: {error.Message}"); }
#endif
                        registered++;
                        MelonLogger.Msg($"FOREST_LOCATION_REGISTERED name={prefab.name} hash={prefab.Hash} colliders={colliders.Length}");
                    }
                    catch (Exception error)
                    {
                        if (root != null) UnityEngine.Object.Destroy(root);
                        MelonLogger.Error($"FOREST_LOCATION_FAILED name={id}: {error}");
                    }
                }
                MelonLogger.Msg($"FOREST_LOCATIONS_REGISTERED count={registered} expected={catalog.Length} role={(ServerBuild ? "server" : "client")}");
            }
            catch (Exception error)
            {
                MelonLogger.Error($"FOREST_LOCATIONS_REGISTRATION_FAILED: {error}");
            }
            finally { models.Clear(); }
        }
    }
}
