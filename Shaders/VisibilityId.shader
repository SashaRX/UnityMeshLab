// VisibilityId.shader — the Visibility tab's view from an eye (VisibilityRaster): every blocking triangle drawn with the
// number of the object it belongs to (1 + its index; 0 blocks the view but is no object), packed into the red, green and
// blue bytes. The vertices are already in world space; _VisibilityVP is the GPU view-projection of one cube face. A
// cutout material's triangles carry its mask (TEXCOORD1 through _MaskST): a texel under _Threshold (0–255) is a hole,
// as on the rays (TriangleAlphaClip); a solid triangle reads a white mask with threshold 0.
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
            sampler2D _Mask;
            float4 _MaskST;
            float _Threshold;
            struct appdata { float4 vertex : POSITION; float2 id : TEXCOORD0; float2 uv : TEXCOORD1; };
            struct v2f { float4 pos : SV_POSITION; nointerpolation float id : TEXCOORD0; float2 uv : TEXCOORD1; };
            v2f vert(appdata v)
            {
                v2f o;
                o.pos = mul(_VisibilityVP, float4(v.vertex.xyz, 1.0));
                o.id = v.id.x;
                o.uv = v.uv * _MaskST.xy + _MaskST.zw;
                return o;
            }
            float4 frag(v2f i) : SV_Target
            {
                // The nearest texel, no mip: the rays read the mask at full size.
                if (_Threshold > 0 && tex2Dlod(_Mask, float4(i.uv, 0, 0)).r * 255.0 + 0.5 < _Threshold) discard;
                uint id = (uint)(i.id + 0.5);
                return float4((id & 255u) / 255.0, ((id >> 8) & 255u) / 255.0, ((id >> 16) & 255u) / 255.0, 1.0);
            }
            ENDCG
        }
    }
}
