// VisibilityPaint.shader — the Visibility tab's paint in the Scene view: a mesh drawn in one colour (its state's), blended
// over the scene, whatever vertex colours the mesh has. _ZTest: LEqual over the meshes (Solid), Always through walls (X-Ray).
Shader "Hidden/MeshLab/VisibilityPaint"
{
    Properties
    {
        _Color ("Color", Color) = (1, 0, 0, 0.7)
        _ZTest ("ZTest", Float) = 4
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off
            ZWrite Off
            ZTest [_ZTest]
            Offset -1, -1
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            fixed4 _Color;
            float4 vert(float4 vertex : POSITION) : SV_POSITION { return UnityObjectToClipPos(vertex); }
            fixed4 frag() : SV_Target { return _Color; }
            ENDCG
        }
    }
}
