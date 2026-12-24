// FileIdRebind.Lods.cs — the levels of the LODGroups that scenes and prefabs keep of their own, when renderers they show
// leave a model's file. A slot left naming nothing keeps its level: the object is gone at that distance, and every list of
// the model's LODs goes on offering a level the model no longer has. So another LOD of the same part stands in for the one
// that left, and a level that shows nothing more, or what the level before it shows, leaves the group with the distance it
// covered given to that level.

using System;
using System.Collections.Generic;
using System.Linq;

namespace SashaRX.UnityMeshLab
{
    internal static partial class FileIdRebind
    {
        /// <summary>Objects that leave an asset, by ID, and for a renderer among them the one shown in its place in a LODGroup.</summary>
        internal sealed class Removal
        {
            internal readonly HashSet<long> ids;
            /// <summary>By a removed renderer: the kept one of the same part of the model, its nearest LOD or what it was merged into.</summary>
            internal readonly Dictionary<long, long> standIns;

            internal Removal(IEnumerable<long> ids, IEnumerable<KeyValuePair<long, long>> standIns = null)
            {
                this.ids = new HashSet<long>(ids ?? Array.Empty<long>());
                this.standIns = new Dictionary<long, long>();
                foreach (var pair in standIns ?? Array.Empty<KeyValuePair<long, long>>()) this.standIns[pair.Key] = pair.Value;
            }
        }

        const string LevelsField = "  m_LODs:", LevelStart = "  - ", SlotStart = "    - renderer: {fileID: ", HeightField = "screenRelativeHeight: ",
            OverriddenSlot = "      propertyPath: m_LODs.Array.data[", SlotEnd = ".renderer", OverriddenValue = "      objectReference: {fileID: ";

        // One level of a LODGroup as its document has it: its lines [start, end), the line of its height, its renderers' lines.
        sealed class LodLevel
        {
            internal int start, end, height = -1;
            internal readonly List<(int line, long id)> slots = new List<(int line, long id)>();
            /// <summary>Whether a renderer of it left; what it shows then.</summary>
            internal bool changed;
            /// <summary>Its slots a stand-in took, and those that went.</summary>
            internal int stoodIn, left;
            internal readonly HashSet<long> shown = new HashSet<long>();

            internal bool ShowsNoMoreThan(LodLevel before)
                => shown.Count == 0 ? changed : (changed || before != null && before.changed) && before != null && shown.SetEquals(before.shown);
        }

        sealed partial class DropPass
        {
            // The stand-ins by the IDs the files built on this one know them by, and by those this file's own references do
            // (a scene gives an instance's object an ID of its own).
            readonly Dictionary<long, long> innerStandIns = new Dictionary<long, long>(), standInsHere = new Dictionary<long, long>();

            /// <summary>What this file's own objects lost.</summary>
            internal Removal Inner => new Removal(gone, innerStandIns);

            /// <summary>The LODGroups of this file without what left them (after <see cref="Subtrees"/>, before <see cref="Clear"/>).</summary>
            internal void Levels()
            {
                if (gone.Count == 0) return;
                FindStandIns();
                foreach (var doc in docs.Where(d => !d.deleted))
                    if (doc.type == LodGroupClass) LevelsOf(doc);
                    else if (doc.type == PrefabInstanceClass && standInsHere.Count > 0) OverriddenSlots(doc);
            }

            // An instance's object that is named in this file has a document that says what it stands for: the stand-in of a
            // removed one is the object of the same instance that stands for the renderer kept.
            void FindStandIns()
            {
                if (standIns.Count == 0) return;
                var kept = new Dictionary<(long instance, long id), long>();
                foreach (var doc in docs.Where(d => !d.deleted && d.correspondingGuid == source)) kept[(doc.prefabInstance, doc.correspondingId)] = doc.id;
                foreach (var doc in docs.Where(d => d.correspondingGuid == source))
                    if (standIns.TryGetValue(doc.correspondingId, out long by) && kept.TryGetValue((doc.prefabInstance, by), out long here))
                        standInsHere[doc.id] = here;
            }

