// FoliageNormalsWords.cs — why a Foliage Normals run or save stopped, said to the user by the
// names of the tab's own fields and buttons: what the calculation throws names its variables.
// The labels such a sentence sends the user to stand here too, so that both change together.
using System;
using System.Collections.Generic;

namespace SashaRX.MeshLab
{
    internal static class FoliageNormalsWords
    {
        internal const string MakeNormals = "Make Leaf Normals";

        // The stages, as their rows are titled.
        internal const string ReadStage = "Read the Leaves", SpheresStage = "Spheres", ShapeStage = "Shape",
            SmoothStage = "Smooth the Shape", EvenOutStage = "Even Out the Shape", NormalsStage = "Leaf Normals";

        // The fields a sentence below sends the user to.
        internal const string LeavesAre = "Leaves are", CrownShape = "Crown shape", ChooseObjects = "Choose objects", Detail = "Detail", Softness = "Softness",
            SetByCount = "Set by count", SphereCount = "Sphere count", MostSpheres = "Most spheres", Spacing = "Spacing",
            OnVertices = "On vertices", InTriangleCentres = "In triangle centres", MergeCloser = "Merge closer than",
            SphereSize = "Sphere size", SizeVariation = "Size variation", SphereRoundness = "Sphere roundness",
            TriangleLimit = "Triangle limit", Strength = "Strength", ShrinkStep = "Shrink step", GrowStep = "Grow step",
            TriangleSize = "Triangle size", Slide = "Slide", Centre = "Centre", Radius = "Radius", Size = "Size, times",
            FarthestDistance = "Farthest distance", Blend = "Blend", RecalculateTangents = "Recalculate tangents",
            SoftenStrength = "Soften strength";

