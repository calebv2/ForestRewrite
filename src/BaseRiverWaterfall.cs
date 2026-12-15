#if FOREST_CLIENT
using System;
using Alta.Chunks;
using Alta.Forests;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static void AddGullyWaterfall(ForestGenerator owner, Transform root, Material material)
        {
            var lower = BaseRiverRoute.Gully;
            var foot = lower[lower.Length - 1];
            var source = BaseRiverRoute.GullyCliffSource;
            float halfWidth = foot.HalfWidth;
            var fall = new GameObject("Gully Cliff Waterfall");
            fall.transform.SetParent(root, false);
            var curtain = BaseRiverRoute.Surface(new[] {
                foot,
                new BaseRiverRoute.Point(-264f, 941.2f, 158f, halfWidth),
                new BaseRiverRoute.Point(-271f, 943f, 185f, halfWidth),
                new BaseRiverRoute.Point(-280f, 945.5f, 212.5f, halfWidth),
                new BaseRiverRoute.Point(source.x, source.z, source.y, halfWidth),
            }, BaseRiverRoute.Tangent(lower, lower.Length - 1));
            fall.AddComponent<MeshFilter>().sharedMesh = curtain;
            var visuals = fall.AddComponent<BaseRiverVisuals>();
            visuals.SetSurface(curtain, material);
            MelonLogger.Msg(FormattableString.Invariant($"BASE_RIVER_WATERFALL_READY cliffSource={source} foot={foot.Center} drop={source.y - foot.Center.y:F1}m fullWidth={halfWidth * 2:F2}m material={material.name}"));

            var template = owner.GetComponentInChildren<WaterfallEffectGenerator>(true);
            var definition = template == null ? null : Get<PooledObjectDefinition>(template, "effect");
            var chunk = LocationChunkHelper.GetBestContaining(foot.Center, null);
            if (definition == null || chunk == null) return;

            // Reuse ATT's waterfall splash and let the stock chunk lifecycle control it.
            var top = new RiverNode(0, null, new Vector2(source.x, source.z), source.y, 1);
            var bottom = new RiverNode(1, null, new Vector2(foot.Center.x, foot.Center.z), foot.Center.y, 1);
            Set(bottom, "width", foot.HalfWidth);
            var waterfall = new Waterfall();
            Set(waterfall, "<Top>k__BackingField", top);
            waterfall.SetBottom(bottom);

            PooledObject splash = null;
            void Unload(Chunk _)
            {
                if (splash == null) return;
                splash.Release();
                splash = null;
            }
            void Load(Chunk _)
            {
                if (splash != null) return;
                try
                {
                    splash = WaterfallEffect.AttachTo(definition, waterfall);
                    if (splash != null) MelonLogger.Msg("BASE_RIVER_WATERFALL_SPLASH_READY");
                }
                catch (Exception error)
                {
                    MelonLogger.Warning("BASE_RIVER_WATERFALL_SPLASH_SKIPPED: " + error.GetBaseException().Message);
                }
            }

            chunk.FullyLoaded += Load;
            chunk.FullyUnloaded += Unload;
            For(owner).ReleaseRiverJoins += () =>
            {
                chunk.FullyLoaded -= Load;
                chunk.FullyUnloaded -= Unload;
                Unload(chunk);
            };
            if (chunk.IsFullyLoaded) Load(chunk);
        }
    }
}
#endif