            void LevelsOf(Doc doc)
            {
                var levels = ReadLevels(doc);
                if (!levels.Any(level => level.slots.Any(slot => gone.Contains(slot.id)))) return;
                // A stand-in is one the group shows: what it was set not to show does not come in.
                var shown = new HashSet<long>(levels.SelectMany(level => level.slots).Select(slot => slot.id).Where(id => !gone.Contains(id)));
                foreach (var level in levels) FillSlots(level, shown);
                LodLevel before = null;
                foreach (var level in levels)
                {
                    // The last one left is kept with nothing in it: the group is the user's, and none has no level.
                    if (!level.ShowsNoMoreThan(before) || (before == null && level == levels[levels.Count - 1]))
                    {
                        before = level;
                        count.stoodIn += level.stoodIn;
                        count.cleared += level.left;
                        continue;
                    }
                    for (int i = level.start; i < level.end; i++) cut[i] = true;
                    if (before != null) TakeHeight(before, level);
                    count.levels++;
                }
            }

            // Each slot of a renderer that left takes the one that stands in for it, unless the level shows that one; else it goes.
            void FillSlots(LodLevel level, HashSet<long> shown)
            {
                level.shown.UnionWith(level.slots.Select(slot => slot.id).Where(id => id != 0 && !gone.Contains(id)));
                foreach (var (line, id) in level.slots.Where(slot => gone.Contains(slot.id)))
                {
                    level.changed = true;
                    if (standInsHere.TryGetValue(id, out long by) && shown.Contains(by) && level.shown.Add(by))
                    {
                        Refer(line, id, by);
                        level.stoodIn++;
                    }
                    else
                    {
                        CutItem(line, level.end);
                        level.left++;
                    }
                }
            }

            void Refer(int line, long id, long by) => lines[line] = lines[line].Replace($"{{fileID: {id}}}", $"{{fileID: {by}}}");

            // The levels an instance sets otherwise than its asset's LODGroup has them: the stand-in takes the slot here too. The
            // levels stay, their number and distances being set entry by entry over the asset's.
            void OverriddenSlots(Doc doc)
            {
                bool slot = false;
                for (int i = doc.start + 1; i < doc.end; i++)
                {
                    if (inString[i] || cut[i]) continue;
                    var line = lines.Trimmed(i);
                    if (line.Has(0, "      propertyPath: ")) slot = line.Has(0, OverriddenSlot) && line.Has(line.Length - SlotEnd.Length, SlotEnd);
                    if (!slot || !line.Has(0, OverriddenValue) || !line.Number(OverriddenValue.Length, out long id, out _)
                        || !gone.Contains(id) || !standInsHere.TryGetValue(id, out long by)) continue;
                    Refer(i, id, by);
                    count.stoodIn++;
                }
            }

            // The distance a level that left covered goes to the one before it: the object would not be drawn there else.
            void TakeHeight(LodLevel level, LodLevel left)
            {
                if (level.height < 0 || left.height < 0) return;
                string own = lines[level.height], other = lines[left.height];
                lines[level.height] = own.Substring(0, own.IndexOf(HeightField, StringComparison.Ordinal)) + other.Substring(other.IndexOf(HeightField, StringComparison.Ordinal));
            }

            List<LodLevel> ReadLevels(Doc doc)
            {
                var levels = new List<LodLevel>();
                int i = doc.start + 1;
                while (i < doc.end && (inString[i] || !(lines.Trimmed(i).Length == LevelsField.Length && lines.At(i).Has(0, LevelsField)))) i++;
                LodLevel level = null;
                for (i++; i < doc.end; i++)
                {
                    var line = lines.Trimmed(i);
                    bool starts = line.Has(0, LevelStart);
                    if (!starts && line.Indent <= 2) break;
                    if (starts) levels.Add(level = new LodLevel { start = i });
                    if (level != null) ReadLevelLine(level, line, i);
                }
                return levels;
            }

            static void ReadLevelLine(LodLevel level, Line line, int i)
            {
                level.end = i + 1;
                // Four in: a level's own field, also the first, which its dash stands before.
                if (line.Has(4, HeightField)) level.height = i;
                else if (line.Has(0, SlotStart) && line.Number(SlotStart.Length, out long id, out _)) level.slots.Add((i, id));
            }
        }
    }
}
