// SidecarStore.cs — the one reader and writer of the `_uv2data.asset` sidecar that
// travels next to an FBX: UV2 entries, collision hulls and the transfer tool's
// settings. Tools used to open the asset themselves (load-or-create, Set, SetDirty,
// SaveAssets) in six places and to collect "the FBX paths behind these entries" in
// five; every one of those goes through here now.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEngine;

namespace SashaRX.UnityMeshLab
{
    /// <summary>
    /// Persistence of <see cref="Uv2DataAsset"/> sidecars. Nothing here touches the
    /// scene or an importer; the postprocessor's replay sets are armed only by
    /// <see cref="ArmTransientReplay"/>, which the export calls when sidecar mode is off.
    /// </summary>
    internal static class SidecarStore
    {
        /// <summary>`Assets/Models/Chair.fbx` → `Assets/Models/Chair_uv2data.asset`.</summary>
        internal static string PathFor(string fbxPath) => Uv2DataAsset.GetSidecarPath(fbxPath);

        /// <summary>The sidecar next to <paramref name="fbxPath"/>, or null when there is none.</summary>
        internal static Uv2DataAsset Load(string fbxPath)
        {
            if (string.IsNullOrEmpty(fbxPath)) return null;
            return AssetDatabase.LoadAssetAtPath<Uv2DataAsset>(PathFor(fbxPath));
        }

        /// <summary>The sidecar next to <paramref name="fbxPath"/>, created on disk when there is none.</summary>
        internal static Uv2DataAsset LoadOrCreate(string fbxPath)
        {
            string sidecarPath = PathFor(fbxPath);
            var data = AssetDatabase.LoadAssetAtPath<Uv2DataAsset>(sidecarPath);
            if (data == null)
            {
                data = ScriptableObject.CreateInstance<Uv2DataAsset>();
                AssetDatabase.CreateAsset(data, sidecarPath);
            }
            return data;
        }

        /// <summary>True when a sidecar exists next to <paramref name="fbxPath"/>.</summary>
        internal static bool Exists(string fbxPath) => Load(fbxPath) != null;

        /// <summary>
        /// What <paramref name="data"/> keeps for the meshes named (null: for every mesh), as the reason not to change their
        /// points in the FBX, with the way out; null when it keeps nothing. The UV2 and the collision were made for the points
        /// as they are, and a save into the FBX leaves them here: saving alone never ends it. <paramref name="replayed"/>:
        /// whether the model's import puts that UV2 on its meshes (null: as Sidecar UV2 Mode is set now); while it does not,
        /// no save into the FBX can take it.
        /// </summary>
        internal static string KeptFor(Uv2DataAsset data, ICollection<string> meshes = null, bool? replayed = null)
        {
            if (data == null) return null;
            string uv2 = KeptNames(data.entries?.Where(e => e != null).Select(e => e.meshName), meshes);
            string collision = KeptNames(data.collisionEntries?.Where(e => e != null).Select(e => e.sourceMeshName), meshes);
            // The save first: the UV2 taken out before it is in the file is lost.
            string uv2Out = replayed ?? PostprocessorDefineManager.IsEnabled()
                ? "press Overwrite FBX, so that the file holds that UV2, then Remove Saved UV2 in the bar over the canvas"
                : "the model does not use it while Sidecar UV2 Mode is off. To drop it, press Remove Saved UV2 in the bar over the canvas; to keep it, "
                    + "turn the mode on in Project Settings ▸ Mesh Lab, reimport the model and press Overwrite FBX first";
            const string collisionOut = "take it out with Remove from FBX… in the Collision tab, and make it again after this change";
            if (uv2 != null && collision != null)
                return $"Mesh Lab keeps UV2 of {uv2} and collision of {collision} beside the FBX, made for the points as they are now. For the UV2, {uv2Out}. For the collision, {collisionOut}";
            if (uv2 != null) return $"Mesh Lab keeps UV2 of {uv2} beside the FBX, made for the points as they are now: {uv2Out}";
            return collision != null ? $"Mesh Lab keeps collision of {collision} beside the FBX, made for the points as they are now: {collisionOut}" : null;
        }

        // The meshes kept among those asked about: the one by its name, more by their number; null for none.
        static string KeptNames(IEnumerable<string> kept, ICollection<string> meshes)
        {
            if (kept == null) return null;
            var names = kept.Where(name => meshes == null || meshes.Contains(name)).Distinct(StringComparer.Ordinal).ToList();
            return names.Count == 0 ? null : names.Count == 1 && !string.IsNullOrEmpty(names[0]) ? $"'{names[0]}'" : MeshValidation.Plural(names.Count, "mesh", "meshes");
        }

        /// <summary>
        /// Writes the sidecar to its file, and nothing else: materials, prefabs or a scene's lighting the user has changed
        /// and not saved stay unsaved.
        /// </summary>
        internal static void Save(Uv2DataAsset data)
        {
            if (data == null) return;
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssetIfDirty(data);
        }

        // ── FBX paths behind a selection ──

