using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Alta.Forests;
using MelonLoader;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ForestRewrite
{
    public sealed partial class ForestRewriteMod
    {
        static readonly Vector3 HollowJunction = new Vector3(1420,55.1086f,1369.24f);
        sealed class HollowSite
        {
            internal GameObject Root;
            internal Mesh Cover;
            internal MeshCollider SurfaceCollider;
            internal delegate bool SampleSurface(float worldX,float worldZ,out float height,out Vector3 normal);
            internal SampleSurface TrySurface;
            internal BaseRiverRoute.Grade Earth;
            internal TownBuilding[] Buildings;
            internal Vector3[] Route;
            internal Transform Pond;
            internal Transform[] ResourceSites;
            // The Depths lift shaft through the far east end of the floor (only while the Depths are on).
            internal bool HasShaft;
            internal Rect ShaftArea;
            internal GameObject ShaftGroup;
            internal Mesh ShaftFloor;
            internal readonly List<Mesh> ShaftMeshes=new List<Mesh>();
            internal readonly List<Material> ShaftMaterials=new List<Material>();
            internal bool[,] ShaftHoles;
            internal RectInt ShaftCells;
#if FOREST_CLIENT
            internal Material HillsideMaterial;
            internal MountainTrailLayout ApproachPaint;
            internal Func<Vector3,float> CoverHeight;

            internal float LightingDepth(Vector3 world)
            {
                if(InDepthsShaft(this,world))return 1;
                var p=Root.transform.InverseTransformPoint(world);
                if(p.x<=12 || p.x>=263 || Mathf.Abs(p.z)>=65)return 0;
                float edge=Clearance(p.x,p.z,out float tread);
                float lateral=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(-.5f,1.5f,edge));
                float below=Mathf.SmoothStep(0,1,Mathf.InverseLerp(tread-10,tread-8,p.y));
                float ceiling=tread+(p.x<105?5.8f:17f);
                if(p.x>=25 && CoverHeight!=null)ceiling=Mathf.Min(ceiling,CoverHeight(p));
                float overhead=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(ceiling-1.5f,ceiling-.2f,p.y));
                return Mathf.SmoothStep(0,1,Mathf.InverseLerp(12,83,p.x))*lateral*below*overhead;
            }
#endif
            internal float Ground(float x,float z,float tread)
            {
                var p=Pond.localPosition;
                float dx=(x-p.x)/14f,dz=(z-p.z)/9f;
                // Leave clearance below the sloped mesh, including near the shore.
                float r=Mathf.Sqrt(dx*dx+dz*dz);
                return tread-8.1f*Mathf.Clamp01((1.98f-r)/1.58f);
            }
            // Signed horizontal clearance from the gallery or the cut around the chamber.
            internal float Clearance(float x,float z,out float tread)
            {
                float ax=Mathf.Abs(x-180),az=Mathf.Abs(z);
                // Match the chamber wall profile so we preserve the original hillside at its corners.
                float best=(Mathf.Pow(Mathf.Pow(ax/79,3.125f)+Mathf.Pow(az/62,3.125f),.32f)-1)*62;
                tread=-20;
                for(int i=1;i<Route.Length;i++)
                {
                    var a=Route[i-1];var b=Route[i];float dx=b.x-a.x,dz=b.z-a.z;
                    float t=Mathf.Clamp01(((x-a.x)*dx+(z-a.z)*dz)/(dx*dx+dz*dz));
                    float rx=x-a.x-t*dx,rz=z-a.z-t*dz;
                    float edge=Mathf.Sqrt(rx*rx+rz*rz)-4.5f;
                    if(edge<best){best=edge;tread=Mathf.Lerp(a.y,b.y,t);}
                }
                return best;
            }
            internal bool Near(Vector3 world,float padding)
            {
                float x=world.x-HollowJunction.x,z=world.z-HollowJunction.z;
                if(x < -6-padding || x > 267+padding || Mathf.Abs(z)>69+padding)return false;
                return Clearance(x,z,out _)<=padding+3;
            }
        }
        static float ForestSurfaceGround(State state,float x,float z,out Vector3 normal)
        {
            if(state.Hollow!=null && state.Hollow.TrySurface(x,z,out var surface,out normal))return surface;
            return state.Terrain.GetHeightAndNormalAtPosition(x,z,out normal);
        }

        static float ForestSurfaceHeight(State state,float x,float z)
        {
            if(state.Hollow!=null && state.Hollow.TrySurface(x,z,out var surface,out _))return surface;
            return state.Terrain.GetHeightAtPosition(x,z);
        }

        static IEnumerable<TownBuilding> ActiveTownBuildings(State state) =>
            state.Hollow==null ? state.Town.Buildings : state.Town.Buildings.Concat(state.Hollow.Buildings);

        static GameObject hollowPrefab;
