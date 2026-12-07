// A shader laid out as the game's Environment Master: alpha clipped by the _ALPHATEST_ON keyword in the opaque queue,
// threshold _AlphaClipThreshold, alpha _MainTex.a × _BaseLayerTint.a, the UV tiled by two vectors (no _MainTex_ST).
Shader "Hidden/MeshLab/Tests/VisibilityCutoutMaster"
{
    Properties
    {
        _GlobalUVTilingOffset ("Global UV Tiling Offset", Vector) = (1, 1, 0, 0)
        _BaseLayerUVTilingOffset ("Base Layer UV Tiling Offset", Vector) = (1, 1, 0, 0)
        _BaseLayerTint ("Base Layer Tint", Color) = (1, 1, 1, 1)
        [Toggle] _UseBaseLayerAlbedoMap ("Use Base Layer Albedo Map?", Float) = 1
        [NoScaleOffset] _MainTex ("Albedo", 2D) = "white" {}
        [Toggle] _UseAlbedoAlphaAsAOMobileOnly ("Use Albedo Alpha As AO?", Range(0, 1)) = 0
        _AlphaClipThreshold ("Alpha Clip Threshold", Range(0, 1)) = 0.5
        [HideInInspector] _AlphaClip ("Alpha Clip", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_fragment _ _ALPHATEST_ON
            #include "UnityCG.cginc"
            float4 vert(float4 vertex : POSITION) : SV_POSITION { return UnityObjectToClipPos(vertex); }
            float4 frag() : SV_Target { return 1; }
            ENDCG
        }
    }
}
