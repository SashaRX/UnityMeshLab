// PrepareHelp.cs — what a finding means: for each check of a prepare report, why it matters and
// how it is fixed. The Prepare tab draws it under a warning or an error (and draws the faces,
// edges or vertices in question on the model, FindingGeometry); a check without an entry has
// nothing to add to its message.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.MeshLab
{
    /// <summary>Why a finding matters and how it is fixed.</summary>
    internal readonly struct PrepareHint
    {
        internal PrepareHint(string why) { Why = why; }

        /// <summary>Why it matters and what fixes it.</summary>
        internal string Why { get; }
    }

    internal static class PrepareHelp
    {
        static readonly Dictionary<string, PrepareHint> Hints = new Dictionary<string, PrepareHint>
        {
            [ModelRequirements.NoLightmapUvCheck] = new PrepareHint(
                "Baked light needs a UV of its own, with no overlaps. Make it in UV2 Transfer, turn on the recipe's step 6 UV2, "
                + "or tick Generate Lightmap UVs in the model's import settings."),
            [ModelRequirements.LightmapUvCheck] = new PrepareHint(
                "In the lightmap the texels past the edge belong to another object, so light bleeds across. "
                + "The Fix step moves a small overshoot onto the edge; a larger one needs a new layout: Make Lightmap UVs in UV2 Transfer, or a fix in the 3D program."),
            [ModelRequirements.DegenerateFacesCheck] = new PrepareHint(
                "A face without area has no normal and no UV area: it breaks lightmap UVs, tangents and collision. "
                + "The Fix step removes it from a collision mesh, in the FBX; on a render mesh remove it in Cleanup or in the 3D program."),
            [ModelRequirements.TinyFacesCheck] = new PrepareHint(
                "A face this small renders as noise and gets no lightmap texel; usually a leftover of a boolean or a bevel. Merge or remove it."),
            [ModelRequirements.ShortEdgesCheck] = new PrepareHint(
                "An edge this short is usually two vertices meant to be one. Weld them in Cleanup or in the 3D program."),
            [ModelRequirements.UnusedVerticesCheck] = new PrepareHint(
                "Vertices no face uses only add to the mesh's size and bounds. Cleanup removes them."),
            [ModelRequirements.NonManifoldEdgesCheck] = new PrepareHint(
                "More than two faces share the edge: an inner face or a doubled surface, which LODs and lightmap UVs come out badly from. Remove the inner faces in the 3D program."),
            [ModelRequirements.FlippedNormalsCheck] = new PrepareHint(
                "The faces' normals point into the surface, so they are lit from behind and hidden from the front. Flip the faces or recalculate the normals in the 3D program."),
            [ModelRequirements.ConcaveFacesCheck] = new PrepareHint(
                "Each program cuts a concave polygon into triangles its own way, so the surface and its shading differ between the 3D program and Unity. Triangulate it before the export."),
            [ModelRequirements.ChannelsCheck] = new PrepareHint(
                "The texture UV, normals and tangents a static object is lit and textured through. Export them from the 3D program (Blender, Maya…), "
                + "or have Unity calculate the normals and tangents in the model's import settings."),
            [ModelRequirements.FiniteValuesCheck] = new PrepareHint(
                "A broken number (NaN or infinity) in a vertex breaks bounds, lighting and collision. Export the mesh again; Cleanup can drop the faces on such vertices."),
            [ModelRequirements.VertexLimitCheck] = new PrepareHint(
                "Past 65535 vertices the mesh needs 32-bit indices, which some platforms lack. Split the mesh or reduce it."),
            [ModelRequirements.LodChainCheck] = new PrepareHint(
                "Parts are paired into LODs by name: a part whose name differs between LODs (a typo, a stray prefix) reads as two parts, each missing a LOD. "
                + "Rename the objects alike, or make the missing LOD."),
            [ModelRequirements.LodTrianglesCheck] = new PrepareHint(
                "A LOD with as many triangles as the one before it saves nothing: usually the wrong mesh under its name. Reduce it, or drop it."),
            [ModelRequirements.LodRatioCheck] = new PrepareHint(
                "A LOD that keeps most of its triangles costs a switch for nothing. Reduce it further, or drop it."),
            [ModelRequirements.NamesCheck] = new PrepareHint("Mesh Lab pairs objects by name; give each object under one parent its own."),
            [ModelRequirements.ImportScaleCheck] = new PrepareHint(
                "A scaled import hides a file in the wrong units. Set Scale Factor 1 and Convert Units in the model's import settings, or in the recipe's preset (step 3)."),
            [ModelRequirements.UnitsCheck] = new PrepareHint(
                "Unity converts the units, so the model has the right size; files in metres keep one scale across all models. Convert to Metres in the recipe (step 2) converts the file and leaves the model in Unity as it is; or set the units in the 3D program's export."),
            [ModelRequirements.NodeScaleCheck] = new PrepareHint(
                "A scaled object skews colliders, lightmap density and anything placed under it; a negative scale mirrors the mesh. Apply (freeze) the transforms in the 3D program."),
            [ModelRequirements.SizeCheck] = new PrepareHint("A model this small or large is usually in the wrong units. Check the export scale."),
            [ModelRequirements.SmoothingCheck] = new PrepareHint(
                "Unity needs them only when it calculates the normals itself: without them it cannot tell hard edges from soft ones. Turn smoothing groups on in the 3D program's FBX export."),
        };

        /// <summary>The hint of a report line's check; false when there is none.</summary>
        internal static bool TryGet(string check, out PrepareHint hint) => Hints.TryGetValue(check ?? "", out hint);

        /// <summary>
        /// A report's lines as they are read, the worst level first. Warnings and errors of one check stand together, in the
        /// order they were found: what a check means is said once, under the <c>last</c> of its lines, not under each LOD's.
        /// </summary>
        internal static IEnumerable<(PrepareLine line, bool last)> ByCheck(IEnumerable<PrepareLine> lines)
            => lines.GroupBy(line => line.level).OrderByDescending(level => level.Key).SelectMany(level => level.Key < PrepareLevel.Warning
                ? level.Select(line => (line, true))
                : level.GroupBy(line => line.check).SelectMany(check => check.Select((line, i) => (line, i == check.Count() - 1))));

        // What stands between a node's path and its mesh's name in a subject, and what ends it. A name may hold an
        // apostrophe of its own, so a subject is read by these, never by counting its quotes.
        const string MeshNamed = "' (mesh '", MeshNamedEnd = "')";

        /// <summary>A line's subject: a node by its path below the root, with its <paramref name="mesh"/> where that has another name (null: none is said).</summary>
        internal static string Subject(string path, string mesh) => mesh == null ? $"'{path}'" : $"'{path}{MeshNamed}{mesh}{MeshNamedEnd}";

        /// <summary>
        /// The node a line's subject names, as a path below the root: the text in its
        /// quotes ('Seat_LOD0' (mesh 'Seat') → Seat_LOD0); null without quotes.
        /// </summary>
        internal static string SubjectPath(string subject)
        {
            if (string.IsNullOrEmpty(subject)) return null;
            int open = subject.IndexOf('\'');
            int close = subject.LastIndexOf(MeshNamed, StringComparison.Ordinal);
            if (close <= open) close = subject.LastIndexOf('\'');
            return close > open ? subject.Substring(open + 1, close - open - 1) : null;
        }

        /// <summary>The mesh a line's subject names beside its node ('Seat_LOD0' (mesh 'Seat') → Seat); null when it names none.</summary>
        internal static string SubjectMeshName(string subject)
        {
            if (string.IsNullOrEmpty(subject) || !subject.EndsWith(MeshNamedEnd, StringComparison.Ordinal)) return null;
            int at = subject.LastIndexOf(MeshNamed, StringComparison.Ordinal);
            int from = at + MeshNamed.Length, to = subject.Length - MeshNamedEnd.Length;
            return at >= 0 && to >= from ? subject.Substring(from, to - from) : null;
        }
    }
}