#if FOREST_CLIENT
        static GameObject hollowLanternFire;
        static Shader hollowHillsideShader;
#endif
        static GameObject HollowPrefab()
        {
            if(hollowPrefab)return hollowPrefab;
            using(var stream=typeof(ForestRewriteMod).Assembly.GetManifestResourceStream("ForestRewrite.RedwoodsHollow"))
            {
                if(stream==null)throw new FileNotFoundException("Redwoods Hollow bundle");
                var bundle=AssetBundle.LoadFromStream(stream);
                if(!bundle)throw new InvalidDataException("Redwoods Hollow bundle did not open.");
                try{
#if FOREST_CLIENT
                    hollowLanternFire=bundle.LoadAsset<GameObject>("Lantern fire");
                    hollowHillsideShader=bundle.LoadAsset<Shader>("assets/redwoodshollow/hollow hillside.shader");
                    depthsShaftPrime=bundle.LoadAsset<Shader>("assets/redwoodshollow/depths shaft prime.shader");
                    depthsShaftOpen=bundle.LoadAsset<Shader>("assets/redwoodshollow/depths shaft open.shader");
                    if(!hollowLanternFire)throw new InvalidDataException("Missing stock lantern fire.");
#endif
                    hollowPrefab=bundle.LoadAsset<GameObject>("Redwoods Hollow");
                }
                finally{bundle.Unload(false);}
                if(!hollowPrefab)throw new InvalidDataException("Cavern prefab unavailable.");
                return hollowPrefab;
            }
        }

        static void PrepareRedwoodsHollow(ForestGenerator owner,int seed)
        {
            var state=For(owner);
            if(seed!=355373694 || state.Town==null || state.Trail?.RedwoodsTrail==null || state.Hollow!=null)return;
            var terrain=state.Terrain;
            float entryHeight=terrain.GetHeightAtPosition(HollowJunction.x,HollowJunction.z);
            if(Mathf.Abs(entryHeight-HollowJunction.y)>1 || !state.Trail.RedwoodsTrail.Trace.Contains(HollowJunction,1f))
            {
                MelonLogger.Warning("REDWOODS_HOLLOW_SKIPPED: original Redwoods trail junction unavailable.");return;
            }
            var origin=new Vector3(HollowJunction.x,entryHeight,HollowJunction.z);
            var site=new HollowSite();
            try
            {
                site.Root=Object.Instantiate(HollowPrefab(),origin,Quaternion.identity,owner.transform);
                site.Root.name="Redwoods Hollow";
                var root=site.Root.transform;
                site.Route=root.Find("Route anchors").Cast<Transform>().Select(t=>t.localPosition).ToArray();
                site.Buildings=root.Find("Building pads").Cast<Transform>().Select(t=>{
                    var original=state.Town.Buildings.Single(b=>b.Prefab==t.name);
                    return new TownBuilding{Prefab=original.Prefab,X=t.position.x,Z=t.position.z,PadY=t.position.y,
                        GroundDatum=original.GroundDatum,HalfX=original.HalfX,HalfZ=original.HalfZ,Stations=original.Stations};
                }).ToArray();
                if(site.Buildings.Length!=3 || site.Route.Length<2)throw new InvalidDataException("Invalid gallery or workshop pads.");
                foreach(var b in site.Buildings)
                    if(!state.Mask.Allows(b.X,b.Z,Mathf.Max(b.HalfX,b.HalfZ)+7) || LakeBlocks(owner,b.Position,28))
                        throw new InvalidDataException("Workshop footprint leaves the forest or intersects the lake.");
                foreach(var collider in root.GetComponentsInChildren<Collider>(true))collider.gameObject.layer=terrain.gameObject.layer;
                site.Pond=root.Find("Fishing pond");
                site.ResourceSites=root.Find("Resource sites").Cast<Transform>().ToArray();
                var river=owner.GetComponentInChildren<RiverCollision>(true);
                if(!site.Pond || !river)throw new InvalidDataException("Missing Hollow pond or native river volume.");
                site.Pond.gameObject.layer=river.gameObject.layer;
                BindNativeRiverVolume(site.Pond.gameObject,river);
#if FOREST_CLIENT
                var atmosphere=site.Root.AddComponent<HollowAtmosphere>();
                atmosphere.Depth=site.LightingDepth;
                atmosphere.TerrainLayer=terrain.gameObject.layer;
                var rockShell=root.Find("Market cavern/Connected cave shell").GetComponent<MeshRenderer>();
                rockShell.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.TwoSided;
                rockShell.receiveShadows=true;
                var material=NativeForestWaterMaterial(owner);
                if(!material)throw new InvalidDataException("Missing native forest water material.");
                void DrawWater(Transform surface,Material waterMaterial)
                {
                    var renderer=surface.gameObject.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial=waterMaterial;
                    renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                    renderer.receiveShadows=false;
                }
                DrawWater(site.Pond,HollowCrystalLighting.Pond(material));
                DrawWater(root.Find("Market cavern/Pond spring/Spring water"),FlowingRiverMaterial(owner) ?? material);
#endif
                BuildHollowGround(site,state,origin);
                try{BuildDepthsShaft(state,site);}
                catch(Exception shaftError){ReleaseDepthsShaft(state,site);if(site.ShaftGroup)Object.Destroy(site.ShaftGroup);MelonLogger.Warning("FOREST_DEPTHS_SHAFT_SKIPPED: "+shaftError);}
                var gallery=root.Find("Walk-in gallery");
                foreach(Transform prop in gallery)
                {
                    if(prop.name!="Hollow entrance sign")continue;
                    var pos=prop.position;
                    if(pos.x>origin.x+20)continue;
                    pos.y=terrain.GetHeightAtPosition(pos.x,pos.z)-.04f;
                    prop.position=pos;
                }
                // Walkable additions share the same transforms and physics layer on both peers.
                BuildHollowFalls(site,terrain.gameObject.layer);
                BuildHollowCliffHomes(site,terrain.gameObject.layer);
#if FOREST_CLIENT
                LightHollowLanterns(root);
                try { BlendHollowRock(root); }
                catch(Exception e) { MelonLogger.Warning("REDWOODS_ROCK_BLEND_SKIPPED "+e); }
                HollowSurfaces.Water(site.Pond.GetComponent<MeshRenderer>().sharedMaterial);
                try { if (DepthsExtras) BuildHollowGrotto(site); }
                catch(Exception e) { MelonLogger.Warning("REDWOODS_GROTTO_SKIPPED "+e); }
                try { atmosphere.Crystals.Build(root); }
                catch(Exception e) { MelonLogger.Warning("REDWOODS_CRYSTALS_SKIPPED "+e); }
                HangHollowRoots(root);
                site.ApproachPaint=new MountainTrailLayout{HalfWidth=2.35f,
                    Trace=new MountainTrailTrace(site.Route.TakeWhile(v=>v.x<=22.01f).Select(v=>origin+v).ToArray())};
                PaintMountainTrail(owner,state,site.ApproachPaint,null,false);
#endif
#if !FOREST_CLIENT
                // The navigation cut only affects AI. A player can always walk through the entrance.
                var gate=new GameObject("Wildlife exclusion");gate.SetActive(false);gate.transform.SetParent(root,false);
                gate.transform.localPosition=new Vector3(16,.8f,.2f);
                var cut=gate.AddComponent<Pathfinding.NavmeshCut>();cut.type=Pathfinding.NavmeshCut.MeshType.Rectangle;
                cut.rectangleSize=new Vector2(6,15);cut.height=9;gate.SetActive(true);cut.ForceUpdate();
                foreach(var lamp in root.GetComponentsInChildren<Light>())lamp.enabled=false;
                foreach(var renderer in root.GetComponentsInChildren<Renderer>())renderer.enabled=false;
#endif
                state.Hollow=site;
#if !FOREST_CLIENT
                if(!sceneryWorkerMode && NetworkSceneManager.IsServer)
                    foreach(var chunk in Alta.Chunks.LocationChunk.AllLocationChunks.OfType<Alta.Chunks.OverworldChunk>())
                        if(chunk.IsFullyLoaded && (site.Buildings.Any(b=>chunk.Bounds.Contains(b.Position)) || site.ResourceSites.Any(m=>chunk.Bounds.Contains(m.position))))ForestTownContentLoaded(chunk);
#endif
                state.StaticKey=CacheHash(state.StaticKey+"|redwoods-hollow-surface-7");
                Physics.SyncTransforms();
                MelonLogger.Msg("REDWOODS_HOLLOW_READY buildings=3 entrance="+origin+" floor="+(entryHeight-20));
            }
            catch(Exception e){ReleaseHollow(state,site);MelonLogger.Warning("REDWOODS_HOLLOW_SKIPPED: "+e);}
        }
