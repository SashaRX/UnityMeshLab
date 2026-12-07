using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>Finds this package's compute shaders by name wherever the package is installed.</summary>
    internal static class ComputeShaders
    {
        public static ComputeShader Find(string name)
        {
            // 1. Editor default resources (user may have copied it there).
            var cs = (ComputeShader)EditorGUIUtility.Load(name + ".compute");
            if (cs != null) return cs;
            // 2. AssetDatabase search by type + name.
            foreach (var guid in AssetDatabase.FindAssets($"t:ComputeShader {name}"))
            {
                cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(AssetDatabase.GUIDToAssetPath(guid));
                if (cs != null) return cs;
            }
            // 3. In the Shaders folder of the package that holds MeshGeometry.cs (UPM packages outside Assets), looked for in
            // each folder above the script, however deep it sits.
            foreach (var guid in AssetDatabase.FindAssets("t:Script MeshGeometry"))
            {
                string dir = System.IO.Path.GetDirectoryName(AssetDatabase.GUIDToAssetPath(guid));
                for (int up = 0; up < 4 && !string.IsNullOrEmpty(dir); up++, dir = System.IO.Path.GetDirectoryName(dir))
                {
                    cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(dir.Replace('\\', '/') + "/Shaders/" + name + ".compute");
                    if (cs != null) return cs;
                }
            }
            return null;
        }
    }
}
