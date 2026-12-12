// Built-in render pipeline. Vertex-coloured Lambert with an optional gloss term (water). Supports GPU instancing (trees).
// _StreetClip = 1 (overview building masses): fragments inside the global _BwStreetRect (world xMin, zMin, xMax, zMax = the
// area covered by loaded street tiles) are discarded, so coarse z12 mass boxes never stand on top of the real street map.
Shader "BluWorld/VertexColorLit"
{
    Properties { _Gloss ("Gloss", Range(0,1)) = 0 _Tint ("Tint", Color) = (1,1,1,1) _StreetClip ("Clip under street tiles", Float) = 0 }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 200
        CGPROGRAM
        #pragma surface surf BlinnPhong vertex:vert addshadow
        #pragma multi_compile_instancing
        #pragma target 3.0
        half _Gloss; fixed4 _Tint; float _StreetClip; float4 _BwStreetRect;
        struct Input { fixed4 vcol; float3 worldPos; };
        void vert (inout appdata_full v, out Input o) { UNITY_INITIALIZE_OUTPUT(Input, o); o.vcol = v.color; }
        void surf (Input IN, inout SurfaceOutput o)
        {
            if (_StreetClip > 0.5 && IN.worldPos.x > _BwStreetRect.x && IN.worldPos.x < _BwStreetRect.z && IN.worldPos.z > _BwStreetRect.y && IN.worldPos.z < _BwStreetRect.w) clip(-1);
            o.Albedo = IN.vcol.rgb * _Tint.rgb;
            o.Specular = max(_Gloss, 0.03); o.Gloss = _Gloss;
        }
        ENDCG
    }
    FallBack "Diffuse"
}