#if FOREST_CLIENT
        // Hang the game's own cave root models on the marks the Hollow carries. Each model is
        // turned so its long axis runs down the mark, with its thicker end set in the rock.
        static void HangHollowRoots(Transform root)
        {
            var marks=root.Find("Hanging roots");
            if(!marks)return;
            int placed=0,missing=0;
            foreach(Transform mark in marks)
            {
                try
                {
                    var piece=Alta.Static.StaticEnvironmentPiece.Load(159u+(uint)(mark.GetSiblingIndex()%6));
                    var prefab=piece?.Prefab;
                    if(prefab==null){missing++;continue;}
                    var lod=prefab.GetComponentInChildren<LODGroup>(true);
                    var renderers=(lod!=null && lod.GetLODs().Length>0?lod.GetLODs()[0].renderers.OfType<MeshRenderer>():
                        prefab.GetComponentsInChildren<MeshRenderer>(true)).Where(r=>r!=null && r.GetComponent<MeshFilter>()?.sharedMesh!=null).ToArray();
                    if(renderers.Length==0){missing++;continue;}
                    var model=new GameObject("Stock cave root");
                    model.transform.SetParent(mark,false);
                    var toPrefab=prefab.transform.worldToLocalMatrix;
                    var bounds=new Bounds();bool first=true;
                    foreach(var source in renderers)
                    {
                        var part=new GameObject(source.name);
                        part.transform.SetParent(model.transform,false);
                        var local=toPrefab*source.transform.localToWorldMatrix;
                        part.transform.localPosition=local.GetColumn(3);
                        part.transform.localRotation=Quaternion.LookRotation(local.GetColumn(2),local.GetColumn(1));
                        part.transform.localScale=new Vector3(local.GetColumn(0).magnitude,local.GetColumn(1).magnitude,local.GetColumn(2).magnitude);
                        var mesh=source.GetComponent<MeshFilter>().sharedMesh;
                        part.AddComponent<MeshFilter>().sharedMesh=mesh;
                        var renderer=part.AddComponent<MeshRenderer>();
                        renderer.sharedMaterials=source.sharedMaterials;
                        renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
                        var mb=mesh.bounds;
                        for(int i=0;i<8;i++)
                        {
                            var corner=local.MultiplyPoint3x4(mb.center+Vector3.Scale(mb.extents,new Vector3((i&1)*2-1,(i>>1&1)*2-1,(i>>2&1)*2-1)));
                            if(first){bounds=new Bounds(corner,Vector3.zero);first=false;}else bounds.Encapsulate(corner);
                        }
                    }
                    // Long axis of the model, and which end is thicker (the end that grows out of the rock).
                    int axis=bounds.size.x>=bounds.size.y && bounds.size.x>=bounds.size.z?0:bounds.size.y>=bounds.size.z?1:2;
                    var along=Vector3.zero;along[axis]=1;
                    float nearEnd=bounds.min[axis],farEnd=bounds.max[axis];
                    bool flip=false;
                    var readable=renderers[0].GetComponent<MeshFilter>().sharedMesh;
                    if(readable.isReadable && renderers.Length==1)
                    {
                        var local=toPrefab*renderers[0].transform.localToWorldMatrix;
                        float nearSpread=0,farSpread=0;int nearCount=0,farCount=0;
                        float quarter=bounds.size[axis]*.25f;
                        var centre=bounds.center;
                        foreach(var vertex in readable.vertices)
                        {
                            var p=local.MultiplyPoint3x4(vertex);
                            var radial=p-centre;radial[axis]=0;
                            if(p[axis]<nearEnd+quarter){nearSpread+=radial.magnitude;nearCount++;}
                            else if(p[axis]>farEnd-quarter){farSpread+=radial.magnitude;farCount++;}
                        }
                        flip=nearCount>0 && farCount>0 && farSpread/farCount>nearSpread/nearCount;
                    }
                    var down=flip?-along:along;
                    var anchor=bounds.center;anchor[axis]=flip?farEnd:nearEnd;
                    var up=axis==1?Vector3.forward:Vector3.up;
                    model.transform.localRotation=Quaternion.Inverse(Quaternion.LookRotation(down,up));
                    model.transform.localPosition=-(model.transform.localRotation*anchor);
                    placed++;
                }
                catch(Exception error){missing++;MelonLogger.Warning("REDWOODS_HOLLOW_ROOT_FAILED "+mark.name+": "+error.Message);}
            }
            MelonLogger.Msg("REDWOODS_HOLLOW_ROOTS placed="+placed+" missing="+missing);
        }
        // The Hollow's rock was authored with one flat mix of the four cave textures, which reads as
        // a blur. Give ground that faces up the cave floor dirt and leave crag on walls and ceilings.
        static void BlendHollowRock(Transform root)
        {
            int done=0,locked=0;
            var seen=new HashSet<Mesh>();
            foreach(var filter in root.GetComponentsInChildren<MeshFilter>(true))
            {
                var mesh=filter.sharedMesh;
                var renderer=filter.GetComponent<MeshRenderer>();
                if(!mesh || !renderer || !renderer.sharedMaterial || !renderer.sharedMaterial.HasProperty("_RockA") || !seen.Add(mesh))continue;
                if(!mesh.isReadable){locked++;continue;}
                var normals=mesh.normals;
                if(normals.Length!=mesh.vertexCount)continue;
                var colors=new Color[normals.Length];
                for(int i=0;i<normals.Length;i++)
                    colors[i]=Color.Lerp(DepthsRockWall,DepthsRockFloor,Mathf.InverseLerp(.45f,.8f,filter.transform.TransformDirection(normals[i]).normalized.y));
                mesh.colors=colors;
                done++;
            }
            MelonLogger.Msg($"REDWOODS_ROCK_BLEND meshes={done} locked={locked}");
        }

        static void LightHollowLanterns(Transform root)
        {
            int posts=0;
            foreach(var fixture in root.GetComponentsInChildren<Light>(true))
            {
                if(fixture.transform.parent?.name!="Fire")continue;
                fixture.shadows=LightShadows.Hard;
                fixture.shadowCustomResolution=256;
                var effect=Object.Instantiate(hollowLanternFire,fixture.transform.parent,false);
                effect.GetComponent<ParticleSystem>().Play(true);
                posts++;
            }
            MelonLogger.Msg("REDWOODS_HOLLOW_LAMPS posts="+posts);
        }
