using System;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Presets;

namespace SashaRX.UnityMeshLab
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
        }

        /// <summary>
        /// Imports the model file at <paramref name="tempPath"/> (an Assets path not yet imported) with the
        /// settings of <paramref name="sourcePath"/>, readable, without animation or materials, and
        /// <paramref name="needs"/>. Returns its importer. The caller keeps the path out of the sidecar replay.
        /// </summary>
        internal static ModelImporter Import(string tempPath, string sourcePath, Needs needs)
        {
            bool metaWritten = WriteMeta(sourcePath, tempPath, needs);
            AssetDatabase.ImportAsset(tempPath, ImportAssetOptions.ForceSynchronousImport);
            var importer = AssetImporter.GetAtPath(tempPath) as ModelImporter
                ?? throw new InvalidOperationException($"The temporary copy '{tempPath}' did not import as a model.");
            if (Settled(importer, needs)) return importer;

            // The .meta did not carry the settings (none written, or a field not found): set them and import again.
            if (!metaWritten && AssetImporter.GetAtPath(sourcePath) is ModelImporter source) new Preset(source).ApplyTo(importer);
            Apply(importer, needs);
            importer.SaveAndReimport();
            UvtLog.Verbose($"[FBX Export] '{tempPath}' imported twice: its settings could not be written before the import.");
            return importer;
        }

        static bool Settled(ModelImporter importer, Needs needs) =>
            importer.isReadable && !importer.importAnimation
            && importer.materialImportMode == ModelImporterMaterialImportMode.None
            && (!needs.uncompressed || importer.meshCompression == ModelImporterMeshCompression.Off)
            && (!needs.noSecondaryUv || !importer.generateSecondaryUV);

        static void Apply(ModelImporter importer, Needs needs)
        {
            importer.isReadable = true;
            importer.importAnimation = false;
            importer.materialImportMode = ModelImporterMaterialImportMode.None;
            if (needs.uncompressed) importer.meshCompression = ModelImporterMeshCompression.Off;
            if (needs.noSecondaryUv) importer.generateSecondaryUV = false;
        }

        /// <summary>
        /// The source's .meta with a new GUID and the needed fields set, written beside the copy. False (nothing
        /// written) when the source has none or its GUID line is not found; a field not found is left as it is.
        /// </summary>
        static bool WriteMeta(string sourcePath, string tempPath, Needs needs)
        {
            string sourceMeta = Path.GetFullPath(sourcePath + ".meta");
            string targetMeta = Path.GetFullPath(tempPath + ".meta");
            if (!File.Exists(sourceMeta) || File.Exists(targetMeta)) return false;
            string text = MetaText(File.ReadAllText(sourceMeta), needs, Guid.NewGuid().ToString("N"));
            if (text == null) return false;
            // The copy and its .meta are temporary; WholeFile is for the files the user keeps.
            File.WriteAllText(targetMeta, text);
            return true;
        }

        /// <summary>
        /// <paramref name="sourceMeta"/> with <paramref name="guid"/> and the fields of <paramref name="needs"/> set (a field
        /// not found left as it is); null when it has no one top-level GUID line.
        /// </summary>
        internal static string MetaText(string sourceMeta, Needs needs, string guid)
        {
            string text = Field(sourceMeta, "guid", guid, topLevel: true);
            if (text == null) return null;
            text = Field(text, "isReadable", "1") ?? text;
            text = Field(text, "importAnimation", "0") ?? text;
            text = Field(text, "materialImportMode", "0") ?? text;
            if (needs.uncompressed) text = Field(text, "meshCompression", "0") ?? text;
            if (needs.noSecondaryUv) text = Field(text, "generateSecondaryUV", "0") ?? text;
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
