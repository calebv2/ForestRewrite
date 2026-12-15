#ifndef DEEP_FORGE_NATIVE_CAVE_SURFACE
#define DEEP_FORGE_NATIVE_CAVE_SURFACE
sampler2D _RockA,_RockB,_RockG,_RockR;
sampler2D _NormalA,_NormalB,_NormalG,_NormalR;
float _Scale,_NormalStrength,_CavityStrength,_WorldSpace;
fixed4 _Color;
float3 NativeTriColor(sampler2D textureMap,float3 p,float3 weight)
{
 return tex2D(textureMap,p.yz).rgb*weight.x+tex2D(textureMap,p.xz).rgb*weight.y+tex2D(textureMap,p.xy).rgb*weight.z;
}
// All four original layers contribute. Normal maps use the dominant projection
// to avoid another twelve texture reads on every cave pixel in VR.
void NativeCaveSurface(float3 localPosition,float3 localNormal,float4 vertexBlend,out fixed3 albedo,out float3 worldNormal)
{
 float3 n=normalize(localNormal);if(_WorldSpace>.5){localPosition=mul(unity_ObjectToWorld,float4(localPosition,1)).xyz;n=normalize(UnityObjectToWorldNormal(n));}float3 w=pow(abs(n),4);w/=max(dot(w,float3(1,1,1)),.001);
 float4 blend=max(vertexBlend,0);if(dot(blend,float4(1,1,1,1))<.001)blend=float4(0,0,0,1);blend/=max(dot(blend,float4(1,1,1,1)),.001);
 float3 p=localPosition*_Scale;
 albedo=(NativeTriColor(_RockR,p,w)*blend.r+NativeTriColor(_RockG,p,w)*blend.g+NativeTriColor(_RockB,p,w)*blend.b*.58+NativeTriColor(_RockA,p,w)*blend.a*.73)*_Color.rgb;
 float2 uv;float3 axisU,axisV;
 if(w.x>w.y&&w.x>w.z){uv=p.yz;axisU=float3(0,1,0);axisV=float3(0,0,1);}
 else if(w.y>w.z){uv=p.xz;axisU=float3(1,0,0);axisV=float3(0,0,1);}
 else{uv=p.xy;axisU=float3(1,0,0);axisV=float3(0,1,0);}
 float3 detail=UnpackNormal(tex2D(_NormalR,uv))*blend.r+UnpackNormal(tex2D(_NormalG,uv))*blend.g+UnpackNormal(tex2D(_NormalB,uv))*blend.b+UnpackNormal(tex2D(_NormalA,uv))*blend.a;
 float3 perturbed=normalize(n+(axisU*detail.x+axisV*detail.y)*_NormalStrength);
 worldNormal=_WorldSpace>.5?perturbed:normalize(UnityObjectToWorldNormal(perturbed));
}
#endif