#endif
        static void BuildHollowGround(HollowSite site,State state,Vector3 origin)
        {
            var terrain=state.Terrain;var data=terrain.TerrainData;var offset=terrain.Offset;var unit=terrain.Unit;
            int x0=Mathf.FloorToInt((origin.x-16-offset.x)/unit.x),z0=Mathf.FloorToInt((origin.z-86-offset.z)/unit.z);
            int cols=Mathf.CeilToInt((origin.x+283-offset.x)/unit.x)-x0+1,rows=Mathf.CeilToInt((origin.z+86-offset.z)/unit.z)-z0+1;
            var before=data.GetHeights(x0,z0,cols,rows);var after=(float[,])before.Clone();
            var vertices=new Vector3[cols*rows];var uv=new Vector2[vertices.Length];var edited=new bool[vertices.Length];

            var indices=new List<int>();
            var roofHeight=new float[rows,cols];
            var shell=site.Root.transform.Find("Market cavern/Connected cave shell").GetComponent<MeshCollider>();
            Physics.SyncTransforms();
            // Survey the actual vault from below instead of assuming a flat roof height.
            for(int z=0;z<rows;z++)for(int x=0;x<cols;x++)
            {
                float wx=offset.x+(x+x0)*unit.x,wz=offset.z+(z+z0)*unit.z;
                roofHeight[z,x]=float.NegativeInfinity;
                if(wx<origin.x+23)continue;
                var ray=new Ray(new Vector3(wx,origin.y-33,wz),Vector3.up);
                if(shell.Raycast(ray,out var hit,58))roofHeight[z,x]=hit.point.y+1.65f;
            }
            int marginX=Mathf.CeilToInt(8/unit.x),marginZ=Mathf.CeilToInt(8/unit.z);
            // Preserve the overlying hillside as a walkable upper surface. The heightfield beneath
            // players stays below the path, including for the game's native below-terrain checks.
            for(int z=0;z<rows;z++)for(int x=0;x<cols;x++)
            {
                float wx=offset.x+(x+x0)*unit.x,wz=offset.z+(z+z0)*unit.z;
                float lx=wx-origin.x,lz=wz-origin.z,h=offset.y+before[z,x]*unit.y;
                float edge=site.Clearance(lx,lz,out float tread);

                int k=z*cols+x;
                uv[k]=new Vector2((wx-offset.x)/terrain.Size.x,(wz-offset.z)/terrain.Size.z);
                float cover=h;
                if(lx>=23 && edge<10){
                    for(int zz=Math.Max(0,z-marginZ);zz<=Math.Min(rows-1,z+marginZ);zz++)
                        for(int xx=Math.Max(0,x-marginX);xx<=Math.Min(cols-1,x+marginX);xx++)
                        {
                            float dx=(xx-x)*unit.x,dz=(zz-z)*unit.z;
                            float distance=Mathf.Sqrt(dx*dx+dz*dz);
                            if(distance<=8)cover=Mathf.Max(cover,roofHeight[zz,xx]-distance*.56f);
                        }
                    float feather=Mathf.SmoothStep(0,1,Mathf.InverseLerp(5,10,edge));
                    cover=Mathf.Lerp(cover,h,feather);
                    cover=Mathf.Lerp(h,cover,Mathf.SmoothStep(0,1,Mathf.InverseLerp(23,24.5f,lx)));
                }
                vertices[k]=new Vector3(lx,cover-origin.y,lz);
                bool entrance=lx<36;
                if(edge>=(entrance?10:4)){
                    after[z,x]=(cover-offset.y)/unit.y;
                    continue;
                }
                if(!state.Mask.Contains(wx,wz))throw new InvalidDataException("Excavation crosses the forest outline.");
                float blend=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(lx<104?.75f:0,4,edge));
                if(lx<0)blend*=Mathf.Clamp01((lx+4)/4);
                float target=origin.y+site.Ground(lx,lz,tread)-.13f;
                float newHeight=Mathf.Lerp(cover,Mathf.Min(cover,target),blend);
                if(entrance){
                    float distance=edge+4.5f;
                    float dirt=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(2.45f,8f,distance));
                    float intoTurn=Mathf.SmoothStep(0,1,Mathf.InverseLerp(-1,4,lx));
                    float underCover=Mathf.SmoothStep(0,1,Mathf.InverseLerp(25,34,lx));
                    float bed=origin.y+tread+Mathf.Lerp(.025f,-.13f,underCover);
                    // Fill low spots as well as cutting high spots so the natural ground is the walking surface.
                    float approach=Mathf.Lerp(h,bed,dirt*intoTurn);
                    // Backfill the portal cheeks, feathering out into the undisturbed hillside.
                    float bank=Mathf.SmoothStep(0,1,Mathf.InverseLerp(3.4f,6.4f,distance))
                            *(1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(6.4f,14.5f,distance)))
                            *Mathf.SmoothStep(0,1,Mathf.InverseLerp(8,18,lx));
                    approach=Mathf.Lerp(approach,Mathf.Max(approach,origin.y+tread+3.15f),bank);
                    newHeight=Mathf.Lerp(approach,newHeight,Mathf.SmoothStep(0,1,Mathf.InverseLerp(28,36,lx)));
                }
                // From the stone threshold onward, tuck the native ground below the
                // footpath and the bottom of the arch so grass cannot poke through.
                if(lx>=20 && lx<38)
                {
                    float stoneEntry=Mathf.SmoothStep(0,1,Mathf.InverseLerp(20,23,lx));
                    float galleryWidth=1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(.8f,3.5f,edge));
                    newHeight=Mathf.Lerp(newHeight,Mathf.Min(newHeight,origin.y+tread-.34f),stoneEntry*galleryWidth);
                }
                if(lx>=24 && lx<35 && edge>.75f)
                {
                    float shoulder=Mathf.SmoothStep(0,1,Mathf.InverseLerp(.75f,3.1f,edge))*
                        (1-Mathf.SmoothStep(0,1,Mathf.InverseLerp(27,35,lx)));
                    newHeight=Mathf.Lerp(newHeight,cover,shoulder);
                }
                edited[k]=cover-newHeight>.001f;
                after[z,x]=(newHeight-offset.y)/unit.y;
            }
            for(int z=0;z<rows-1;z++)for(int x=0;x<cols-1;x++)
            {
                int a=z*cols+x,b=a+cols;
                if(vertices[a].x<24)continue;
                Add(a,b,a+1);Add(a+1,b,b+1);
            }
            void Add(int a,int b,int c){if(edited[a]||edited[b]||edited[c]){indices.Add(a);indices.Add(b);indices.Add(c);}}
            site.Cover=new Mesh{name="Redwoods hillside surface",indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};
            site.Cover.vertices=vertices;site.Cover.uv=uv;site.Cover.SetTriangles(indices,0);site.Cover.RecalculateNormals();site.Cover.RecalculateBounds();
            var roof=new GameObject("Original hillside over hollow"){layer=terrain.gameObject.layer};roof.transform.SetParent(site.Root.transform,false);
            site.SurfaceCollider=roof.AddComponent<MeshCollider>();
            site.SurfaceCollider.sharedMesh=site.Cover;
            // Use the same triangles as the walkable hillside, including its partially cut edges.
            site.TrySurface=(float wx,float wz,out float height,out Vector3 normal)=>{
                height=0;normal=Vector3.up;
                float gx=(wx-offset.x)/unit.x-x0,gz=(wz-offset.z)/unit.z-z0;
                if(gx<0 || gz<0 || gx>=cols-1 || gz>=rows-1)return false;
                int x=(int)gx,z=(int)gz,a=z*cols+x,b=a+cols;
                if(vertices[a].x<24)return false;
                float tx=gx-x,tz=gz-z,dx,dz,localY;
                if(tx+tz<=1){
                    if(!(edited[a]||edited[b]||edited[a+1]))return false;
                    dx=vertices[a+1].y-vertices[a].y;dz=vertices[b].y-vertices[a].y;
                    localY=vertices[a].y+tx*dx+tz*dz;
                }else{
                    if(!(edited[a+1]||edited[b]||edited[b+1]))return false;
                    dx=vertices[b+1].y-vertices[b].y;dz=vertices[b+1].y-vertices[a+1].y;
                    localY=vertices[b+1].y-(1-tx)*dx-(1-tz)*dz;
                }
                height=origin.y+localY;normal=new Vector3(-dx/unit.x,1,-dz/unit.z).normalized;return true;
            };