        /// <summary>
        /// The distinct `.fbx` asset paths the entries were imported from (the FBX
        /// sub-asset first, the working mesh when there is none), in entry order.
        /// </summary>
        internal static List<string> FbxPaths(IEnumerable<MeshEntry> entries)
        {
            var paths = new List<string>();
            if (entries == null) return paths;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in entries)
            {
                if (e == null) continue;
                Mesh m = e.fbxMesh ?? e.originalMesh;
                if (m == null) continue;
                string p = AssetDatabase.GetAssetPath(m);
                if (IsFbxPath(p) && seen.Add(p)) paths.Add(p);
            }
            return paths;
        }

        /// <summary>The `.fbx` asset paths under the meshes of <paramref name="root"/>'s MeshFilters.</summary>
        internal static List<string> FbxPaths(GameObject root)
        {
            var paths = new List<string>();
            if (root == null) return paths;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mf in root.GetComponentsInChildren<MeshFilter>())
            {
                if (mf.sharedMesh == null) continue;
                string p = AssetDatabase.GetAssetPath(mf.sharedMesh);
                if (IsFbxPath(p) && seen.Add(p)) paths.Add(p);
            }
            return paths;
        }

        /// <summary>True for a non-empty path ending in `.fbx` (any case).</summary>
        internal static bool IsFbxPath(string path)
            => !string.IsNullOrEmpty(path) && path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The first of <paramref name="fbxPaths"/> that has a sidecar (with UV2 entries, for
        /// <paramref name="withUv2"/>: one holding only collision is no UV2 to reset), with that
        /// sidecar's path; false when none has one.
        /// </summary>
        internal static bool TryFindFirst(IEnumerable<string> fbxPaths, out string fbxPath, out string sidecarPath, bool withUv2 = false)
        {
            fbxPath = sidecarPath = null;
            if (fbxPaths == null) return false;
            foreach (string fbx in fbxPaths)
            {
                string sp = PathFor(fbx);
                var data = AssetDatabase.LoadAssetAtPath<Uv2DataAsset>(sp);
                if (data == null || (withUv2 && (data.entries == null || data.entries.Count == 0))) continue;
                fbxPath = fbx;
                sidecarPath = sp;
                return true;
            }
            return false;
        }

        /// <summary>
        /// <see cref="TryFindFirst"/> over the FBX files <paramref name="meshes"/> come from, a mesh or a file a step
        /// (a level root's thousands of meshes in one call held a selection change 100–152 ms); calls
        /// <paramref name="found"/> with the FBX and its sidecar when one has a sidecar, and stops there.
        /// </summary>
        internal static IEnumerable<bool> FindFirstSteps(IEnumerable<Mesh> meshes, bool withUv2, Action<string, string> found,
            IEnumerable<Mesh> otherwise = null)
        {
            var paths = new List<string>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenMeshes = new HashSet<Mesh>();
            foreach (var mesh in meshes)
            {
                if (mesh == null || !seenMeshes.Add(mesh)) continue;
                string p = AssetDatabase.GetAssetPath(mesh);
                if (IsFbxPath(p) && seenPaths.Add(p)) paths.Add(p);
                yield return true;
            }
            // The meshes looked at only when the first gave no FBX file (a runtime mesh loaded, FBX children under it).
            if (paths.Count == 0 && otherwise != null)
                foreach (var mesh in otherwise)
                {
                    if (mesh == null || !seenMeshes.Add(mesh)) continue;
                    string p = AssetDatabase.GetAssetPath(mesh);
                    if (IsFbxPath(p) && seenPaths.Add(p)) paths.Add(p);
                    yield return true;
                }
            foreach (string fbx in paths)
            {
                if (TryFindFirst(new[] { fbx }, out var fbxPath, out var sidecarPath, withUv2))
                {
                    found(fbxPath, sidecarPath);
                    yield break;
                }
                yield return true;
            }
        }

        // ── UV2 entries ──

        /// <summary>
        /// Adds or replaces <paramref name="entries"/> in the sidecar next to <paramref name="fbxPath"/>, creating it
        /// when there is an entry to store. Returns the number stored.
        /// </summary>
        internal static int SaveEntries(string fbxPath, IEnumerable<MeshUv2Entry> entries)
            => UpdateEntries(fbxPath, null, entries).saved;

        /// <summary>
        /// Drops the UV2 entries of the meshes named in <paramref name="dropped"/>, then stores <paramref name="entries"/>
        /// as <see cref="SaveEntries"/> does, in one write of the file; none when neither changes anything.
        /// </summary>
        internal static (int removed, int saved) UpdateEntries(string fbxPath, IEnumerable<string> dropped, IEnumerable<MeshUv2Entry> entries)
        {
            if (string.IsNullOrEmpty(fbxPath)) return (0, 0);
            var stored = entries == null ? new List<MeshUv2Entry>() : entries.Where(entry => entry != null).ToList();
            var data = stored.Count > 0 ? LoadOrCreate(fbxPath) : Load(fbxPath);
            if (data == null) return (0, 0);
            int removed = 0;
            foreach (string name in dropped ?? Enumerable.Empty<string>())
                if (data.Remove(name)) removed++;
            foreach (var entry in stored) data.Set(entry);
            if (removed + stored.Count > 0) Save(data);
            return (removed, stored.Count);
        }

        /// <summary>
        /// Drops the UV2 entries of every sidecar behind <paramref name="fbxPaths"/>. Everything else a sidecar
        /// holds stays: saved collision, its plan, the nodes placed at the root and the tool settings; one left
        /// with nothing is deleted. Returns the number of sidecars that had UV2 entries.
        /// </summary>
        internal static int ClearUv2Entries(IEnumerable<string> fbxPaths)
        {
            int cleared = 0;
            if (fbxPaths == null) return 0;
            foreach (var fbxPath in fbxPaths)
            {
                if (string.IsNullOrEmpty(fbxPath)) continue;
                string sidecarPath = PathFor(fbxPath);
                var data = AssetDatabase.LoadAssetAtPath<Uv2DataAsset>(sidecarPath);
                if (data == null) continue;

                bool hasUv2 = data.entries != null && data.entries.Count > 0;
                if (!hasUv2) continue;

                data.entries.Clear();
                cleared++;
                if (IsEmpty(data)) AssetDatabase.DeleteAsset(sidecarPath);
                else Save(data);
            }
            return cleared;
        }

        /// <summary>How many meshes the sidecar of <paramref name="fbxPath"/> keeps collision of.</summary>
        internal static int CollisionCount(string fbxPath) => Load(fbxPath)?.collisionEntries?.Count ?? 0;

        /// <summary>
        /// Drops the collision kept in every sidecar behind <paramref name="fbxPaths"/>, the FBX untouched: for files that hold
        /// no collision mesh, where no save would take it out. The plan it was made by and everything else stay; a sidecar left
        /// with nothing is deleted. Returns the number of sidecars that had collision.
        /// </summary>
        internal static int ClearCollisionEntries(IEnumerable<string> fbxPaths)
        {
            int cleared = 0;
            foreach (string fbxPath in fbxPaths)
            {
                if (CollisionCount(fbxPath) == 0) continue;
                var data = Load(fbxPath);
                data.collisionEntries.Clear();
                cleared++;
                if (IsEmpty(data)) AssetDatabase.DeleteAsset(PathFor(fbxPath));
                else Save(data);
            }
            return cleared;
        }

        // Nothing left to keep: no UV2 entries, collision, plan of a collision, collision placements or tool settings.
        static bool IsEmpty(Uv2DataAsset data)
            => (data.entries == null || data.entries.Count == 0)
            && (data.collisionEntries == null || data.collisionEntries.Count == 0)
            && (data.collisionAtRoot == null || data.collisionAtRoot.Count == 0)
            && !CollisionPlan.SetsAnything(data.collisionPlan)
            && !HasSettings(data);

        // Settings saved (or, in a sidecar written before ToolSettings.saved, differing from the
        // defaults): Unity gives every sidecar a ToolSettings, so a default unsaved one is none.
        static bool HasSettings(Uv2DataAsset data)
            => data.toolSettings != null
            && (data.toolSettings.saved || JsonUtility.ToJson(data.toolSettings) != JsonUtility.ToJson(new ToolSettings()));

        // ── Collision placed at the root (sidecar mode) ──

        /// <summary>
        /// The collision nodes the sidecar of <paramref name="fbxPath"/> has every import put at
        /// the root's placement (paths below the imported root); a copy, empty when there are none.
        /// </summary>
        internal static List<string> CollisionAtRoot(string fbxPath)
            => new List<string>(Load(fbxPath)?.collisionAtRoot ?? new List<string>());

        /// <summary>
        /// Sets them: a sidecar is created for a first one, and one left with nothing else is
        /// deleted. The model is not reimported here.
        /// </summary>
        internal static void SetCollisionAtRoot(string fbxPath, IEnumerable<string> paths)
        {
            var list = paths.Where(p => !string.IsNullOrEmpty(p)).Distinct(StringComparer.Ordinal).ToList();
            var data = list.Count > 0 ? LoadOrCreate(fbxPath) : Load(fbxPath);
            if (data == null) return;
            data.collisionAtRoot = list;
            if (IsEmpty(data)) AssetDatabase.DeleteAsset(PathFor(fbxPath));
            else Save(data);
        }

        /// <summary>
        /// Hands <paramref name="entries"/> to the postprocessor for the next import of
        /// <paramref name="fbxPath"/> only (sidecar mode off): the UV2 is replayed once and
        /// nothing is written to disk.
        /// </summary>
        internal static void ArmTransientReplay(string fbxPath, List<MeshUv2Entry> entries)
        {
            if (string.IsNullOrEmpty(fbxPath) || entries == null || entries.Count == 0) return;
            Uv2AssetPostprocessor.SetTransientReplayEntries(fbxPath, entries);
            Uv2AssetPostprocessor.managedImportPaths.Add(fbxPath);
            Uv2AssetPostprocessor.transientReplayPaths.Add(fbxPath);
        }

        /// <summary>
        /// Stores <paramref name="entries"/> for <paramref name="fbxPath"/> the way the
        /// current sidecar mode wants: on disk when it is on, as a one-shot replay when
        /// it is off. Either way the postprocessor treats the next import as managed.
        /// </summary>
        internal static void StoreForImport(string fbxPath, List<MeshUv2Entry> entries, bool persistent)
        {
            if (persistent) SaveEntries(fbxPath, entries);
            else Uv2AssetPostprocessor.SetTransientReplayEntries(fbxPath, entries);
            Uv2AssetPostprocessor.managedImportPaths.Add(fbxPath);
            if (!persistent) Uv2AssetPostprocessor.transientReplayPaths.Add(fbxPath);
        }

        // ── Entry construction ──

        /// <summary>
        /// Which UV component vertex AO was written to, as the export needs it: a UV
        /// channel (0–7) and component (0 = X, 1 = Y). <see cref="None"/> when AO went to a
        /// vertex colour channel, nothing was applied, or the channel is UV1 — the lightmap
        /// channel, which the export never merges AO into.
        /// </summary>
        internal readonly struct AoUvTarget
        {
            public readonly int channel;
            public readonly int component;
            public AoUvTarget(int channel, int component) { this.channel = channel; this.component = component; }
            public bool IsSet => channel >= 0;
            public static readonly AoUvTarget None = new AoUvTarget(-1, 0);

            /// <summary>The target behind a vertex-AO channel choice, honouring the UV1 rule.</summary>
            public static AoUvTarget From(AOTargetChannel? applied)
            {
                if (!applied.HasValue) return None;
                int channel = VertexChannels.UvChannel(applied.Value);
                if (channel < 0 || channel == 1) return None;
                return new AoUvTarget(channel, VertexChannels.UvComponent(applied.Value));
            }
        }

        /// <summary>
        /// The UV2 sidecar entry for one exported mesh: the result's UV1 (or the AO
        /// channel when UV1 is absent), positions, UV0, colours, the source fingerprint
        /// and the pipeline steps the entry went through. False when the result has no
        /// UV1 and no AO channel to store.
        /// </summary>
        /// <param name="isSourceLod">True when the entry is the repack (source) LOD, false for a transfer target.</param>
        internal static bool TryBuildEntry(MeshEntry entry, Mesh resultMesh, bool isSourceLod, AoUvTarget ao, out MeshUv2Entry sidecarEntry)
        {
            sidecarEntry = null;
            if (entry == null || resultMesh == null) return false;

            var sidecarMesh = UnityEngine.Object.Instantiate(resultMesh);
            sidecarMesh.name = resultMesh.name;
            try
            {
                if (entry.fbxMesh != null)
                    FbxExport.PreserveUvChannels(sidecarMesh, entry.fbxMesh);
                if (entry.originalMesh != null && entry.originalMesh != entry.fbxMesh)
                {
                    FbxExport.PreserveUvChannels(sidecarMesh, entry.originalMesh);
                    if (entry.repackedMesh == null && entry.transferredMesh == null)
                        FbxExport.OverwriteUvChannel(sidecarMesh, entry.originalMesh, 1);
                }

                // TBN: keep tangent presence in sync with the source FBX. If the FBX
                // import did not produce tangents, do not let derived/welded meshes
                // smuggle a synthesized tangent stream into the sidecar payload.
                TangentValidator.EnforceTangentsMatchOriginal(sidecarMesh, entry.fbxMesh, "Sidecar");

                Vector2[] auxiliaryUv = null;
                int auxiliaryTargetUvChannel = -1;
                if (ao.IsSet)
                {
                    var uvDonor = FbxExport.SelectUvDonor(entry, resultMesh, ao.channel);
                    if (uvDonor != null)
                    {
                        FbxExport.MergeUvComponentFromDonor(sidecarMesh, uvDonor, ao.channel, ao.component);
                        var auxiliaryUvList = new List<Vector2>();
                        sidecarMesh.GetUVs(ao.channel, auxiliaryUvList);
                        if (auxiliaryUvList.Count == sidecarMesh.vertexCount)
                        {
                            auxiliaryUv = auxiliaryUvList.ToArray();
                            auxiliaryTargetUvChannel = ao.channel;
                        }
                    }
                }

                var primaryUvList = new List<Vector2>();
                sidecarMesh.GetUVs(1, primaryUvList);
                Vector2[] primaryUv = primaryUvList.Count == sidecarMesh.vertexCount ? primaryUvList.ToArray() : null;
                int primaryTargetUvChannel = 1;
                if (primaryUv == null && auxiliaryUv != null)
                {
                    primaryUv = auxiliaryUv;
                    primaryTargetUvChannel = auxiliaryTargetUvChannel;
                    auxiliaryUv = null;
                    auxiliaryTargetUvChannel = -1;
                }
                if (primaryUv == null) return false;

                var positions = sidecarMesh.vertices;
                var colors = sidecarMesh.colors32;
                var uv0List = new List<Vector2>();
                (string.IsNullOrEmpty(entry.reverseTransferJson) ? entry.originalMesh ?? resultMesh : sidecarMesh).GetUVs(0, uv0List);

                string meshName = entry.fbxMesh != null
                    ? entry.fbxMesh.name
                    : (entry.originalMesh != null ? entry.originalMesh.name : resultMesh.name);
                MeshFingerprint fp = entry.fbxMesh != null ? MeshFingerprint.Compute(entry.fbxMesh) : null;

                sidecarEntry = new MeshUv2Entry
                {
                    meshName = meshName,
                    reverseTransferJson = entry.reverseTransferJson,
                    uv2 = primaryUv,
                    welded = entry.wasWelded,
                    edgeWelded = entry.wasEdgeWelded,
                    vertPositions = positions,
                    vertUv0 = uv0List.ToArray(),
                    optimizedColors = colors.Length == sidecarMesh.vertexCount ? colors : null,
                    schemaVersion = Uv2DataAsset.CurrentSchemaVersion,
                    toolVersion = Uv2DataAsset.ToolVersionStr,
                    sourceFingerprint = fp,
                    targetUvChannel = primaryTargetUvChannel,
                    auxiliaryUv = auxiliaryUv,
                    auxiliaryTargetUvChannel = auxiliaryTargetUvChannel,
                    stepMeshopt = entry.wasWelded,
                    stepEdgeWeld = entry.wasEdgeWelded,
                    stepSymmetrySplit = entry.wasSymmetrySplit,
                    stepRepack = isSourceLod,
                    stepTransfer = !isSourceLod,
                };
                if (!string.IsNullOrEmpty(entry.reverseTransferJson)) {
                    // These existing payload fields also identify legacy reverse topology;
                    // hasReplayData/vertexRemap retain their deterministic-replay meaning.
                    sidecarEntry.optimizedTriangles = sidecarMesh.triangles;
                    sidecarEntry.submeshTriangleCounts = Enumerable.Range(0, sidecarMesh.subMeshCount)
                        .Select(submesh => sidecarMesh.GetTriangles(submesh).Length).ToArray();
                }
                if (!string.IsNullOrEmpty(entry.reverseTransferJson)
                    && !ReverseLegacyTopologySafe(entry.fbxMesh, sidecarEntry))
                {
                    UvtLog.Warn("[ReverseUV] Sidecar cannot replay changed topology or UV2 seam splits. Save the result as a mesh asset or export a new FBX; sidecar application was refused.");
                    sidecarEntry = null;
                    return false;
                }
                return true;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(sidecarMesh);
            }
        }

        /// <summary>What the check of a mesh against its saved Reverse UV record came to, for the contents both had then.</summary>
        sealed class ReverseRestore
        {
            internal Hash128 contents;
            internal string json;   // null: the record does not describe the mesh
            internal int atlasSize;
        }

        // A model is read again on each selection, Undo and edit of its LODs, and parsing a record and comparing it with a
        // large mesh takes a tenth of a second and more. Kept by the contents of both, not by the objects or their dirty
        // counts: an edit of a UV or a face in place has to be seen. Goes with the mesh.
        static readonly ConditionalWeakTable<Mesh, ReverseRestore> reverseRestores = new ConditionalWeakTable<Mesh, ReverseRestore>();

        internal static void RestoreReverseProvenance(MeshEntry entry)
        {
            var raw = entry.fbxMesh;
            if (!raw) return;
            string path = AssetDatabase.GetAssetPath(raw);
            if (!IsFbxPath(path)) return;
            RestoreReverseProvenance(entry, Load(path)?.Find(raw.name));
        }

        internal static void RestoreReverseProvenance(MeshEntry entry, MeshUv2Entry saved)
        {
            var raw = entry.fbxMesh;
            // The record is checked against the mesh the entry works from: a scene edit on the
            // renderer, else the import. An edit with other faces or another layout is not the mesh
            // the record describes, and the save must still write it.
            var current = entry.Baseline;
            if (!raw || !current) return;
            if (saved == null || saved.targetUvChannel != 1 || string.IsNullOrEmpty(saved.reverseTransferJson)
                || !ReverseCountsMatch(current, saved)) return;
            var contents = ReverseContents(raw.name, current, saved);
            var kept = reverseRestores.GetOrCreateValue(current);
            if (kept.contents != contents)
            {
                (kept.json, kept.atlasSize) = CheckedReverseRecord(raw.name, current, saved);
                kept.contents = contents;
            }
            if (kept.json == null) return;
            entry.reverseTransferJson = kept.json;
            entry.repackedAtlasWidth = entry.repackedAtlasHeight = (uint)kept.atlasSize;
        }

        // The record as the entry carries it and the side of its atlas; no record where it does not describe the mesh.
        static (string json, int atlasSize) CheckedReverseRecord(string meshName, Mesh current, MeshUv2Entry saved)
        {
            var provenance = ReverseUvAudit.ParseProvenance(saved.reverseTransferJson, out bool upgraded);
            if (provenance == null || provenance.key != meshName || !provenance.Describes(saved.optimizedTriangles.Length / 3)
                || provenance.atlasSize <= 0 || !ReverseTopologyMatches(current, saved, verifyLayout: true)) return (null, 0);
            // A record in the earlier whole-report schema carries on in the compact one.
            return (upgraded ? JsonUtility.ToJson(provenance) : saved.reverseTransferJson, provenance.atlasSize);
        }

        // Everything the check reads: the mesh's own buffers, and the record.
        static Hash128 ReverseContents(string meshName, Mesh current, MeshUv2Entry saved)
        {
            var hash = FoliageTargetSnapshot.ContentFingerprint(current);
            hash.Append(meshName);
            hash.Append(saved.reverseTransferJson);
            hash.Append(saved.uv2);
            hash.Append(saved.vertPositions);
            hash.Append(saved.vertUv0);
            hash.Append(saved.optimizedTriangles);
            hash.Append(saved.submeshTriangleCounts);
            return hash;
        }

        internal static bool ReverseLegacyTopologySafe(Mesh raw, MeshUv2Entry entry)
            => ReverseTopologyMatches(raw, entry, verifyLayout: false);

        // Whether the record is whole and of as many vertices and submeshes as the mesh.
        static bool ReverseCountsMatch(Mesh raw, MeshUv2Entry entry)
            => raw && entry != null && entry.uv2 != null && entry.uv2.Length == raw.vertexCount
                && entry.vertPositions != null && entry.vertPositions.Length == raw.vertexCount
                && entry.vertUv0 != null && entry.vertUv0.Length == raw.vertexCount
                && entry.optimizedTriangles != null && entry.submeshTriangleCounts != null
                && entry.submeshTriangleCounts.Length == raw.subMeshCount;

        static bool ReverseTopologyMatches(Mesh raw, MeshUv2Entry entry, bool verifyLayout)
        {
            if (!ReverseCountsMatch(raw, entry)) return false;
            Mesh readable = null;
            try {
                if (!raw.isReadable) readable = MeshAccess.ReadableCopy(raw);
                var current = readable ? readable : raw;
                if (!ReverseVertexKeys(current, entry, out var storedIds, out var currentIds, verifyLayout)
                    || !ReverseTriangleKeys(current, entry, storedIds, currentIds)) return false;
                return !verifyLayout || ReverseLayoutMatches(current, entry, storedIds, currentIds);
            }
            finally { if (readable) UnityEngine.Object.DestroyImmediate(readable); }
        }

        static bool ReverseLayoutMatches(Mesh current, MeshUv2Entry entry, int[] storedIds, int[] currentIds)
        {
            var uv = new List<Vector2>(); current.GetUVs(1, uv);
            if (uv.Count != current.vertexCount) return false;
            var byKey = new Dictionary<int, Vector2>();
            for (int i = 0; i < storedIds.Length; ++i) {
                if (byKey.TryGetValue(storedIds[i], out var previous) && !previous.Equals(entry.uv2[i])) return false;
                byKey[storedIds[i]] = entry.uv2[i];
            }
            for (int i = 0; i < currentIds.Length; ++i)
                if (!byKey[currentIds[i]].Equals(uv[i])) return false;
            // Provenance is indexed by face. Vertex reordering is harmless, but
            // changed face order cannot inherit old overlap permissions or ancestry.
            int offset = 0;
            for (int submesh = 0; submesh < current.subMeshCount; ++submesh) {
                var triangles = current.GetTriangles(submesh);
                for (int i = 0; i < triangles.Length; i += 3)
                    if (!TryTriangleKey(entry.optimizedTriangles, offset + i, storedIds, out var expected)
                        || !TryTriangleKey(triangles, i, currentIds, out var actual) || expected != actual) return false;
                offset += triangles.Length;
            }
            return true;
        }

        static bool ReverseVertexKeys(Mesh current, MeshUv2Entry entry, out int[] storedIds, out int[] currentIds, bool verifyLayout)
        {
            storedIds = new int[entry.uv2.Length]; currentIds = new int[entry.uv2.Length];
            // Existing UV2 seams distinguish vertex identities when restoring
            // history. Legacy replay still requires one UV2 per position/UV0.
            var lightmap = new List<Vector2>();
            if (verifyLayout) {
                current.GetUVs(1, lightmap);
                if (lightmap.Count != current.vertexCount) return false;
            }
            var keys = new Dictionary<((int,int,int), Vector2, Vector2), int>();
            var counts = new List<int>();
            if (!ReverseStoredVertexKeys(entry, storedIds, keys, counts, verifyLayout)) return false;
            var positions = current.vertices;
            var uv = new List<Vector2>(); current.GetUVs(0, uv);
            if (uv.Count != positions.Length) return false;
            for (int i = 0; i < positions.Length; ++i) {
                var key = (Uv2AssetPostprocessor.QuantizePos(positions[i]), uv[i], verifyLayout ? lightmap[i] : default);
                if (!keys.TryGetValue(key, out int id) || counts[id] <= 0) return false;
                currentIds[i] = id; --counts[id];
            }
            return true;
        }

        // Build identities and multiplicities once, rejecting ambiguous UV2
        // values before comparing the imported mesh with the saved vertices.
        static bool ReverseStoredVertexKeys(MeshUv2Entry entry, int[] storedIds,
            Dictionary<((int,int,int), Vector2, Vector2), int> keys, List<int> counts, bool verifyLayout)
        {
            var values = new List<Vector2>();
            for (int i = 0; i < storedIds.Length; ++i) {
                var key = (Uv2AssetPostprocessor.QuantizePos(entry.vertPositions[i]), entry.vertUv0[i], verifyLayout ? entry.uv2[i] : default);
                if (!keys.TryGetValue(key, out int id)) {
                    id = keys.Count; keys.Add(key, id); values.Add(entry.uv2[i]); counts.Add(0);
                }
                if (values[id] != entry.uv2[i]) return false;
                storedIds[i] = id; ++counts[id];
            }
            return true;
        }

        static bool ReverseTriangleKeys(Mesh current, MeshUv2Entry entry, int[] storedIds, int[] currentIds)
        {
            int offset = 0;
            for (int submesh = 0; submesh < current.subMeshCount; ++submesh) {
                int count = entry.submeshTriangleCounts[submesh];
                if (count < 0 || count % 3 != 0 || count > entry.optimizedTriangles.Length - offset
                    || !SubmeshTopology.IsFaces(current.GetTopology(submesh))) return false;
                var actual = current.GetTriangles(submesh);
                if (actual.Length != count) return false;
                var expected = new Dictionary<(int,int,int), int>();
                for (int i = offset; i < offset + count; i += 3) {
                    if (!TryTriangleKey(entry.optimizedTriangles, i, storedIds, out var key)) return false;
                    expected.TryGetValue(key, out int copies); expected[key] = copies + 1;
                }
                for (int i = 0; i < actual.Length; i += 3) {
                    if (!TryTriangleKey(actual, i, currentIds, out var key)
                        || !expected.TryGetValue(key, out int copies) || copies <= 0) return false;
                    expected[key] = copies - 1;
                }
                offset += count;
            }
            return offset == entry.optimizedTriangles.Length;
        }

        // Cyclic rotations and triangle/vertex ordering are harmless. Winding and
        // material boundaries must still agree with the geometry that was captured.
        static bool TryTriangleKey(int[] indices, int offset, int[] ids, out (int,int,int) key)
        {
            key = default;
            int a = indices[offset], b = indices[offset + 1], c = indices[offset + 2];
            if ((uint)a >= ids.Length || (uint)b >= ids.Length || (uint)c >= ids.Length) return false;
            a = ids[a]; b = ids[b]; c = ids[c]; key = (a, b, c);
            var second = (b, c, a); var third = (c, a, b);
            if (second.CompareTo(key) < 0) key = second;
            if (third.CompareTo(key) < 0) key = third;
            return true;
        }

        // ── Collision entries ──

        // Bounds keep malformed project-controlled sidecars from causing large
        // secondary allocations during export. They are deliberately far above
        // the expected size of collision geometry.
        const int MaxHullCount = 1024;
        const int MaxVertexCount = 1_000_000;
        const int MaxIndexCount = 3_000_000;

        internal static Dictionary<string, CollisionMeshEntry> CollisionSources(string fbxPath)
        {
            var result = new Dictionary<string, CollisionMeshEntry>(StringComparer.Ordinal);
            var data = Load(fbxPath);
            if (data?.collisionEntries == null) return result;
            foreach (var entry in data.collisionEntries)
                if (entry != null && !string.IsNullOrEmpty(entry.meshGroupKey))
                    result[entry.meshGroupKey] = entry;
            return result;
        }

        /// <summary>The plan the model's saved collision was made by, as a copy the caller may change; null when there is no sidecar.</summary>
        internal static CollisionPlan.Model CollisionPlanOf(string fbxPath)
        {
            var data = Load(fbxPath);
            if (data == null || data.collisionPlan == null) return null;
            return JsonUtility.FromJson<CollisionPlan.Model>(JsonUtility.ToJson(data.collisionPlan));
        }

        /// <summary>
        /// The collision meshes stored next to <paramref name="fbxPath"/>, one list per
        /// entry: a single mesh for a simplified collider, one per hull for a convex
        /// decomposition. The meshes are new objects the caller owns and destroys.
        /// Invalid entries are logged and skipped.
        /// </summary>
        internal static List<(string meshName, List<Mesh> meshes, bool isConvex)> CollisionMeshes(string fbxPath)
            => CollisionMeshes(Load(fbxPath)?.collisionEntries);

        internal static List<(string meshName, List<Mesh> meshes, bool isConvex)> CollisionMeshes(IEnumerable<CollisionMeshEntry> entries)
        {
            var result = new List<(string, List<Mesh>, bool)>();
            if (entries == null) return result;

            foreach (var entry in entries)
            {
                if (!TryValidateCollisionEntry(entry, out var globalTriangleIndices, out string validationError))
                {
                    UvtLog.Warn($"[Collision] Ignoring invalid sidecar entry: {validationError}");
                    continue;
                }

                bool isConvex = entry.mode == 1;
                var meshes = new List<Mesh>();
                int hullCount = entry.positionOffsets.Length;
                for (int h = 0; h < hullCount; h++)
                {
                    int posStart = entry.positionOffsets[h];
                    int posEnd   = (h + 1 < hullCount) ? entry.positionOffsets[h + 1] : entry.allPositions.Length;
                    int triStart = entry.triangleOffsets[h];
                    int triEnd   = (h + 1 < hullCount) ? entry.triangleOffsets[h + 1] : entry.allTriangles.Length;

                    int vertCount = posEnd - posStart;
                    var verts = new Vector3[vertCount];
                    Array.Copy(entry.allPositions, posStart, verts, 0, vertCount);

                    int idxCount = triEnd - triStart;
                    var tris = new int[idxCount];
                    Array.Copy(entry.allTriangles, triStart, tris, 0, idxCount);
                    if (globalTriangleIndices[h])
                    {
                        // Current sidecars store indices in the flattened vertex array.
                        for (int i = 0; i < tris.Length; i++) tris[i] -= posStart;
                    }

                    // Built as the generators build theirs: the indices of a large collider need 32 bits.
                    var mesh = CollisionMeshBuilder.CreateMesh(isConvex ? $"{entry.meshGroupKey}_COL_Hull{h}" : $"{entry.meshGroupKey}_COL", verts, tris);
                    mesh.RecalculateNormals();
                    meshes.Add(mesh);
                }
                result.Add((entry.meshGroupKey, meshes, isConvex));
            }
            return result;
        }

        /// <summary>
        /// Checks a collision entry's arrays and offsets, and tells for each hull whether
        /// its triangle indices address the flattened array (current) or the hull's own
        /// vertices (legacy); both encodings are accepted.
        /// </summary>
        internal static bool TryValidateCollisionEntry(CollisionMeshEntry entry, out bool[] globalTriangleIndices, out string error)
        {
            globalTriangleIndices = null;
            error = null;

            if (entry == null)
                return Invalid("entry is null", out error);
            if (entry.mode != 0 && entry.mode != 1)
                return Invalid($"'{entry.meshGroupKey}' has unknown mode {entry.mode}", out error);
            if (entry.allPositions == null || entry.positionOffsets == null ||
                entry.allTriangles == null || entry.triangleOffsets == null)
                return Invalid($"'{entry.meshGroupKey}' has missing mesh arrays", out error);

            int hullCount = entry.positionOffsets.Length;
            if (hullCount == 0 || hullCount > MaxHullCount)
                return Invalid($"'{entry.meshGroupKey}' has invalid hull count {hullCount}", out error);
            if (entry.triangleOffsets.Length != hullCount)
                return Invalid($"'{entry.meshGroupKey}' has mismatched offset arrays", out error);
            if (entry.positionOffsets[0] != 0 || entry.triangleOffsets[0] != 0)
                return Invalid($"'{entry.meshGroupKey}' has non-zero initial offsets", out error);
            if (entry.allPositions.Length > MaxVertexCount || entry.allTriangles.Length > MaxIndexCount)
                return Invalid($"'{entry.meshGroupKey}' exceeds collision mesh size limits", out error);

            globalTriangleIndices = new bool[hullCount];
            for (int h = 0; h < hullCount; h++)
            {
                int posStart = entry.positionOffsets[h];
                int posEnd = h + 1 < hullCount ? entry.positionOffsets[h + 1] : entry.allPositions.Length;
                int triStart = entry.triangleOffsets[h];
                int triEnd = h + 1 < hullCount ? entry.triangleOffsets[h + 1] : entry.allTriangles.Length;

                if (posStart < 0 || posEnd <= posStart || posEnd > entry.allPositions.Length)
                    return Invalid($"'{entry.meshGroupKey}' has invalid vertex range for hull {h}", out error);
                if (triStart < 0 || triEnd <= triStart || triEnd > entry.allTriangles.Length || (triEnd - triStart) % 3 != 0)
                    return Invalid($"'{entry.meshGroupKey}' has invalid triangle range for hull {h}", out error);

                int vertexCount = posEnd - posStart;
                bool canBeLocal = true;
                bool canBeGlobal = true;
                for (int i = triStart; i < triEnd; i++)
                {
                    int index = entry.allTriangles[i];
                    canBeLocal &= index >= 0 && index < vertexCount;
                    canBeGlobal &= index >= posStart && index < posEnd;
                }
                if (!canBeLocal && !canBeGlobal)
                    return Invalid($"'{entry.meshGroupKey}' has out-of-range indices for hull {h}", out error);

                // Before global rebasing was added, multi-hull sidecars stored per-hull
                // local indices. Prefer the current global encoding when a range is
                // valid as both; legacy local data normally contains index zero.
                globalTriangleIndices[h] = canBeGlobal;
            }
            return true;
        }

        static bool Invalid(string message, out string error)
        {
            error = message;
            return false;
        }

        // ── Tool settings ──

        /// <summary>The transfer tool settings saved in the sidecar at <paramref name="sidecarPath"/>; null when there are none.</summary>
        internal static ToolSettings LoadSettings(string sidecarPath)
        {
            if (string.IsNullOrEmpty(sidecarPath)) return null;
            var data = AssetDatabase.LoadAssetAtPath<Uv2DataAsset>(sidecarPath);
            return data != null && HasSettings(data) ? data.toolSettings : null;
        }

        /// <summary>
        /// Lets <paramref name="edit"/> fill the settings block of the sidecar at
        /// <paramref name="sidecarPath"/> (created when missing) and saves it. A no-op
        /// when there is no sidecar.
        /// </summary>
        internal static void SaveSettings(string sidecarPath, Action<ToolSettings> edit)
        {
            if (string.IsNullOrEmpty(sidecarPath) || edit == null) return;
            var data = AssetDatabase.LoadAssetAtPath<Uv2DataAsset>(sidecarPath);
            if (data == null) return;
            if (data.toolSettings == null) data.toolSettings = new ToolSettings();
            edit(data.toolSettings);
            data.toolSettings.saved = true;
            Save(data);
        }
    }
}
