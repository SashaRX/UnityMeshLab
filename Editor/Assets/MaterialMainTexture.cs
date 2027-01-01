using UnityEngine;
using UnityEngine.Rendering;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// Which texture property of a material holds its base colour. Material.mainTexture logs an error on a shader with
    /// neither a [MainTexture] property nor _MainTex, as many Shader Graphs are; a name found here can be read.
    /// </summary>
    internal static class MaterialMainTexture
    {
        const string UnityName = "_MainTex";
        /// <summary>The names shaders give their base colour's texture, the first of them a material has being the one meant.</summary>
        internal static readonly string[] BaseColourNames = { "_BaseMap", UnityName, "_BaseColorMap", "_AlbedoMap", "_Albedo" };

        /// <summary>The property the shader declares as its main one ([MainTexture]), else the first of the common base-colour names it has as a texture, else null.</summary>
        internal static string Property(Material material)
        {
            string declared = Declared(material.shader);
            if (declared != null) return declared;
            foreach (string name in BaseColourNames)
                if (HasTexture(material.shader, name)) return name;
            return null;
        }

        /// <summary>The property Material.mainTexture reads, or null where reading it logs an error.</summary>
        internal static string UnityProperty(Material material)
            => Declared(material.shader) ?? (HasTexture(material.shader, UnityName) ? UnityName : null);

        // A shader may use such a name for a colour or a number (_Albedo often is one): reading that as a texture logs an error.
        static bool HasTexture(Shader shader, string name)
        {
            int index = shader != null ? shader.FindPropertyIndex(name) : -1;
            return index >= 0 && shader.GetPropertyType(index) == ShaderPropertyType.Texture;
        }

        static string Declared(Shader shader)
        {
            if (shader == null) return null;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
                if (shader.GetPropertyType(i) == ShaderPropertyType.Texture && (shader.GetPropertyFlags(i) & ShaderPropertyFlags.MainTexture) != 0)
                    return shader.GetPropertyName(i);
            return null;
        }
    }
}