        // A part of the message, and the sentence in its place: the first that fits is taken.
        static readonly (string part, string words)[] Sentences =
        {
            ("Recapture", $"The plant changed since its leaves were read. Press {MakeNormals} again."),
            ("Build and transfer a current result first", $"There is no result for the plant as it is now. Press {MakeNormals}."),
            ("unavailable in Prefab Mode", "Apply to Scene does not work in Prefab Mode: open the object in a scene, or save into the FBX."),
            ("No selected static foliage triangles", $"No leaves found. Tick the leaf material under {LeavesAre}, and an object where {ChooseObjects} is on."),
            ("No selected vertices", $"No leaves found. Tick the leaf material under {LeavesAre}."),
            ("No non-degenerate foliage faces", "The faces taken as leaves have no area, so no shape can be built around them."),
            ("Select a scene or Prefab Mode root", "Select an object of the open scene or prefab, not a file in the Project window."),
            ("Primitive geometry budget", $"The spheres need too much memory. Lower {SphereCount} (or raise {Spacing}) under {SpheresStage}, or set {SphereRoundness} to 0 under {ShapeStage}."),
            ("cannot cover every island", $"The leaves are in more separate pieces than there are spheres. Turn {SetByCount} on, or raise {MostSpheres}, under {SpheresStage}."),
            ("Scatter exceeds one million", $"Too many places for spheres. Raise {Spacing} under {SpheresStage}."),
            ("Scatter candidate budget", $"Too many places for spheres. Raise {Spacing}, or turn {OnVertices} and {InTriangleCentres} off, under {SpheresStage}."),
            ("Voxel envelope bounds exceed", $"The shape came out too far from its spheres. Raise {Detail}, or {SphereSize} under {SpheresStage}."),
            ("Proxy triangle budget exceeded", $"The shape needs more triangles than the limit. Lower {Detail}, or raise {TriangleLimit} under {ShapeStage}."),
            ("half its volume", $"Smoothing changed the shape too much. Lower {Softness}, or {Strength} under {SmoothStage}."),
            ("Smoothing inverted", $"Smoothing turned the shape inside out. Lower {Softness}, or {Strength} under {SmoothStage}."),
            ("Taubin compensation", $"{GrowStep} must be at least as large as {ShrinkStep} (under {SmoothStage}, Fine-tuning)."),
            ("Proxy remesh triangle budget", $"Evening out needs too many triangles. Raise {TriangleSize} under {EvenOutStage}, or lower {Detail}."),
            ("Proxy remesh component volume", $"Evening out changed the shape too much. Lower {TriangleSize} or {Slide} under {EvenOutStage}, or turn that stage off."),
            ("Proxy remesh deviates", $"Evening out moved the shape too far. Lower {TriangleSize} or {Slide} under {EvenOutStage}, or turn that stage off."),
            ("Proxy remesh", $"Evening out broke the shape. Change {TriangleSize} under {EvenOutStage}, or turn that stage off."),
            ("remesh edit", $"Evening out broke the shape. Change {TriangleSize} under {EvenOutStage}, or turn that stage off."),
            ("Shape proxy has degenerate", $"The shape has no inside. Change its {Centre} or size under {ShapeStage}."),
            ("Proxy center and rotation must be finite", $"{Centre} and Rotation under {ShapeStage} must be numbers."),
            ("Object bounding box", "The plant has no size to fit a shape to."),
            ("Proxy fit has no finite", "The leaves have no size to fit a shape to."),
            ("closed and manifold", $"No closed shape came out. Raise {SphereSize} under {SpheresStage}, or change {Detail}."),
            ("malformed foliage proxy", $"No shape came out. Raise {SphereSize} under {SpheresStage}, or change {Detail}."),
            ("no finite enclosed volume", $"A part of the shape has no volume. Raise {SphereSize} under {SpheresStage}, or change {Detail}."),
            ("No normals transferred", $"No leaf is near enough to the shape. Raise {FarthestDistance} under {NormalsStage}, or set it to 0."),
            ("requires authored normals", "The mesh has no normals. Set Normals to Import or Calculate in the model's import settings, then press " + MakeNormals + " again."),
            ("Additional vertex streams", "An object keeps vertex data of its own beside its mesh (Additional Vertex Streams, often painted colours): it would be lost. Remove it from the Mesh Renderer first."),
            ("Float32 normals", "The mesh keeps its normals in a packed format that cannot be written back unchanged. Turn Vertex Compression off for normals in the Player settings."),
            ("Float32 tangents", $"The mesh keeps its tangents in a packed format. Turn {RecalculateTangents} off under {NormalsStage}."),
            ("skin/blend shape channels", "This mesh has bones or blend shapes and cannot be read. Turn Read/Write on in the model's import settings, or use a mesh without them."),
            ("instanced with different foliage selections", "One mesh is used by several objects, and different parts of it are ticked as leaves. Tick the same leaves on each of them, or save them one after another."),
            ("preflight failed", "Nothing was written: the FBX and the result do not match. The Console names the mesh."),
        };

        // A field of the settings by the name on the screen.
        static readonly (string field, string label)[] Fields =
        {
            (nameof(FoliageNormalsSettings.maxTransferDistance), FarthestDistance),
            (nameof(FoliageNormalsSettings.transferBlend), Blend),
            (nameof(FoliageNormalsSettings.normalRelaxStrength), SoftenStrength),
            (nameof(FoliageNormalsSettings.proxyRadiusScale), Size),
            (nameof(FoliageNormalsSettings.proxyRadius), Radius),
            (nameof(FoliageNormalsSettings.sampleSpacing), Spacing),
            (nameof(FoliageNormalsSettings.radiusMultiplier), SphereSize),
            (nameof(FoliageNormalsSettings.sampleRadiusVariation), SizeVariation),
            (nameof(FoliageNormalsSettings.dedupSpacingFraction), MergeCloser),
            (nameof(FoliageNormalsSettings.smoothingStrength), Strength),
            (nameof(FoliageNormalsSettings.lambda), ShrinkStep),
            (nameof(FoliageNormalsSettings.mu), GrowStep),
            (nameof(FoliageNormalsSettings.remeshEdgeLength), TriangleSize),
            (nameof(FoliageNormalsSettings.remeshRelaxation), Slide),
        };

        /// <summary>Why the shape was not evened out, and what the leaves read instead.</summary>
        internal static string NotEvened(string message) => $"{Failure(message)} The leaves take their direction from the smoothed shape.";

        const string OutOfRange = " must be finite and between ";

