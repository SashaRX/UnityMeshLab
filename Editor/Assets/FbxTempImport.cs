using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Presets;

namespace SashaRX.MeshLab
{
    /// <summary>
    /// A temporary model copy imported once with the settings it needs: its .meta, the source's with a new
    /// GUID and those settings set, is written beside it before the first import, so Unity (and every other
    /// postprocessor in the project) imports it once instead of once as found and again with the settings.
    /// A .meta whose fields could not be set is caught after the import and the copy imported again, as before.
    /// </summary>
    internal static class FbxTempImport
    {
        /// <summary>What a temporary import needs beyond the source's settings.</summary>
        internal struct Needs
        {
            /// <summary>Positions at full precision.</summary>
            public bool uncompressed;
            /// <summary>No lightmap UVs generated (the copy's own corners are read).</summary>
            public bool noSecondaryUv;
            /// <summary>The cameras and lights the source's import has.</summary>
            public bool viewpoints;
            /// <summary>
            /// The file's animation, cut into clips as the source's settings say, with every key: compression drops keys by
            /// the values' size, which rounds in another place in another unit. Imported also where the source leaves it out.
            /// </summary>
            public bool animation;
        }

        /// <summary>
        /// Imports the model file at <paramref name="tempPath"/> (an Assets path not yet imported) with the
        /// settings of <paramref name="sourcePath"/>, readable, without materials, colliders, cameras,
        /// lights or constraints, without animation and visibility unless <paramref name="needs"/> says so. Returns its importer. The caller keeps the
        /// path out of the sidecar replay.
        /// </summary>
        /// The copy is imported a second time only when a setting its meshes depend on (readable, uncompressed, no
        /// lightmap UVs) did not take because the .meta could not carry it. One the .meta carried and the import still
        /// lacks was changed by a postprocessor of the project, which would change it again: another import costs as
        /// much as the first and changes nothing. A setting that only makes the import lighter never asks for another.
        /// <paramref name="phase"/>, when given, names the import in the save's timing line (<see cref="FbxSavePhases"/>), a
        /// second import as "again".
        internal static ModelImporter Import(string tempPath, string sourcePath, Needs needs, string phase = null)
        {
            var carried = new HashSet<string>(StringComparer.Ordinal);
            bool metaWritten = WriteMeta(sourcePath, tempPath, needs, carried);
            if (needs.animation && !metaWritten)
                throw new InvalidOperationException("the source's animation import settings could not be copied");
            ModelImportPass.Run("Unity's import of a temporary copy", 1, () =>
            {
                // One refresh: the copies read before this one go, their folder comes in with the first.
                FbxTempFolder.DeleteSpent();
                if (FbxTempFolder.Contains(tempPath) && !AssetDatabase.IsValidFolder(FbxTempFolder.Folder))
                    AssetDatabase.ImportAsset(FbxTempFolder.Folder);
                AssetDatabase.ImportAsset(tempPath, ImportAssetOptions.ForceSynchronousImport);
            });
            if (phase != null) FbxSavePhases.Mark(phase);
            var importer = AssetImporter.GetAtPath(tempPath) as ModelImporter
                ?? throw new InvalidOperationException($"The temporary copy '{tempPath}' did not import as a model.");
            var unsettled = Unsettled(importer, needs);
            if (unsettled.Count == 0) return importer;
            if (metaWritten && unsettled.All(carried.Contains))
            {
                NoteForced(sourcePath, unsettled);
                return importer;
            }

            // The .meta did not carry the settings (none written, or a field not found): set them and import again.
            if (!metaWritten && AssetImporter.GetAtPath(sourcePath) is ModelImporter source) CopySettings(source, importer);
            Apply(importer, needs);
            UiJob.UnityCall("Unity's import of a temporary copy, again");
            using (ModelImportPass.InEditor()) importer.SaveAndReimport();
            if (phase != null) FbxSavePhases.Mark(phase + " again");
            UvtLog.Verbose($"[FBX Export] '{tempPath}' imported twice: its settings ({string.Join(", ", unsettled)}) could not be written before the import.");
            return importer;
        }

        /// <summary>Gives <paramref name="to"/> the import settings of <paramref name="from"/>; the caller writes them.</summary>
        internal static void CopySettings(ModelImporter from, ModelImporter to)
        {
            var preset = new Preset(from);
            try { preset.ApplyTo(to); }
            finally { UnityEngine.Object.DestroyImmediate(preset); }
        }

