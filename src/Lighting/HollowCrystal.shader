Shader "ForestRewrite/Hollow crystal light"
{
 Properties
 {
  _RockA("ATT crag 04 (alpha layer)",2D)="white"{}
  _RockB("ATT crag 03 (blue layer)",2D)="white"{}
  _RockG("ATT slate (green layer)",2D)="white"{}
  _RockR("ATT hard dirt (red layer)",2D)="white"{}
  _NormalA("ATT crag 04 normal",2D)="bump"{}
  _NormalB("ATT crag 03 normal",2D)="bump"{}
  _NormalG("ATT slate normal",2D)="bump"{}
  _NormalR("ATT hard dirt normal",2D)="bump"{}
  _Color("Native surface tint",Color)=(1,1,1,1)
  _Scale("Native triplanar texture scale",Float)=.35
  _NormalStrength("Rock normal strength",Range(0,1))=.35
  _CavityStrength("Authored cave cavity shading",Range(0,1))=.25
  _WorldSpace("World texture coordinates for scaled native rock",Float)=0
 }
 SubShader
 {
  Tags {"RenderType"="Opaque"} LOD 250 Cull Off
  Pass
  {
   Tags {"LightMode"="ForwardBase"}
   HLSLPROGRAM
   #pragma target 3.5
   #pragma vertex vert
   #pragma fragment frag
   #pragma multi_compile __ DEEP_FORGE_STEREO
   #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
   #pragma multi_compile_instancing
   #pragma multi_compile_fwdbase
   #pragma multi_compile_fog
   #include "DeepForgeStereo.cginc"
   #include "Lighting.cginc"
   #include "AutoLight.cginc"
   #include "NativeCaveSurface.cginc"
   sampler3D _HollowCrystalField;
   float4 _HollowCrystalMin, _HollowCrystalScale;
   float _HollowCrystalWeight;
   struct appdata {float4 vertex:POSITION;float3 normal:NORMAL;float4 color:COLOR;float4 cave:TEXCOORD2;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct v2f {float4 pos:SV_POSITION;float3 localPos:TEXCOORD0;float3 localNormal:TEXCOORD1;float3 worldPos:TEXCOORD2;float3 vertexLights:TEXCOORD3;float cavity:TEXCOORD6;float4 blend:COLOR;SHADOW_COORDS(4) UNITY_FOG_COORDS(5) UNITY_VERTEX_INPUT_INSTANCE_ID UNITY_VERTEX_OUTPUT_STEREO};
   v2f vert(appdata v)
   {
    v2f o;UNITY_SETUP_INSTANCE_ID(v);UNITY_INITIALIZE_OUTPUT(v2f,o);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    UNITY_TRANSFER_INSTANCE_ID(v,o);o.pos=UnityObjectToClipPos(v.vertex);o.localPos=v.vertex.xyz;o.localNormal=v.normal;o.blend=v.color;o.cavity=v.cave.x;o.worldPos=mul(unity_ObjectToWorld,v.vertex).xyz;o.vertexLights=0;
    #ifdef VERTEXLIGHT_ON
    o.vertexLights=Shade4PointLights(unity_4LightPosX0,unity_4LightPosY0,unity_4LightPosZ0,unity_LightColor[0].rgb,unity_LightColor[1].rgb,unity_LightColor[2].rgb,unity_LightColor[3].rgb,unity_4LightAtten0,o.worldPos,normalize(UnityObjectToWorldNormal(v.normal)));
    #endif
    TRANSFER_SHADOW(o);UNITY_TRANSFER_FOG(o,o.pos);return o;
   }
   fixed4 frag(v2f i):SV_Target
   {
    UNITY_SETUP_INSTANCE_ID(i);UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);fixed3 albedo;float3 normal;NativeCaveSurface(i.localPos,i.localNormal,i.blend,albedo,normal);UNITY_LIGHT_ATTENUATION(atten,i,i.worldPos);
    float3 ambient=max(UNITY_LIGHTMODEL_AMBIENT.rgb*.5,0)*lerp(1,1-_CavityStrength,saturate(i.cavity));
    float3 light=ambient+i.vertexLights+_LightColor0.rgb*saturate(dot(normal,normalize(UnityWorldSpaceLightDir(i.worldPos))))*atten;
    // Trilinear, linear-space irradiance from the fixed gem formations.
    // Sample on the exposed side of the surface for a little normal-map relief.
    float3 uvw=(i.worldPos+normal*.72-_HollowCrystalMin.xyz)*_HollowCrystalScale.xyz;
    float4 field=tex3D(_HollowCrystalField,uvw);
    light+=(field.rgb+float3(.031,.042,.059))*_HollowCrystalWeight;
    light*=lerp(1,field.a,saturate(_HollowCrystalWeight));
    fixed4 result=fixed4(albedo*light,1);UNITY_APPLY_FOG(i.fogCoord,result);return result;
   }
   ENDHLSL
  }
  Pass
  {
   Tags {"LightMode"="ForwardAdd"} Blend One One ZWrite Off
   HLSLPROGRAM
   #pragma target 3.5
   #pragma vertex vertAdd
   #pragma fragment fragAdd
   #pragma multi_compile __ DEEP_FORGE_STEREO
   #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
   #pragma multi_compile_instancing
   #pragma multi_compile_fwdadd_fullshadows
   #pragma multi_compile_fog
   #include "DeepForgeStereo.cginc"
   #include "Lighting.cginc"
   #include "AutoLight.cginc"
   #include "NativeCaveSurface.cginc"
   struct appdataAdd {float4 vertex:POSITION;float3 normal:NORMAL;float4 color:COLOR;UNITY_VERTEX_INPUT_INSTANCE_ID};
   struct v2fAdd {float4 pos:SV_POSITION;float3 localPos:TEXCOORD0;float3 localNormal:TEXCOORD1;float3 worldPos:TEXCOORD2;float4 blend:COLOR;LIGHTING_COORDS(3,4) UNITY_FOG_COORDS(5) UNITY_VERTEX_INPUT_INSTANCE_ID UNITY_VERTEX_OUTPUT_STEREO};
   v2fAdd vertAdd(appdataAdd v)
   {
    v2fAdd o;UNITY_SETUP_INSTANCE_ID(v);UNITY_INITIALIZE_OUTPUT(v2fAdd,o);UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);UNITY_TRANSFER_INSTANCE_ID(v,o);o.pos=UnityObjectToClipPos(v.vertex);o.localPos=v.vertex.xyz;o.localNormal=v.normal;o.blend=v.color;o.worldPos=mul(unity_ObjectToWorld,v.vertex).xyz;TRANSFER_VERTEX_TO_FRAGMENT(o);UNITY_TRANSFER_FOG(o,o.pos);return o;
   }
   fixed4 fragAdd(v2fAdd i):SV_Target
   {
    UNITY_SETUP_INSTANCE_ID(i);UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);fixed3 albedo;float3 normal;NativeCaveSurface(i.localPos,i.localNormal,i.blend,albedo,normal);UNITY_LIGHT_ATTENUATION(atten,i,i.worldPos);
    fixed4 result=fixed4(albedo*_LightColor0.rgb*saturate(dot(normal,normalize(UnityWorldSpaceLightDir(i.worldPos))))*atten,0);UNITY_APPLY_FOG_COLOR(i.fogCoord,result,fixed4(0,0,0,0));return result;
   }
   ENDHLSL
  }
  UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
 }
 Fallback "Diffuse"
}
