Shader "ForestRewrite/Hollow details"
{
 Properties
 {
  _Vault("Baked occlusion",2D)="black"{}
  _Plank("Planks and iron",2D)="white"{}
  _Grain("Grain",2D)="bump"{}
  _Rock("Crag",2D)="white"{}
  _Crag("Crag normal",2D)="bump"{}
  _Slate("Slate",2D)="white"{}
  _SlateBump("Slate normal",2D)="bump"{}
  _Twist("Rope",2D)="white"{}
  _Cord("Rope normal",2D)="bump"{}
  _Moss("Moss",2D)="white"{}
  _Wall("Brick",2D)="white"{}
  _Mortar("Mortar",2D)="bump"{}
  _Cap("Mushroom",2D)="white"{}
  _Flower("ATT flower and leaf atlas",2D)="gray"{}
  _Facet("Crystal normal",2D)="bump"{}
 }
 SubShader
 {
  Tags { "RenderType"="Opaque" }
  Pass
  {
   Tags { "LightMode"="ForwardBase" }
   HLSLPROGRAM
   #pragma target 3.5
   #pragma vertex vert
   #pragma fragment frag
   #pragma multi_compile __ DEEP_FORGE_STEREO
   #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
   #pragma multi_compile_instancing
   #pragma multi_compile_fog
   #pragma multi_compile_fwdbase
   #include "DeepForgeStereo.cginc"
   #include "AutoLight.cginc"
   sampler2D _Vault,_Plank,_Grain,_Rock,_Crag,_Slate,_SlateBump,_Twist,_Cord,_Moss,_Wall,_Mortar,_Cap,_Facet,_Flower;
   float4 _VaultOrigin,_VaultSize;
   // RGB is the surface swatch, A identifies plain, emissive or spore.
   // Indirect lantern and cap light is baked into the second set of vertex data.
   struct appdata {
    float4 vertex:POSITION; float3 normal:NORMAL; float4 color:COLOR;
    float4 lux:TEXCOORD0; float3 atlas:TEXCOORD1; UNITY_VERTEX_INPUT_INSTANCE_ID
   };
   struct v2f {
    float4 pos:SV_POSITION; float4 color:COLOR; float3 world:TEXCOORD0;
    float3 atlas:TEXCOORD2;float3 vault:TEXCOORD3;
    SHADOW_COORDS(4) UNITY_FOG_COORDS(1) UNITY_VERTEX_OUTPUT_STEREO
   };
   v2f vert(appdata v)
   {
    v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f,o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    float3 n=UnityObjectToWorldNormal(v.normal);
    float3 world=mul(unity_ObjectToWorld,v.vertex).xyz;
    float kind=v.color.a;
    float3 albedo=GammaToLinearSpace(v.color.rgb);
    float shade=saturate(dot(n,float3(-.37,.84,.39))*.5+.5);
    float3 lit=albedo*(float3(.088,.111,.15)+float3(.41,.39,.38)*shade*shade+v.lux.xyz*(.28+.4*shade));
    // Thin foliage transmits window light, especially on the underside.
    if(v.atlas.z>8.5)
     lit=albedo*(.48+.48*shade+.15*min(v.lux.xyz,1.3));
    if(kind<.84) lit=albedo*(.54+.66*shade);
    if(kind<.15) {
     float t=_Time.y*.73+v.lux.w*62.832;
     world+=float3(sin(t*.62)*.25,sin(t*.77)*.37+cos(t*.29)*.16,cos(t*.43)*.215);
     lit=albedo*(1.17+.61*sin(t));
    }
    o.pos=UnityWorldToClipPos(world);
    o.world=world; o.color=float4(lit,kind); o.atlas=v.atlas;
    float3 q=v.vertex.xyz-_VaultOrigin.xyz;
    o.vault=float3(.5+(q.xz+float2(.35,-.32)*q.y)*_VaultSize.xy,q.y+_VaultOrigin.w);
    TRANSFER_SHADOW(o);
    UNITY_TRANSFER_FOG(o,o.pos);
    return o;
   }
   float Tap(float3 p,float2 offset) {
    float z=tex2D(_Vault,p.xy+offset*_VaultSize.zw).r;
    return smoothstep(.085,.18,z-p.z);
   }
   half4 frag(v2f i):SV_Target
   {
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
    float3 c=i.color.rgb;
    float skin=i.atlas.z;
    float2 uv=i.atlas.xy;
    float3 tex=1; float3 n=float3(0,0,1);
    if(skin>.5 && skin<2.5) {
     tex=tex2D(_Plank,uv).rgb;
     n=UnpackNormal(tex2D(_Grain,uv));
    } else if(skin>2.5 && skin<3.5) {
     tex=tex2D(_Rock,uv).rgb;n=UnpackNormal(tex2D(_Crag,uv));
    } else if(skin>3.5 && skin<4.5) {
     tex=tex2D(_Slate,uv).rgb;n=UnpackNormal(tex2D(_SlateBump,uv));
    } else if(skin>4.5 && skin<5.5) {
     tex=tex2D(_Twist,uv).rgb;n=UnpackNormal(tex2D(_Cord,uv));
    } else if(skin>5.5 && skin<6.5) {
     tex=tex2D(_Moss,uv).rgb;
    } else if(skin>6.5 && skin<7.5) {
     tex=tex2D(_Wall,uv).rgb;n=UnpackNormal(tex2D(_Mortar,uv));
    } else if(skin>8.5) {
     float3 flower=tex2D(_Flower,uv).rgb;
     // The green swatch has dark veins. Preserve the painted striations
     // on both the red and blue petals when varying their colour by house.
     if(skin<9.5) c*=float3(.36,.45,.49)+float3(1.68,1.45,1.21)*flower.g;
     else c*=(.39+.83*max(flower.r,flower.b));
    } else if(skin>7.5) {
     float3 fungus=tex2D(_Cap,uv).rgb;
     c=lerp(c*(.54+.64*fungus.r),float3(.79,.89,1),fungus.g*fungus.g*.8);
    }
    if(skin>.5 && skin<7.5) {
     float grain=dot(tex,float3(.24,.65,.11));
     c*=lerp(.43+grain*2.96,.48+tex*2.36,.38)*(1+dot(n.xy,float2(-.38,.47)));
    }
    if(i.color.a>.84) {
     float occlusion=.25*(Tap(i.vault,float2(-.5,-.5))+Tap(i.vault,float2(-.5,.5))+
                            Tap(i.vault,float2(.5,.5))+Tap(i.vault,float2(.5,-.5)));
     c*= (1-(skin>8.5?.29:.51)*occlusion)*lerp(.68,1,SHADOW_ATTENUATION(i));
    }
    if(skin<.5 && i.color.a>.55 && i.color.a<.84)
     c*=1+.17*UnpackNormal(tex2D(_Facet,uv)).x;
    half4 col=half4(c,1); UNITY_APPLY_FOG(i.fogCoord,col); return col;
   }
   ENDHLSL
  }
  UsePass "Legacy Shaders/VertexLit/SHADOWCASTER"
 }
}
