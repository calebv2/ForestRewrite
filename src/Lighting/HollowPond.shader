Shader "ForestRewrite/Crystal pond"
{
 Properties { _Ripple("ATT pond normals",2D)="bump"{} }
 SubShader
 {
  Tags { "RenderType"="Opaque" "Queue"="Geometry+10" } Cull Off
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
   sampler2D _Ripple;
   struct appdata { float4 vertex:POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
   struct v2f { float4 pos:SV_POSITION; float3 world:TEXCOORD0; float3 local:TEXCOORD1;
                UNITY_FOG_COORDS(2) UNITY_VERTEX_OUTPUT_STEREO };
   v2f vert(appdata v) {
    v2f o; UNITY_SETUP_INSTANCE_ID(v); UNITY_INITIALIZE_OUTPUT(v2f,o); UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
    o.pos=UnityObjectToClipPos(v.vertex);o.local=v.vertex.xyz;
    o.world=mul(unity_ObjectToWorld,v.vertex).xyz;
    UNITY_TRANSFER_FOG(o,o.pos); return o;
   }
   // Soft, view-dependent images of the fall, hanging stones and lamp on a
   // rippled plane. No screen reads, second cameras or eye-dependent textures.
   float gleam(float3 light, float3 p, float3 ray, float radius) {
    float3 v=light-p;
    float along=dot(v,ray);
    float3 delta=v-ray*along;
    delta.y*=.55;
    float d=dot(delta,delta)/(radius*radius);
    return saturate(along)*rcp(1+d*(1.9+d));
   }
   half4 frag(v2f i):SV_Target {
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
    float t=_Time.y;
    float3 p=i.local;
    float2 q=p.xz;
    float d=length(q-float2(10.85,0));
    float a=sin(q.x*5.6+sin(q.y*2.2+t*.61)+t*1.74);
    float b=cos(q.y*4.3+q.x*9.1+sin(q.x*2-q.y*4.1+t*.34)-t*1.96);
    float c=cos(q.x*16.75-q.y*5.07+sin(q.y*4.55-t*.83)+t*2.2);
    float pulse=length((q-float2(10.82,0))*float2(1,.72))*6.71-t*4.2;
    float ring=sin(pulse)*saturate(1.-d*.105);
    float2 ripple=float2(.042*a+.028*c+ring*.044,.056*b+.026*c);
    ripple+=UnpackNormal(tex2D(_Ripple,q*.18+float2(t*.032,t*.014))).xy*.073;
    float3 dir=normalize(i.world-_WorldSpaceCameraPos.xyz);
    float3 ray=reflect(dir,normalize(float3(ripple.x,1,ripple.y)));
    float shore=smoothstep(.62,1.04,length(q/float2(14,9)));
    float shimmer=saturate(.5+.29*a+.27*b+.23*c);
    float3 water=lerp(float3(.004,.031,.054),float3(.009,.139,.163),shore);
    water*=.84+.31*shimmer+.12*ring;
    float3 blue=float3(.044,.56,.96), rose=float3(.93,.12,.63), lime=float3(.34,.79,.093);
    water+=float3(.02,.49,.62)*(.80+.14*ring)*saturate(1-d*.17);
    // Project foam onto the actual water instead of spawning overlapping discs.
    float arc=smoothstep(.84,.995,sin(pulse+.32*b+.21*c));
    float spray=smoothstep(.32,.84,shimmer)*arc*(1-smoothstep(.9,3.6,d));
    float impact=length((q-float2(10.87,0))*float2(1.9,.64));
    float white=1-smoothstep(.67,1.21,impact+.13*a+.13*c);
    water=lerp(water,float3(.41,.87,.88),saturate(.48*spray+white*(.48+.46*shimmer)));
    water+=float3(.03,.72,.83)*gleam(float3(11,2.1,0),p,ray,1.87);
    water+=blue*(gleam(float3(-4.5,16.2,-2.2),p,ray,2.4)+gleam(float3(7.8,16.2,-5.5),p,ray,2.2)+
                   gleam(float3(13.77,5.5,3.23),p,ray,1.04)+gleam(float3(11.8,2.9,-3.58),p,ray,.92))*.58;
    water+=rose*(gleam(float3(.9,16.4,5.2),p,ray,2.4)+gleam(float3(-9.5,16.7,.5),p,ray,2.5))*.52;
    water+=lime*(gleam(float3(1.2,17.4,-1.1),p,ray,1.6)+gleam(float3(-.3,16.6,-7.2),p,ray,2.4))*.49;
    water+=float3(1,.37,.038)*gleam(float3(-9,2.78,2.89),p,ray,.65);
    // Darken the underside of the pier and the moored boat.
    float pier=(1-smoothstep(1.12,1.5,abs(q.y-1.65)))*(1-smoothstep(-5.1,-4.5,q.x));
    float boat=1-smoothstep(.79,1.21,length((q-float2(-7.95,-.88))/float2(1.91,.73)));
    water*=1-.72*max(boat,pier);
    half4 result=half4(water,1);
    UNITY_APPLY_FOG(i.fogCoord,result); return result;
   }
   ENDHLSL
  }
 }
}
