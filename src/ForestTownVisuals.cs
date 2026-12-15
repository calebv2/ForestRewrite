#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MelonLoader;
using UnityEngine;

namespace ForestRewrite
{
    public sealed class ForestTownModelPresence : MonoBehaviour
    {
        internal const float CullDistance = 180f;
        internal const float LightScale = .78f;
        internal static readonly HashSet<ForestTownModelPresence> Active = new HashSet<ForestTownModelPresence>();
        static readonly int distanceId = Shader.PropertyToID("_ForestTownShellDistance");
        static readonly int exteriorShellId = Shader.PropertyToID("_ForestTownExteriorShell");
        static readonly int shadowDistanceId = Shader.PropertyToID("_ForestTownNativeShadowDistance");
        static readonly int colorId = Shader.PropertyToID("_Color");
        static bool renderHookInstalled;
        static float lastShadowDistance = -1f;
        [SerializeField] internal string PrefabId;
        [SerializeField] internal bool ExteriorOnly;
        [SerializeField] bool inHollow;
        // Underground exterior LODs use SH lighting instead of the town
        // material's ambient override. Supply one static sample for all three
        // workshops, with a cooler sky and slightly warmer reflected light.
        static UnityEngine.Rendering.SphericalHarmonicsL2[] HollowProbe()
        {
            var sh=new UnityEngine.Rendering.SphericalHarmonicsL2();
            sh.AddAmbientLight(new Color(.084f,.099f,.134f));
            sh.AddDirectionalLight(new Vector3(-.42f,.85f,.31f).normalized,new Color(.72f,.79f,1),.088f);
            sh.AddDirectionalLight(new Vector3(.25f,-.61f,-.75f).normalized,new Color(1,.56f,.22f),.04f);
            return new[]{sh};
        }
        [SerializeField] Renderer[] buildingRenderers;
        bool culled;

        void OnEnable()
        {
            if(!renderHookInstalled)
            {
                Camera.onPreCull+=CullForCamera;
                renderHookInstalled=true;
            }
            ApplyMaterialStyle();
            Active.Add(this);
            if (!ExteriorOnly) ForestRewriteMod.HideTownShellForDetail(this);
        }

        void OnDisable()
        {
            Active.Remove(this);
            SetCulled(false);
            if(Active.Count==0 && renderHookInstalled)
            {
                Camera.onPreCull-=CullForCamera;
                renderHookInstalled=false;
            }
        }

        internal void Configure(string id,bool exteriorOnly,bool underground=false)
        {
            PrefabId=id;
            ExteriorOnly=exteriorOnly;
            inHollow=underground;
            buildingRenderers=GetComponentsInChildren<Renderer>(true);
            if(isActiveAndEnabled)ApplyMaterialStyle();
        }

        static void CullForCamera(Camera camera)
        {
            float shadowDistance = QualitySettings.shadows == ShadowQuality.Disable ? 0f : Mathf.Max(0f, QualitySettings.shadowDistance);
            if (shadowDistance != lastShadowDistance)
            {
                Shader.SetGlobalFloat(shadowDistanceId, shadowDistance);
                lastShadowDistance = shadowDistance;
            }
            Vector3 eye=camera.transform.position;
            float shellRange=NativeShellRange();
            foreach(var view in Active)
                if(view!=null)
                {
                    float range=view.ExteriorOnly?shellRange:CullDistance;
                    view.SetCulled((view.transform.position-eye).sqrMagnitude>range*range);
                }
        }

        static float NativeShellRange() =>
            QualitySettings.shadows == ShadowQuality.Disable ? 36f :
                Mathf.Clamp(QualitySettings.shadowDistance, 36f, CullDistance);

        void SetCulled(bool hide)
        {
            if(culled==hide || buildingRenderers==null)return;
            culled=hide;
            foreach(var renderer in buildingRenderers)
                if(renderer!=null)renderer.forceRenderingOff=hide;
        }

