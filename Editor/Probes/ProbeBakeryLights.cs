using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SashaRX.MeshLab
{
    // Bakery is optional: read its serialized components on the main thread without referencing its assemblies.
    internal static class ProbeBakeryLights
    {
        private const string PointType = "BakeryPointLight";
        private const string DirectType = "BakeryDirectLight";
        private const string MeshType = "BakeryLightMesh";
        private const string SkyType = "BakerySkyLight";

        internal static bool IsSource(Component component) => component != null && IsSourceName(component.GetType().Name);

        private static bool IsSourceName(string name) =>
            name == PointType || name == DirectType || name == MeshType || name == SkyType;

        internal static bool HasSourceBelow(GameObject root) => root.GetComponentsInChildren<MonoBehaviour>(true).Any(IsSource);

        private static IEnumerable<MonoBehaviour> Sources(Scene scene) =>
            Active(scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<MonoBehaviour>(false)));

        private static IEnumerable<MonoBehaviour> Active(IEnumerable<MonoBehaviour> components) =>
            components.Where(component => component != null && component.isActiveAndEnabled && IsSource(component));

        // All local sources of the opted-in baker, at their real position or emitting mesh's area-weighted centre. known: the
        // scene's sources read before (ProbeSceneObjects); null: the scene is walked for them.
        internal static List<(Transform owner, ProbeLamp lamp)> Local(Scene scene, Bounds region, ProbeSceneRules rules, IEnumerable<MonoBehaviour> known = null)
        {
            var lamps = new List<(Transform owner, ProbeLamp lamp)>();
            var reference = ProbeSceneCapture.ReferenceRoot(scene, rules);
            foreach (var component in known != null ? Active(known) : Sources(scene))
            {
                var transform = component.transform;
                if ((reference != null && transform.IsChildOf(reference)) || rules.IsIgnored(transform))
                    continue;
                if (!TryLocal(component, out var position, out var axis, out float reach))
                    continue;
                if (!region.Contains(position) || (rules.Areas != null && rules.Areas.InExcludedBox(position)))
                    continue;
                lamps.Add((transform, new ProbeLamp("Bakery: " + ProbeSceneCapture.PathOf(transform), position, axis, reach,
                    ProbeSceneCapture.FixtureRenderers(transform, rules))));
            }
            return lamps;
        }

        private static bool TryLocal(MonoBehaviour component, out Vector3 position, out Vector3 axis, out float reach)
        {
            var transform = component.transform;
            position = transform.position;
            axis = Vector3.down;
            reach = 0f;
            string type = component.GetType().Name;
            if (type != PointType && type != MeshType)
                return false;

            using var data = new SerializedObject(component);
            if (!ReadPositive(data, "intensity", out _) || !ReadPositive(data, "cutoff", out reach))
                return false;
            if (type == MeshType)
                return MeshAxis(transform, out position, out axis);
            axis = PointAxis(data, transform);
            return true;
        }

        private static Vector3 PointAxis(SerializedObject data, Transform transform)
        {
            string mode = EnumName(data, "projMode");
            switch (mode)
            {
                case "Cone":
                    return transform.forward;
                case "Cookie":
                    return HasAsset(data, "cookie") ? transform.forward : Vector3.down;
                case "IES":
                    if (HasAsset(data, "iesFile"))
                        return EnumName(data, "directionMode") == "PositiveZ" ? transform.forward : -transform.up;
                    return Vector3.down;
                default:
                    return Vector3.down; // Omni or a cubemap has no single axis, like Unity Point.
            }
        }

        // Use the emitting triangles rather than transform.forward: an arbitrarily rotated mesh need not face +Z.
        private static bool MeshAxis(Transform transform, out Vector3 position, out Vector3 axis)
        {
            position = transform.position;
            axis = Vector3.zero;
            if (!transform.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null)
                return false;
            var (vertices, indices) = ProbeMeshReader.ReadFlat(filter.sharedMesh);
            var matrix = transform.localToWorldMatrix;
            Vector3 weightedCentre = Vector3.zero, normal = Vector3.zero, largestCentre = position, largestNormal = Vector3.zero;
            float total = 0f, largest = 0f;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                Vector3 a = matrix.MultiplyPoint3x4(vertices[indices[i]]);
                Vector3 b = matrix.MultiplyPoint3x4(vertices[indices[i + 1]]);
                Vector3 c = matrix.MultiplyPoint3x4(vertices[indices[i + 2]]);
                var cross = Vector3.Cross(b - a, c - a);
                float area = cross.magnitude;
                if (area <= 1e-8f)
                    continue;
                var centre = (a + b + c) / 3f;
                weightedCentre += centre * area;
                // Bakery exports the local triangle normal through TransformDirection, not a world-space cross.
                // The area weight still comes from world geometry, including nonuniform and mirrored scale.
                var localNormal = Vector3.Cross(vertices[indices[i + 1]] - vertices[indices[i]], vertices[indices[i + 2]] - vertices[indices[i]]);
                var emittingNormal = transform.TransformDirection(localNormal.normalized) * area;
                normal += emittingNormal;
                total += area;
                if (area > largest)
                {
                    largest = area;
                    largestCentre = centre;
                    largestNormal = emittingNormal;
                }
            }
            if (total <= 0f)
                return false;
            // A non-planar mesh with opposing faces has no single normal: use its largest emitting triangle.
            bool coherent = normal.magnitude > total * .1f;
            position = coherent ? weightedCentre / total : largestCentre;
            axis = (coherent ? normal : largestNormal).normalized;
            return true;
        }

        // The outdoor solver models one sun. When enabled, take the brightest active Bakery directional source; Unity
        // remains the fallback. Shadow spread is a cone radius, mapped approximately to the solver's full angular width.
        internal static bool TrySun(Scene scene, ProbeSceneRules rules, out string name, out Vector3 toSun, out float angle)
        {
            name = null;
            toSun = Vector3.zero;
            angle = 0f;
            float brightest = 0f;
            var reference = ProbeSceneCapture.ReferenceRoot(scene, rules);
            foreach (var component in Sources(scene).Where(source => source.GetType().Name == DirectType))
            {
                var transform = component.transform;
                // A directional emitter illuminates the whole scene, independent of its position or Volume.
                if ((reference != null && transform.IsChildOf(reference)) || rules.IsIgnored(transform))
                    continue;
                using var data = new SerializedObject(component);
                if (!ReadPositive(data, "intensity", out float intensity) || intensity <= brightest)
                    continue;
                brightest = intensity;
                name = component.name;
                toSun = -component.transform.forward;
                float spread = ReadFloat(data, "shadowSpread");
                angle = float.IsNaN(spread) ? 0f : 2f * Mathf.Atan(Mathf.Clamp01(spread)) * Mathf.Rad2Deg;
            }
            return name != null;
        }

        private static bool ReadPositive(SerializedObject data, string field, out float value)
        {
            value = ReadFloat(data, field);
            return value > 0f && !float.IsInfinity(value);
        }

        private static float ReadFloat(SerializedObject data, string field)
        {
            var property = data.FindProperty(field);
            return property != null && property.propertyType == SerializedPropertyType.Float ? property.floatValue : 0f;
        }

        private static string EnumName(SerializedObject data, string field)
        {
            var property = data.FindProperty(field);
            if (property == null || property.propertyType != SerializedPropertyType.Enum)
                return "";
            int index = property.enumValueIndex;
            return index >= 0 && index < property.enumNames.Length ? property.enumNames[index] : "";
        }

        private static bool HasAsset(SerializedObject data, string field)
        {
            var property = data.FindProperty(field);
            return property != null && property.propertyType == SerializedPropertyType.ObjectReference && property.objectReferenceValue != null;
        }
    }
}
