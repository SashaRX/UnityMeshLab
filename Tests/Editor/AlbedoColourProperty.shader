Shader "Hidden/MeshLab/Tests/AlbedoColourProperty"
{
    Properties
    {
        _Albedo ("Base colour, no texture", Color) = (1,0,0,1)
    }
    SubShader
    {
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 _Albedo;
            float4 vert(float4 vertex : POSITION) : SV_POSITION { return UnityObjectToClipPos(vertex); }
            float4 frag() : SV_Target { return _Albedo; }
            ENDCG
        }
    }
}