#if FOREST_CLIENT
            var surfaceMesh=roof.AddComponent<MeshFilter>();
            surfaceMesh.sharedMesh=site.Cover;

            var manager=terrain.GetComponent<MegaSplatTerrainManager>();
            bool HasForestShader(Material m) => m && m.HasProperty("_SplatControl") && m.HasProperty("_Diffuse") &&
                m.GetTexture("_Diffuse") is Texture2DArray;
            var native=new[]{manager?.matInstance,terrain.GetComponent<Terrain>().materialTemplate,manager?.templateMaterial}
                .FirstOrDefault(HasForestShader);
            if(!native)native=Resources.FindObjectsOfTypeAll<Material>().FirstOrDefault(m=>HasForestShader(m) &&
                m.GetTexture("_Diffuse").name=="TOW_Overworld_diff_tarray");
            var diffuse=native && native.HasProperty("_Diffuse") ? native.GetTexture("_Diffuse") as Texture2DArray : null;
            if(diffuse==null)
                diffuse=Resources.FindObjectsOfTypeAll<Texture2DArray>().FirstOrDefault(a=>a.name=="TOW_Overworld_diff_tarray");
            var surfaceRenderer=roof.AddComponent<MeshRenderer>();
            if(native && native.shader.isSupported && native.HasProperty("_SplatControl") && native.HasProperty("_Diffuse")){
                // Render the original world UVs through the live terrain shader, including
                // its macro map, normal array, distance fades and runtime splat bindings.
                site.HillsideMaterial=new Material(native){name="Redwoods forest ground",enableInstancing=false};
                site.HillsideMaterial.SetTexture("_SplatControl",terrain.Splat);
                var properties=new MaterialPropertyBlock();
                terrain.GetComponent<Terrain>().GetSplatMaterialPropertyBlock(properties);
                surfaceRenderer.sharedMaterial=site.HillsideMaterial;
                surfaceRenderer.SetPropertyBlock(properties);
            }else if(hollowHillsideShader && diffuse){
                site.HillsideMaterial=new Material(hollowHillsideShader){name="Hollow overworld ground"};
                site.HillsideMaterial.SetTexture("_SplatControl",terrain.Splat);
                site.HillsideMaterial.SetTexture("_Diffuse",diffuse);
                surfaceRenderer.sharedMaterial=site.HillsideMaterial;
                site.Cover.colors=Enumerable.Repeat(Color.white,vertices.Length).ToArray();
            }else{
                var worldUV=new Vector2[uv.Length];
                for(int k=0;k<vertices.Length;k++)worldUV[k]=new Vector2(origin.x+vertices[k].x,origin.z+vertices[k].z);
                site.Cover.uv=worldUV;
                surfaceRenderer.sharedMaterial=roof.AddComponent<GullyRockMaterial>().CreateMaterial(terrain,origin+Vector3.right*65);
            }
