Shader "ForestRewrite/Hollow cascade"
{
 Properties
 {
  _Noise("ATT river noise",2D)="gray"{}
  _BigCascade("ATT cascade",2D)="black"{}
  _Foam("ATT foam",2D)="black"{}
  _BigCascadeNormal("ATT waterfall normal",2D)="bump"{}
  _SmallCascadeNormal("ATT rapids normal",2D)="bump"{}
 }
 SubShader
 {
  Tags { "RenderType"="Opaque" "Queue"="Geometry+9" }
  Cull Off
  Pass
  {
   HLSLPROGRAM
   #pragma target 3.5
   #pragma vertex vert
   #pragma fragment frag
   #pragma multi_compile __ DEEP_FORGE_STEREO
   #pragma multi_compile _ STEREO_INSTANCING_ON STEREO_MULTIVIEW_ON
   #pragma multi_compile_instancing
   #pragma multi_compile_fog
   #include "DeepForgeStereo.cginc"
   sampler2D _Noise,_BigCascade,_Foam,_BigCascadeNormal,_SmallCascadeNormal;
   struct appdata {
    float4 vertex:POSITION; float4 flow:TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
   };
   struct v2f {
    float4 pos:SV_POSITION; float4 flow:TEXCOORD0;
    UNITY_FOG_COORDS(1) UNITY_VERTEX_OUTPUT_STEREO
   };
   // X is the bank-to-bank coordinate. Y is travel time along the sheet.
   // Z follows the drop and W marks the rounded crest of the plunge pool.
   v2f vert(appdata v)
   {
    v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f,o);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    float t=_Time.y;
    float a=6.28318*(v.flow.x*2.4+v.flow.y-t*.63);
    v.vertex.x+=.024*sin(a)*saturate(v.flow.z*4);
    v.vertex.y+=.038*v.flow.w*sin(a*1.7+t*.74);
    o.pos=UnityObjectToClipPos(v.vertex);
    o.flow=v.flow;
    UNITY_TRANSFER_FOG(o,o.pos);return o;
   }
   half4 frag(v2f i):SV_Target
   {
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
    float t=_Time.y;
    float x=i.flow.x, fall=i.flow.z, swell=i.flow.w;
    float2 uv=float2(x,i.flow.y);
    float2 along=float2(x,i.flow.y-t*.63);
    // The game's cascade, blended foam and river noise are Alpha8 textures.
    float n=tex2D(_Noise,float2(uv.x*.92,uv.y*.19-t*.046)).a;
    float2 lane=along+float2((n-.5)*.043,0);
    float2 fast=UnpackNormal(tex2D(_BigCascadeNormal,lane*float2(1.11,.54))).xy;
    float2 slow=UnpackNormal(tex2D(_SmallCascadeNormal,uv*.68-float2(.01,.27)*t)).xy;
    float2 d=lerp(slow,fast,smoothstep(.01,.27,fall));
    float streak=tex2D(_BigCascade,lane*float2(.74,.13)+float2(.31,.08)).a;
    float froth=tex2D(_Foam,along*float2(.63,.51)+.12*d).a;
    float edge=smoothstep(.83,1.04,abs(x*2-1)+.12*(n-.48));
    float crest=1-smoothstep(.0,.17,abs(fall-.115));
    float base=smoothstep(.68,1.04,fall+.18*(n-.5));
    float3 deep=float3(.012,.145,.191), pale=float3(.045,.48,.55);
    float3 color=lerp(deep,pale,saturate(.35+.8*(n-.32)+.7*d.y+.2*crest));
    color+=float3(.14,.32,.33)*saturate(abs(d.x)*1.54+.1);
    float foam=.32*edge+.25*crest+.28*base+.42*swell;
    foam+=(.16+.13*crest+.13*edge)*streak+(.07+.33*swell+.22*base)*froth;
    color=lerp(color,float3(.64,.95,1),saturate(foam));
    half4 col=half4(color,1);UNITY_APPLY_FOG(i.fogCoord,col);return col;
   }
   ENDHLSL
  }
 }
}
