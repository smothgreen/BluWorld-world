// Built-in render pipeline. Vertex-coloured Lambert with an optional gloss term (water). Supports GPU instancing (trees).
Shader "BluWorld/VertexColorLit"
{
    Properties { _Gloss ("Gloss", Range(0,1)) = 0 _Tint ("Tint", Color) = (1,1,1,1) }
    SubShader
    {
        Tags { "RenderType"="Opaque" }
        LOD 200
        CGPROGRAM
        #pragma surface surf BlinnPhong vertex:vert addshadow
        #pragma multi_compile_instancing
        #pragma target 3.0
        half _Gloss; fixed4 _Tint;
        struct Input { fixed4 vcol; };
        void vert (inout appdata_full v, out Input o) { UNITY_INITIALIZE_OUTPUT(Input, o); o.vcol = v.color; }
        void surf (Input IN, inout SurfaceOutput o)
        {
            o.Albedo = IN.vcol.rgb * _Tint.rgb;
            o.Specular = max(_Gloss, 0.03); o.Gloss = _Gloss;
        }
        ENDCG
    }
    FallBack "Diffuse"
}
