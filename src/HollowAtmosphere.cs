#if FOREST_CLIENT
using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Environmental.Atmosphere;
using UnityEngine;
using UnityEngine.Rendering;

namespace ForestRewrite
{
    internal sealed class HollowAtmosphere : MonoBehaviour
    {
        internal Func<Vector3,float> Depth;
        internal readonly HollowCrystalLighting Crystals = new HollowCrystalLighting();
        void OnDestroy() => Crystals.Release();
        AtmosphereManager owner;
        AtmosphereSet preset,previous;
        CaveAmbience caveAudio;
        bool created, priorDark, entered, hasDaylight;
        float restoreDaylightAt;
        Camera rendering;
        internal int TerrainLayer;
        readonly Dictionary<Light,float> directionalIntensities=new Dictionary<Light,float>();
        float atlasActive;
        Vector4 atlas,fogShader;
        Lighting original,daylight;
        struct Lighting
        {
            internal AmbientMode Mode;
            internal Color Sky,Equator,Ground,Ambient,Fog;
            internal float Reflection,FogDensity;

            internal static Lighting Read()=>new Lighting {
                Mode=RenderSettings.ambientMode, Sky=RenderSettings.ambientSkyColor,
                Equator=RenderSettings.ambientEquatorColor, Ground=RenderSettings.ambientGroundColor,
                Ambient=RenderSettings.ambientLight, Reflection=RenderSettings.reflectionIntensity,
                Fog=RenderSettings.fogColor, FogDensity=RenderSettings.fogDensity
            };

            internal void Apply()
            {
                RenderSettings.ambientMode=Mode;
                RenderSettings.ambientSkyColor=Sky;
                RenderSettings.ambientEquatorColor=Equator;
                RenderSettings.ambientGroundColor=Ground;
                RenderSettings.ambientLight=Ambient;
                RenderSettings.reflectionIntensity=Reflection;
                RenderSettings.fogColor=Fog;
                RenderSettings.fogDensity=FogDensity;
            }
        }
        static readonly int atlasColor=Shader.PropertyToID("_ATTLocationAmbient");
        static readonly int atlasEnabled=Shader.PropertyToID("_ATTLocationAmbientActive");
        static readonly int customFog=Shader.PropertyToID("_CustomFogColor");
        static readonly Color caveFog=new Color(.027f,.033f,.043f);

