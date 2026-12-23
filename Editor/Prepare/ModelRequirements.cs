// ModelRequirements.cs — what a model must satisfy, and how hard: each check is Off, a
// Warning (shown, Apply runs) or an Error (blocks Apply). Serializable so a recipe can
// carry its own set; Default is the static-prop rule set.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    /// <summary>How a failed requirement is reported.</summary>
    internal enum RequirementLevel { Off, Warning, Error }

    [Serializable]
    internal sealed class ModelRequirements
    {
        // ── Geometry ──

        /// <summary>NaN or infinity in a position, normal, tangent or UV.</summary>
        public RequirementLevel finiteValues = RequirementLevel.Error;

        /// <summary>A face with a zero-length edge or no area (its height under a millionth of its longest edge).</summary>
        public RequirementLevel degenerateFaces = RequirementLevel.Error;

        /// <summary>A vertex in no face.</summary>
        public RequirementLevel unusedVertices = RequirementLevel.Warning;

        /// <summary>An edge (by position) shared by more than two faces.</summary>
        public RequirementLevel nonManifoldEdges = RequirementLevel.Warning;

        /// <summary>A face whose three vertex normals all point against its winding.</summary>
        public RequirementLevel flippedNormals = RequirementLevel.Warning;

        /// <summary>A face with an area of at most <see cref="maxFaceArea"/> square metres (one with no area is a degenerate face).</summary>
        public RequirementLevel smallFaces = RequirementLevel.Warning;
        public float maxFaceArea = 1e-8f;

        /// <summary>An edge at most <see cref="maxEdgeLength"/> metres long.</summary>
        public RequirementLevel shortEdges = RequirementLevel.Warning;
        public float maxEdgeLength = 1e-4f;

        /// <summary>A polygon of the FBX (four corners or more) that is concave: it triangulates unevenly.</summary>
        public RequirementLevel concaveFaces = RequirementLevel.Warning;

        // ── Channels (render meshes; collision meshes need none) ──

        /// <summary>The level of a missing required channel below.</summary>
        public RequirementLevel channels = RequirementLevel.Error;
        public bool requireUv0 = true;
        /// <summary>Whether a mesh needs a lightmap UV at all; a missing one is reported at <see cref="missingLightmapUv"/>.</summary>
        public bool requireLightmapUv = true;
        public bool requireNormals = true;
        public bool requireTangents = true;

        /// <summary>A render mesh without a lightmap UV (UV1): Mesh Lab or the importer can make it, so it is no error by itself.</summary>
        public RequirementLevel missingLightmapUv = RequirementLevel.Warning;

        /// <summary>A lightmap UV (UV1) outside [0,1]: it samples another island's texels.</summary>
        public RequirementLevel lightmapInsideUnit = RequirementLevel.Error;

        // ── File: import settings, units, scale, smoothing ──

        /// <summary>The importer's Scale Factor at 1 and Convert Units on.</summary>
        public RequirementLevel importScale = RequirementLevel.Error;

        /// <summary>The file in metres (the importer's file scale is 1). A warning: Unity converts the units of a file.</summary>
        public RequirementLevel fileUnits = RequirementLevel.Warning;

        /// <summary>Every node at scale 1 (an asset's root too); a negative scale mirrors.</summary>
        public RequirementLevel nodeScale = RequirementLevel.Error;

        /// <summary>The model's largest extent between <see cref="minSize"/> and <see cref="maxSize"/> metres: outside, the units are likely wrong.</summary>
        public RequirementLevel modelSize = RequirementLevel.Warning;
        public float minSize = 0.01f;
        public float maxSize = 200f;

        /// <summary>Each render mesh of an FBX carries smoothing groups. A warning: the file's normals import without them.</summary>
        public RequirementLevel smoothingGroups = RequirementLevel.Warning;

        // ── LODs, limits, names ──

        /// <summary>A render mesh with more than <see cref="maxVertices"/> vertices (65535: 16-bit indices).</summary>
        public RequirementLevel vertexLimit = RequirementLevel.Error;
        public int maxVertices = 65535;

        /// <summary>A part's LOD with at least as many triangles as the LOD before it.</summary>
        public RequirementLevel lodReduction = RequirementLevel.Error;

        /// <summary>A part's LOD keeping more than <see cref="maxLodRatio"/> of the triangles of the LOD before it.</summary>
        public RequirementLevel lodRatio = RequirementLevel.Warning;
        public float maxLodRatio = .8f;

        /// <summary>A part missing a LOD level that it or another part has, or a LOD past the eight a LODGroup holds.</summary>
        public RequirementLevel lodChain = RequirementLevel.Warning;

        /// <summary>Sibling nodes with one name: steps that pair nodes by name cannot tell them apart.</summary>
        public RequirementLevel duplicateNames = RequirementLevel.Warning;

        /// <summary>
        /// The checks that are on, a line per group ("Geometry: finite values, degenerate faces
        /// (error); unused vertices (warning)"): what a model that passes was checked for.
        /// Without a model's file (<paramref name="file"/> false: a prefab or scene object not
        /// made from one) the checks that read the file are left out; smoothing groups are read
        /// from an FBX only (<paramref name="fbx"/>), and its concave polygons only where the
        /// FBX SDK is there to read them (<paramref name="polygons"/>).
        /// </summary>
        internal IReadOnlyList<string> Checked(bool file = true, bool fbx = true, bool polygons = true)
        {
            var off = RequirementLevel.Off;
            var channelNames = new List<string>();
            if (requireUv0) channelNames.Add("UV0");
            if (requireNormals) channelNames.Add("normals");
            if (requireTangents) channelNames.Add("tangents");
            var lines = new List<string>();
            Group(lines, "Geometry", ("finite values", finiteValues), ("degenerate faces", degenerateFaces), ("unused vertices", unusedVertices),
                ("non-manifold edges", nonManifoldEdges), ("flipped normals", flippedNormals), ("tiny faces", smallFaces),
                ("short edges", shortEdges), ("concave polygons", file && fbx && polygons ? concaveFaces : off));
            Group(lines, "Channels", (channelNames.Count > 0 ? "has " + string.Join(", ", channelNames) : null, channels),
                ("has a lightmap UV", MissingLightmapUv), ("lightmap UV inside [0,1]", lightmapInsideUnit));
            Group(lines, file ? "File" : "Scale", ("import scale", file ? importScale : off), ("units", file ? fileUnits : off),
                ("node scale", nodeScale), ("size", modelSize), ("smoothing groups", file && fbx ? smoothingGroups : off));
            Group(lines, "LODs and names", ("vertex limit", vertexLimit), ("LOD reduction", lodReduction), ("LOD ratio", lodRatio),
                ("LOD chain", lodChain), ("duplicate names", duplicateNames));
            return lines;
        }

        // "Geometry: a, b (error); c (warning)"; nothing when every check of the group is off.
        static void Group(List<string> lines, string name, params (string check, RequirementLevel level)[] checks)
        {
            var parts = new List<string>();
            foreach (var level in new[] { RequirementLevel.Error, RequirementLevel.Warning })
            {
                var names = new List<string>();
                foreach (var (check, at) in checks)
                    if (at == level && check != null) names.Add(check);
                if (names.Count > 0) parts.Add($"{string.Join(", ", names)} ({(level == RequirementLevel.Error ? "error" : "warning")})");
            }
            if (parts.Count > 0) lines.Add($"{name}: {string.Join("; ", parts)}");
        }

        internal static ModelRequirements Default => new ModelRequirements();

        /// <summary>How a missing lightmap UV is reported: Off where the meshes need none.</summary>
        internal RequirementLevel MissingLightmapUv
        {
            get => requireLightmapUv ? missingLightmapUv : RequirementLevel.Off;
            set { requireLightmapUv = value != RequirementLevel.Off; missingLightmapUv = value; }
        }

        // ── The checks by the names a report and the settings give them: a name for each, so that a finding leads to its row ──

        internal const string FiniteValuesCheck = "Finite values";
        internal const string DegenerateFacesCheck = "Degenerate faces";
        internal const string UnusedVerticesCheck = "Unused vertices";
        internal const string NonManifoldEdgesCheck = "Non-manifold edges";
        internal const string FlippedNormalsCheck = "Flipped normals";
        internal const string TinyFacesCheck = "Tiny faces";
        internal const string ShortEdgesCheck = "Short edges";
        internal const string ConcaveFacesCheck = "Concave faces";
        internal const string VertexLimitCheck = "Vertex limit";
        internal const string ChannelsCheck = "Channels";
        internal const string NoLightmapUvCheck = "Missing lightmap UV";
        internal const string LightmapUvCheck = "Lightmap UV outside [0,1]";
        internal const string ImportScaleCheck = "Import scale";
        internal const string UnitsCheck = "Units";
        internal const string NodeScaleCheck = "Node scale";
        internal const string SizeCheck = "Size";
        internal const string SmoothingCheck = "Smoothing groups";
        internal const string LodChainCheck = "LOD chain";
        internal const string LodTrianglesCheck = "LOD not reduced";
        internal const string LodRatioCheck = "LOD reduced too little";
        internal const string NamesCheck = "Names";

        /// <summary>One check as the settings list it: its name, its level, the limit it holds to.</summary>
        internal sealed class Row
        {
            /// <summary>The heading it stands under.</summary>
            internal string Heading { get; }

            /// <summary>Its name in the settings, and on a report's line (<see cref="PrepareLine.check"/>).</summary>
            internal string Check { get; }

            internal Func<ModelRequirements, RequirementLevel> Get { get; }
            internal Action<ModelRequirements, RequirementLevel> Set { get; }

            /// <summary>The numbers the check holds to, with their units.</summary>
            internal IReadOnlyList<Limit> Limits { get; }

            internal Row(string heading, string check, Func<ModelRequirements, RequirementLevel> get,
                Action<ModelRequirements, RequirementLevel> set, params Limit[] limits)
            {
                Heading = heading; Check = check; Get = get; Set = set; Limits = limits;
            }
        }

        /// <summary>A number a check holds to, in the unit the settings show it in.</summary>
        internal sealed class Limit
        {
            internal string Label { get; }
            internal string Tooltip { get; }
            internal bool Whole { get; }
            internal Func<ModelRequirements, float> Get { get; }
            internal Action<ModelRequirements, float> Set { get; }

            internal Limit(string label, string tooltip, Func<ModelRequirements, float> get, Action<ModelRequirements, float> set, bool whole = false)
            {
                Label = label; Tooltip = tooltip; Get = get; Set = set; Whole = whole;
            }
        }

        internal const string MeshGroup = "Mesh", ChannelsGroup = "UVs and Channels", FileGroup = "File and Scale", LodGroup = "LODs";

        // Lengths in the settings are millimetres and areas square millimetres: 1e-08 m² says nothing to a reader.
        const float Millimetres = 1e3f, SquareMillimetres = 1e6f;

        /// <summary>Every check in the order of the settings, by group.</summary>
        internal static readonly IReadOnlyList<Row> Rows = new[]
        {
            new Row(MeshGroup, FiniteValuesCheck, r => r.finiteValues, (r, v) => r.finiteValues = v),
            new Row(MeshGroup, DegenerateFacesCheck, r => r.degenerateFaces, (r, v) => r.degenerateFaces = v),
            new Row(MeshGroup, TinyFacesCheck, r => r.smallFaces, (r, v) => r.smallFaces = v,
                new Limit("Up to, mm²", "A face with at most this area, in square millimetres, is reported.",
                    r => r.maxFaceArea * SquareMillimetres, (r, v) => r.maxFaceArea = Math.Max(0f, v) / SquareMillimetres)),
            new Row(MeshGroup, ShortEdgesCheck, r => r.shortEdges, (r, v) => r.shortEdges = v,
                new Limit("Up to, mm", "An edge at most this long, in millimetres, is reported.",
                    r => r.maxEdgeLength * Millimetres, (r, v) => r.maxEdgeLength = Math.Max(0f, v) / Millimetres)),
            new Row(MeshGroup, UnusedVerticesCheck, r => r.unusedVertices, (r, v) => r.unusedVertices = v),
            new Row(MeshGroup, NonManifoldEdgesCheck, r => r.nonManifoldEdges, (r, v) => r.nonManifoldEdges = v),
            new Row(MeshGroup, FlippedNormalsCheck, r => r.flippedNormals, (r, v) => r.flippedNormals = v),
            new Row(MeshGroup, ConcaveFacesCheck, r => r.concaveFaces, (r, v) => r.concaveFaces = v),
            new Row(MeshGroup, VertexLimitCheck, r => r.vertexLimit, (r, v) => r.vertexLimit = v,
                new Limit("At most, vertices", "A mesh with more vertices is reported. 65535 is what 16-bit indices reach.",
                    r => r.maxVertices, (r, v) => r.maxVertices = Math.Max(0, (int)v), whole: true)),

            new Row(ChannelsGroup, ChannelsCheck, r => r.channels, (r, v) => r.channels = v),
            new Row(ChannelsGroup, NoLightmapUvCheck, r => r.MissingLightmapUv, (r, v) => r.MissingLightmapUv = v),
            new Row(ChannelsGroup, LightmapUvCheck, r => r.lightmapInsideUnit, (r, v) => r.lightmapInsideUnit = v),

            new Row(FileGroup, ImportScaleCheck, r => r.importScale, (r, v) => r.importScale = v),
            new Row(FileGroup, UnitsCheck, r => r.fileUnits, (r, v) => r.fileUnits = v),
            new Row(FileGroup, NodeScaleCheck, r => r.nodeScale, (r, v) => r.nodeScale = v),
            new Row(FileGroup, SizeCheck, r => r.modelSize, (r, v) => r.modelSize = v,
                new Limit("From, m", "A model smaller than this, in metres along its longest side, is reported.", r => r.minSize, (r, v) => r.minSize = Math.Max(0f, v)),
                new Limit("To, m", "A model larger than this, in metres along its longest side, is reported.", r => r.maxSize, (r, v) => r.maxSize = Math.Max(0f, v))),
            new Row(FileGroup, SmoothingCheck, r => r.smoothingGroups, (r, v) => r.smoothingGroups = v),
            new Row(FileGroup, NamesCheck, r => r.duplicateNames, (r, v) => r.duplicateNames = v),

            new Row(LodGroup, LodChainCheck, r => r.lodChain, (r, v) => r.lodChain = v),
            new Row(LodGroup, LodTrianglesCheck, r => r.lodReduction, (r, v) => r.lodReduction = v),
            new Row(LodGroup, LodRatioCheck, r => r.lodRatio, (r, v) => r.lodRatio = v,
                new Limit("Keeps at most, %", "A LOD that keeps more than this share of the triangles of the LOD before it is reported.",
                    r => r.maxLodRatio * 100f, (r, v) => r.maxLodRatio = Math.Min(Math.Max(0f, v), 100f) / 100f)),
        };

        /// <summary>The row a finding of <paramref name="check"/> comes from; null for one that is no requirement (a mesh that could not be read).</summary>
        internal static Row RowOf(string check) => Rows.FirstOrDefault(row => row.Check == check);
    }
}
