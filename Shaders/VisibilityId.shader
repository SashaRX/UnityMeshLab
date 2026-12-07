// VisibilityId.shader — the Visibility tab's view from an eye (VisibilityRaster): every blocking triangle drawn with the
// number of the object it belongs to (1 + its index; 0 blocks the view but is no object), packed into the red, green and
// blue bytes. The vertices are already in world space; _VisibilityVP is the GPU view-projection of one cube face.
Shader "Hidden/MeshLab/VisibilityId"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        Pass
        {
            Cull Off
            ZWrite On
            ZTest LEqual
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4x4 _VisibilityVP;
            struct appdata { float4 vertex : POSITION; float2 id : TEXCOORD0; };
            struct v2f { float4 pos : SV_POSITION; nointerpolation float id : TEXCOORD0; };
            v2f vert(appdata v)
            {
                v2f o;
                o.pos = mul(_VisibilityVP, float4(v.vertex.xyz, 1.0));
                o.id = v.id.x;
                return o;
            }
            float4 frag(v2f i) : SV_Target
            {
                uint id = (uint)(i.id + 0.5);
                return float4((id & 255u) / 255.0, ((id >> 8) & 255u) / 255.0, ((id >> 16) & 255u) / 255.0, 1.0);
            }
            ENDCG
        }
    }
}