        void ApplyMaterialStyle()
        {
            if(buildingRenderers==null)return;
            var properties=new MaterialPropertyBlock();
            var probe=ExteriorOnly && inHollow ? HollowProbe() : null;
            foreach(var renderer in buildingRenderers)
            {
                if(renderer==null)continue;
                // Keep artist-supplied properties and tint each submesh from its own material.
                var materials=renderer.sharedMaterials;
                for(int index=0;index<materials.Length;index++)
                {
                    var material=materials[index];
                    if(material==null || !material.HasProperty(distanceId) || !material.HasProperty(colorId))continue;
                    renderer.GetPropertyBlock(properties,index);
                    if(properties.isEmpty)renderer.GetPropertyBlock(properties);
                    // The renderer cutoff compares to the building center. Leave room for eaves in the shader fallback.
                    properties.SetFloat(distanceId,CullDistance+32f);
                    if(material.HasProperty(exteriorShellId)) properties.SetFloat(exteriorShellId,ExteriorOnly?1f:0f);
                    var tint=material.GetColor(colorId);
                    properties.SetColor(colorId,new Color(tint.r*LightScale,tint.g*LightScale,tint.b*LightScale,tint.a));
                    if(probe!=null)
                    {
                        renderer.lightProbeUsage=UnityEngine.Rendering.LightProbeUsage.CustomProvided;
                        properties.CopySHCoefficientArraysFrom(probe);
                    }
                    renderer.SetPropertyBlock(properties,index);
                }
            }
        }
    }

    public sealed partial class ForestRewriteMod
    {
        sealed class TownVisualTemplate
        {
            internal Transform Source;
            internal MeshRenderer[] ShellMeshes;
            internal MeshRenderer[] ApproachMeshes;
            internal Collider[] SolidColliders;
        }

        sealed class TownVisual
        {
            internal string Prefab;
            internal Vector3 Position;
            internal GameObject Shell;
            internal GameObject DistantArt;
            internal TownVisualTemplate Template;
            internal GameObject Collision;
        }

        sealed class TownVisualLod
        {
            internal MeshRenderer Renderer;
            internal string Family;
            internal int Level;
            internal bool ExplicitLevel;
        }

