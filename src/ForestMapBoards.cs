using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Alta;
using Alta.Chunks;
using Alta.Forests;
using Alta.Map;
using Alta.Networking;
using ATT.Saving;
using HarmonyLib;
using MelonLoader;
using UnityEngine;
using ForestMap = Alta.Map.Map;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        const uint ForestMapHash = 64172;
        const int MapBoardResolution = 2048;
        static readonly Vector2 ForestMapMin = new Vector2(-460,-980);
        static readonly Vector2 ForestMapMax = new Vector2(1950,1950);
        static ForestMap discoveryMap;
#if FOREST_CLIENT
        static Texture2D forestMapArt;
#endif

        sealed class ForestMapBoardSite
        {
            public string Name;
            public int Piece;
            public Vector3 Position;
            public Quaternion Rotation;
        }

        // Player map files store every registered map and the game cannot read an unknown map ID back.
        // Register the discovery map before anything else, even when the mod is disabled or its setup
        // fails, so files written by an earlier session always load. Never change ForestMapPieceCount:
        // the stored piece flags have no length prefix.
        const int ForestMapPieceCount = 5;
        static void RegisterForestDiscoveryMap()
        {
            if (discoveryMap != null) return;
            HashedGeneralValue<ForestMap>.CheckItems();
            var catalog = (Dictionary<uint,ForestMap>)Field(typeof(HashedGeneralValue<ForestMap>),"items").GetValue(null);
            if (catalog.TryGetValue(ForestMapHash, out var existing))
            {
                if (existing != null && existing.name == "Forest Rewrite Discovery Map" && existing.Pieces?.Length == ForestMapPieceCount)
                {
                    discoveryMap = existing;
                    return;
                }
                throw new InvalidOperationException("Forest discovery map ID is already in use.");
            }
            var map = ScriptableObject.CreateInstance<ForestMap>();
            map.name = "Forest Rewrite Discovery Map";
            Set(map,"hash",(int)ForestMapHash);
            Set(map,"worldPositionBottomLeft",ForestMapMin);
            Set(map,"worldPositionTopRight",ForestMapMax);
            var pieces = new MapPiece[ForestMapPieceCount];
            for (int i=0;i<pieces.Length;i++)
            {
                pieces[i]=ScriptableObject.CreateInstance<MapPiece>();
                pieces[i].name="Forest discovery section "+i;
                pieces[i].Offset=Vector2.one*(MapBoardResolution*.5f);
            }
            Set(map,"pieces",pieces);
            Set(map,"globalMapPieces",Array.Empty<MapPiece>());
            catalog.Add(ForestMapHash,map);
            discoveryMap=map;
            MelonLogger.Msg("FOREST_MAP_BOARDS_REGISTERED hash="+ForestMapHash+" pieces="+pieces.Length);
        }

        static void InstallForestMapBoards(HarmonyLib.Harmony harmony)
        {
            RegisterForestDiscoveryMap();
#if FOREST_CLIENT
            Patch(harmony,typeof(MapBoard),"SyncBoard",nameof(ForestMapBoardSyncPrefix),nameof(ForestMapBoardSyncPostfix));
#endif
        }

        static void PlanForestMapBoards(ForestGenerator owner, TrailLayout trail)
        {
            var state=For(owner);
            var named = new[]
            {
                (Name:"Forest Entrance", Points:trail.Tracks[0], TowardEnd:true),
                (Name:"Tiny Town", Points:trail.Tracks[1], TowardEnd:false),
                (Name:"Forest Pond", Points:trail.PondTrail?.Trace.Points, TowardEnd:false),
                (Name:"Redwoods Fork", Points:trail.RedwoodsTrail?.Trace.Points, TowardEnd:true),
                (Name:"Mountain Summit", Points:trail.Mountain?.Trace.Points, TowardEnd:false)
            };
            for (int index=0;index<named.Length;index++)
            {
                var site=named[index];
                if (site.Points==null || site.Points.Length<2) continue;
                float best=float.PositiveInfinity;
                ForestMapBoardSite selected=null;
                var end=site.TowardEnd ? site.Points[0] : site.Points[site.Points.Length-1];
                foreach (var onTrail in site.TowardEnd ? site.Points : site.Points.Reverse())
                {
                    float along=DistanceXZ(end,onTrail);
                    if (along>37f) break;
                    for(int direction=0;direction<16;direction++)
                    for(int distance=5;distance<=12;distance+=2)
                    {
                        float angle=direction*Mathf.PI/8;
                        var position=onTrail+new Vector3(Mathf.Cos(angle)*distance,0,Mathf.Sin(angle)*distance);
                        if(!state.Mask.Allows(position.x,position.z,2f) || TrailBlocks(owner,position,2.15f) ||
                            TownBlocks(owner,position,2.6f) || LakeBlocks(owner,position,4f))continue;
                        var terrain=state.Terrain;
                        position.y=terrain.GetHeightAndNormalAtPosition(position.x,position.z,out var normal);
                        float flat=0, approach=0, previous=terrain.GetHeightAtPosition(onTrail.x,onTrail.z);
                        for(int step=1;step<=8;step++)
                        {
                            var p=Vector3.Lerp(onTrail,position,step/8f);
                            float y=terrain.GetHeightAtPosition(p.x,p.z);
                            approach=Mathf.Max(approach,Mathf.Abs(y-previous));
                            previous=y;
                        }
                        for(int corner=0;corner<8;corner++)
                        {
                            float arc=corner*Mathf.PI/4;
                            flat=Mathf.Max(flat,Mathf.Abs(terrain.GetHeightAtPosition(position.x+Mathf.Cos(arc)*1.8f,
                                position.z+Mathf.Sin(arc)*1.8f)-position.y));
                        }
                        if(normal.y<.89f || flat>.55f || approach>.72f)continue;
                        float score=along*.45f+distance+flat*4+approach*2;
                        if(score>=best)continue;
                        best=score;
                        var intoBoard=position-onTrail;
                        intoBoard.y=0;
                        selected=new ForestMapBoardSite {Name=site.Name,Piece=index,Position=position-Vector3.up*.10f,
                            Rotation=Quaternion.LookRotation(intoBoard)};
                    }
                }
                if(selected==null) MelonLogger.Warning("FOREST_MAP_BOARD_SITE_SKIPPED "+site.Name);
                else
                {
                    trail.MapBoards.Add(selected);
                    MelonLogger.Msg(FormattableString.Invariant($"FOREST_MAP_BOARD_SITE {site.Name} at=({selected.Position.x:F1},{selected.Position.y:F1},{selected.Position.z:F1})"));
                }
            }
            state.StaticKey=CacheHash(state.StaticKey+"|map-board-sites-v1");
        }

        static bool ForestMapBoardBlocks(TrailLayout trail, Vector3 point,float padding) =>
            trail?.MapBoards.Any(site=>DistanceXZ(site.Position,point)<3.4f+Mathf.Clamp(padding,0,10))==true;