        void OnEnable(){Camera.onPreCull+=BeforeCamera;Camera.onPostRender+=AfterCamera;}
        void OnDisable(){
            Camera.onPreCull-=BeforeCamera;Camera.onPostRender-=AfterCamera;
            HollowCreatureAudio.UpdateListener(this,0);
            if(rendering)AfterCamera(rendering);
            Leave();
            if(created && preset)Destroy(preset);
        }
        void Update(){
            var head=PlayerController.Current?.Head;
            if(head)UpdatePosition(head.position);
            else{HollowCreatureAudio.UpdateListener(this,0);Leave();}
        }
        internal void UpdatePosition(Vector3 point){
            float depth=Depth?.Invoke(point)??0;
            HollowCreatureAudio.UpdateListener(this,depth);
            // Wait until the lighting is already at its cave level before enabling
            // the stock preset, which immediately switches off surface effects.
            if(depth>=(entered?.94f:.995f))Enter();else Leave();
        }
        internal void Enter(){
            var manager=AtmosphereManager.instance;
            if(entered && owner && owner!=manager)Leave();
            if(!entered){
                CaptureDaylight(Lighting.Read());
                priorDark=DarknessTrigger.IsDark;entered=true;DarknessTrigger.SetIsDark(true);
            }
            else if(!DarknessTrigger.IsDark)DarknessTrigger.SetIsDark(true);
            if(!manager || manager.AmbientColor==null || manager.AtmospherePlugins==null)return;
            if(!owner){
                var cave=manager.AtmospherePlugins.OfType<CaveAmbience>().FirstOrDefault(p=>p.IsInitialized && p.Hash>=0);
                if(!cave)return;
                if(created && preset)Destroy(preset);
                preset=Resources.FindObjectsOfTypeAll<AtmosphereSet>().FirstOrDefault(s=>s.enabledIndices!=null &&
                    s.enabledIndices.Contains(cave.Hash) && s.name.IndexOf("cave",StringComparison.OrdinalIgnoreCase)>=0);
                created=!preset;
                if(created){
                    preset=ScriptableObject.CreateInstance<AtmosphereSet>();preset.name="Redwoods Hollow cave atmosphere";
                    preset.enabledIndices=new List<int>{cave.Hash};preset.disabledIndices=new List<int>();preset.disableEverythingElse=true;
                }
                owner=manager;previous=manager.CurrentSet;caveAudio=cave;manager.Resolve+=Resolve;
            }
            if(manager.CurrentSet!=preset)manager.ReadAtmosphereSet(preset);
        }
        void Resolve(ref AtmosphereSet set){if(entered && preset)set=preset;}
        internal void Leave(){
            if(!entered)return;
            entered=false;DarknessTrigger.SetIsDark(priorDark);
            restoreDaylightAt=Time.realtimeSinceStartup+Mathf.Max(1,owner?owner.AmbienceLerpTime*2:1);
            if(owner){
                owner.Resolve-=Resolve;
                var local=Alta.Chunks.LocationChunk.ChunkWithLocalPlayer;
                var destination=local?.Environment?.OverrideSet;
                bool nativeCave=local?.ChunkRegion==Alta.FriendLocation.ChunkRegion.caves &&
                    UsesCavePlugin(destination,caveAudio);
                if(owner.CurrentSet==preset){
                    if(destination && (nativeCave || !UsesCavePlugin(destination,caveAudio)))
                        owner.ReadAtmosphereSet(destination);
                    else if(previous && !UsesCavePlugin(previous,caveAudio))
                        owner.ReadAtmosphereSet(previous);
                    else
                        owner.ReturnToBase();
                }
                if(caveAudio && !nativeCave){
                    // The native mixer retains the old main source as secondary.
                    // Finish that handoff before the outdoor mixer can replace the slot.
                    if(owner.SecondaryAudio==caveAudio && owner.MainAudio!=caveAudio)
                        owner.AmbienceAudio.Snap(1f);
                    else caveAudio.StopAudio();
                }
            }
            owner=null;previous=null;caveAudio=null;
        }
        static bool UsesCavePlugin(AtmosphereSet set,CaveAmbience cave)=>
            set && cave && set.enabledIndices?.Contains(cave.Hash)==true;
        // The Hollow shares physical chunks with the sunlit forest directly above.
        // Scope daylight and the town atlas override to the actual viewing camera.
        void CaptureDaylight(Lighting values){
            if(!hasDaylight || (!entered && Time.realtimeSinceStartup>=restoreDaylightAt)){
                daylight=values;hasDaylight=true;
            }
        }
        void BeforeCamera(Camera cam){
            if(rendering || Depth==null)return;
            float depth=Depth(cam.transform.position);
            if(depth<=0)return;
            rendering=cam;
            float transmission=(1-depth)*(1-depth);
            void Fade(Light light){
                if(!light || !light.isActiveAndEnabled || directionalIntensities.ContainsKey(light))return;
                directionalIntensities.Add(light,light.intensity);
                light.intensity*=transmission;
            }
            Fade(RenderSettings.sun);
            foreach(var light in Light.GetLights(LightType.Directional,gameObject.layer))Fade(light);
            if(TerrainLayer!=gameObject.layer)
                foreach(var light in Light.GetLights(LightType.Directional,TerrainLayer))Fade(light);
            original=Lighting.Read();
            CaptureDaylight(original);
            atlas=Shader.GetGlobalVector(atlasColor);atlasActive=Shader.GetGlobalFloat(atlasEnabled);
            fogShader=Shader.GetGlobalVector(customFog);
            var lit=daylight;
            lit.Mode=daylight.Mode==AmbientMode.Flat ? AmbientMode.Flat : AmbientMode.Trilight;
            if(daylight.Mode==AmbientMode.Skybox)lit.Sky=lit.Equator=lit.Ground=daylight.Ambient;
            lit.Sky=Color.Lerp(lit.Sky,Color.black,depth);
            lit.Equator=Color.Lerp(lit.Equator,Color.black,depth);
            lit.Ground=Color.Lerp(lit.Ground,Color.black,depth);
            lit.Ambient=Color.Lerp(daylight.Ambient,Color.black,depth);
            lit.Reflection=Mathf.Lerp(daylight.Reflection,0,depth);
            lit.Fog=Color.Lerp(daylight.Fog,caveFog,depth);
            lit.FogDensity=Mathf.Lerp(daylight.FogDensity,.004f,depth);
            lit.Apply();
            var fog=lit.Fog.linear;
            fog.a=Mathf.Clamp01((lit.FogDensity-.002f)/.998f)*.9f;
            Shader.SetGlobalColor(customFog,fog);
            // A little cool reflected light on ATT's workshop atlas keeps
            // the woodwork visible beyond the four nearest crystal lights.
            // Fade in across the mouth of the market, above the mine shaft.
            var eye=transform.InverseTransformPoint(cam.transform.position);
            float market=Mathf.SmoothStep(0,1,Mathf.InverseLerp(99,133,eye.x))*
                         Mathf.SmoothStep(0,1,Mathf.InverseLerp(-29,-20,eye.y));
            var bounce=Color.Lerp(Color.black,new Color(.105f,.127f,.166f),market);
            Shader.SetGlobalVector(atlasColor,Color.Lerp(daylight.Ambient.linear*.5f,bounce,depth));
            Shader.SetGlobalFloat(atlasEnabled,1);
            Crystals.Begin(cam.transform.position,depth);
        }
        void AfterCamera(Camera cam){
            if(rendering!=cam)return;
            Crystals.End();
            foreach(var entry in directionalIntensities)
                if(entry.Key)entry.Key.intensity=entry.Value;
            directionalIntensities.Clear();
            original.Apply();
            Shader.SetGlobalVector(customFog,fogShader);
            Shader.SetGlobalVector(atlasColor,atlas);Shader.SetGlobalFloat(atlasEnabled,atlasActive);
            rendering=null;
        }
    }
}
#endif