        /// <summary>What stopped a run or a save, in the user's words; a message this table does not know as it is.</summary>
        internal static string Failure(string message)
        {
            if (string.IsNullOrEmpty(message)) return message;
            if (FieldOutOfRange(message) is string field) return field;
            if (SharedName(message) is string shared) return shared;
            if (UnmatchedSubmeshes(message) is string unmatched) return unmatched;
            foreach (var (part, words) in Sentences)
                if (message.IndexOf(part, StringComparison.Ordinal) >= 0) return words;
            return message;
        }

        // "mu must be finite and between -0.65 and -0.001."
        static string FieldOutOfRange(string message)
        {
            int at = message.IndexOf(OutOfRange, StringComparison.Ordinal);
            if (at < 0) return null;
            string name = message.Substring(0, at);
            foreach (var (field, label) in Fields)
                if (field == name) return $"{label} must be between {message.Substring(at + OutOfRange.Length)}";
            return null;
        }

        // "Ambiguous foliage LOD siblings for Oak_LOD1. Use distinct mesh family names."
        static string SharedName(string message)
        {
            if (message.IndexOf("Use distinct mesh family names", StringComparison.Ordinal) < 0) return null;
            return $"The LODs of '{Between(message, " for ", ". Use")}' cannot be told apart: several objects of one LOD share a name. Give each its own name.";
        }

        // "Cannot match selected submeshes from A to B: selected and excluded faces need distinct material references."
        static string UnmatchedSubmeshes(string message)
        {
            if (!message.StartsWith("Cannot match selected submeshes", StringComparison.Ordinal)) return null;
            return $"The leaves ticked in '{Between(message, " from ", " to ")}' cannot be found in '{Between(message, " to ", ":")}': " +
                "leaves and wood need materials of their own to be followed from LOD to LOD.";
        }

        static string Between(string text, string from, string to)
        {
            int start = text.IndexOf(from, StringComparison.Ordinal);
            if (start < 0) return "";
            start += from.Length;
            int end = text.IndexOf(to, start, StringComparison.Ordinal);
            return end < 0 ? text.Substring(start) : text.Substring(start, end - start);
        }

        /// <summary>
        /// Why a save into the models' FBX files stopped at <paramref name="file"/>, and what it left: nothing, or the new
        /// normals in the files of <paramref name="left"/>, which could not be put back.
        /// </summary>
        internal static string OverwriteStopped(string file, IReadOnlyCollection<string> left)
        {
            string stopped = $"{file} could not be written or imported (the Console says why), ";
            if (left.Count == 0) return stopped + "so nothing is saved: every file is as it was before.";
            return stopped + "and " + NotTakenBack(left);
        }

        static string NotTakenBack(IReadOnlyCollection<string> left)
        {
            string they = left.Count == 1 ? "It holds" : "They hold", them = left.Count == 1 ? "it" : "them";
            return $"the save could not be taken back from {string.Join(", ", left)}. {they} the new normals: reimport {them} once the cause is fixed.";
        }

        /// <summary>What a cancelled save left on disk. <paramref name="left"/>: the files that could not be put back; <paramref name="created"/>: the new ones that could not be deleted.</summary>
        internal static string SaveCancelled(IReadOnlyCollection<string> left, IReadOnlyCollection<string> created)
        {
            if (left.Count > 0) return "The save was cancelled, but " + NotTakenBack(left);
            if (created.Count == 0) return "The save was cancelled: every file is as it was before.";
            return $"The save was cancelled, but {string.Join(", ", created)} could not be deleted (the Console says why): delete {(created.Count == 1 ? "it" : "them")} by hand.";
        }

        /// <summary>A save that stopped after a file was imported: its message, and that the result went with it.</summary>
        internal static string ResultDropped(string stopped) => $"{stopped} The result was dropped: press {MakeNormals} again before the next save.";

        /// <summary>"3 LODs", or "1 mesh" for a plant without levels.</summary>
        internal static string Levels(int levels, int meshes)
        {
            if (levels > 1) return UiNumber.Count(levels) + " LODs";
            return meshes == 1 ? "1 mesh" : UiNumber.Count(meshes) + " meshes";
        }
    }
}
