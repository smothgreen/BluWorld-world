// Gradient sky from the BluWorld references: blue overhead (#5C83C9) to peach-pink at the horizon (#D6B7CC), with a soft
// warm glow around the sun. Cheap enough for phones (no textures, no loops).
Shader "BluWorld/SkyGradient"
{
    Properties
    {
        _Top ("Top", Color) = (0.36, 0.51, 0.79, 1)
        _Horizon ("Horizon", Color) = (0.84, 0.72, 0.80, 1)
        _Below ("Below horizon", Color) = (0.70, 0.62, 0.62, 1)
        _Glow ("Sun glow", Color) = (1.0, 0.80, 0.58, 1)
        _GlowPower ("Glow tightness", Range(1, 64)) = 10
        _Bend ("Horizon band", Range(0.05, 1)) = 0.32
        _SunDir ("Sun direction", Vector) = (0.5, 0.4, 0.5, 0)
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            fixed4 _Top, _Horizon, _Below, _Glow; half _GlowPower, _Bend; float4 _SunDir;
            struct v2f { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; };
            v2f vert (appdata_base v) { v2f o; o.pos = UnityObjectToClipPos(v.vertex); o.dir = v.vertex.xyz; return o; }
            fixed4 frag (v2f i) : SV_Target
            {
                float3 d = normalize(i.dir); float h = d.y;
                fixed3 c = h >= 0 ? lerp(_Horizon.rgb, _Top.rgb, pow(saturate(h / _Bend), 0.7)) : lerp(_Horizon.rgb, _Below.rgb, saturate(-h * 6));
                float g = pow(saturate(dot(d, normalize(_SunDir.xyz))), _GlowPower);
                c += _Glow.rgb * g * 0.55;
                return fixed4(c, 1);
            }
            ENDCG
        }
    }
}