        // The settings the copy's meshes depend on that the import does not have.
        static List<string> Unsettled(ModelImporter importer, Needs needs)
        {
            var unsettled = new List<string>();
            if (!importer.isReadable) unsettled.Add("isReadable");
            if (needs.uncompressed && importer.meshCompression != ModelImporterMeshCompression.Off) unsettled.Add("meshCompression");
            if (needs.noSecondaryUv && importer.generateSecondaryUV) unsettled.Add("generateSecondaryUV");
            if (needs.animation && !importer.importAnimation) unsettled.Add("importAnimation");
            if (needs.animation && importer.animationType == ModelImporterAnimationType.None) unsettled.Add("animationType");
            if (needs.animation && importer.animationCompression != ModelImporterAnimationCompression.Off) unsettled.Add("animationCompression");
            return unsettled;
        }

        static readonly HashSet<string> forcedNoted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Said once a session per model: the save goes on with the import as the project's postprocessors made it.
        static void NoteForced(string sourcePath, List<string> unsettled)
        {
            if (!forcedNoted.Add(sourcePath)) return;
            UvtLog.Info($"[FBX Export] '{Path.GetFileName(sourcePath)}': a postprocessor of the project sets {string.Join(", ", unsettled)} " +
                "on the temporary copy against its .meta; the copy is not imported again for it.");
        }

        static void Apply(ModelImporter importer, Needs needs)
        {
            importer.isReadable = true;
            importer.importAnimation = needs.animation;
            if (needs.animation)
            {
                if (importer.animationType == ModelImporterAnimationType.None) importer.animationType = ModelImporterAnimationType.Generic;
                importer.animationCompression = ModelImporterAnimationCompression.Off;
            }
            importer.materialImportMode = ModelImporterMaterialImportMode.None;
            importer.addCollider = false;
            if (!needs.viewpoints) importer.importCameras = importer.importLights = false;
            if (!needs.animation) importer.importVisibility = false;
            importer.importConstraints = false;
            if (needs.uncompressed) importer.meshCompression = ModelImporterMeshCompression.Off;
            if (needs.noSecondaryUv) importer.generateSecondaryUV = false;
        }

        /// <summary>
        /// The source's .meta with a new GUID and the needed fields set, written beside the copy. False (nothing
        /// written) when the source has none or its GUID line is not found; a field not found is left as it is.
        /// </summary>
        static bool WriteMeta(string sourcePath, string tempPath, Needs needs, HashSet<string> carried)
        {
            string sourceMeta = Path.GetFullPath(sourcePath + ".meta");
            string targetMeta = Path.GetFullPath(tempPath + ".meta");
            if (!File.Exists(sourceMeta) || File.Exists(targetMeta)) return false;
            string text = MetaText(File.ReadAllText(sourceMeta), needs, Guid.NewGuid().ToString("N"), carried);
            if (text == null) return false;
            // The copy and its .meta are temporary; WholeFile is for the files the user keeps.
            File.WriteAllText(targetMeta, text);
            return true;
        }

        /// <summary>
        /// <paramref name="sourceMeta"/> with <paramref name="guid"/> and the fields of <paramref name="needs"/> set (a field
        /// not found left as it is); null when it has no one top-level GUID line. <paramref name="carried"/>, when given,
        /// gets the fields set.
        /// </summary>
        internal static string MetaText(string sourceMeta, Needs needs, string guid, HashSet<string> carried = null)
        {
            string text = Field(sourceMeta, "guid", guid, topLevel: true);
            if (text == null) return null;
            void Set(string key, string value)
            {
                string changed = Field(text, key, value);
                if (changed == null) return;
                text = changed;
                carried?.Add(key);
            }
            Set("isReadable", "1");
            Set("importAnimation", needs.animation ? "1" : "0");
            if (needs.animation)
            {
                Set("animationCompression", "0");
                // A rig of None plays nothing: Generic does.
                if (Field(text, "animationType", "0") == text) Set("animationType", "2");
            }
            Set("materialImportMode", "0");
            // Lighter: nothing of these reaches the copy's meshes.
            Set("addColliders", "0");
            if (!needs.viewpoints)
            {
                Set("importCameras", "0");
                Set("importLights", "0");
            }
            if (!needs.animation) Set("importVisibility", "0");
            Set("importConstraints", "0");
            if (needs.uncompressed) Set("meshCompression", "0");
            if (needs.noSecondaryUv) Set("generateSecondaryUV", "0");
            return text;
        }

        /// <summary>The text with the one line of <paramref name="key"/> set to <paramref name="value"/>; null when not exactly one.</summary>
        static string Field(string text, string key, string value, bool topLevel = false)
        {
            string indent = topLevel ? "" : @"[ \t]+";
            var pattern = new Regex($@"^({indent}{Regex.Escape(key)}:)[^\r\n]*", RegexOptions.Multiline, TimeSpan.FromSeconds(1));
            var matches = pattern.Matches(text);
            if (matches.Count != 1) return null;
            var match = matches[0];
            return text.Substring(0, match.Index) + match.Groups[1].Value + " " + value + text.Substring(match.Index + match.Length);
        }
    }
}
