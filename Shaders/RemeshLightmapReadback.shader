Shader "Hidden/MeshLab/RemeshLightmapReadback"
{
    // One renderer's region of a lightmap, as linear light: a map can be 16K, of which a bake asks for a small part.
    Properties { _MainTex ("Lightmap", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D_float _MainTex;
            float4 _Region; // xy: the region's share of the map, zw: where it begins
            float _Light;   // 0: a map of directions, as it is; 1: light as it is; 2: light in the target's encoding
            float4 frag(v2f_img i) : SV_Target
            {
                float4 c = tex2D(_MainTex, i.uv * _Region.xy + _Region.zw);
                if (_Light < 0.5) return c;
                if (_Light > 1.5)
                {
                    // DecodeLightmap of UnityCG. The defines follow the active target's Lightmap Encoding; the factors stand
                    // in unity_Lightmap_HDR, which is set for a renderer and not for a blit.
                    #if defined(UNITY_LIGHTMAP_DLDR_ENCODING)
                        #ifdef UNITY_COLORSPACE_GAMMA
                        c.rgb *= 2.0;
                        #else
                        c.rgb *= 4.59482;
                        #endif
                    #elif defined(UNITY_LIGHTMAP_RGBM_ENCODING)
                        #ifdef UNITY_COLORSPACE_GAMMA
                        c.rgb *= 5.0 * c.a;
                        #else
                        c.rgb *= 34.493242 * pow(c.a, 2.2);
                        #endif
                    #endif
                }
                // A Gamma project shades with the light as it is stored; the bake counts in linear.
                #ifdef UNITY_COLORSPACE_GAMMA
                c.rgb = float3(GammaToLinearSpaceExact(c.r), GammaToLinearSpaceExact(c.g), GammaToLinearSpaceExact(c.b));
                #endif
                return float4(c.rgb, 1);
            }
            ENDCG
        }
    }
}