#endif
#if FOREST_CLIENT
            site.CoverHeight=local=>{
                float xx=(origin.x+local.x-offset.x)/unit.x-x0,zz=(origin.z+local.z-offset.z)/unit.z-z0;
                int x=Mathf.Clamp(Mathf.FloorToInt(xx),0,cols-2),z=Mathf.Clamp(Mathf.FloorToInt(zz),0,rows-2);
                int a=z*cols+x;
                return Mathf.Lerp(Mathf.Lerp(vertices[a].y,vertices[a+1].y,xx-x),
                    Mathf.Lerp(vertices[a+cols].y,vertices[a+cols+1].y,xx-x),zz-z);
            };
#endif
            site.Earth=new BaseRiverRoute.Grade(x0,z0,before,after,0,0);
            site.Earth.Apply(data);
        }
        static void ReleaseHollow(State state,HollowSite site)
        {
            if(site==null)return;
#if FOREST_CLIENT
            if(site.ApproachPaint!=null)TryRestoreMountainPaint(state,site.ApproachPaint,true);
            if(site.HillsideMaterial)Object.Destroy(site.HillsideMaterial);
#endif
            ReleaseDepthsShaft(state,site);
            foreach(var material in site.ShaftMaterials)if(material)Object.Destroy(material);
            site.ShaftMaterials.Clear();
            if(state.Terrain && state.Terrain.TerrainData)site.Earth?.Restore(state.Terrain.TerrainData);
            if(site.Root)Object.Destroy(site.Root);
            if(site.Cover)Object.Destroy(site.Cover);
            state.Hollow=null;
        }
    }
}