#if !FOREST_CLIENT
        static void SpawnForestMapBoards(OverworldChunk chunk)
        {
            if(discoveryMap==null || chunk.Entities==null)return;
            foreach(var site in states.Values.SelectMany(state=>state.Trail?.MapBoards ?? Enumerable.Empty<ForestMapBoardSite>())
                .Concat(watchtowers.Select(tower=>tower.Board)))
            {
                if(site.Position.x<chunk.Bounds.min.x || site.Position.x>=chunk.Bounds.max.x ||
                    site.Position.z<chunk.Bounds.min.z || site.Position.z>=chunk.Bounds.max.z)continue;
                if(chunk.Entities.Entities.Any(entity=>entity!=null && !entity.IsBeingDestroyed &&
                    entity.GetComponent<MapBoard>()?.Map==discoveryMap && DistanceXZ(entity.transform.position,site.Position)<.5f))continue;
                try
                {
                    var prefab=Resources.Load<GameObject>("network prefabs/map/Map Board")?.GetComponent<NetworkPrefab>();
                    if(prefab==null)throw new InvalidOperationException("Stock map board is unavailable.");
                    var entity=SpawnHelper.Spawn(prefab,SpawnData.Default,chunk,site.Position,site.Rotation,created=>
                    {
                        created.Prefab.SaveMode=SaveMode.Ignore;
                        var board=created.GetComponent<MapBoard>();
                        Set(board,"map",discoveryMap);
                        Set(board,"unlockPieceIndex",site.Piece);
                        Set(board,"positionOffset",Vector2.zero);
                        Set(board,"zoom",1f);
                    });
                    if(entity?.GetComponent<MapBoard>()?.Map!=discoveryMap)
                        throw new InvalidOperationException("Forest map was not bound.");
                    MelonLogger.Msg($"FOREST_MAP_BOARD_SPAWNED site={site.Name} piece={site.Piece} chunk={chunk.ChunkIdentifier}");
                }
                catch(Exception error) { MelonLogger.Warning($"FOREST_MAP_BOARD_SPAWN_FAILED site={site.Name} {error}"); }
            }
        }
#else
        static Texture2D LoadForestBoardArt(string name)
        {
            using(var input=typeof(ForestRewriteMod).Assembly.GetManifestResourceStream("ForestRewrite.Defaults."+name+".png"))
            using(var bytes=new MemoryStream())
            {
                if(input==null)throw new InvalidDataException("Missing forest board art "+name);
                input.CopyTo(bytes);
                var texture=new Texture2D(2,2,TextureFormat.RGBA32,false) {name=name,wrapMode=TextureWrapMode.Clamp};
                if(!ImageConversion.LoadImage(texture,bytes.ToArray(),true))
                    throw new InvalidDataException("Invalid forest board art "+name);
                return texture;
            }
        }

        static void ForestMapBoardSyncPrefix(MapBoard __instance, out ForestMap __state) => __state=__instance.Map;

        static void ForestMapBoardSyncPostfix(MapBoard __instance, Alta.Serialization.Stream stream, ForestMap __state)
        {
            if(stream.IsReading && __instance.Map==discoveryMap && !ApplicationManager.IsHeadless)
                ConfigureForestMapBoardVisual(__instance,__state);
        }

        static void ConfigureForestMapBoardVisual(MapBoard board, ForestMap originalMap)
        {
            var renderer=board.GetComponentInChildren<MapBoardDirectRenderer>(true);
            if(!renderer) return;
            if(!forestMapArt)
            {
                forestMapArt=LoadForestBoardArt("forest-board-atlas");
                for(int i=0;i<discoveryMap.Pieces.Length;i++)
                {
                    var texture=LoadForestBoardArt("forest-board-mask-"+i);
                    var sprite=Sprite.Create(texture,new Rect(0,0,texture.width,texture.height),Vector2.one*.5f);
                    Set(discoveryMap.Pieces[i],"sprite",sprite);
                }
            }
            Set(renderer,"map",forestMapArt);
            var update=(Action<int,MapPiece>)Delegate.CreateDelegate(typeof(Action<int,MapPiece>),renderer,
                Method(typeof(MapBoardDirectRenderer),"CheckRenderDiscover"));
            if(originalMap!=null)originalMap.PieceDiscovered-=update;
            discoveryMap.PieceDiscovered-=update;
            discoveryMap.PieceDiscovered+=update;
            Call(renderer,"RenderMap");
        }
#endif
    }
}