        static readonly Dictionary<string,TownVisualTemplate> townVisualTemplates =
            new Dictionary<string,TownVisualTemplate>(StringComparer.Ordinal);
        static readonly Regex townLodName = new Regex(@"(?:_| )LOD([0-9]+)(?=_| |$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static void RegisterTownVisuals(string id, GameObject root)
        {
            if(id!="ATT_TownBlacksmith" && id!="ATT_TownCarpentry" && id!="ATT_TownCrafting")return;

            var renderers=root.GetComponentsInChildren<MeshRenderer>(true)
                .Where(renderer=>renderer.enabled && ActiveInTownTemplate(root.transform,renderer.transform) &&
                    renderer.GetComponent<MeshFilter>()?.sharedMesh!=null).ToArray();
            var claimed=new HashSet<Renderer>();
            var retained=new HashSet<Renderer>();
            var far=new HashSet<MeshRenderer>();
            int repaired=0, adoptedBases=0, rejectedLevels=0;
            string exteriorName=id=="ATT_TownBlacksmith" ? "Chunk 20-32_prefab 6" :
                id=="ATT_TownCarpentry" ? "Chunk 20-33_prefab 11" : "Chunk 19-33_prefab";
            var exterior=root.transform.Find(exteriorName);
            var smithRoof=id=="ATT_TownBlacksmith" ? root.transform.Find("Blacksmith Building Chunk_prefab") : null;
            foreach(var group in root.GetComponentsInChildren<LODGroup>(true))
            {
                var levels=group.GetLODs();
                foreach(var level in levels)
                    foreach(var renderer in level.renderers)
                        if(renderer!=null)claimed.Add(renderer);
                if(ReplaceCollapsedTownLods(levels)>0)
                {
                    group.SetLODs(levels);
                    group.RecalculateBounds();
                }
                KeepRenderers(levels);
                if(levels.Length>0)
                    AddShellMeshes(levels[levels.Length-1].renderers.OfType<MeshRenderer>());
            }

            var loose=renderers.Where(renderer=>!claimed.Contains(renderer)).ToArray();
            int duplicates=RemoveTownMeshDuplicates(root.transform,loose);
            loose=loose.Where(renderer=>renderer.enabled).ToArray();
            var unmatched=loose.Select(ReadTownLod).GroupBy(level=>(level.Renderer.transform.parent,level.Family));
            foreach(var siblings in unmatched)
            {
                if(!siblings.Any(level=>level.ExplicitLevel && level.Level>0))continue;
                var families=new List<List<TownVisualLod>>();
                foreach(var level in siblings)
                {
                    var family=families.FirstOrDefault(list=>SameTownPosition(list[0].Renderer.transform,level.Renderer.transform));
                    if(family==null){family=new List<TownVisualLod>();families.Add(family);}
                    family.Add(level);
                }
                foreach(var family in families)
                {
                    var variants=TownLodVariants(family);
                    if(variants.Length<2)continue;
                    var levels=new LOD[variants.Length];
                    for(int i=0;i<variants.Length;i++)
                        levels[i]=new LOD(i==variants.Length-1 ? .001f : .21f/(i+1),variants[i]);
                    ReplaceCollapsedTownLods(levels);
                    AddTownLodGroup(root.transform,levels);
                    foreach(var renderer in variants.SelectMany(level=>level))claimed.Add(renderer);
                    KeepRenderers(levels);
                    AddShellMeshes(levels[levels.Length-1].renderers.OfType<MeshRenderer>());
                    adoptedBases+=family.Count(level=>!level.ExplicitLevel && claimed.Contains(level.Renderer));
                    repaired++;
                }
            }
            // A renderer omitted from the new LOD lists would otherwise draw at every distance.
            foreach(var renderer in claimed)
                if(!retained.Contains(renderer))renderer.enabled=false;
            AddShellMeshes(loose.Where(renderer=>!claimed.Contains(renderer)));
            if(far.Count==0)throw new InvalidOperationException(id+" is missing exterior building meshes.");
            root.AddComponent<ForestTownModelPresence>().Configure(id,false);
            townVisualTemplates[id]=new TownVisualTemplate {
                Source=root.transform,
                ShellMeshes=far.ToArray(),
                ApproachMeshes=loose.Where(renderer=>!claimed.Contains(renderer))
                    .Concat(root.GetComponentsInChildren<LODGroup>(true)
                        .SelectMany(group=>group.GetLODs().Take(1)).SelectMany(level=>level.renderers).OfType<MeshRenderer>())
                    .Where(renderer=>renderer!=null && renderer.enabled && ActiveInTownTemplate(root.transform,renderer.transform))
                    .Distinct().ToArray(),
                SolidColliders=root.GetComponentsInChildren<Collider>(true).Where(collider =>
                    collider.enabled && !collider.isTrigger && ActiveInTownTemplate(root.transform,collider.transform)).ToArray(),
            };
            MelonLogger.Msg($"FOREST_TOWN_VISUAL_TEMPLATE name={id} repairedLodGroups={repaired} unsuffixedLod0={adoptedBases} retainedHigherDetail={rejectedLevels} duplicateRenderers={duplicates} shellRenderers={far.Count}");

            void KeepRenderers(LOD[] levels)
            {
                foreach(var renderer in levels.SelectMany(level=>level.renderers))
                    if(renderer!=null)retained.Add(renderer);
            }

            int ReplaceCollapsedTownLods(LOD[] levels)
            {
                int count=RepairCollapsedTownLods(levels);
                rejectedLevels+=count;
                return count;
            }

            void AddShellMeshes(IEnumerable<MeshRenderer> candidates)
            {
                foreach(var renderer in candidates)
                    if(renderer!=null && renderer.name.StartsWith("Joined Mesh for Buildings",StringComparison.OrdinalIgnoreCase) &&
                        (renderer.transform.parent==exterior || (smithRoof!=null && renderer.transform.parent==smithRoof &&
                         Vector3.Distance(renderer.transform.localPosition,new Vector3(-1.1900024f,-4.2299957f,-12.320002f))<.02f)))
                        far.Add(renderer);
            }
        }

        static int RemoveTownMeshDuplicates(Transform root,MeshRenderer[] renderers)
        {
            int removed=0;
            foreach(var group in renderers.GroupBy(renderer=>(renderer.name,renderer.GetComponent<MeshFilter>().sharedMesh)))
            {
                var kept=new List<MeshRenderer>();
                foreach(var candidate in group)
                {
                    var pose=root.worldToLocalMatrix*candidate.transform.localToWorldMatrix;
                    bool duplicate=kept.Any(renderer=>root.worldToLocalMatrix*renderer.transform.localToWorldMatrix==pose &&
                        candidate.sharedMaterials.SequenceEqual(renderer.sharedMaterials));
                    if(duplicate) {candidate.enabled=false;removed++;}
                    else kept.Add(candidate);
                }
            }
            return removed;
        }

        static TownVisualLod ReadTownLod(MeshRenderer renderer)
        {
            string name=renderer.name;
            var match=townLodName.Match(name);
            bool explicitLevel=int.TryParse(match.Groups[1].Value,out int level);
            return new TownVisualLod
            {
                Renderer=renderer, Level=level, ExplicitLevel=explicitLevel,
                Family=explicitLevel ? name.Remove(match.Index,match.Length) : name,
            };
        }

        static MeshRenderer[][] TownLodVariants(List<TownVisualLod> family)
        {
            bool hasNamedBase=family.Any(level=>level.ExplicitLevel && level.Level==0);
            // Unity's original crates call LOD0 "crate_01" without a suffix. A bare
            // name joins only its co-located named family, when there is no explicit LOD0.
            return family.Where(level=>level.ExplicitLevel || !hasNamedBase)
                .GroupBy(level=>level.Level).OrderBy(group=>group.Key)
                .Select(group=>group.Select(level=>level.Renderer).ToArray()).ToArray();
        }

        static int RepairCollapsedTownLods(LOD[] levels)
        {
            if(levels.Length<2 ||
                !DescribeTownLod(levels[0].renderers,out Bounds original,out ulong originalTriangles) || originalTriangles==0)
                return 0;

            int count=0;
            var lastGood=levels[0].renderers;
            for(int i=1;i<levels.Length;i++)
            {
                var current=levels[i].renderers;
                if(current.Length==0 || (DescribeTownLod(current,out Bounds bounds,out ulong triangles) &&
                    CollapsedTownLod(original.size,originalTriangles,bounds.size,triangles)))
                {
                    levels[i].renderers=lastGood;
                    count++;
                }
                else
                    lastGood=current;
            }
            return count;
        }

        static bool DescribeTownLod(Renderer[] renderers,out Bounds bounds,out ulong triangles)
        {
            bounds=default;
            triangles=0;
            bool hasMesh=false;
            foreach(var renderer in renderers)
            {
                if(!(renderer is MeshRenderer meshRenderer) || meshRenderer==null)
                    return false;
                var mesh=meshRenderer.GetComponent<MeshFilter>()?.sharedMesh;
                if(mesh==null)return false;
                if(!hasMesh)bounds=renderer.bounds;
                else bounds.Encapsulate(renderer.bounds);
                hasMesh=true;
                for(int i=0;i<mesh.subMeshCount;i++)
                    if(mesh.GetTopology(i)==MeshTopology.Triangles)triangles+=mesh.GetIndexCount(i)/3;
            }
            return hasMesh;
        }

        static bool CollapsedTownLod(Vector3 original,ulong originalTriangles,Vector3 simplified,ulong simplifiedTriangles)
        {
            // Preserve legitimate low-poly meshes. A near-complete loss of geometry
            // or major extent is different from normal simplification.
            if(simplifiedTriangles==0 || (simplifiedTriangles<=4 && originalTriangles>=24))return true;
            if(simplifiedTriangles>=originalTriangles)return false;
            return LostExtent(original.x,simplified.x) || LostExtent(original.y,simplified.y) ||
                LostExtent(original.z,simplified.z);

            bool LostExtent(float extent,float simplifiedExtent) => extent>.10f && simplifiedExtent<extent*.40f;
        }

        static bool ActiveInTownTemplate(Transform root, Transform part)
        {
            for(var parent=part;parent!=null;parent=parent.parent)
            {
                if(!parent.gameObject.activeSelf)return false;
                if(parent==root)return true;
            }
            return false;
        }

        static bool SameTownPosition(Transform a, Transform b) =>
            (a.localPosition-b.localPosition).sqrMagnitude<.0004f &&
            Quaternion.Angle(a.localRotation,b.localRotation)<.5f &&
            (a.localScale-b.localScale).sqrMagnitude<.0001f;

        static void AddTownLodGroup(Transform parent, LOD[] levels)
        {
            var holder=new GameObject("Town visual detail levels");
            holder.transform.SetParent(parent,false);
            var group=holder.AddComponent<LODGroup>();
            group.SetLODs(levels);
            group.fadeMode=LODFadeMode.None;
            group.RecalculateBounds();
        }

        static GameObject CreateTownShell(Transform parent, TownBuilding building, TownVisualTemplate template, bool underground,out GameObject distantArt)
        {
            var shell=new GameObject(building.Prefab+" distant exterior");
            shell.transform.SetParent(parent,false);
            shell.transform.SetPositionAndRotation(building.Position,Quaternion.identity);
            distantArt=new GameObject("Exterior geometry");
            distantArt.transform.SetParent(shell.transform,false);
            var copied=new Dictionary<Transform,Transform> {{template.Source,distantArt.transform}};
            CopyTownMeshes(template.ShellMeshes,copied);
            shell.AddComponent<ForestTownModelPresence>().Configure(building.Prefab,true,underground);
            return shell;
        }

        static void CopyTownMeshes(IEnumerable<MeshRenderer> sources,Dictionary<Transform,Transform> copied)
        {
            foreach(var source in sources)
            {
                var part=CopyTownPose(source.transform,copied);
                part.gameObject.AddComponent<MeshFilter>().sharedMesh=source.GetComponent<MeshFilter>().sharedMesh;
                var renderer=part.gameObject.AddComponent<MeshRenderer>();
                renderer.sharedMaterials=source.sharedMaterials;
                renderer.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.On;
                renderer.receiveShadows=true;
                renderer.lightProbeUsage=UnityEngine.Rendering.LightProbeUsage.BlendProbes;
                renderer.reflectionProbeUsage=source.reflectionProbeUsage;
            }
        }

        static Transform CopyTownPose(Transform original,Dictionary<Transform,Transform> copied)
        {
            if(copied.TryGetValue(original,out var existing))return existing;
            var clone=new GameObject(original.name){layer=original.gameObject.layer}.transform;
            clone.SetParent(CopyTownPose(original.parent,copied),false);
            clone.localPosition=original.localPosition;
            clone.localRotation=original.localRotation;
            clone.localScale=original.localScale;
            copied.Add(original,clone);
            return clone;
        }

        static bool IsTownDetailFor(TownVisual view,ForestTownModelPresence presence) =>
            presence != null && !presence.ExteriorOnly && presence.PrefabId == view.Prefab &&
            (presence.transform.position - view.Position).sqrMagnitude < 2f;

        internal static void HideTownShellForDetail(ForestTownModelPresence presence)
        {
            if (string.IsNullOrEmpty(presence.PrefabId)) return;
            foreach (var state in states.Values)
                if (state.TownVisuals != null)
                    foreach (var view in state.TownVisuals)
                        if (IsTownDetailFor(view,presence)) SetTownShellAvailability(view,true,null);
        }

        static void UpdateForestTownVisuals()
        {
            if(townVisualTemplates.Count==0)return;
            var player=PlayerController.Current;
            Vector3? feet=player?(Vector3?)player.RealFeetPosition:null;
            foreach(var entry in states)
            {
                var state=entry.Value;
                if(state.Town==null)continue;
                if(state.TownVisuals==null)
                {
                    state.TownVisuals=new List<TownVisual>();
                    foreach(var building in ActiveTownBuildings(state))
                    {
                        if(!townVisualTemplates.TryGetValue(building.Prefab,out var template) || template.Source==null)continue;
                        bool underground=state.Hollow?.Buildings?.Contains(building)==true;
                        var shell=CreateTownShell(entry.Key.transform,building,template,underground,out var distantArt);
                        state.TownVisuals.Add(new TownVisual {Prefab=building.Prefab,Position=building.Position,Shell=shell,DistantArt=distantArt,Template=template});
                    }
                    if(state.TownVisuals.Count!=0) MelonLogger.Msg($"FOREST_TOWN_DISTANT_SHELLS placed={state.TownVisuals.Count}");
                }
                foreach(var view in state.TownVisuals)
                {
                    bool fullLoaded=false;
                    foreach(var presence in ForestTownModelPresence.Active)
                    {
                        if(!IsTownDetailFor(view,presence))continue;
                        fullLoaded=true;
                        break;
                    }
                    SetTownShellAvailability(view,fullLoaded,state.Layout.IsServerLayout?feet:null);
                }
            }
        }
    }
}
#endif
