#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using MelonLoader;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace ForestRewrite
{
    // Owned by a single Hollow instance. Fixed rock receives the full set of
    // crystals in one texture lookup. Only nearby gems need real-time lights
    // for players, moving props, roots and the buildings.
    internal sealed class HollowCrystalLighting
    {
        struct Source
        {
            internal Vector3 Position;
            internal Color Tint;
            internal float Radius, Power;
            internal bool Interior;
        }

        readonly List<Source> sources = new List<Source>(100);
        readonly Dictionary<Material,Material> rock = new Dictionary<Material,Material>();
        readonly Light[] pool = new Light[4];
        readonly int[] nearest = new int[5];
        readonly float[] weights = new float[5];
        static readonly int glow = Shader.PropertyToID("_Glow");
        static readonly int weight = Shader.PropertyToID("_HollowCrystalWeight");
        static Shader rockShader, detailShader, pondShader, cascadeShader;
        static Material pond;
        internal static Material Pond(Material fallback)
        {
            try
            {
                LoadShaders();
                if(pondShader && pondShader.isSupported)
                {
                    if(!pond) pond=new Material(pondShader) { name="Crystal pond" };
                    return pond;
                }
            }
            catch(Exception e) { MelonLogger.Warning("HOLLOW_POND_FALLBACK "+e.Message); }
            return fallback;
        }
        internal static Shader Cascade { get { LoadShaders(); return cascadeShader; } }
        internal static Shader Details { get { LoadShaders(); return detailShader; } }
        static void LoadShaders()
        {
            if (rockShader && detailShader && pondShader && cascadeShader) return;
            using(var stream=typeof(HollowCrystalLighting).Assembly.GetManifestResourceStream("ForestRewrite.HollowLight"))
            {
                var bundle=AssetBundle.LoadFromStream(stream);
                if (!bundle) throw new InvalidOperationException("Missing Hollow light bundle");
                try
                {
                    rockShader=bundle.LoadAsset<Shader>("Assets/HollowCrystal.shader");
                    detailShader=bundle.LoadAsset<Shader>("Assets/HollowArt.shader");
                    pondShader=bundle.LoadAsset<Shader>("Assets/HollowPond.shader");
                    cascadeShader=bundle.LoadAsset<Shader>("Assets/HollowCascade.shader");
                }
                finally { bundle.Unload(false); }
            }
        }
        readonly List<Source> fixedLight = new List<Source>();
        readonly List<(Vector3 p,Vector3 r,float strength)> contacts=new List<(Vector3,Vector3,float)>();
        internal void Shade(Vector3 world,Vector3 size,float power) => contacts.Add((world,size,power));
        internal void Paint(Vector3 world,Color tint,float range,float power)
        {
            fixedLight.Add(new Source { Position=world,Tint=tint,Radius=range,Power=power });
        }
        // The timber and masonry already have baked lamplight. Share the
        // existing four lights with stock fixtures, pickups and players.
        internal void RoomLamp(Vector3 world)
        {
            sources.Add(new Source { Position=world, Tint=new Color(1,.8f,.57f), Radius=4.4f, Power=2.5f, Interior=true });
        }
        Texture3D field;

        enum Kind { Floor, Roof, Tunnel, Shaft, Seam }
        internal void Build(Transform root)
        {
            var props = new MaterialPropertyBlock();
            int facets = 0;
            void Collect(Transform parent, Kind kind)
            {
                if (!parent) return;
                foreach (Transform formation in parent)
                {
                    if (!formation.gameObject.activeInHierarchy ||
                        (kind == Kind.Shaft && !formation.name.StartsWith("Shaft gem ",StringComparison.Ordinal))) continue;
                    var renderers = formation.GetComponentsInChildren<MeshRenderer>();
                    if (renderers.Length == 0) continue;
                    var name = renderers[0].name;
                    bool seam = kind == Kind.Seam;
                    if (!seam && !name.StartsWith("crystal_01 ",StringComparison.Ordinal)) continue;
                    var tint = name.EndsWith("green",StringComparison.Ordinal) ? new Color(.61f,1f,.43f) :
                               name.EndsWith("pink",StringComparison.Ordinal) ? new Color(1f,.47f,.9f) :
                               new Color(.31f,.73f,1f);
                    var bounds = renderers[0].bounds;
                    foreach (var r in renderers)
                    {
                        bounds.Encapsulate(r.bounds);
                        if (!r.sharedMaterial || !r.sharedMaterial.HasProperty(glow)) continue;
                        // Keep the stock facet atlas and never change the shared
                        // material used by the Well and the mine discoveries.
                        r.GetPropertyBlock(props);
                        props.SetFloat(glow,seam ? .52f : .75f);
                        // The larger seams use a neutral swatch on the same atlas.
                        if (seam && r.sharedMaterial.HasProperty("_Color"))
                            props.SetColor("_Color",new Color(.40f,.77f,1f));
                        r.SetPropertyBlock(props);
                        facets++;
                    }
                    float h = bounds.size.y;
                    bool hanging = kind == Kind.Roof || kind == Kind.Tunnel;
                    var at = bounds.center + Vector3.up*(hanging ? -.29f*h : .18f*h);
                    float range = kind == Kind.Roof ? 15f+h*.85f : kind == Kind.Floor ? 7.5f+h :
                                  kind == Kind.Shaft ? 5.8f : seam ? 12f :
                                  at.x-root.position.x>=105f ? 17f : 10.5f;
                    sources.Add(new Source { Position=at, Tint=tint, Radius=range,
                        Power=kind == Kind.Roof ? .62f : kind == Kind.Tunnel ? .91f : .95f });
                }
            }

            int interiors=sources.Count;
            var market = root.Find("Market cavern");
            if (!market) return;
            Collect(market.Find("Floor crystals"),Kind.Floor);
            Collect(market.Find("Ceiling crystals"),Kind.Roof);
            Collect(market.Find("Tunnel crystals"),Kind.Tunnel);
            Collect(market.Find("Crystal seams"),Kind.Seam);
            Collect(root.Find("Depths lift shaft"),Kind.Shaft);
            if (sources.Count==0) return;
            var group=new GameObject("Crystal illumination").transform;
            group.SetParent(root,false);
            for(int i=0;i<pool.Length;i++)
            {
                var light=new GameObject("Crystal spill").AddComponent<Light>();
                light.enabled=false;
                light.transform.SetParent(group,false);
                light.type=LightType.Point;
                light.shadows=LightShadows.None;
                light.renderMode=LightRenderMode.Auto;
                pool[i]=light;
            }
            try { LightRock(root); }
            catch (Exception e) { MelonLogger.Warning("REDWOODS_CRYSTAL_FIELD_FALLBACK "+e.Message); }
            MelonLogger.Msg($"REDWOODS_CRYSTAL_LIGHTS sources={sources.Count-interiors} rooms={interiors} facets={facets} materials={rock.Count} nearby={pool.Length}");
        }

        // The chamber, gallery and shaft fit in this Hollow-local grid. The
        // one-time bake touches only the cells within each source's radius.
        const int X=192,Y=54,Z=96;
        const float CellsPerMetre=.75f;
        static readonly Vector3 corner=new Vector3(8,-60,-64);
        static readonly Vector3 scale=new Vector3(CellsPerMetre/X,CellsPerMetre/Y,CellsPerMetre/Z);
        void LightRock(Transform root)
        {
            if (!SystemInfo.supports3DTextures) return;
            LoadShaders();
            if (!rockShader || !rockShader.isSupported) throw new InvalidOperationException("Hollow light shader unavailable");
            var pixels=new Color32[X*Y*Z];
            foreach(var s in sources) if(!s.Interior) fixedLight.Add(s);
            foreach(var source in fixedLight)
            {
                Vector3 c=(source.Position-root.position-corner)*CellsPerMetre-Vector3.one*.5f;
                float r=source.Radius*CellsPerMetre, inverse=1f/(r*r);
                var low=Vector3Int.Max(Vector3Int.zero,Vector3Int.FloorToInt(c-Vector3.one*r));
                var high=Vector3Int.Min(new Vector3Int(X-1,Y-1,Z-1),Vector3Int.CeilToInt(c+Vector3.one*r));
                var rgb=source.Tint.linear*(source.Power*160f);
                for(int z=low.z;z<=high.z;z++)
                for(int y=low.y;y<=high.y;y++)
                for(int x=low.x;x<=high.x;x++)
                {
                    float dx=x-c.x, dy=y-c.y, dz=z-c.z;
                    float d=(dx*dx+dy*dy+dz*dz)*inverse;
                    if (d>=1f) continue;
                    float falloff=(1f-d)*(1f-d)/(1f+8f*d);
                    int index=x+X*(y+Y*z);
                    var old=pixels[index];
                    pixels[index]=new Color32((byte)Mathf.Min(255,old.r+rgb.r*falloff+.5f),
                        (byte)Mathf.Min(255,old.g+rgb.g*falloff+.5f),(byte)Mathf.Min(255,old.b+rgb.b*falloff+.5f),255);
                }
            }
            // Alpha holds the contact shadows of fixed supports, moss shelves and abutments.
            for(int i=0;i<pixels.Length;i++)pixels[i].a=255;
            foreach(var contact in contacts)
            {
                Vector3 c=(contact.p-root.position-corner)*CellsPerMetre-Vector3.one*.5f;
                Vector3 radius=Vector3.Max(contact.r*CellsPerMetre,Vector3.one*1.28f);
                var low=Vector3Int.Max(Vector3Int.zero,Vector3Int.FloorToInt(c-radius));
                var high=Vector3Int.Min(new Vector3Int(X-1,Y-1,Z-1),Vector3Int.CeilToInt(c+radius));
                for(int z=low.z;z<=high.z;z++)
                for(int y=low.y;y<=high.y;y++)
                for(int x=low.x;x<=high.x;x++)
                {
                    float r=new Vector3((x-c.x)/radius.x,(y-c.y)/radius.y,(z-c.z)/radius.z).sqrMagnitude;
                    if(r>=1)continue;
                    int index=x+X*(y+Y*z);
                    pixels[index].a=(byte)Mathf.Min(pixels[index].a,255*Mathf.Clamp01(1-contact.strength*(1-r)));
                }
            }
            field=new Texture3D(X,Y,Z,GraphicsFormat.R8G8B8A8_UNorm,TextureCreationFlags.None) {
                name="Hollow crystal light",filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp };
            field.SetPixels32(pixels);
            field.Apply(false,true);
            foreach(var rend in root.GetComponentsInChildren<MeshRenderer>())
            {
                var mat=rend.sharedMaterial;
                if (!mat || !mat.shader || mat.shader.name!="DeepForge/Native Cave Lit") continue;
                if (!rock.TryGetValue(mat,out var lit))
                {
                    lit=new Material(mat) { shader=rockShader, name=mat.name+" (Hollow)" };
                    lit.SetTexture("_HollowCrystalField",field);
                    lit.SetVector("_HollowCrystalMin",root.position+corner);
                    lit.SetVector("_HollowCrystalScale",scale);
                    lit.SetFloat(weight,0f);
                    rock.Add(mat,lit);
                }
                rend.sharedMaterial=lit;
            }
        }

        internal void Begin(Vector3 eye,float depth)
        {
            if (sources.Count==0) return;
            float fade=Mathf.SmoothStep(0,1,depth*4f);
            // 1.5 painted the whole cavern and tunnel in rainbow bands. Keep only a faint
            // tint on the rock right beside each crystal.
            foreach(var mat in rock.Values) mat.SetFloat(weight,.35f*fade);
            // Keep a fifth score so the weakest light fades through zero as
            // another takes its place. No allocations or sorting per frame.
            Array.Clear(weights,0,weights.Length);
            for(int i=0;i<sources.Count;i++)
            {
                var s=sources[i];
                float limit=12f+s.Radius;
                float distance=(s.Position-eye).sqrMagnitude;
                // Keep one warm light while inside a cottage. Let it fade
                // into the normal crystal selection on the approach.
                float score=s.Interior ? 1.35f-distance/100f : 1-distance/(limit*limit);
                if (score<=weights[pool.Length]) continue;
                int j=pool.Length;
                while(j>0 && score>weights[j-1])
                {
                    nearest[j]=nearest[j-1];
                    weights[j]=weights[j-1];
                    j--;
                }
                nearest[j]=i;
                weights[j]=score;
            }
            for(int i=0;i<pool.Length;i++)
            {
                var lamp=pool[i];
                if (!lamp || weights[i]<=0) continue;
                var s=sources[nearest[i]];
                lamp.transform.position=s.Position;
                lamp.range=s.Radius;
                lamp.color=s.Tint;
                float strength=Mathf.SmoothStep(0,1,(weights[i]-weights[pool.Length])/.16f);
                var mode=s.Interior ? LightRenderMode.ForcePixel : LightRenderMode.Auto;
                if(lamp.renderMode!=mode) lamp.renderMode=mode;
                lamp.intensity=fade*strength*s.Power*(s.Interior ? 1f : rock.Count>0 ? .64f : 1.65f);
                lamp.enabled=lamp.intensity>.001f;
            }
        }

        internal void End()
        {
            foreach(var lamp in pool) if (lamp) lamp.enabled=false;
            foreach(var mat in rock.Values) if(mat) mat.SetFloat(weight,0f);
        }

        internal void Release()
        {
            End();
            foreach(var mat in rock.Values) if(mat) Object.Destroy(mat);
            rock.Clear();
            if(field) Object.Destroy(field);
        }
    }
}
#endif
